using System.Windows;
using GvLive.Localization;
using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvLive.Views;

public partial class LiveConnectDialog : Window
{
    public RemoteLiveConnectionOptions? ConnectionOptions { get; private set; }
    public bool RememberPassword { get; private set; } = true;

    public LiveConnectDialog(AppSettings settings)
    {
        InitializeComponent();

        HostBox.Text = settings.RemoteHost ?? string.Empty;
        Port4550Box.Text = (settings.RemoteHttpPort is > 0 and <= 65535 ? settings.RemoteHttpPort.Value : 4550).ToString();
        Port5550Box.Text = (settings.RemoteViewLogPort is > 0 and <= 65535 ? settings.RemoteViewLogPort.Value : 5550).ToString();
        UsernameBox.Text = settings.RemoteUsername ?? string.Empty;

        if (!string.IsNullOrEmpty(settings.RemoteEncryptedPassword))
        {
            PasswordBox.Password = SecretStores.Default.Unprotect(SecretStores.RemotePasswordKey("gv-live"), settings.RemoteEncryptedPassword);
        }

        HostBox.Focus();
    }

    private void OnConnectClick(object sender, RoutedEventArgs e)
    {
        var host = HostBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(host))
        {
            MessageBox.Show(this, Loc.Instance["MsgValidationHost"], Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(Port4550Box.Text.Trim(), out var port4550) || port4550 is < 1 or > 65535 ||
            !int.TryParse(Port5550Box.Text.Trim(), out var port5550) || port5550 is < 1 or > 65535)
        {
            MessageBox.Show(this, Loc.Instance["MsgValidationPort"], Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ConnectionOptions = new RemoteLiveConnectionOptions
        {
            Host = host,
            Port4550 = port4550,
            Port5550 = port5550,
            Username = UsernameBox.Text.Trim(),
            Password = PasswordBox.Password
        };
        RememberPassword = SavePasswordBox.IsChecked == true;
        DialogResult = true;
    }
}
