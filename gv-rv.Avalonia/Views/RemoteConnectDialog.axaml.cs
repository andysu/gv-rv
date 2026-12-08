using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvRv.Avalonia.Views;

/// <summary>Server (Remote ViewLog, port 5552), credentials and days to load, as the WPF <c>RemoteConnectDialog</c>.</summary>
public partial class RemoteConnectDialog : Window
{
    private readonly Action<RemoteViewLogConnectionOptions, int>? _onTestedSuccessfully;

    public RemoteConnectDialog()
        : this(new AppSettings(), null)
    {
    }

    public RemoteConnectDialog(AppSettings settings, Action<RemoteViewLogConnectionOptions, int>? onTestedSuccessfully)
    {
        InitializeComponent();
        _onTestedSuccessfully = onTestedSuccessfully;
        var loc = Loc.Instance;
        Title = loc["RemoteConnectTitle"];
        HostLabel.Text = loc["RemoteHostLabel"];
        PortLabel.Text = loc["RemoteViewLogPortLabel"];
        DaysLabel.Text = loc["RemoteDaysLabel"];
        UserLabel.Text = loc["RemoteUserLabel"];
        PasswordLabel.Text = loc["RemotePasswordLabel"];
        TestButton.Content = loc["RemoteTestButton"];
        ConnectButton.Content = loc["RemoteConnectButton"];
        CancelButton.Content = loc["RemoteCancelButton"];

        HostBox.Text = settings.RemoteHost ?? string.Empty;
        PortBox.Text = (settings.RemoteViewLogPort is >= 1 and <= 65535
            ? settings.RemoteViewLogPort.Value
            : RemoteViewLogConnectionOptions.DefaultPort).ToString(CultureInfo.InvariantCulture);
        DaysBox.Text = (settings.RemoteDaysToLoad is >= 1 and <= 90 ? settings.RemoteDaysToLoad.Value : 2)
            .ToString(CultureInfo.InvariantCulture);
        UserBox.Text = settings.RemoteUsername ?? string.Empty;
        if (!string.IsNullOrEmpty(settings.RemoteEncryptedPassword))
        {
            PasswordBox.Text = SecretStores.Default.Unprotect(App.PasswordKey, settings.RemoteEncryptedPassword);
        }

        Opened += (_, _) => HostBox.Focus();
    }

    public RemoteViewLogConnectionOptions? ConnectionOptions { get; private set; }

    public int DaysToLoad { get; private set; } = 2;

    public RemoteTimeoutProfile? MeasuredTimeoutProfile { get; private set; }

    private RemoteViewLogConnectionOptions? BuildOptions(out int days)
    {
        var options = RemoteConnectInput.TryBuild(HostBox.Text, PortBox.Text, DaysBox.Text, UserBox.Text, PasswordBox.Text, out days, out var error);
        if (error is not null)
        {
            ShowStatus(Loc.Instance[error], isError: true);
        }

        return options;
    }

    private async void OnTestClick(object? sender, RoutedEventArgs e)
    {
        if (BuildOptions(out var days) is not { } options)
        {
            return;
        }

        TestButton.IsEnabled = false;
        ConnectButton.IsEnabled = false;
        ShowStatus("…", isError: false);
        try
        {
            var profile = await RemoteLatencyProbe.MeasureAsync(options.Host, options.Port);
            MeasuredTimeoutProfile = profile;
            using var client = new RemoteViewLogClient(options.Host, options.Port, options.Username, options.Password, profile);
            await client.ConnectAndLoginAsync();
            var cameras = 0;
            for (var cameraId = 1; cameraId <= 16; cameraId++)
            {
                if (await client.GetCameraInfoAsync(cameraId) is not null)
                {
                    cameras++;
                }
            }

            _onTestedSuccessfully?.Invoke(options, days);
            var ping = profile.MeasuredRttMs is { } rtt ? $" | Ping: {rtt} ms" : string.Empty;
            ShowStatus(Loc.Instance.Format("RemoteTestOkFormat", cameras) + ping, isError: false);
        }
        catch (Exception ex)
        {
            ShowStatus(Loc.Instance.Format("RemoteTestFailFormat", ex.Message), isError: true);
        }
        finally
        {
            TestButton.IsEnabled = true;
            ConnectButton.IsEnabled = true;
        }
    }

    private void OnConnectClick(object? sender, RoutedEventArgs e)
    {
        if (BuildOptions(out var days) is not { } options)
        {
            return;
        }

        ConnectionOptions = options;
        DaysToLoad = days;
        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void ShowStatus(string text, bool isError)
    {
        StatusText.Text = text;
        StatusText.IsVisible = true;
        StatusText.Classes.Set("error", isError);
    }
}
