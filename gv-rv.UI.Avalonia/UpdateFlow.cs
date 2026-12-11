using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvRv.UI;

/// <summary>
/// Update check and the update window of gv-rv.Avalonia and gv-live.Avalonia: on startup the window opens only
/// when a newer version with a package for this system exists ("Update" / "Later"); the menu command always reports the result.
/// </summary>
public sealed class UpdateFlow : IDisposable
{
    private readonly GitHubUpdateService _service;
    private readonly string _appName;
    private readonly Func<string> _getLang;
    private readonly Func<bool> _getAutoCheck;
    private readonly Action<bool> _setAutoCheck;
    private readonly Action _requestExit;
    private bool _startupRunning;
    private bool _checking;
    private bool _windowOpen;
    private bool _windowShown;

    /// <param name="requestExit">Closes the application after the installer step has started.</param>
    public UpdateFlow(
        UpdateAppKind app,
        string appName,
        Func<string> getLang,
        Func<bool> getAutoCheck,
        Action<bool> setAutoCheck,
        Action requestExit,
        GitHubUpdateService? service = null)
    {
        _service = service ?? new GitHubUpdateService(app: app);
        _appName = appName;
        _getLang = getLang;
        _getAutoCheck = getAutoCheck;
        _setAutoCheck = setAutoCheck;
        _requestExit = requestExit;
    }

    /// <summary>Background check on startup; silent unless an update can be offered.</summary>
    public async Task CheckOnStartupAsync(Window owner)
    {
        if (_startupRunning || !_getAutoCheck())
        {
            return;
        }

        _startupRunning = true;
        try
        {
            UpdateCheckResult result;
            try
            {
                result = await _service.CheckForUpdatesAsync();
            }
            catch (Exception)
            {
                return;
            }

            if (!result.IsUpdateAvailable || result.LatestRelease is null)
            {
                return;
            }

            // Do not stack the window on top of a dialog that is already open (connection, folder picker).
            while (owner.IsVisible && owner.OwnedWindows.Count > 0)
            {
                await Task.Delay(1000);
            }

            // The menu command may have shown the window meanwhile; do not offer the same update twice.
            if (owner.IsVisible && !_windowOpen && !_windowShown)
            {
                await ShowAsync(owner, result);
            }
        }
        finally
        {
            _startupRunning = false;
        }
    }

    /// <summary>Menu command: checks now and shows the result in any case.</summary>
    public async Task CheckNowAsync(Window? owner)
    {
        if (_checking || _windowOpen)
        {
            return;
        }

        _checking = true;
        try
        {
            UpdateCheckResult result;
            try
            {
                result = await _service.CheckForUpdatesAsync();
            }
            catch (Exception ex)
            {
                result = new UpdateCheckResult(false, GitHubUpdateService.GetCurrentAppVersion(), null, ex.Message);
            }

            if (!_windowOpen)
            {
                await ShowAsync(owner, result);
            }
        }
        finally
        {
            _checking = false;
        }
    }

