using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GvRv.Avalonia.ViewModels;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.UI;
using static GvRv.UI.Ui;

namespace GvRv.Avalonia.Views;

/// <summary>
/// Archive window: local folder or server (port 5552), cameras, recordings by date and the camera grid.
/// The same index and selection logic as the WPF gv-rv <c>MainWindow</c>; playback follows in item 64b.
/// </summary>
public partial class MainWindow : Window
{
    private readonly ArchiveIndexer _indexer = new();
    private readonly AviRepairService _aviRepairService = new();
    private readonly ArchiveSessionController _controller = new();
    private readonly List<ArchiveTile> _tiles = new(ArchiveLayout.MaxTiles);
    private readonly ObservableCollection<ArchiveTreeNode> _treeNodes = new();
    private readonly ConcurrentDictionary<string, AviRepairService.AviInspectionResult> _inspectionCache =
        new(StringComparer.Ordinal);

    private IArchiveSource? _source;
    private ArchiveIndexResult? _lastIndex;
    private CancellationTokenSource? _indexCts;
    private CancellationTokenSource? _inspectCts;
    private RemoteTimeoutProfile? _timeoutProfile;
    private string? _timeoutHost;
    private string? _pendingSourceTitle;
    private string? _indexError;
    private bool _indexing;
    private bool _refreshingCameras;

    public MainWindow()
    {
        InitializeComponent();
        _controller.SetLayoutMode(GridLayoutMode.Single);
        for (var i = 0; i < ArchiveLayout.MaxTiles; i++)
        {
            var tile = new ArchiveTile();
            _tiles.Add(tile);
            VideoGrid.Children.Add(tile);
        }

        RecordingsTree.ItemsSource = _treeNodes;
        Loc.Instance.LanguageChanged += (_, _) => ApplyTexts();
        ApplyTexts();
        ApplyGridLayout();
        Opened += OnWindowOpened;
        Closed += (_, _) =>
        {
            _indexCts?.Cancel();
            _inspectCts?.Cancel();
            (_source as IDisposable)?.Dispose();
        };
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        var folder = App.CurrentSettings.ArchiveDirectory;
        if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
        {
            await LoadSourceAsync(new LocalDirectoryArchiveSource(folder, _indexer, _aviRepairService), saveFolder: folder);
        }
    }

    private async void OnOpenFolderClick(object? sender, RoutedEventArgs e)
    {
        var options = new FolderPickerOpenOptions { Title = Loc.Instance["SelectArchiveFolderTitle"] };
        var saved = App.CurrentSettings.ArchiveDirectory;
        if (!string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved))
        {
            options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(saved);
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(options);
        var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await LoadSourceAsync(new LocalDirectoryArchiveSource(path, _indexer, _aviRepairService), saveFolder: path);
    }

    private async void OnOpenServerClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new RemoteConnectDialog(App.CurrentSettings, SaveRemoteSettings);
        if (!await dialog.ShowDialog<bool>(this) || dialog.ConnectionOptions is not { } options)
        {
            return;
        }

        var profile = dialog.MeasuredTimeoutProfile;
        if (profile is null && _timeoutProfile is not null &&
            string.Equals(_timeoutHost, options.Host, StringComparison.OrdinalIgnoreCase))
        {
            profile = _timeoutProfile;
        }

        profile ??= await RemoteLatencyProbe.MeasureAsync(options.Host, options.Port);
        _timeoutProfile = profile;
        _timeoutHost = options.Host;

