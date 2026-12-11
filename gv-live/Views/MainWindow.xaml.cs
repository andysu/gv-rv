using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GvLive.Localization;
using GvLive.Themes;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.Imaging;

namespace GvLive.Views;

public partial class MainWindow : Window
{
    private const int MaxTiles = 8;

    private readonly List<LiveTileControl> _tiles = new(MaxTiles);

    /// <summary>The Windows installer is shared: it updates both gv-rv and gv-live.</summary>
    private readonly GitHubUpdateService _updateService = new(app: UpdateAppKind.Live);

    private static readonly GvRv.Wpf.UpdateUiTexts UpdateTexts = new(
        key => Loc.Instance[key],
        () => Loc.Instance.CurrentLanguageCode,
        null,
        "AccentButtonStyle");

    private UpdateCheckResult? _latestUpdateCheck;
    private RemoteLiveConnectionOptions? _activeOptions;
    private IReadOnlyList<RemoteLiveCamera> _cameras = [];
    private int _gridMode; // 0 = Auto, 1, 4, 6, 8
    private RemoteLiveStreamProfile _streamProfile = RemoteLiveStreamProfile.Stream2;
    private int _nextTileIndex;
    private LiveTileControl? _fullscreenTile;
    private DateTime _videoAdjustClosedAt;

    public MainWindow()
    {
        InitializeComponent();

        for (var i = 0; i < MaxTiles; i++)
        {
            var tile = new LiveTileControl();
            tile.TileDoubleClicked += OnTileDoubleClicked;
            _tiles.Add(tile);
            VideoGrid.Children.Add(tile);
        }

        SetupVideoAdjust();
        UpdateToolbarSelectionStyles();
        UpdateConnectionButtonState();
        UpdateWindowTitle();
        UpdateUpdatesButtonText();
        ApplyGridLayout();
        Loaded += OnWindowLoaded;
    }

