using System.Windows;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.Localization;

namespace GvRv.Views;

/// <summary>
/// Prompts for remote GeoVision Remote ViewLog (port 5552) connection details and tests connectivity.
/// </summary>
public partial class RemoteConnectDialog : Window
{
    private readonly Action<RemoteViewLogConnectionOptions, int>? _onConnectionTestedSuccess;

    public RemoteConnectDialog(
        AppSettings? savedSettings = null,
        Action<RemoteViewLogConnectionOptions, int>? onConnectionTestedSuccess = null)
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

        var password = SecretStores.Default.Unprotect(SecretStores.RemotePasswordKey("gv-rv"), settings.RemoteEncryptedPassword);
        if (!string.IsNullOrEmpty(password))
        {
            PasswordInput.Password = password;
        }
    }

    public RemoteViewLogConnectionOptions? ConnectionOptions { get; private set; }

    public int DaysToLoad { get; private set; } = 2;

    public RemoteTimeoutProfile? MeasuredTimeoutProfile { get; private set; }

    private bool TryBuildInputs(out RemoteViewLogConnectionOptions? options, out int days)
    {
        options = null;
        days = 2;

        var host = HostTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(host) ||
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
        if (!TryBuildInputs(out var options, out var days) || options is null)
        {
            return;
        }

        TestButton.IsEnabled = false;
        ConnectButton.IsEnabled = false;
        StatusText.Text = "...";
        try
        {
            var profile = await RemoteLatencyProbe.MeasureAsync(options.Host, options.Port);
            MeasuredTimeoutProfile = profile;

            using var client = new RemoteViewLogClient(options.Host, options.Port, options.Username, options.Password, profile);
            await client.ConnectAndLoginAsync();

            var camCount = 0;
            for (var camId = 1; camId <= 16; camId++)
            {
                if (await client.GetCameraInfoAsync(camId) is not null)
                {
                    camCount++;
                }
            }

            _onConnectionTestedSuccess?.Invoke(options, days);
            var pingText = profile.MeasuredRttMs.HasValue ? $" | Ping: {profile.MeasuredRttMs.Value} ms" : string.Empty;
            StatusText.Text = Loc.Instance.Format("RemoteTestOkFormat", camCount) + pingText;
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
        if (!TryBuildInputs(out var options, out var days) || options is null)
        {
            return;
        }

        ConnectionOptions = options;
        DaysToLoad = days;
        DialogResult = true;
    }
}
