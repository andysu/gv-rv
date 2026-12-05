using System.Diagnostics;
using System.Windows;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.Localization;

namespace GvRv.Views;

/// <summary>
/// Displays available GitHub release details and downloads/launches the Windows x86 installer.
/// </summary>
public partial class UpdateDialog : Window
{
    private readonly GitHubUpdateService _updateService;
    private readonly GitHubReleaseInfo _release;
    private CancellationTokenSource? _downloadCts;
    private bool _isDownloading;

    public UpdateDialog(
        GitHubUpdateService updateService,
        Version currentVersion,
        GitHubReleaseInfo release,
        bool autoCheckUpdates)
    {
        InitializeComponent();

        _updateService = updateService;
        _release = release;

        HeaderText.Text = Loc.Instance.Format(
            "UpdateAvailableHeaderFormat",
            release.Version.ToString(3),
            currentVersion.ToString(3));

        ReleaseNotesBox.Text = string.IsNullOrWhiteSpace(release.ReleaseNotes)
            ? release.TagName
            : release.ReleaseNotes.Trim();

        AutoCheckBox.IsChecked = autoCheckUpdates;
        OpenPageButton.IsEnabled = !string.IsNullOrWhiteSpace(release.HtmlUrl);

        if (release.InstallerAsset is null)
        {
            InstallButton.IsEnabled = false;
            ProgressPanel.Visibility = Visibility.Visible;
            DownloadProgressBar.Visibility = Visibility.Collapsed;
            ProgressStatusText.Text = Loc.Instance["UpdateNoInstallerAsset"];
        }

        Closing += (_, _) => _downloadCts?.Cancel();
    }

    public bool AutoCheckUpdates => AutoCheckBox.IsChecked == true;

    public bool InstallerLaunched { get; private set; }

    private void OpenPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_release.HtmlUrl))
        {
            return;
        }

        Process.Start(new ProcessStartInfo(_release.HtmlUrl)
        {
            UseShellExecute = true
        });
    }

    private void CancelOrLaterButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            _downloadCts?.Cancel();
            return;
        }

        DialogResult = false;
        Close();
    }

    private async void InstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (_release.InstallerAsset is null || _isDownloading)
        {
            return;
        }

        _isDownloading = true;
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();

        InstallButton.IsEnabled = false;
        CancelOrLaterButton.Content = Loc.Instance["UpdateCancel"];
        ProgressPanel.Visibility = Visibility.Visible;
        DownloadProgressBar.Visibility = Visibility.Visible;
        DownloadProgressBar.Value = 0;
        ProgressStatusText.Text = Loc.Instance.Format("UpdateDownloadingFormat", 0);

        var progress = new Progress<double>(ratio =>
        {
            var pct = Math.Clamp(ratio * 100.0, 0.0, 100.0);
            DownloadProgressBar.Value = pct;
            ProgressStatusText.Text = Loc.Instance.Format("UpdateDownloadingFormat", pct);
        });

        try
        {
            var installerPath = await _updateService.DownloadInstallerAsync(
                _release.InstallerAsset,
                progress: progress,
                cancellationToken: _downloadCts.Token);

            Process.Start(new ProcessStartInfo(installerPath)
            {
                UseShellExecute = true
            });

            InstallerLaunched = true;
            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            ResetAfterDownloadEnd();
            ProgressPanel.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ResetAfterDownloadEnd();
            MessageBox.Show(
                this,
                Loc.Instance.Format("UpdateDownloadFailedFormat", ex.Message),
                Loc.Instance["UpdateAvailableTitle"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void ResetAfterDownloadEnd()
    {
        _isDownloading = false;
        InstallButton.IsEnabled = _release.InstallerAsset is not null;
        CancelOrLaterButton.Content = Loc.Instance["UpdateLater"];
    }
}