        var end = DateTime.Today.AddDays(1).AddSeconds(-1);
        var start = DateTime.Today.AddDays(-(dialog.DaysToLoad - 1));
        var source = new RemoteViewLogArchiveSource(options, rangeStart: start, rangeEnd: end, timeoutProfile: profile);
        var days = dialog.DaysToLoad;
        await LoadSourceAsync(source, saveFolder: null, onFirstSuccess: () => SaveRemoteSettings(options, days));
    }

    private static void SaveRemoteSettings(RemoteViewLogConnectionOptions options, int days) =>
        App.SaveSettings(App.CurrentSettings with
        {
            RemoteHost = options.Host,
            RemoteViewLogPort = options.Port,
            RemoteDaysToLoad = days,
            RemoteUsername = options.Username,
            RemoteEncryptedPassword = SecretStores.Default.Protect(App.PasswordKey, options.Password)
        });

    /// <summary>Indexes a source; a server sends its index in batches, each shown as it arrives.</summary>
    private async Task LoadSourceAsync(IArchiveSource source, string? saveFolder, Action? onFirstSuccess = null)
    {
        _indexCts?.Cancel();
        _indexCts?.Dispose();
        _indexCts = new CancellationTokenSource();
        var token = _indexCts.Token;

        var previous = _source;
        _source = null;
        (previous as IDisposable)?.Dispose();
        _inspectionCache.Clear();
        _lastIndex = null;
        _indexError = null;
        _indexing = true;
        _pendingSourceTitle = ArchiveLayout.SourceTitle(source.Kind, source.DisplayName);
        ShowIndex(new ArchiveIndexResult([], [], TimeSpan.Zero), keepSelection: false);
        SourceButton.IsEnabled = false;
        AppLog.Info("archive", $"Open source {source.Kind}");

        try
        {
            ArchiveIndexResult result;
            if (source is RemoteViewLogArchiveSource remote)
            {
                var first = true;
                var progress = new Progress<ArchiveIndexResult>(batch =>
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    if (first)
                    {
                        onFirstSuccess?.Invoke();
                        onFirstSuccess = null;
                    }

                    _source = source;
                    ShowIndex(batch, keepSelection: !first);
                    first = false;
                });
                result = await remote.LoadIndexAsync(progress, token);
            }
            else
            {
                result = await source.LoadIndexAsync(token);
            }

            onFirstSuccess?.Invoke();
            _source = source;
            _indexing = false;
            ShowIndex(result, keepSelection: _lastIndex is not null);
            if (saveFolder is not null)
            {
                App.SaveSettings(App.CurrentSettings with { ArchiveDirectory = saveFolder });
            }

            AppLog.Info("archive", $"Index: {result.Segments.Count} segments in {result.Elapsed.TotalMilliseconds:F0} ms, " +
                $"{result.SkippedFiles.Count} skipped");
        }
        catch (OperationCanceledException)
        {
            _indexing = false;
        }
        catch (Exception ex)
        {
            AppLog.Error("archive", "Indexing failed", ex);
            _indexing = false;
            _indexError = ex.Message;
            if (_lastIndex is null)
            {
                _pendingSourceTitle = null;
            }
        }
        finally
        {
            SourceButton.IsEnabled = true;
            ApplyTexts();
        }
    }

    private void ShowIndex(ArchiveIndexResult index, bool keepSelection)
    {
        _lastIndex = index.Segments.Count > 0 || keepSelection ? index : null;
        if (keepSelection)
        {
            _controller.UpdateIndexPreservingSelection(index);
        }
        else
        {
            _controller.LoadIndex(index);
        }

        RefreshCameraList();
        PopulateRecordingsTree(keepExpanded: keepSelection);
        ApplyGridLayout();
        ApplyTexts();
    }

    private void RefreshCameraList()
    {
        _refreshingCameras = true;
        var cameras = _controller.AvailableCameras;
        CameraListBox.ItemsSource = cameras.Select(id => Loc.Instance.Format("CameraItemFormat", id)).ToList();
        var index = cameras.ToList().IndexOf(_controller.PrimaryCameraId);
        CameraListBox.SelectedIndex = cameras.Count == 0 ? -1 : Math.Max(0, index);
        _refreshingCameras = false;
    }

    private void OnCameraSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var cameras = _controller.AvailableCameras;
        if (_refreshingCameras || CameraListBox.SelectedIndex < 0 || CameraListBox.SelectedIndex >= cameras.Count)
        {
            return;
        }

        _controller.SelectPrimaryCamera(cameras[CameraListBox.SelectedIndex]);
        PopulateRecordingsTree(keepExpanded: false);
        ApplyGridLayout();
    }

    /// <summary>Dates of the selected camera, newest first; the newest one is expanded (as in WPF).</summary>
    private void PopulateRecordingsTree(bool keepExpanded)
    {
        HashSet<DateOnly> expanded = keepExpanded
            ? _treeNodes.OfType<DateTreeNode>().Where(n => n.IsExpanded).Select(n => n.Date).ToHashSet()
            : [];
        _inspectCts?.Cancel();
        _inspectCts = new CancellationTokenSource();
        var token = _inspectCts.Token;
        _treeNodes.Clear();

        var dates = _controller.GetAvailableDatesForPrimaryCamera().OrderByDescending(d => d).ToList();
        for (var i = 0; i < dates.Count; i++)
        {
            var node = new DateTreeNode(dates[i], _controller.GetSegmentsForPrimaryCameraOnDate(dates[i]));
            node.ChildrenLoaded += (_, _) => QueueInspection(node.Segments, token);
            _treeNodes.Add(node);
            if (keepExpanded ? expanded.Contains(node.Date) : i == 0)
            {
                node.IsExpanded = true;
            }
        }

        if (!keepExpanded && dates.Count > 0)
        {
            _controller.SelectDate(dates[0]);
        }

        NoRecordingsText.IsVisible = _source is not null && dates.Count == 0 && !_indexing;
    }

    /// <summary>Durations and damage of local files are read in the background; server segments carry them.</summary>
    private void QueueInspection(IEnumerable<SegmentTreeNode> nodes, CancellationToken token)
    {
        var pending = new List<SegmentTreeNode>();
        foreach (var node in nodes)
        {
            if (node.Segment.IsRemote)
            {
                node.ApplyInspectionResult(node.Segment.IsDamaged, node.Segment.Duration);
            }
            else if (_inspectionCache.TryGetValue(InspectionKey(node.Segment), out var cached))
            {
                node.ApplyInspectionResult(!cached.IsHealthy, cached.Duration);
            }
            else
            {
                pending.Add(node);
            }
        }

        if (pending.Count == 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                Parallel.ForEach(
                    pending,
                    new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8) },
                    node =>
                    {
                        var result = _inspectionCache.GetOrAdd(InspectionKey(node.Segment), _ => AviRepairService.InspectAvi(node.Segment.FilePath));
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!token.IsCancellationRequested)
                            {
                                node.ApplyInspectionResult(!result.IsHealthy, result.Duration);
                            }
                        });
                    });
            }
            catch (OperationCanceledException)
            {
                // Another camera or source was selected.
            }
        }, token);
    }

    private static string InspectionKey(ArchiveSegment segment) => $"{segment.FilePath}|{segment.FileSizeBytes}";

    private void OnRecordingSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        DateOnly? date = RecordingsTree.SelectedItem switch
        {
            DateTreeNode dateNode => dateNode.Date,
            SegmentTreeNode segment => segment.Date,
            _ => null
        };
        if (date is { } value)
        {
            _controller.SelectDate(value);
        }
    }

    private void OnToggleSidebarClick(object? sender, RoutedEventArgs e) => Sidebar.IsVisible = !Sidebar.IsVisible;

    private void OnGridItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && int.TryParse(tag, out var count) && Enum.IsDefined((GridLayoutMode)count))
        {
            _controller.SetLayoutMode((GridLayoutMode)count);
            ApplyGridLayout();
            UpdateSelectionStyles();
        }
    }

    private void ApplyGridLayout()
    {
        (VideoGrid.Rows, VideoGrid.Columns) = ArchiveLayout.Shape(_controller.LayoutMode);
        var visible = (int)_controller.LayoutMode;
        IReadOnlyList<int> cameras = _lastIndex is null ? [] : _controller.GetVisibleCameraIds();
        for (var i = 0; i < _tiles.Count; i++)
        {
            _tiles[i].IsVisible = i < visible;
            _tiles[i].Assign(i < cameras.Count ? cameras[i] : null);
        }
    }

    private void UpdateSelectionStyles()
    {
        Grid1Item.IsChecked = _controller.LayoutMode == GridLayoutMode.Single;
        Grid4Item.IsChecked = _controller.LayoutMode == GridLayoutMode.Quad;
        Grid8Item.IsChecked = _controller.LayoutMode == GridLayoutMode.Octa;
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
        SetIcon(SidebarButton, Icons.Videocam, loc["SidebarToolTip"]);
        SetIcon(MoreButton, Icons.MoreVert, loc["MoreMenu"]);
        GridIcon.Text = Icons.GridView;
        GridExpandIcon.Text = Icons.ExpandMore;
        SetAccessibleName(GridButton, loc["GridLabel"]);
        GridHeader.Header = loc["GridLabel"];

        SourceIcon.Text = _source?.Kind == ArchiveSourceKind.RemoteViewLogServer ? Icons.Dns : Icons.FolderOpen;
        SourceExpandIcon.Text = Icons.ExpandMore;
        SourceStatusText.Text = SourceStatus(out var details);
        SourceStatusText.Classes.Set("error", _indexError is not null);
        SetAccessibleName(SourceButton, $"{loc["OpenSourceToolTip"]}: {details}");
        OpenFolderItem.Header = loc["OpenFolderMenu"];
        OpenFolderItem.Icon = MenuIcon(Icons.FolderOpen);
        OpenServerItem.Header = loc["OpenServerMenu"];
        OpenServerItem.Icon = MenuIcon(Icons.Dns);

        ThemeMenu.Header = loc["ThemeLabel"];
        ThemeMenu.Icon = MenuIcon(Icons.Contrast);
        ThemeSystemItem.Header = loc["ThemeSystem"];
        ThemeDayItem.Header = loc["MenuThemeDay"];
        ThemeNightItem.Header = loc["MenuThemeNight"];
        LanguageMenu.Header = loc["MenuLanguage"];
        LanguageMenu.Icon = MenuIcon(Icons.Language);

        CamerasLabel.Text = loc["CamerasHeader"];
        RecordingsLabel.Text = loc["RecordingsHeader"];
        NoRecordingsText.Text = loc["NoRecordingsForCamera"];
        if (CameraListBox.ItemsSource is not null)
        {
            RefreshCameraList();
        }

        UpdateSelectionStyles();
        foreach (var tile in _tiles)
        {
            tile.ApplyTexts();
        }
    }

    /// <summary>Toolbar text: what is open and its size; <paramref name="details"/> is the full line for the tooltip.</summary>
    private string SourceStatus(out string details)
    {
        var loc = Loc.Instance;
        if (_indexError is not null)
        {
            details = $"{loc["IndexingError"]}: {_indexError}";
            return details;
        }

        if (_pendingSourceTitle is null)
        {
            details = loc["ArchiveNotSelected"];
            return details;
        }

        var segments = _lastIndex?.Segments.Count ?? 0;
        var summary = loc.Format("ArchiveSummaryFormat", _pendingSourceTitle, _controller.AvailableCameras.Count, segments);
        if (_indexing)
        {
            details = $"{_pendingSourceTitle} · {loc["IndexingArchive"]}";
            return segments > 0 ? $"{summary} · {loc["IndexingArchive"]}" : details;
        }

        details = _lastIndex is { } index
            ? $"{_source?.DisplayName} | " + loc.Format("ArchiveStatsFormat", index.Segments.Count, _controller.AvailableCameras.Count,
                index.SkippedFiles.Count, index.Elapsed.TotalMilliseconds)
            : summary;
        return summary;
    }

    private void OnThemeItemClick(object? sender, RoutedEventArgs e)
    {
        var mode = ReferenceEquals(sender, ThemeNightItem) ? AppThemeMode.Dark
            : ReferenceEquals(sender, ThemeDayItem) ? AppThemeMode.Light
            : AppThemeMode.System;
        App.ApplyTheme(mode);
        App.SaveSettings(App.CurrentSettings with { ThemeMode = mode, IsDarkTheme = mode == AppThemeMode.Dark });
        UpdateSelectionStyles();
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
}