    private void SetupVideoAdjust()
    {
        var s = App.CurrentSettings;
        var initial = new VideoAdjustOptions(
            s.VideoBrightness,
            s.VideoContrast,
            s.VideoSmoothness,
            s.VideoFilterEnabled,
            s.VideoDeinterlace,
            s.VideoSharpness,
            s.VideoShadows,
            s.VideoTemporalDnr,
            s.VideoLocalContrast,
            s.VideoMotionObjects);
        VideoAdjustPanel.SetValues(initial);
        ApplyVideoAdjust(initial);

        VideoAdjustPanel.Adjusted += (_, options) => ApplyVideoAdjust(options);
        VideoAdjustPanel.Committed += (_, options) => SaveVideoAdjust(options);
        VideoAdjustPopup.Closed += (_, _) =>
        {
            _videoAdjustClosedAt = DateTime.UtcNow;
            SaveVideoAdjust(VideoAdjustPanel.CurrentOptions);
        };
        // The panel opens in its own popup window: keyboard focus goes into it, Esc closes it and returns focus to
        // the button.
        VideoAdjustPopup.Opened += (_, _) => VideoAdjustPanel.FocusFirst();
        VideoAdjustPopup.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                VideoAdjustPopup.IsOpen = false;
                VideoAdjustButton.Focus();
                e.Handled = true;
            }
        };
        // Slider changes are saved when the panel closes; closing the window with the panel open saves them too.
        Closing += (_, _) => SaveVideoAdjust(VideoAdjustPanel.CurrentOptions);
    }

    private void OnVideoAdjustClick(object sender, RoutedEventArgs e)
    {
        // A click on the button while the panel is open first closes the panel (StaysOpen="False"); it must not open it
        // again at once.
        if (DateTime.UtcNow - _videoAdjustClosedAt < TimeSpan.FromMilliseconds(300))
        {
            return;
        }

        VideoAdjustPopup.IsOpen = true;
    }

    private void ApplyVideoAdjust(VideoAdjustOptions options)
    {
        foreach (var tile in _tiles)
        {
            tile.SetVideoAdjustments(options);
        }

        VideoAdjustButton.SetResourceReference(
            ForegroundProperty,
            !options.IsIdentity || options.MotionObjects ? "ActiveTextBrush" : "TextPrimaryBrush");
    }

    private static void SaveVideoAdjust(VideoAdjustOptions options)
    {
        var updated = App.CurrentSettings with
        {
            VideoBrightness = options.Brightness,
            VideoContrast = options.Contrast,
            VideoSmoothness = options.Smoothness,
            VideoFilterEnabled = options.Enabled,
            VideoDeinterlace = options.Deinterlace,
            VideoSharpness = options.Sharpness,
            VideoShadows = options.Shadows,
            VideoTemporalDnr = options.TemporalDnr,
            VideoLocalContrast = options.LocalContrast,
            VideoMotionObjects = options.MotionObjects
        };
        if (updated != App.CurrentSettings)
        {
            App.SaveSettings(updated);
        }
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (App.CurrentSettings.AutoCheckUpdates)
        {
            _ = CheckForUpdatesSilentlyAsync();
        }

        var s = App.CurrentSettings;
        if (string.IsNullOrWhiteSpace(s.RemoteHost) ||
            string.IsNullOrWhiteSpace(s.RemoteUsername) ||
            string.IsNullOrEmpty(s.RemoteEncryptedPassword))
        {
            return;
        }

        var password = SecretStores.Default.Unprotect(SecretStores.RemotePasswordKey("gv-live"), s.RemoteEncryptedPassword);
        if (string.IsNullOrEmpty(password))
        {
            return;
        }

        var options = new RemoteLiveConnectionOptions
        {
            Host = s.RemoteHost,
            Port4550 = s.RemoteHttpPort is > 0 and <= 65535 ? s.RemoteHttpPort.Value : 4550,
            Port5550 = s.RemoteViewLogPort is > 0 and <= 65535 ? s.RemoteViewLogPort.Value : 5550,
            Username = s.RemoteUsername,
            Password = password
        };

        await ConnectWithOptionsAsync(options, showErrorDialog: false);
    }

    private async void OnConnectDisconnectClick(object sender, RoutedEventArgs e)
    {
        if (_activeOptions is not null)
        {
            Disconnect();
            return;
        }

        var dialog = new LiveConnectDialog(App.CurrentSettings) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.ConnectionOptions is null)
        {
            return;
        }

        var options = dialog.ConnectionOptions;
        var encryptedPwd = dialog.RememberPassword
            ? SecretStores.Default.Protect(SecretStores.RemotePasswordKey("gv-live"), options.Password)
            : null;

        App.SaveSettings(App.CurrentSettings with
        {
            RemoteHost = options.Host,
            RemoteHttpPort = options.Port4550,
            RemoteViewLogPort = options.Port5550,
            RemoteUsername = options.Username,
            RemoteEncryptedPassword = encryptedPwd
        });

        await ConnectWithOptionsAsync(options, showErrorDialog: true);
    }

    private async Task ConnectWithOptionsAsync(RemoteLiveConnectionOptions options, bool showErrorDialog)
    {
        ConnectDisconnectButton.IsEnabled = false;
        ConnectionStatusText.Text = Loc.Instance["StatusConnecting"];

        try
        {
            var client = new RemoteLiveClient();
            var cameras = await client.GetCamerasAsync(options);

            _activeOptions = options;
            _cameras = cameras;
            CameraListBox.ItemsSource = cameras;
            ConnectionStatusText.Text = string.Format(Loc.Instance["StatusConnected"], cameras.Count);

            if (cameras.Count > 0)
            {
                CameraListBox.SelectedIndex = 0;
                CameraSidebar.Visibility = Visibility.Collapsed;
                ApplyGridLayout();
                StartGridCameras();
            }
        }
        catch (Exception ex)
        {
            ConnectionStatusText.Text = string.Format(Loc.Instance["MsgConnectFailed"], ex.Message);
            if (showErrorDialog)
            {
                MessageBox.Show(
                    this,
                    string.Format(Loc.Instance["MsgConnectFailed"], ex.Message),
                    Title,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
        finally
        {
            ConnectDisconnectButton.IsEnabled = true;
            UpdateConnectionButtonState();
        }
    }

    private void Disconnect()
    {
        StopAllStreams();
        _activeOptions = null;
        _cameras = [];
        CameraListBox.ItemsSource = null;
        CameraSidebar.Visibility = Visibility.Visible;
        StartLiveButton.IsEnabled = false;
        ConnectionStatusText.Text = Loc.Instance["StatusDisconnected"];
        UpdateConnectionButtonState();
        ApplyGridLayout();
    }

    private void OnToggleSidebarClick(object sender, RoutedEventArgs e)
    {
        CameraSidebar.Visibility = CameraSidebar.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void OnCameraSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        StartLiveButton.IsEnabled = _activeOptions is not null && CameraListBox.SelectedItem is RemoteLiveCamera;
    }

    private void OnStartSelectedCameraClick(object sender, RoutedEventArgs e)
    {
        StartSelectedCamera();
    }

    private void OnCameraListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        StartSelectedCamera();
    }

    private void StartSelectedCamera()
    {
        if (_activeOptions is null || CameraListBox.SelectedItem is not RemoteLiveCamera camera)
        {
            return;
        }

        var visibleCount = GetVisibleTileCount();
        var targetTile = _tiles.Take(visibleCount).FirstOrDefault(t => t.AssignedCamera?.Index == camera.Index)
                         ?? _tiles.Take(visibleCount).FirstOrDefault(t => !t.IsStreaming);

        if (targetTile is null)
        {
            targetTile = _tiles[_nextTileIndex % visibleCount];
            _nextTileIndex = (_nextTileIndex + 1) % visibleCount;
        }

        targetTile.StartStream(_activeOptions, camera, _streamProfile);
    }

    private void OnStopAllClick(object sender, RoutedEventArgs e)
    {
        StopAllStreams();
    }

    private void StopAllStreams()
    {
        foreach (var tile in _tiles)
        {
            tile.StopStream();
        }
        _nextTileIndex = 0;
    }

    private void OnStream1Click(object sender, RoutedEventArgs e) => SetStreamProfile(RemoteLiveStreamProfile.Stream1);
    private void OnStream2Click(object sender, RoutedEventArgs e) => SetStreamProfile(RemoteLiveStreamProfile.Stream2);

    private void SetStreamProfile(RemoteLiveStreamProfile profile)
    {
        if (_streamProfile == profile)
        {
            return;
        }

        _streamProfile = profile;
        UpdateToolbarSelectionStyles();

        if (_activeOptions is null)
        {
            return;
        }

        // Restart currently streaming tiles with the newly selected stream profile.
        var visibleCount = GetVisibleTileCount();
        for (var i = 0; i < visibleCount; i++)
        {
            var cam = _tiles[i].AssignedCamera;
            if (cam is not null && _tiles[i].IsStreaming)
            {
                _tiles[i].StartStream(_activeOptions, cam, _streamProfile);
            }
        }
    }

    private void OnGridAutoClick(object sender, RoutedEventArgs e) => SetGridMode(0);
    private void OnGrid1Click(object sender, RoutedEventArgs e) => SetGridMode(1);
    private void OnGrid4Click(object sender, RoutedEventArgs e) => SetGridMode(4);
    private void OnGrid6Click(object sender, RoutedEventArgs e) => SetGridMode(6);
    private void OnGrid8Click(object sender, RoutedEventArgs e) => SetGridMode(8);

    private void SetGridMode(int mode)
    {
        _fullscreenTile = null;
        _gridMode = mode;
        UpdateToolbarSelectionStyles();
        ApplyGridLayout();

        var visibleCount = GetVisibleTileCount();
        for (var i = visibleCount; i < _tiles.Count; i++)
        {
            _tiles[i].StopStream();
        }

        if (_activeOptions is not null && _cameras.Count > 0)
        {
            StartGridCameras();
        }
    }

    private void StartGridCameras()
    {
        if (_activeOptions is null || _cameras.Count == 0)
        {
            return;
        }

        var visibleCount = GetVisibleTileCount();
        var activeSet = _tiles
            .Take(visibleCount)
            .Where(t => t.IsStreaming && t.AssignedCamera is not null)
            .Select(t => t.AssignedCamera!.Index)
            .ToHashSet();

        var camCursor = 0;
        for (var i = 0; i < visibleCount; i++)
        {
            if (_tiles[i].IsStreaming)
            {
                continue;
            }

            while (camCursor < _cameras.Count && activeSet.Contains(_cameras[camCursor].Index))
            {
                camCursor++;
            }

            if (camCursor >= _cameras.Count)
            {
                break;
            }

            var cam = _cameras[camCursor++];
            activeSet.Add(cam.Index);
            _tiles[i].StartStream(_activeOptions, cam, _streamProfile);
            _nextTileIndex = (i + 1) % visibleCount;
        }
    }

    private int GetVisibleTileCount()
    {
        if (_gridMode > 0)
        {
            return _gridMode;
        }

        return _cameras.Count > 0 ? Math.Clamp(_cameras.Count, 1, MaxTiles) : 4;
    }

    private void OnTileDoubleClicked(object? sender, EventArgs e)
    {
        if (sender is not LiveTileControl clicked)
        {
            return;
        }

        _fullscreenTile = ReferenceEquals(_fullscreenTile, clicked) ? null : clicked;
        ApplyGridLayout();
    }

    private void ApplyGridLayout()
    {
        if (_fullscreenTile is not null)
        {
            VideoGrid.Rows = 1;
            VideoGrid.Columns = 1;
            foreach (var tile in _tiles)
            {
                tile.Visibility = ReferenceEquals(tile, _fullscreenTile)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            return;
        }

        var visibleCount = GetVisibleTileCount();
        (VideoGrid.Rows, VideoGrid.Columns) = visibleCount switch
        {
            1 => (1, 1),
            2 => (1, 2),
            <= 4 => (2, 2),
            <= 6 => (2, 3),
            _ => (2, 4)
        };

        for (var i = 0; i < _tiles.Count; i++)
        {
            _tiles[i].Visibility = i < visibleCount ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void UpdateToolbarSelectionStyles()
    {
        var accentStyle = (Style)FindResource("AccentButtonStyle");
        var defaultStyle = (Style)FindResource(typeof(Button));

        Stream1Button.Style = _streamProfile == RemoteLiveStreamProfile.Stream1 ? accentStyle : defaultStyle;
        Stream2Button.Style = _streamProfile == RemoteLiveStreamProfile.Stream2 ? accentStyle : defaultStyle;

        GridAutoButton.Style = _gridMode == 0 ? accentStyle : defaultStyle;
        Grid1Button.Style = _gridMode == 1 ? accentStyle : defaultStyle;
        Grid4Button.Style = _gridMode == 4 ? accentStyle : defaultStyle;
        Grid6Button.Style = _gridMode == 6 ? accentStyle : defaultStyle;
        Grid8Button.Style = _gridMode == 8 ? accentStyle : defaultStyle;
    }

    private void UpdateConnectionButtonState()
    {
        var accentStyle = (Style)FindResource("AccentButtonStyle");
        var defaultStyle = (Style)FindResource(typeof(Button));

        if (_activeOptions is not null)
        {
            ConnectDisconnectButton.Content = Loc.Instance["BtnDisconnect"];
            ConnectDisconnectButton.Style = defaultStyle;
        }
        else
        {
            ConnectDisconnectButton.Content = Loc.Instance["BtnConnect"];
            ConnectDisconnectButton.Style = accentStyle;
        }
    }

    /// <summary>Theme menu: System (follows Windows), Day, Night — as in the Avalonia application.</summary>
    private void OnToggleThemeClick(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
        };

        (AppThemeMode Mode, string Key)[] items =
        [
            (AppThemeMode.System, "ThemeSystem"),
            (AppThemeMode.Light, "ThemeDay"),
            (AppThemeMode.Dark, "ThemeNight")
        ];

        foreach (var (mode, key) in items)
        {
            var item = new MenuItem
            {
                Header = Loc.Instance[key],
                IsCheckable = true,
                IsChecked = ThemeManager.SelectedTheme == mode
            };
            var selected = mode;
            item.Click += (_, _) => SelectTheme(selected);
            menu.Items.Add(item);
        }

        // Not attached as the button's ContextMenu: a right click would open this menu again with stale checks.
        menu.IsOpen = true;
    }

    private void SelectTheme(AppThemeMode mode)
    {
        ThemeManager.ApplyTheme(mode);
        App.SaveSettings(App.CurrentSettings with
        {
            ThemeMode = ThemeManager.SelectedTheme,
            IsDarkTheme = ThemeManager.SelectedTheme == AppThemeMode.Dark
        });
    }

    /// <summary>"Updates", or "Update to vX.Y.Z" in the accent colour when a newer version was found.</summary>
    private void UpdateUpdatesButtonText()
    {
        if (_latestUpdateCheck is { IsUpdateAvailable: true, LatestRelease: not null })
        {
            CheckUpdatesButton.Content = string.Format(
                Loc.Instance["CheckUpdatesAvailableFormat"],
                _latestUpdateCheck.LatestRelease.Version.ToString(3));
            CheckUpdatesButton.SetResourceReference(BackgroundProperty, "AccentBrush");
            CheckUpdatesButton.SetResourceReference(ForegroundProperty, "AccentTextBrush");
        }
        else
        {
            CheckUpdatesButton.Content = Loc.Instance["CheckUpdates"];
            CheckUpdatesButton.ClearValue(BackgroundProperty);
            CheckUpdatesButton.ClearValue(ForegroundProperty);
        }
    }

    private async Task CheckForUpdatesSilentlyAsync()
    {
        try
        {
            var result = await _updateService.CheckForUpdatesAsync();
            if (result.IsUpdateAvailable)
            {
                _latestUpdateCheck = result;
                UpdateUpdatesButtonText();
            }
        }
        catch
        {
            // Startup check errors are not shown, as in gv-rv.
        }
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        try
        {
            var result = await _updateService.CheckForUpdatesAsync();
            _latestUpdateCheck = result;
            UpdateUpdatesButtonText();

            var (autoCheckUpdates, installerLaunched) = GvRv.Wpf.UpdateDialog.ShowCheckResult(
                this,
                _updateService,
                result,
                App.CurrentSettings.AutoCheckUpdates,
                UpdateTexts);
            if (autoCheckUpdates != App.CurrentSettings.AutoCheckUpdates)
            {
                App.SaveSettings(App.CurrentSettings with { AutoCheckUpdates = autoCheckUpdates });
            }

            if (installerLaunched)
            {
                Application.Current.Shutdown();
            }
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void OnToggleLanguageClick(object sender, RoutedEventArgs e)
    {
        var next = Loc.Instance.CurrentLanguageCode == "uk" ? "en" : "uk";
        Loc.Instance.SetLanguage(next);
        App.SaveSettings(App.CurrentSettings with { Language = next });
        UpdateConnectionButtonState();
        UpdateUpdatesButtonText();
        UpdateWindowTitle();
        if (_activeOptions is not null && _cameras.Count > 0)
        {
            ConnectionStatusText.Text = string.Format(Loc.Instance["StatusConnected"], _cameras.Count);
        }
        else
        {
            ConnectionStatusText.Text = Loc.Instance["StatusDisconnected"];
        }
    }

    private void UpdateWindowTitle()
    {
        Title = AppVersionHelper.FormatWindowTitle(Loc.Instance["AppTitle"], typeof(MainWindow).Assembly);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        StopAllStreams();
        base.OnClosing(e);
    }
}