    private async Task ShowAsync(Window? owner, UpdateCheckResult result)
    {
        var lang = _getLang();
        var release = result.LatestRelease;
        var offer = result.IsUpdateAvailable && release?.InstallerAsset is not null;
        var plan = offer ? UpdateInstaller.PlanForCurrentProcess(_service.Target) : null;
        var current = result.CurrentVersion.ToString(3);

        var heading = new TextBlock { FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var body = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var progress = new ProgressBar { Minimum = 0, Maximum = 1, IsVisible = false };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var autoCheck = new CheckBox { Content = UpdateTexts.AutoCheck(lang), IsChecked = _getAutoCheck() };
        var primary = new Button { Classes = { "accent" }, IsDefault = true, MinWidth = 96 };
        var later = new Button { Content = UpdateTexts.Later(lang), IsCancel = true, MinWidth = 96, IsVisible = offer };

        if (offer)
        {
            heading.Text = UpdateTexts.Available(lang, _appName, release!.Version.ToString(3));
            body.Text = UpdateTexts.Installed(lang, current) + "\n" + UpdateTexts.Note(lang, plan!.Mode, _appName);
            primary.Content = UpdateTexts.Update(lang, plan.Mode);
        }
        else
        {
            heading.Text = !string.IsNullOrWhiteSpace(result.ErrorMessage)
                ? UpdateTexts.CheckFailed(lang, result.ErrorMessage)
                : result.IsPackagePending
                    ? UpdateTexts.PackagePending(lang, release!.Version.ToString(3), current)
                    : UpdateTexts.UpToDate(lang, _appName, current);
            heading.FontSize = 14;
            heading.FontWeight = FontWeight.Normal;
            body.IsVisible = false;
            primary.Content = UpdateTexts.Close(lang);
            primary.IsCancel = true;
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { later, primary }
        };

        var window = new Window
        {
            Title = UpdateTexts.Title(lang),
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = owner is null,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 12,
                Children = { heading, body, progress, status, autoCheck, buttons }
            }
        };

        CancellationTokenSource? download = null;
        var exitAfterClose = false;
        var closed = false;
        later.Click += (_, _) => window.Close();
        window.Closing += (_, _) => download?.Cancel();
        window.Closed += (_, _) =>
        {
            closed = true;
            _windowOpen = false;
            var wanted = autoCheck.IsChecked == true;
            if (wanted != _getAutoCheck())
            {
                _setAutoCheck(wanted);
            }

            download?.Dispose();
            if (exitAfterClose)
            {
                _requestExit();
            }
        };

        primary.Click += async (_, _) =>
        {
            if (!offer)
            {
                window.Close();
                return;
            }

            if (!plan!.NeedsDownload)
            {
                if (TryStart(plan, null, release!.HtmlUrl, status) is not null)
                {
                    window.Close();
                }

                return;
            }

            primary.IsEnabled = false;
            later.Content = UpdateTexts.Cancel(lang);
            progress.Value = 0;
            progress.IsVisible = true;
            status.IsVisible = true;
            status.Text = UpdateTexts.Downloading(lang, 0);
            download = new CancellationTokenSource();
            string path;
            try
            {
                path = await _service.DownloadInstallerAsync(
                    release!.InstallerAsset!,
                    progress: new Progress<double>(p =>
                    {
                        progress.Value = p;
                        status.Text = UpdateTexts.Downloading(lang, p);
                    }),
                    cancellationToken: download.Token);
            }
            catch (OperationCanceledException) when (download.IsCancellationRequested)
            {
                // Closed with "Cancel" / Esc during the download.
                return;
            }
            catch (Exception ex)
            {
                // Includes the HttpClient timeout, which is also an OperationCanceledException.
                progress.IsVisible = false;
                status.Text = UpdateTexts.DownloadFailed(lang, ex.Message);
                later.Content = UpdateTexts.Later(lang);
                primary.IsEnabled = true;
                return;
            }

            // The window may have been closed after the last byte arrived: the user declined, start nothing.
            if (closed)
            {
                return;
            }

            if (TryStart(plan, path, release.HtmlUrl, status) is not { } closes)
            {
                progress.IsVisible = false;
                later.Content = UpdateTexts.Later(lang);
                primary.IsEnabled = true;
                return;
            }

            exitAfterClose = closes;
            window.Close();
        };

        _windowOpen = true;
        _windowShown = true;
        if (owner is not null)
        {
            await window.ShowDialog(owner);
        }
        else
        {
            var closedTask = new TaskCompletionSource();
            window.Closed += (_, _) => closedTask.TrySetResult();
            window.Show();
            await closedTask.Task;
        }
    }

    /// <summary>Starts the install step; null when it failed (the error is shown in <paramref name="status"/>).</summary>
    private bool? TryStart(UpdateInstallPlan plan, string? path, string releaseUrl, TextBlock status)
    {
        try
        {
            return UpdateInstaller.Start(plan, path, releaseUrl);
        }
        catch (Exception ex)
        {
            status.IsVisible = true;
            status.Text = UpdateTexts.StartFailed(_getLang(), ex.Message);
            return null;
        }
    }

    public void Dispose() => _service.Dispose();
}
