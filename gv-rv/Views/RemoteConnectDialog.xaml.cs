using System.Windows;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.Localization;

namespace GvRv.Views;

/// <summary>
/// Prompts for remote GeoVision server connection details and tests HTTP/ViewLog connectivity.
/// </summary>
public partial class RemoteConnectDialog : Window
{
    private readonly Action<RemoteViewLogConnectionOptions, int, int>? _onConnectionTestedSuccess;

    public RemoteConnectDialog(
        AppSettings? savedSettings = null,
        Action<RemoteViewLogConnectionOptions, int, int>? onConnectionTestedSuccess = null)
    {
        InitializeComponent();
        _onConnectionTestedSuccess = onConnectionTestedSuccess;
        if (savedSettings is not null)
        {
            ApplySavedSettings(savedSettings);
        }
    }

    private void ApplySavedSettings(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.RemoteHost))
        {
            HostTextBox.Text = settings.RemoteHost;
        }

        if (settings.RemoteHttpPort is >= 1 and <= 65535)
        {
            HttpPortTextBox.Text = settings.RemoteHttpPort.Value.ToString();
        }

        if (settings.RemoteViewLogPort is >= 1 and <= 65535)
        {
            ViewLogPortTextBox.Text = settings.RemoteViewLogPort.Value.ToString();
        }

        if (settings.RemoteDaysToLoad is >= 1 and <= 90)
        {
            DaysTextBox.Text = settings.RemoteDaysToLoad.Value.ToString();
        }

        if (!string.IsNullOrWhiteSpace(settings.RemoteUsername))
        {
            UserTextBox.Text = settings.RemoteUsername;
        }

        var password = SecretProtector.Unprotect(settings.RemoteEncryptedPassword);
        if (!string.IsNullOrEmpty(password))
        {
            PasswordInput.Password = password;
        }
    }

    public RemoteViewLogConnectionOptions? ConnectionOptions { get; private set; }

    public int HttpPort { get; private set; } = 80;

    public int DaysToLoad { get; private set; } = 2;

    public RemoteTimeoutProfile? MeasuredTimeoutProfile { get; private set; }

    private bool TryBuildInputs(out RemoteViewLogConnectionOptions? options, out int httpPort, out int days)
    {
        options = null;
        httpPort = 80;
        days = 2;

        var host = HostTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(host) ||
            !int.TryParse(HttpPortTextBox.Text.Trim(), out httpPort) || httpPort is < 1 or > 65535 ||
            !int.TryParse(ViewLogPortTextBox.Text.Trim(), out var vlPort) || vlPort is < 1 or > 65535 ||
            !int.TryParse(DaysTextBox.Text.Trim(), out days) || days is < 1 or > 90)
        {
            StatusText.Text = Loc.Instance["RemoteValidationError"];
            return false;
        }

        options = new RemoteViewLogConnectionOptions(
            host: host,
            port: vlPort,
            username: UserTextBox.Text.Trim(),
            password: PasswordInput.Password);
        return true;
    }

    private async void TestButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBuildInputs(out var options, out var httpPort, out var days) || options is null)
        {
            return;
        }

        TestButton.IsEnabled = false;
        ConnectButton.IsEnabled = false;
        StatusText.Text = "...";
        try
        {
            var profile = await RemoteLatencyProbe.MeasureAsync(options.Host, httpPort);
            MeasuredTimeoutProfile = profile;
            using var client = new RemoteHttpArchiveClient(requestTimeout: profile.HttpRequestTimeout);
            var baseUri = new Uri($"http://{options.Host}:{httpPort}");
            var idKey = await client.LoginAsync(baseUri, options.Username, options.Password);
            var cameras = await client.GetCamerasAsync(baseUri, idKey);
            _onConnectionTestedSuccess?.Invoke(options, httpPort, days);
            var pingText = profile.MeasuredRttMs.HasValue ? $" | Ping: {profile.MeasuredRttMs.Value} ms" : string.Empty;
            StatusText.Text = Loc.Instance.Format("RemoteTestOkFormat", cameras.Count) + pingText;
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Instance.Format("RemoteTestFailFormat", ex.Message);
        }
        finally
        {
            TestButton.IsEnabled = true;
            ConnectButton.IsEnabled = true;
        }
    }

    private void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBuildInputs(out var options, out var httpPort, out var days) || options is null)
        {
            return;
        }

        ConnectionOptions = options;
        HttpPort = httpPort;
        DaysToLoad = days;
        DialogResult = true;
    }
}
