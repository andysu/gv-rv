using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using GvRv.Core.Models;
using GvRv.Core.Services;

namespace GvLive.Avalonia.Views;

/// <summary>Live view window, the same behaviour as the WPF gv-live <c>MainWindow</c>.</summary>
public partial class MainWindow : Window
{
    private readonly List<LiveTile> _tiles = new(LiveGridLayout.MaxTiles);
    private RemoteLiveConnectionOptions? _activeOptions;
    private IReadOnlyList<RemoteLiveCamera> _cameras = [];
    private int _gridMode; // 0 = Auto, 1, 4, 6, 8
    private RemoteLiveStreamProfile _streamProfile = RemoteLiveStreamProfile.Stream2;
    private int _nextTileIndex;
    private LiveTile? _fullscreenTile;
    private LiveTile? _selectedTile;
    private bool _connecting;
    private string? _connectionError;

    public MainWindow()
    {
        InitializeComponent();
        for (var i = 0; i < LiveGridLayout.MaxTiles; i++)
        {
            var tile = new LiveTile();
            tile.TileDoubleClicked += OnTileDoubleClicked;
            tile.TileSelected += (_, _) => _selectedTile = tile;
            _tiles.Add(tile);
            VideoGrid.Children.Add(tile);
        }

        Loc.Instance.LanguageChanged += (_, _) => ApplyTexts();
        ApplyTexts();
        UpdateSelectionStyles();
        ApplyGridLayout();
        Opened += OnWindowOpened;
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        var s = App.CurrentSettings;
        if (string.IsNullOrWhiteSpace(s.RemoteHost) || string.IsNullOrWhiteSpace(s.RemoteUsername) ||
            string.IsNullOrEmpty(s.RemoteEncryptedPassword))
        {
            return;
        }

        var password = SecretStores.Default.Unprotect(App.PasswordKey, s.RemoteEncryptedPassword);
        if (string.IsNullOrEmpty(password))
        {
            return;
        }

        await ConnectAsync(new RemoteLiveConnectionOptions
        {
            Host = s.RemoteHost,
            Port4550 = s.RemoteHttpPort is > 0 and <= 65535 ? s.RemoteHttpPort.Value : 4550,
            Port5550 = s.RemoteViewLogPort is > 0 and <= 65535 ? s.RemoteViewLogPort.Value : 5550,
            Username = s.RemoteUsername,
            Password = password
        });
    }

    private void OnDisconnectClick(object? sender, RoutedEventArgs e) => Disconnect();

