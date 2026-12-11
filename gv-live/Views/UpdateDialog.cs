using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvRv.Wpf;

/// <summary>
/// Texts and button styles of the update dialog; each WPF application passes its own strings
/// (keys <c>Update*</c> / <c>CheckUpdates*</c> in <c>Resources/Strings*.resx</c>) and style keys.
/// </summary>
public sealed class UpdateUiTexts(Func<string, string> text, Func<string> languageCode, string? flatButtonStyleKey, string accentButtonStyleKey)
{
    public string this[string key] => text(key);

    public string Format(string key, params object[] args) =>
        string.Format(CultureInfo.GetCultureInfo(languageCode()), text(key), args);

    public string? FlatButtonStyleKey { get; } = flatButtonStyleKey;

    public string AccentButtonStyleKey { get; } = accentButtonStyleKey;
}

/// <summary>
/// Update dialog of the WPF gv-rv and gv-live (shared source, linked into gv-rv): new and installed versions,
/// release notes, download progress, "Open Releases Page", "Later" / "Cancel" and "Download &amp; Install".
/// One installer updates both applications.
/// </summary>
public sealed class UpdateDialog : Window
{
    private readonly GitHubUpdateService _updateService;
    private readonly GitHubReleaseInfo _release;
    private readonly UpdateUiTexts _texts;
    private readonly StackPanel _progressPanel = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 12) };
    private readonly TextBlock _progressStatusText = new() { FontSize = 12, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _downloadProgressBar = new() { Minimum = 0, Maximum = 100, Height = 8 };
    private readonly CheckBox _autoCheckBox = new() { Margin = new Thickness(0, 0, 0, 14) };
    private readonly Button _openPageButton = new();
    private readonly Button _cancelOrLaterButton = new() { Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _installButton = new();
    private CancellationTokenSource? _downloadCts;
    private bool _isDownloading;
    private bool _closed;

    public UpdateDialog(
        GitHubUpdateService updateService,
        Version currentVersion,
        GitHubReleaseInfo release,
        bool autoCheckUpdates,
        UpdateUiTexts texts)
    {
        _updateService = updateService;
        _release = release;
        _texts = texts;

        Title = texts["UpdateAvailableTitle"];
        Width = 520;
        Height = 420;
        MinWidth = 440;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        ShowInTaskbar = false;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        SetResourceReference(BackgroundProperty, "WindowBgBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");

        var header = new TextBlock
        {
            Text = texts.Format("UpdateAvailableHeaderFormat", release.Version.ToString(3), currentVersion.ToString(3)),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        };

        var notes = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(release.ReleaseNotes) ? release.TagName : release.ReleaseNotes.Trim(),
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8),
            FontSize = 13
        };
        notes.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var notesBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(2),
            Margin = new Thickness(0, 0, 0, 12),
            Child = notes
        };
        notesBorder.SetResourceReference(Border.BackgroundProperty, "SurfaceBgBrush");
        notesBorder.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");

        _progressStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _progressPanel.Children.Add(_progressStatusText);
        _progressPanel.Children.Add(_downloadProgressBar);

        _autoCheckBox.Content = texts["UpdateAutoCheckLabel"];
        _autoCheckBox.IsChecked = autoCheckUpdates;
        _autoCheckBox.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");

        _openPageButton.Content = texts["UpdateOpenReleasesPage"];
        _openPageButton.IsEnabled = !string.IsNullOrWhiteSpace(release.HtmlUrl);
        _cancelOrLaterButton.Content = texts["UpdateLater"];
        _installButton.Content = texts["UpdateDownloadAndInstall"];
        foreach (var button in new[] { _openPageButton, _cancelOrLaterButton })
        {
            if (texts.FlatButtonStyleKey is { } flat)
            {
                button.SetResourceReference(StyleProperty, flat);
                button.SetResourceReference(BackgroundProperty, "SurfaceAltBgBrush");
            }
        }

        _installButton.SetResourceReference(StyleProperty, texts.AccentButtonStyleKey);
        _openPageButton.Click += (_, _) => OpenReleasePage();
        _cancelOrLaterButton.Click += OnCancelOrLaterClick;
        _installButton.Click += OnInstallClick;

        var rightButtons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(rightButtons, Dock.Right);
        rightButtons.Children.Add(_cancelOrLaterButton);
        rightButtons.Children.Add(_installButton);
        var buttons = new DockPanel { LastChildFill = false };
        buttons.Children.Add(rightButtons);
        buttons.Children.Add(_openPageButton);

        var grid = new Grid { Margin = new Thickness(18) };
        foreach (var height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = height });
        }

        var headerPanel = new StackPanel();
        headerPanel.Children.Add(header);
        if (release.MissingPrerequisites != WindowsUpdatePrerequisites.None)
        {
            // The lite update would leave a program that does not start or play: the full installer was chosen.
            var missing = new List<string>();
            if (release.MissingPrerequisites.HasFlag(WindowsUpdatePrerequisites.DotNetRuntime))
            {
                missing.Add(texts["UpdateMissingDotNet"]);
            }

            if (release.MissingPrerequisites.HasFlag(WindowsUpdatePrerequisites.GeoCodec))
            {
                missing.Add(texts["UpdateMissingCodecs"]);
            }

            var reason = new TextBlock
            {
                Text = texts.Format("UpdateFullInstallerReasonFormat", string.Join(", ", missing)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            };
            reason.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            headerPanel.Children.Add(reason);
        }

        AddRow(grid, headerPanel, 0);
        AddRow(grid, notesBorder, 1);
        AddRow(grid, _progressPanel, 2);
        AddRow(grid, _autoCheckBox, 3);
        AddRow(grid, buttons, 4);
        Content = grid;

        if (release.InstallerAsset is null)
        {
            _installButton.IsEnabled = false;
            _progressPanel.Visibility = Visibility.Visible;
            _downloadProgressBar.Visibility = Visibility.Collapsed;
            _progressStatusText.Text = texts["UpdateNoInstallerAsset"];
        }

        Closing += (_, _) => _downloadCts?.Cancel();
        Closed += (_, _) =>
        {
            _closed = true;
            _downloadCts?.Dispose();
        };
    }

    public bool AutoCheckUpdates => _autoCheckBox.IsChecked == true;

    public bool InstallerLaunched { get; private set; }

    /// <summary>
    /// Shows the result of a manual check: an error, "latest version", "installer not in the release yet",
    /// or this dialog. Returns the dialog's choice of the startup check and whether the installer was started
    /// (then the application must close).
    /// </summary>
    public static (bool AutoCheckUpdates, bool InstallerLaunched) ShowCheckResult(
        Window owner,
        GitHubUpdateService updateService,
        UpdateCheckResult result,
        bool autoCheckUpdates,
        UpdateUiTexts texts)
    {
        if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            MessageBox.Show(owner, texts.Format("UpdateCheckFailedFormat", result.ErrorMessage), texts["UpdateUpToDateTitle"], MessageBoxButton.OK, MessageBoxImage.Warning);
            return (autoCheckUpdates, false);
        }

        if (result.IsPackagePending)
        {
            MessageBox.Show(
                owner,
                texts.Format("UpdatePackagePendingFormat", result.LatestRelease!.Version.ToString(3), result.CurrentVersion.ToString(3)),
                texts["UpdateUpToDateTitle"],
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return (autoCheckUpdates, false);
        }

        if (!result.IsUpdateAvailable || result.LatestRelease is null)
        {
            MessageBox.Show(owner, texts.Format("UpdateUpToDateMessageFormat", result.CurrentVersion.ToString(3)), texts["UpdateUpToDateTitle"], MessageBoxButton.OK, MessageBoxImage.Information);
            return (autoCheckUpdates, false);
        }

        var dialog = new UpdateDialog(updateService, result.CurrentVersion, result.LatestRelease, autoCheckUpdates, texts)
        {
            Owner = owner,
            Icon = owner.Icon
        };
        dialog.ShowDialog();
        return (dialog.AutoCheckUpdates, dialog.InstallerLaunched);
    }

    private static void AddRow(Grid grid, UIElement element, int row)
    {
        Grid.SetRow(element, row);
        grid.Children.Add(element);
    }

    private void OpenReleasePage()
    {
        if (!string.IsNullOrWhiteSpace(_release.HtmlUrl))
        {
            Process.Start(new ProcessStartInfo(_release.HtmlUrl) { UseShellExecute = true });
        }
    }

    private void OnCancelOrLaterClick(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            _downloadCts?.Cancel();
            return;
        }

        DialogResult = false;
    }

    private async void OnInstallClick(object sender, RoutedEventArgs e)
    {
        if (_release.InstallerAsset is null || _isDownloading)
        {
            return;
        }

        _isDownloading = true;
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();

        _installButton.IsEnabled = false;
        _cancelOrLaterButton.Content = _texts["UpdateCancel"];
        _progressPanel.Visibility = Visibility.Visible;
        _downloadProgressBar.Visibility = Visibility.Visible;
        _downloadProgressBar.Value = 0;
        _progressStatusText.Text = _texts.Format("UpdateDownloadingFormat", 0);

        var progress = new Progress<double>(ratio =>
        {
            var pct = Math.Clamp(ratio * 100.0, 0.0, 100.0);
            _downloadProgressBar.Value = pct;
            _progressStatusText.Text = _texts.Format("UpdateDownloadingFormat", pct);
        });

        try
        {
            var installerPath = await _updateService.DownloadInstallerAsync(
                _release.InstallerAsset,
                progress: progress,
                cancellationToken: _downloadCts.Token);

            // Closed while the last bytes were written: the user declined, start nothing.
            if (_closed)
            {
                return;
            }

            Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
            InstallerLaunched = true;
            DialogResult = true;
        }
        catch (OperationCanceledException) when (_downloadCts.IsCancellationRequested)
        {
            if (!_closed)
            {
                ResetAfterDownloadEnd();
                _progressPanel.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            if (_closed)
            {
                return;
            }

            ResetAfterDownloadEnd();
            MessageBox.Show(
                this,
                _texts.Format("UpdateDownloadFailedFormat", ex.Message),
                _texts["UpdateAvailableTitle"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void ResetAfterDownloadEnd()
    {
        _isDownloading = false;
        _installButton.IsEnabled = _release.InstallerAsset is not null;
        _cancelOrLaterButton.Content = _texts["UpdateLater"];
    }
}
