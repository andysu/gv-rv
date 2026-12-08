using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvLive.Avalonia.Views;

/// <summary>Server address, ports 4550/5550 and credentials, as the WPF <c>LiveConnectDialog</c>.</summary>
public partial class ConnectDialog : Window
{
    public ConnectDialog()
        : this(new AppSettings())
    {
    }

    public ConnectDialog(AppSettings settings)
    {
        InitializeComponent();
        var loc = Loc.Instance;
        Title = loc["ConnectTitle"];
        HostLabel.Text = loc["LblHost"];
        Port4550Label.Text = loc["LblPort4550"];
        Port5550Label.Text = loc["LblPort5550"];
        UsernameLabel.Text = loc["LblUsername"];
        PasswordLabel.Text = loc["LblPassword"];
        SavePasswordBox.Content = loc["LblSavePassword"];
        OkButton.Content = loc["BtnOk"];
        CancelButton.Content = loc["BtnCancel"];

        HostBox.Text = settings.RemoteHost ?? string.Empty;
        Port4550Box.Text = Port(settings.RemoteHttpPort, 4550);
        Port5550Box.Text = Port(settings.RemoteViewLogPort, 5550);
        UsernameBox.Text = settings.RemoteUsername ?? string.Empty;
        if (!string.IsNullOrEmpty(settings.RemoteEncryptedPassword))
        {
            PasswordBox.Text = SecretStores.Default.Unprotect(App.PasswordKey, settings.RemoteEncryptedPassword);
        }

        Opened += (_, _) => HostBox.Focus();
    }

    public RemoteLiveConnectionOptions? ConnectionOptions { get; private set; }

    public bool RememberPassword { get; private set; } = true;

    private static string Port(int? value, int fallback) =>
        (value is > 0 and <= 65535 ? value.Value : fallback).ToString(CultureInfo.InvariantCulture);

    private void OnConnectClick(object? sender, RoutedEventArgs e)
    {
        var host = HostBox.Text?.Trim() ?? string.Empty;
        if (host.Length == 0)
        {
            ShowError("MsgValidationHost");
            return;
        }

        if (!int.TryParse(Port4550Box.Text?.Trim(), out var port4550) || port4550 is < 1 or > 65535 ||
            !int.TryParse(Port5550Box.Text?.Trim(), out var port5550) || port5550 is < 1 or > 65535)
        {
            ShowError("MsgValidationPort");
            return;
        }

        ConnectionOptions = new RemoteLiveConnectionOptions
        {
            Host = host,
            Port4550 = port4550,
            Port5550 = port5550,
            Username = UsernameBox.Text?.Trim() ?? string.Empty,
            Password = PasswordBox.Text ?? string.Empty
        };
        RememberPassword = SavePasswordBox.IsChecked == true;
        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void ShowError(string key)
    {
        ErrorText.Text = Loc.Instance[key];
        ErrorText.IsVisible = true;
    }
}