    private async void OnConnectClick(object? sender, RoutedEventArgs e)
    {
        if (_activeOptions is not null)
        {
            return;
        }

        var dialog = new ConnectDialog(App.CurrentSettings);
        if (!await dialog.ShowDialog<bool>(this) || dialog.ConnectionOptions is not { } options)
        {
            return;
        }

        App.SaveSettings(App.CurrentSettings with
        {
            RemoteHost = options.Host,
            RemoteHttpPort = options.Port4550,
            RemoteViewLogPort = options.Port5550,
            RemoteUsername = options.Username,
            RemoteEncryptedPassword = NullIfEmpty(SecretStores.Default.Protect(App.PasswordKey, dialog.RememberPassword ? options.Password : null))
        });

        await ConnectAsync(options);
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private async Task ConnectAsync(RemoteLiveConnectionOptions options)
    {
        _connecting = true;
        _connectionError = null;
        ConnectionButton.IsEnabled = false;
        ApplyTexts();
        try
        {
            var cameras = await new RemoteLiveClient().GetCamerasAsync(options);
            _activeOptions = options;
            _cameras = cameras;
            CameraListBox.ItemsSource = cameras;
            if (cameras.Count > 0)
            {
                CameraListBox.SelectedIndex = 0;
                CameraSidebar.IsVisible = false;
                ApplyGridLayout();
                StartGridCameras();
            }
        }
        catch (Exception ex)
        {
            _connectionError = ex.Message;
        }
        finally
        {
            _connecting = false;
            ConnectionButton.IsEnabled = true;
            ApplyTexts();
        }
    }

    private void Disconnect()
    {
        StopAllStreams();
        _activeOptions = null;
        _cameras = [];
        CameraListBox.ItemsSource = null;
        CameraSidebar.IsVisible = true;
        StartLiveButton.IsEnabled = false;
        _connectionError = null;
        ApplyTexts();
        ApplyGridLayout();
    }

    private void OnToggleSidebarClick(object? sender, RoutedEventArgs e) => CameraSidebar.IsVisible = !CameraSidebar.IsVisible;

    private void OnCameraSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        StartLiveButton.IsEnabled = _activeOptions is not null && CameraListBox.SelectedItem is RemoteLiveCamera;

    private void OnStartSelectedCameraClick(object? sender, RoutedEventArgs e) => StartSelectedCamera();

    private void OnCameraListDoubleTapped(object? sender, RoutedEventArgs e) => StartSelectedCamera();

    private void StartSelectedCamera()
    {
        if (_activeOptions is null || CameraListBox.SelectedItem is not RemoteLiveCamera camera)
        {
            return;
        }

        var visible = VisibleTileCount();
        var target = _tiles.Take(visible).FirstOrDefault(t => t.AssignedCamera?.Index == camera.Index)
                     ?? _tiles.Take(visible).FirstOrDefault(t => !t.IsStreaming);
        if (target is null)
        {
            target = _tiles[_nextTileIndex % visible];
            _nextTileIndex = (_nextTileIndex + 1) % visible;
        }

        target.StartStream(_activeOptions, camera, _streamProfile);
    }

    private void OnStopAllClick(object? sender, RoutedEventArgs e) => StopAllStreams();

    private void StopAllStreams()
    {
        foreach (var tile in _tiles)
        {
            tile.StopStream();
        }

        _nextTileIndex = 0;
    }

    private void OnStream1Click(object? sender, RoutedEventArgs e) => SetStreamProfile(RemoteLiveStreamProfile.Stream1);

    private void OnStream2Click(object? sender, RoutedEventArgs e) => SetStreamProfile(RemoteLiveStreamProfile.Stream2);

    private void SetStreamProfile(RemoteLiveStreamProfile profile)
    {
        if (_streamProfile == profile)
        {
            return;
        }

        _streamProfile = profile;
        UpdateSelectionStyles();
        if (_activeOptions is null)
        {
            return;
        }

        foreach (var tile in _tiles.Take(VisibleTileCount()))
        {
            if (tile.AssignedCamera is { } camera && tile.IsStreaming)
            {
                tile.StartStream(_activeOptions, camera, _streamProfile);
            }
        }
    }

    private void OnGridItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && int.TryParse(tag, out var mode))
        {
            SetGridMode(mode);
        }
    }

    private void SetGridMode(int mode)
    {
        _fullscreenTile = null;
        _gridMode = mode;
        UpdateSelectionStyles();
        ApplyGridLayout();
        var visible = VisibleTileCount();
        for (var i = visible; i < _tiles.Count; i++)
        {
            _tiles[i].StopStream();
        }

        StartGridCameras();
    }

    private void StartGridCameras()
    {
        if (_activeOptions is null || _cameras.Count == 0)
        {
            return;
        }

        var visible = VisibleTileCount();
        var active = _tiles.Take(visible)
            .Where(t => t.IsStreaming && t.AssignedCamera is not null)
            .Select(t => t.AssignedCamera!.Index)
            .ToHashSet();
        var cursor = 0;
        for (var i = 0; i < visible; i++)
        {
            if (_tiles[i].IsStreaming)
            {
                continue;
            }

            while (cursor < _cameras.Count && active.Contains(_cameras[cursor].Index))
            {
                cursor++;
            }

            if (cursor >= _cameras.Count)
            {
                break;
            }

            var camera = _cameras[cursor++];
            active.Add(camera.Index);
            _tiles[i].StartStream(_activeOptions, camera, _streamProfile);
            _nextTileIndex = (i + 1) % visible;
        }
    }

    private int VisibleTileCount() => LiveGridLayout.VisibleTileCount(_gridMode, _cameras.Count);

    private void OnTileDoubleClicked(object? sender, EventArgs e)
    {
        if (sender is LiveTile tile)
        {
            _fullscreenTile = ReferenceEquals(_fullscreenTile, tile) ? null : tile;
            ApplyGridLayout();
        }
    }

    private void ApplyGridLayout()
    {
        if (_fullscreenTile is not null)
        {
            VideoGrid.Rows = 1;
            VideoGrid.Columns = 1;
            foreach (var tile in _tiles)
            {
                tile.IsVisible = ReferenceEquals(tile, _fullscreenTile);
            }

            return;
        }

        var visible = VisibleTileCount();
        (VideoGrid.Rows, VideoGrid.Columns) = LiveGridLayout.Shape(visible);
        for (var i = 0; i < _tiles.Count; i++)
        {
            _tiles[i].IsVisible = i < visible;
        }
    }

    private void UpdateSelectionStyles()
    {
        Stream1Item.IsChecked = _streamProfile == RemoteLiveStreamProfile.Stream1;
        Stream2Item.IsChecked = _streamProfile == RemoteLiveStreamProfile.Stream2;
        GridAutoItem.IsChecked = _gridMode == 0;
        Grid1Item.IsChecked = _gridMode == 1;
        Grid4Item.IsChecked = _gridMode == 4;
        Grid6Item.IsChecked = _gridMode == 6;
        Grid8Item.IsChecked = _gridMode == 8;
        ThemeSystemItem.IsChecked = App.ThemeMode == AppThemeMode.System;
        ThemeDayItem.IsChecked = App.ThemeMode == AppThemeMode.Light;
        ThemeNightItem.IsChecked = App.ThemeMode == AppThemeMode.Dark;
        LanguageEnItem.IsChecked = Loc.Instance.CurrentLanguageCode == "en";
        LanguageUkItem.IsChecked = Loc.Instance.CurrentLanguageCode == "uk";
    }

    private void ApplyTexts()
    {
        var loc = Loc.Instance;
        Title = AppVersionHelper.FormatWindowTitle(loc["AppTitle"], typeof(MainWindow).Assembly);
        SetIcon(CamerasButton, Icons.Videocam, loc["LblCameras"]);
        SetIcon(MoreButton, Icons.MoreVert, loc["BtnMore"]);
        GridIcon.Text = Icons.GridView;
        GridExpandIcon.Text = Icons.ExpandMore;
        ConnectionExpandIcon.Text = Icons.ExpandMore;
        SetAccessibleName(GridButton, $"{loc["LblGrid"].TrimEnd(':')} / {loc["LblStream"].TrimEnd(':')}");

        var connected = _activeOptions is not null;
        ConnectionDot.Classes.Set("connected", connected);
        ConnectionStatusText.Text = _connecting
            ? loc["StatusConnecting"]
            : _connectionError is not null
                ? string.Format(loc["MsgConnectFailed"], _connectionError)
                : connected ? string.Format(loc["StatusConnected"], _cameras.Count) : loc["StatusDisconnected"];
        SetAccessibleName(ConnectionButton, $"{loc["LblConnection"]}: {ConnectionStatusText.Text}");
        ConnectItem.Header = loc["BtnConnect"];
        ConnectItem.Icon = MenuIcon(Icons.Link);
        ConnectItem.IsVisible = !connected;
        DisconnectItem.Header = loc["BtnDisconnect"];
        DisconnectItem.Icon = MenuIcon(Icons.LinkOff);
        DisconnectItem.IsVisible = connected;

        GridHeader.Header = loc["LblGrid"].TrimEnd(':');
        GridAutoItem.Header = loc["BtnGridAuto"];
        StreamHeader.Header = loc["LblStream"].TrimEnd(':');
        FullscreenHintItem.Header = loc["HintFullscreen"];
        FullscreenHintItem.Icon = MenuIcon(Icons.Fullscreen);
        Stream1Item.Header = loc["BtnStream1"];
        Stream2Item.Header = loc["BtnStream2"];
        StopAllItem.Header = loc["BtnStopLive"];
        StopAllItem.Icon = MenuIcon(Icons.StopCircle);
        ThemeMenu.Header = loc["BtnTheme"];
        ThemeMenu.Icon = MenuIcon(Icons.Contrast);
        ThemeSystemItem.Header = loc["ThemeSystem"];
        ThemeDayItem.Header = loc["ThemeDay"];
        ThemeNightItem.Header = loc["ThemeNight"];
        LanguageMenu.Header = loc["LblLanguage"];
        LanguageMenu.Icon = MenuIcon(Icons.Language);

        CamerasLabel.Text = loc["LblCameras"];
        StartLiveButton.Content = loc["BtnStartLive"];
        UpdateSelectionStyles();
        foreach (var tile in _tiles)
        {
            tile.ApplyTexts();
        }
    }

    private static void SetIcon(Button button, string glyph, string name)
    {
        button.Content = glyph;
        SetAccessibleName(button, name);
    }

    /// <summary>Icon-only controls get a tooltip and a name for screen readers.</summary>
    private static void SetAccessibleName(Control control, string name)
    {
        AutomationProperties.SetName(control, name);
        ToolTip.SetTip(control, name);
    }

    private static TextBlock MenuIcon(string glyph) => new() { Text = glyph, Classes = { "icon" } };

    private void OnThemeItemClick(object? sender, RoutedEventArgs e)
    {
        var mode = ReferenceEquals(sender, ThemeNightItem) ? AppThemeMode.Dark
            : ReferenceEquals(sender, ThemeDayItem) ? AppThemeMode.Light
            : AppThemeMode.System;
        App.ApplyTheme(mode);
        App.SaveSettings(App.CurrentSettings with { ThemeMode = mode, IsDarkTheme = mode == AppThemeMode.Dark });
        ApplyTexts();
    }

    private void OnLanguageItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string code })
        {
            Loc.Instance.SetLanguage(code);
            App.SaveSettings(App.CurrentSettings with { Language = code });
            UpdateSelectionStyles();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.F11)
        {
            var tile = _fullscreenTile is not null ? null : _selectedTile ?? _tiles.FirstOrDefault(t => t.IsVisible);
            _fullscreenTile = tile;
            ApplyGridLayout();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _fullscreenTile is not null)
        {
            _fullscreenTile = null;
            ApplyGridLayout();
            e.Handled = true;
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        StopAllStreams();
        base.OnClosing(e);
    }
}
