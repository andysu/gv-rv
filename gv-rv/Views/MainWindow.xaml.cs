using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.Imaging;
using GvRv.Localization;
using GvRv.Themes;
using GvRv.ViewModels;
using Microsoft.Win32;

namespace GvRv.Views;

/// <summary>
/// Main application window: camera-first date/segment tree, Metro Light/Dark themes, and bottom playback controls.
/// </summary>
public partial class MainWindow : Window
{
    private readonly ArchiveIndexer _indexer = new();
    private readonly AviRepairService _aviRepairService = new();
    private readonly AviMotionAnalyzer _motionAnalyzer;
    private readonly ArchiveSessionController _controller = new();
    private readonly GitHubUpdateService _updateService = new();
    private readonly CodecDialogSuppressor _codecDialogSuppressor = new();
    private readonly List<CameraTileControl> _tiles = new(8);
    private readonly Dictionary<CameraTileControl, CancellationTokenSource> _tileLoadCts = new();
    private readonly Dictionary<int, int> _keyIntervalByCamera = new();
    private readonly Dictionary<CameraTileControl, int> _consecutiveFailures = new();
    private const int MaxConsecutiveSegmentFailures = 20;
    private readonly ConcurrentDictionary<string, AviRepairService.AviInspectionResult> _aviInspectionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SegmentMotionResult> _motionCacheByFile = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MotionInterval> _currentDayMotionIntervals = new();
    private readonly ObservableCollection<DateTreeNode> _treeNodes = new();
    private readonly DispatcherTimer _playbackTimer;

    private AppSettings _settings;
    private IArchiveSource? _archiveSource;
    private CancellationTokenSource? _indexCts;
    private CancellationTokenSource? _treeInspectCts;
    private CancellationTokenSource? _motionCts;
    private bool _isAnalyzingMotion;
    private int _motionDoneCount;
    private int _motionTotalCount;
    private ArchiveIndexResult? _lastIndexResult;
    private UpdateCheckResult? _latestUpdateCheck;
    private IReadOnlyList<DailyTimelineHelper.ProjectedSegment> _projectedTimelineSegments = Array.Empty<DailyTimelineHelper.ProjectedSegment>();
    private Rectangle? _dayPlayheadRect;
    private Rectangle? _dayHoverLine;
    private int _lastTimelineCameraId = -1;
    private DateOnly? _lastTimelineDate;
    private double _lastTimelineWidth = -1;
    private double _timelineViewStartSec;
    private double _timelineViewEndSec = DailyTimelineHelper.FullDaySeconds;
    private double _lastRenderedViewStartSec = -1;
    private double _lastRenderedViewEndSec = -1;
    private double _lastTimelineHoverX = -1;
    private bool _isPanningTimeline;
    private Point _timelinePanStartPoint;
    private double _timelinePanStartViewSec;
    private double _timelinePanEndViewSec;
    private string _archiveStatusKey = "ArchiveNotSelected";
    private DateTime? _lastObservedTimeOfDay;
    private bool _isPlaying;
    private bool _isUpdatingSlider;
    private bool _isDraggingSlider;
    private bool _isRefreshingCameras;
    private bool _isInitializingLanguage;
    private bool _isInitializingTheme;
    private bool _isInitializingVideoAdjustments;

    public MainWindow()
    {
        InitializeComponent();
        _motionAnalyzer = new AviMotionAnalyzer(_aviRepairService);
        _settings = AppSettingsStore.Default.Load(Loc.Instance.CurrentLanguageCode);
        RecordingsTreeView.ItemsSource = _treeNodes;

        _controller.SetLayoutMode(GridLayoutMode.Single);

        _isInitializingLanguage = true;
        LanguageComboBox.SelectedIndex = Loc.Instance.CurrentLanguageCode == "uk" ? 1 : 0;
        _isInitializingLanguage = false;
        SyncThemeSelectors();

        Loc.Instance.LanguageChanged += (_, _) => RefreshLocalizedUi();
        ThemeManager.Instance.PropertyChanged += (_, _) =>
        {
            ApplyThemeChrome();
            ApplyLayoutGrid();
            UpdateThemeButtonText();
            RedrawDailyTimeline(force: true);
        };
        Deactivated += (_, _) => HideTimelineCursorLegend();
        LocationChanged += (_, _) => HideTimelineCursorLegend();

        for (var i = 0; i < 8; i++)
        {
            var tile = new CameraTileControl();
            tile.SegmentEnded += Tile_SegmentEnded;
            tile.SegmentFailed += Tile_SegmentFailed;
            tile.SessionFullyRead += Tile_SessionFullyRead;
            tile.SetVideoAdjustments(VideoAdjustFromSettings(_settings));
            _tiles.Add(tile);
            VideoGrid.Children.Add(tile);
        }

        SetVideoAdjustControls(VideoAdjustFromSettings(_settings));

        _playbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _playbackTimer.Tick += PlaybackTimer_Tick;

        ApplyThemeChrome();
        ApplyLayoutGrid();
        UpdateSpeedButtons();
        UpdateSaveClipButtonState();
        RefreshLocalizedUi();
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= MainWindow_Loaded;
        if (_settings.AutoCheckUpdates)
        {
            _ = CheckForUpdatesSilentlyAsync();
        }

        var savedDir = _settings.ArchiveDirectory;
        if (!string.IsNullOrWhiteSpace(savedDir) && Directory.Exists(savedDir))
        {
            await LoadArchiveDirectoryAsync(savedDir, showErrorDialog: false);
        }

        if (!string.IsNullOrWhiteSpace(_settings.RemoteHost) && !string.IsNullOrWhiteSpace(_settings.RemoteUsername))
        {
            _ = ProbeSavedRemoteLatencyAsync(_settings.RemoteHost, _settings.RemoteViewLogPort ?? 5552);
        }
    }

    private RemoteTimeoutProfile? _remoteTimeoutProfile;
    private string? _remoteTimeoutHost;

    private async Task ProbeSavedRemoteLatencyAsync(string host, int httpPort)
    {
        try
        {
            var profile = await RemoteLatencyProbe.MeasureAsync(host, httpPort);
            _remoteTimeoutProfile = profile;
            _remoteTimeoutHost = host;
        }
        catch
        {
            // Ignore background startup probe failures.
        }
    }

    private async void OpenArchiveButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Loc.Instance["SelectArchiveFolderTitle"]
        };

        var savedDir = _settings.ArchiveDirectory;
        if (!string.IsNullOrWhiteSpace(savedDir) && Directory.Exists(savedDir))
        {
            dialog.InitialDirectory = savedDir;
        }

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        await LoadArchiveDirectoryAsync(dialog.FolderName, showErrorDialog: true);
    }

    private async void OpenRemoteButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new RemoteConnectDialog(_settings, SaveRemoteConnectionSettings)
        {
            Owner = this
        };
        if (dialog.ShowDialog() != true || dialog.ConnectionOptions is null)
        {
            return;
        }

        var timeoutProfile = dialog.MeasuredTimeoutProfile;
        if (timeoutProfile is null)
        {
            if (_remoteTimeoutProfile is not null &&
                string.Equals(_remoteTimeoutHost, dialog.ConnectionOptions.Host, StringComparison.OrdinalIgnoreCase))
            {
                timeoutProfile = _remoteTimeoutProfile;
            }
            else
            {
                timeoutProfile = await RemoteLatencyProbe.MeasureAsync(dialog.ConnectionOptions.Host, dialog.ConnectionOptions.Port);
                _remoteTimeoutProfile = timeoutProfile;
                _remoteTimeoutHost = dialog.ConnectionOptions.Host;
            }
        }
        else
        {
            _remoteTimeoutProfile = timeoutProfile;
            _remoteTimeoutHost = dialog.ConnectionOptions.Host;
        }

        var end = DateTime.Today.AddDays(1).AddSeconds(-1);
        var start = DateTime.Today.AddDays(-(dialog.DaysToLoad - 1));
        var source = new RemoteViewLogArchiveSource(
            dialog.ConnectionOptions,
            rangeStart: start,
            rangeEnd: end,
            timeoutProfile: timeoutProfile);

        await LoadArchiveSourceAsync(
            source,
            saveArchiveDirectory: null,
            showErrorDialog: true,
            onFirstSuccess: () => SaveRemoteConnectionSettings(dialog.ConnectionOptions, dialog.DaysToLoad));
    }

    private void SaveRemoteConnectionSettings(RemoteViewLogConnectionOptions options, int daysToLoad)
    {
        SaveSettings(
            remoteHost: options.Host,
            remoteViewLogPort: options.Port,
            remoteDaysToLoad: daysToLoad,
            remoteUsername: options.Username,
            remoteEncryptedPassword: SecretStores.Default.Protect(SecretStores.RemotePasswordKey("gv-rv"), options.Password));
    }

    private Task LoadArchiveDirectoryAsync(string folderPath, bool showErrorDialog)
    {
        var source = new LocalDirectoryArchiveSource(folderPath, _indexer, _aviRepairService);
        return LoadArchiveSourceAsync(source, saveArchiveDirectory: folderPath, showErrorDialog: showErrorDialog);
    }

    private async Task LoadArchiveSourceAsync(
        IArchiveSource source,
        string? saveArchiveDirectory,
        bool showErrorDialog,
        Action? onFirstSuccess = null)
    {
        _indexCts?.Cancel();
        _indexCts?.Dispose();
        _indexCts = new CancellationTokenSource();
        var token = _indexCts.Token;

        OpenArchiveButton.IsEnabled = false;
        OpenRemoteButton.IsEnabled = false;
        // Tiles stop their playback sessions before the source closes their connections.
        ClearAllTiles();
        var previousSource = _archiveSource;
        _archiveSource = null;
        if (previousSource is RemoteViewLogArchiveSource)
        {
            await Task.WhenAny(
                Task.WhenAll(_tiles.Select(t => t.WhenSessionsDisposedAsync())),
                Task.Delay(TimeSpan.FromSeconds(3)));
        }

        (previousSource as IDisposable)?.Dispose();
        _keyIntervalByCamera.Clear();
        _aviInspectionCache.Clear();
        _lastIndexResult = null;
        _controller.LoadIndex(new ArchiveIndexResult(Array.Empty<ArchiveSegment>(), Array.Empty<string>(), TimeSpan.Zero));
        RefreshCameraList(selectFirst: true);
        PopulateRecordingsTreeForPrimaryCamera();

        _archiveStatusKey = "IndexingArchive";
        UpdateArchiveStatusText();
        AppLog.Info("archive", $"Open source {source.Kind} '{source.DisplayName}'");

        try
        {
            if (source is RemoteViewLogArchiveSource remoteSource)
            {
                var firstBatchHandled = false;
                var firstSuccessInvoked = false;
                var progress = new Progress<ArchiveIndexResult>(batch =>
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    _archiveSource = source;
                    if (!firstSuccessInvoked)
                    {
                        firstSuccessInvoked = true;
                        onFirstSuccess?.Invoke();
                    }

                    _lastIndexResult = batch;
                    _archiveStatusKey = "ArchiveStatsFormat";
                    UpdateArchiveStatusText();

                    if (!firstBatchHandled)
                    {
                        firstBatchHandled = true;
                        _controller.LoadIndex(batch);
                        RefreshCameraList(selectFirst: true);
                        PopulateRecordingsTreeForPrimaryCamera();
                    }
                    else
                    {
                        _controller.UpdateIndexPreservingSelection(batch);
                        RefreshCameraList(selectFirst: false);
                        MergeRecordingsTreeForPrimaryCamera();
                    }
                });

                var finalResult = await remoteSource.LoadIndexAsync(progress, token);
                LogIndexResult(finalResult);
                _archiveSource = source;
                if (!firstSuccessInvoked)
                {
                    onFirstSuccess?.Invoke();
                }

                _lastIndexResult = finalResult;
                _archiveStatusKey = "ArchiveStatsFormat";
                UpdateArchiveStatusText();

                if (!firstBatchHandled)
                {
                    _controller.LoadIndex(finalResult);
                    RefreshCameraList(selectFirst: true);
                    PopulateRecordingsTreeForPrimaryCamera();
                }
                else
                {
                    _controller.UpdateIndexPreservingSelection(finalResult);
                    RefreshCameraList(selectFirst: false);
                    MergeRecordingsTreeForPrimaryCamera();
                }
            }
            else
            {
                var result = await source.LoadIndexAsync(token);
                LogIndexResult(result);
                _archiveSource = source;
                _controller.LoadIndex(result);
                _lastIndexResult = result;
                _archiveStatusKey = "ArchiveStatsFormat";
                UpdateArchiveStatusText();

                if (!string.IsNullOrWhiteSpace(saveArchiveDirectory))
                {
                    SaveSettings(archiveDirectory: saveArchiveDirectory);
                }

                RefreshCameraList(selectFirst: true);
                PopulateRecordingsTreeForPrimaryCamera();
            }
        }
        catch (OperationCanceledException)
        {
            _lastIndexResult = null;
            _archiveStatusKey = "IndexingCancelled";
            UpdateArchiveStatusText();
        }
        catch (Exception ex)
        {
            AppLog.Error("archive", "Indexing failed", ex);
            _lastIndexResult = null;
            _archiveStatusKey = "IndexingError";
            UpdateArchiveStatusText();
            if (showErrorDialog)
            {
                MessageBox.Show(this, ex.Message, "gv-rv", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        finally
        {
            OpenArchiveButton.IsEnabled = true;
            OpenRemoteButton.IsEnabled = true;
        }
    }

    private static void LogIndexResult(ArchiveIndexResult result)
    {
        var cameras = result.Segments
            .GroupBy(static s => s.CameraId)
            .OrderBy(static g => g.Key)
            .Select(static g => $"{g.Key}:{g.Count()}");
        AppLog.Info("archive", $"Index: {result.Segments.Count} segments in {result.Elapsed.TotalMilliseconds:F0} ms, " +
            $"{result.SkippedFiles.Count} skipped; by camera {string.Join(", ", cameras)}");
    }

    private void RefreshCameraList(bool selectFirst)
    {
        var previousIndex = CamerasListBox.SelectedIndex;
        var primaryCameraIndex = _controller.AvailableCameras.ToList().IndexOf(_controller.PrimaryCameraId);
        _isRefreshingCameras = true;
        CamerasListBox.ItemsSource = _controller.AvailableCameras
            .Select(static c => Loc.Instance.Format("CameraItemFormat", c))
            .ToList();

        if (CamerasListBox.Items.Count > 0)
        {
            if (selectFirst)
            {
                CamerasListBox.SelectedIndex = 0;
            }
            else if (primaryCameraIndex >= 0)
            {
                CamerasListBox.SelectedIndex = primaryCameraIndex;
            }
            else
            {
                CamerasListBox.SelectedIndex = previousIndex >= 0 && previousIndex < CamerasListBox.Items.Count
                    ? previousIndex
                    : 0;
            }
        }
        _isRefreshingCameras = false;
    }

    private void PopulateRecordingsTreeForPrimaryCamera()
    {
        UpdateClassicLcdCameraText();
        CancelTreeInspection();
        CancelMotionAnalysis();
        _treeInspectCts = new CancellationTokenSource();
        _treeNodes.Clear();

        var dates = _controller.GetAvailableDatesForPrimaryCamera();
        if (dates.Count == 0)
        {
            RebuildCurrentDayMotionIntervals();
            RedrawDailyTimeline(force: true);
            return;
        }

        // Show newest date first and expand it immediately so recordings are one double-click away.
        var orderedDates = dates.OrderByDescending(static d => d).ToList();
        _controller.SelectDate(orderedDates[0]);

        var inspectNodes = new List<SegmentTreeNode>();
        for (var i = 0; i < orderedDates.Count; i++)
        {
            var date = orderedDates[i];
            var segments = _controller.GetSegmentsForPrimaryCameraOnDate(date);
            var dateNode = new DateTreeNode(date, segments, expandInitially: i == 0);
            foreach (var child in dateNode.Children)
            {
                if (!child.IsPlaceholder && child.Segment is not null &&
                    _motionCacheByFile.TryGetValue(child.Segment.FilePath, out var cachedMotion))
                {
                    child.HasMotion = cachedMotion.HasMotion;
                }
            }
            dateNode.PropertyChanged += DateTreeNode_PropertyChanged;
            _treeNodes.Add(dateNode);

            if (dateNode.IsExpanded)
            {
                inspectNodes.AddRange(dateNode.Children);
            }
        }

        RebuildCurrentDayMotionIntervals();
        RedrawDailyTimeline(force: true);
        QueueTreeHealthInspection(inspectNodes, _treeInspectCts.Token);
    }

    private void MergeRecordingsTreeForPrimaryCamera()
    {
        UpdateClassicLcdCameraText();
        var dates = _controller.GetAvailableDatesForPrimaryCamera();
        if (dates.Count == 0)
        {
            if (_treeNodes.Count > 0)
            {
                PopulateRecordingsTreeForPrimaryCamera();
            }
            else
            {
                RebuildCurrentDayMotionIntervals();
                RedrawDailyTimeline(force: true);
            }
            return;
        }

        if (_treeNodes.Count == 0)
        {
            PopulateRecordingsTreeForPrimaryCamera();
            return;
        }

        var orderedDates = dates.OrderByDescending(static d => d).ToList();
        var existingByDate = _treeNodes.ToDictionary(static n => n.Date);
        var inspectNodes = new List<SegmentTreeNode>();

        for (var i = 0; i < orderedDates.Count; i++)
        {
            var date = orderedDates[i];
            var segments = _controller.GetSegmentsForPrimaryCameraOnDate(date);
            if (existingByDate.TryGetValue(date, out var existingNode) && existingNode.Children.Count == segments.Count)
            {
                continue;
            }

            var wasExpanded = existingNode?.IsExpanded ?? (i == 0);
            if (existingNode is not null)
            {
                existingNode.PropertyChanged -= DateTreeNode_PropertyChanged;
                _treeNodes.Remove(existingNode);
            }

            var dateNode = new DateTreeNode(date, segments, expandInitially: wasExpanded);
            foreach (var child in dateNode.Children)
            {
                if (!child.IsPlaceholder && child.Segment is not null &&
                    _motionCacheByFile.TryGetValue(child.Segment.FilePath, out var cachedMotion))
                {
                    child.HasMotion = cachedMotion.HasMotion;
                }
            }
            dateNode.PropertyChanged += DateTreeNode_PropertyChanged;

            var insertIndex = 0;
            while (insertIndex < _treeNodes.Count && _treeNodes[insertIndex].Date > date)
            {
                insertIndex++;
            }
            _treeNodes.Insert(insertIndex, dateNode);

            if (dateNode.IsExpanded)
            {
                inspectNodes.AddRange(dateNode.Children);
            }
        }

        RebuildCurrentDayMotionIntervals();
        RedrawDailyTimeline(force: true);
        if (inspectNodes.Count > 0)
        {
            _treeInspectCts ??= new CancellationTokenSource();
            QueueTreeHealthInspection(inspectNodes, _treeInspectCts.Token);
        }
    }

    private void DateTreeNode_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is DateTreeNode dateNode &&
            e.PropertyName == nameof(DateTreeNode.IsExpanded) &&
            dateNode.IsExpanded &&
            _treeInspectCts is { IsCancellationRequested: false })
        {
            QueueTreeHealthInspection(dateNode.Children, _treeInspectCts.Token);
        }
    }

    private void QueueTreeHealthInspection(IEnumerable<SegmentTreeNode> candidates, CancellationToken cancellationToken)
    {
        var pending = new List<SegmentTreeNode>();
        foreach (var node in candidates)
        {
            if (node.IsPlaceholder || node.Segment is null)
            {
                continue;
            }

            if (node.Segment.IsRemote)
            {
                node.ApplyInspectionResult(node.Segment.IsDamaged, node.Segment.Duration);
                continue;
            }

            var key = $"{node.Segment.FilePath}|{node.Segment.FileSizeBytes}";
            if (_aviInspectionCache.TryGetValue(key, out var inspected))
            {
                node.ApplyInspectionResult(!inspected.IsHealthy, inspected.Duration);
            }
            else
            {
                pending.Add(node);
            }
        }

        if (pending.Count > 0)
        {
            _ = InspectNodesInBackgroundAsync(pending, cancellationToken);
        }
    }

    private async Task InspectNodesInBackgroundAsync(IReadOnlyList<SegmentTreeNode> nodes, CancellationToken cancellationToken)
    {
        try
        {
            var completed = new ConcurrentQueue<(SegmentTreeNode Node, AviRepairService.AviInspectionResult Result)>();
            var workerTask = Task.Run(() =>
            {
                Parallel.ForEach(
                    nodes,
                    new ParallelOptions
                    {
                        CancellationToken = cancellationToken,
                        MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount * 2, 4, 16)
                    },
                    node =>
                    {
                        var seg = node.Segment;
                        var key = $"{seg.FilePath}|{seg.FileSizeBytes}";
                        var result = _aviInspectionCache.GetOrAdd(key, _ => AviRepairService.InspectAvi(seg.FilePath));
                        completed.Enqueue((node, result));
                    });
            }, cancellationToken);

            while (!workerTask.IsCompleted)
            {
                await Task.Delay(120, cancellationToken);
                if (ApplyInspectionBatch(completed, maxItems: 64))
                {
                    RedrawDailyTimeline(force: true);
                }
            }

            await workerTask;
            if (!cancellationToken.IsCancellationRequested && ApplyInspectionBatch(completed, maxItems: int.MaxValue))
            {
                RedrawDailyTimeline(force: true);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when switching cameras or loading a different archive.
        }
    }

    private static bool ApplyInspectionBatch(
        ConcurrentQueue<(SegmentTreeNode Node, AviRepairService.AviInspectionResult Result)> completed,
        int maxItems)
    {
        var applied = 0;
        while (applied < maxItems && completed.TryDequeue(out var item))
        {
            item.Node.ApplyInspectionResult(!item.Result.IsHealthy, item.Result.Duration);
            applied++;
        }

        return applied > 0;
    }

    private void CancelTreeInspection()
    {
        _treeInspectCts?.Cancel();
        _treeInspectCts?.Dispose();
        _treeInspectCts = null;
    }

    private void ClearAllTiles()
    {
        CancelAllTileLoads();
        _isPlaying = false;
        _lastObservedTimeOfDay = null;
        _playbackTimer.Stop();
        UpdatePlayPauseButtonText();

        var visible = _controller.GetVisibleCameraIds();
        for (var i = 0; i < _tiles.Count; i++)
        {
            if (i < visible.Count)
            {
                _tiles[i].Clear(visible[i]);
                _tiles[i].Visibility = Visibility.Visible;
            }
            else
            {
                _tiles[i].Clear(i + 1);
                _tiles[i].Visibility = Visibility.Collapsed;
            }
        }

        ResetPlaybackIndicators();
        UpdateSaveClipButtonState();
    }

    private void ResetPlaybackIndicators()
    {
        _isUpdatingSlider = true;
        PlaybackSlider.Minimum = 0;
        PlaybackSlider.Maximum = 180;
        PlaybackSlider.Value = 0;
        ClassicPlaybackSlider.Minimum = 0;
        ClassicPlaybackSlider.Maximum = 180;
        ClassicPlaybackSlider.Value = 0;
        _isUpdatingSlider = false;

        CurrentTimeText.Text = "00:00:00";
        ClipProgressText.Text = "00:00 / 00:00";
        ClassicLcdTimeText.Text = "00:00:00.000";
        ClassicLcdDateText.Text = _controller.SelectedDate?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "--.--.----";
        ClassicClipProgressText.Text = "00:00 / 00:00";
        UpdateDayPlayhead(null);
    }

    private void PlayFromSegment(ArchiveSegment segment, DateOnly date)
    {
        _controller.SelectDate(date);
        _isPlaying = true;
        UpdatePlayPauseButtonText();
        RedrawDailyTimeline();

        var visibleCameras = _controller.GetVisibleCameraIds();
        var positions = _controller.ResolvePositionsAt(segment.StartTime);

        for (var i = 0; i < _tiles.Count; i++)
        {
            if (i < visibleCameras.Count)
            {
                var camId = visibleCameras[i];
                _tiles[i].Visibility = Visibility.Visible;

                if (camId == _controller.PrimaryCameraId)
                {
                    LoadTileWithPreload(_tiles[i], camId, segment, TimeSpan.Zero, date, autoPlay: true);
                }
                else
                {
                    var pos = positions.GetValueOrDefault(camId);
                    LoadTileWithPreload(_tiles[i], camId, pos?.Segment, pos?.Offset ?? TimeSpan.Zero, date, autoPlay: true);
                }
            }
            else
            {
                CancelTileLoad(_tiles[i]);
                _tiles[i].Clear(i + 1);
                _tiles[i].Visibility = Visibility.Collapsed;
            }
        }

        HighlightSegmentInTree(segment);
        UpdatePlaybackIndicators(segment.StartTime, TimeSpan.Zero, segment.Duration);
        _playbackTimer.Start();
    }

    private void SeekToTime(DateTime targetTime)
    {
        if (_controller.SelectedDate is null)
        {
            return;
        }

        var activeDate = _controller.SelectedDate.Value;
        var visibleCameras = _controller.GetVisibleCameraIds();
        var positions = _controller.ResolvePositionsAt(targetTime);

        for (var i = 0; i < _tiles.Count; i++)
        {
            if (i < visibleCameras.Count)
            {
                var camId = visibleCameras[i];
                var pos = positions.GetValueOrDefault(camId);
                _tiles[i].Visibility = Visibility.Visible;
                LoadTileWithPreload(_tiles[i], camId, pos?.Segment, pos?.Offset ?? TimeSpan.Zero, activeDate, _isPlaying);
            }
            else
            {
                CancelTileLoad(_tiles[i]);
                _tiles[i].Clear(i + 1);
                _tiles[i].Visibility = Visibility.Collapsed;
            }
        }

        var primaryPos = positions.GetValueOrDefault(_controller.PrimaryCameraId);
        if (primaryPos is not null)
        {
            UpdatePlaybackIndicators(
                primaryPos.Segment.StartTime + primaryPos.Offset,
                primaryPos.Offset,
                primaryPos.Segment.Duration);
            HighlightSegmentInTree(primaryPos.Segment);
        }
        else
        {
            UpdatePlaybackIndicators(targetTime, TimeSpan.Zero, TimeSpan.Zero);
        }

        if (_isPlaying)
        {
            _playbackTimer.Start();
        }
    }

    private void LoadTileWithPreload(
        CameraTileControl tile,
        int cameraId,
        ArchiveSegment? segment,
        TimeSpan offset,
        DateOnly activeDate,
        bool autoPlay)
    {
        CancelTileLoad(tile);
        _consecutiveFailures.Remove(tile);

        if (segment is null)
        {
            tile.Clear(cameraId, "NoRecording");
            return;
        }

        var source = _archiveSource;
        if (source is null)
        {
            tile.LoadSegment(cameraId, segment, offset, _controller.SpeedRatio, autoPlay);
            tile.PreloadNext(_controller.GetNextSegmentInDay(segment, activeDate));
            return;
        }

        if (CanPlayAsSession(source, segment, out var remoteSource))
        {
            AppLog.Info("tile", $"Tile {_tiles.IndexOf(tile)}: cam {cameraId} {segment.StartTime:yyyy-MM-dd HH:mm:ss} at {offset.TotalSeconds:F1} s via session");
            _ = StartTileSessionAsync(tile, remoteSource, cameraId, segment, offset, autoPlay && _isPlaying);
            return;
        }

        AppLog.Info("tile", $"Tile {_tiles.IndexOf(tile)}: cam {cameraId} {segment.StartTime:yyyy-MM-dd HH:mm:ss} at {offset.TotalSeconds:F1} s via file");
        var cts = new CancellationTokenSource();
        _tileLoadCts[tile] = cts;
        _ = MaterializeAndLoadTileAsync(tile, source, cameraId, segment, offset, activeDate, autoPlay, cts.Token);
    }

    /// <summary>Remote segments that are not cached play while they download (RemotePlaybackSession).</summary>
    private static bool CanPlayAsSession(
        IArchiveSource? source,
        ArchiveSegment segment,
        [NotNullWhen(true)] out RemoteViewLogArchiveSource? remoteSource)
    {
        if (source is RemoteViewLogArchiveSource remote &&
            remote.SupportsSessionPlayback &&
            segment.IsRemote &&
            !remote.TryGetLocalSegmentPath(segment, out _))
        {
            remoteSource = remote;
            return true;
        }

        remoteSource = null;
        return false;
    }

    private RemotePlaybackOptions CreateSessionOptions(int cameraId, bool startPaused) => new()
    {
        InitialSpeed = _controller.SpeedRatio,
        StartPaused = startPaused,
        KeyIntervalHint = _keyIntervalByCamera.TryGetValue(cameraId, out var interval) ? interval : null,
    };

    private int GetBaseSessionSlot(CameraTileControl tile) => Math.Max(0, _tiles.IndexOf(tile)) * 2;

    /// <summary>
    /// Grid: one server connection per tile (slot 2i). Single view: two (2i and 2i+1), so the next segment
    /// is read on the second connection while the current one plays. A new session avoids the connection
    /// that is still busy reading, when it can.
    /// </summary>
    private int GetSessionSlotForNewLoad(CameraTileControl tile)
    {
        var baseSlot = GetBaseSessionSlot(tile);
        if (_controller.LayoutMode != GridLayoutMode.Single)
        {
            return baseSlot;
        }

        if (tile.HasAnyPreparedSession)
        {
            return tile.PreparedSessionSlot ^ 1;
        }

        if (tile.IsSessionMode)
        {
            return tile.IsSessionFullyRead ? tile.SessionSlot : tile.SessionSlot ^ 1;
        }

        return baseSlot;
    }

    private int GetSlotForPreparedSession(CameraTileControl tile) =>
        tile.IsSessionMode ? tile.SessionSlot ^ 1 : GetBaseSessionSlot(tile);

    private void RememberKeyFrameInterval(CameraTileControl tile)
    {
        if (tile.SessionKeyFrameInterval is int interval && tile.CurrentSegment is { } current)
        {
            _keyIntervalByCamera[current.CameraId] = interval;
        }
    }

    private async Task StartTileSessionAsync(
        CameraTileControl tile,
        RemoteViewLogArchiveSource source,
        int cameraId,
        ArchiveSegment segment,
        TimeSpan offset,
        bool autoPlay)
    {
        try
        {
            // Timeline seek inside the segment the tile already streams: reuse its session.
            if (tile.TrySeekCurrentSession(segment, offset, autoPlay))
            {
                return;
            }

            RememberKeyFrameInterval(tile);
            if (!tile.TryTakePreparedSession(segment, out var session, out var slot, out var pendingOpen))
            {
                slot = GetSessionSlotForNewLoad(tile);
                session = source.CreatePlaybackSession(segment, slot, CreateSessionOptions(segment.CameraId, startPaused: !autoPlay));
                pendingOpen = null;
            }

            var load = tile.LoadSessionAsync(cameraId, segment, session, slot, pendingOpen, offset, _controller.SpeedRatio, autoPlay);
            UpdateSaveClipButtonState();
            await load;
        }
        catch (Exception ex)
        {
            AppLog.Warn("tile", $"Session start failed: cam {segment.CameraId} {segment.StartTime:yyyy-MM-dd HH:mm:ss}", ex);
            tile.FailCurrentSegment(segment, "InvalidAvi", ex.Message);
            ArchiveStatusText.Text = ex.Message;
        }
    }

    /// <summary>Single view: once the current segment is fully read, the next one is opened (paused) for a gapless switch.</summary>
    private void Tile_SessionFullyRead(object? sender, ArchiveSegment segment)
    {
        if (sender is not CameraTileControl tile)
        {
            return;
        }

        RememberKeyFrameInterval(tile);
        _consecutiveFailures.Remove(tile);
        TryPrepareNextSession(tile, segment);
    }

    /// <summary>
    /// Single view only: opens (paused) the session of the segment after <paramref name="current"/> on the tile's
    /// second connection, without downloading the whole segment.
    /// </summary>
    private void TryPrepareNextSession(CameraTileControl tile, ArchiveSegment current)
    {
        if (_controller.LayoutMode != GridLayoutMode.Single)
        {
            return;
        }

        var activeDate = _controller.SelectedDate ?? DateOnly.FromDateTime(current.StartTime);
        var next = _controller.GetNextSegmentInDay(current, activeDate);
        if (next is null || tile.HasPreparedSession(next) || !CanPlayAsSession(_archiveSource, next, out var remoteSource))
        {
            return;
        }

        try
        {
            var slot = GetSlotForPreparedSession(tile);
            var session = remoteSource.CreatePlaybackSession(next, slot, CreateSessionOptions(next.CameraId, startPaused: true));
            tile.PrepareNextSession(next, session, slot);
        }
        catch (Exception)
        {
            // Without a prepared session the next segment opens when it starts.
        }
    }

    private async Task MaterializeAndLoadTileAsync(
        CameraTileControl tile,
        IArchiveSource source,
        int cameraId,
        ArchiveSegment segment,
        TimeSpan offset,
        DateOnly activeDate,
        bool autoPlay,
        CancellationToken cancellationToken)
    {
        if (segment.IsRemote)
        {
            tile.ShowLoading(cameraId);
        }

        try
        {
            var (playablePath, isValid, errorDetail) = await MaterializeAndValidateAsync(source, segment, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                tile.HideLoading();
                return;
            }

            if (!isValid)
            {
                AppLog.Warn("tile", $"Segment file invalid: cam {segment.CameraId} {segment.StartTime:yyyy-MM-dd HH:mm:ss} '{playablePath}': {errorDetail}");
                tile.FailCurrentSegment(segment, "InvalidAvi", errorDetail);
                if (!string.IsNullOrWhiteSpace(errorDetail))
                {
                    ArchiveStatusText.Text = errorDetail;
                }
                return;
            }

            var enableDecoderPreload = _controller.LayoutMode == GridLayoutMode.Single;
            tile.LoadSegment(cameraId, segment, offset, _controller.SpeedRatio, autoPlay && _isPlaying, playablePath);
            UpdateSaveClipButtonState();

            var nextSegment = _controller.GetNextSegmentInDay(segment, activeDate);
            if (nextSegment is null || CanPlayAsSession(source, nextSegment, out _))
            {
                tile.PreloadNext(null);
                TryPrepareNextSession(tile, segment);
                return;
            }

            var (nextPlayablePath, nextValid, _) = await MaterializeAndValidateAsync(source, nextSegment, cancellationToken);
            if (!cancellationToken.IsCancellationRequested)
            {
                tile.PreloadNext(nextValid ? nextSegment : null, nextPlayablePath, enableDecoderPreload);
            }
        }
        catch (OperationCanceledException)
        {
            tile.HideLoading();
        }
        catch (Exception ex)
        {
            tile.FailCurrentSegment(segment, "InvalidAvi", ex.Message);
            ArchiveStatusText.Text = ex.Message;
        }
    }

    private static async Task<(string PlayablePath, bool IsValid, string? ErrorDetail)> MaterializeAndValidateAsync(
        IArchiveSource source,
        ArchiveSegment segment,
        CancellationToken cancellationToken)
    {
        string playablePath;
        try
        {
            playablePath = await source.MaterializeSegmentAsync(segment, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (segment.FilePath, false, ex.Message);
        }

        var isValid = await Task.Run(() => AviHeaderValidator.IsValidAviFile(playablePath), cancellationToken);
        return (playablePath, isValid, null);
    }

    private void CancelTileLoad(CameraTileControl tile)
    {
        if (_tileLoadCts.Remove(tile, out var existing))
        {
            existing.Cancel();
            existing.Dispose();
        }
    }

    private void CancelAllTileLoads()
    {
        foreach (var cts in _tileLoadCts.Values)
        {
            cts.Cancel();
            cts.Dispose();
        }

        _tileLoadCts.Clear();
    }

    private void ApplyThemeChrome()
    {
        var isClassic = ThemeManager.Instance.IsClassicViewLog;

        TopMetroToolbar.Visibility = isClassic ? Visibility.Collapsed : Visibility.Visible;
        MetroTransportGrid.Visibility = isClassic ? Visibility.Collapsed : Visibility.Visible;
        ClassicTransportGrid.Visibility = isClassic ? Visibility.Visible : Visibility.Collapsed;
        ClassicRightRail.Visibility = isClassic ? Visibility.Visible : Visibility.Collapsed;

        MetroSidebarColumn.Width = isClassic ? new GridLength(0) : new GridLength(235);
        ClassicSidebarColumn.Width = isClassic ? new GridLength(230) : new GridLength(0);
        ClassicRightRailColumn.Width = isClassic ? new GridLength(74) : new GridLength(0);
        Grid.SetColumn(SidebarBorder, isClassic ? 2 : 0);

        VideoViewportFrame.Background = isClassic ? Brushes.Black : Brushes.Transparent;
        VideoGrid.Margin = isClassic ? new Thickness(2) : new Thickness(10);
    }

    private void ApplyLayoutGrid()
    {
        VideoGrid.RowDefinitions.Clear();
        VideoGrid.ColumnDefinitions.Clear();

        var isClassic = ThemeManager.Instance.IsClassicViewLog;
        var rows = 1;
        var cols = 1;

        switch (_controller.LayoutMode)
        {
            case GridLayoutMode.Single:
                rows = 1;
                cols = 1;
                break;
            case GridLayoutMode.Quad:
                rows = 2;
                cols = 2;
                break;
            case GridLayoutMode.Octa:
                if (isClassic)
                {
                    rows = 4;
                    cols = 4;
                }
                else
                {
                    rows = 2;
                    cols = 4;
                }
                break;
        }

        for (var r = 0; r < rows; r++)
        {
            VideoGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        }

        for (var c = 0; c < cols; c++)
        {
            VideoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        Layout1Button.Tag = _controller.LayoutMode == GridLayoutMode.Single ? "Active" : null;
        Layout4Button.Tag = _controller.LayoutMode == GridLayoutMode.Quad ? "Active" : null;
        Layout8Button.Tag = _controller.LayoutMode == GridLayoutMode.Octa ? "Active" : null;

        var visible = _controller.GetVisibleCameraIds();
        UpdateClassicLcdCameraText();

        for (var i = 0; i < _tiles.Count; i++)
        {
            var tile = _tiles[i];
            if (i < visible.Count)
            {
                tile.Visibility = Visibility.Visible;
                PositionTileInGrid(tile, i, _controller.LayoutMode, isClassic, cols);
            }
            else
            {
                CancelTileLoad(tile);
                tile.Clear(i + 1);
                tile.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void UpdateClassicLcdCameraText()
    {
        var camId = _controller.PrimaryCameraId;
        ClassicLcdGridText.Text = camId > 0 ? $"CH{camId}" : "--CH";
    }

    private static void PositionTileInGrid(
        UIElement tile,
        int index,
        GridLayoutMode mode,
        bool isClassic,
        int cols)
    {
        if (mode == GridLayoutMode.Octa && isClassic)
        {
            // Classic ViewLog 1+7 layout: tile 0 occupies 3x3 top-left, 1..3 on right, 4..7 along bottom.
            switch (index)
            {
                case 0:
                    Grid.SetRow(tile, 0);
                    Grid.SetColumn(tile, 0);
                    Grid.SetRowSpan(tile, 3);
                    Grid.SetColumnSpan(tile, 3);
                    return;
                case 1:
                case 2:
                case 3:
                    Grid.SetRow(tile, index - 1);
                    Grid.SetColumn(tile, 3);
                    Grid.SetRowSpan(tile, 1);
                    Grid.SetColumnSpan(tile, 1);
                    return;
                default:
                    Grid.SetRow(tile, 3);
                    Grid.SetColumn(tile, 7 - index);
                    Grid.SetRowSpan(tile, 1);
                    Grid.SetColumnSpan(tile, 1);
                    return;
            }
        }

        Grid.SetRow(tile, index / cols);
        Grid.SetColumn(tile, index % cols);
        Grid.SetRowSpan(tile, 1);
        Grid.SetColumnSpan(tile, 1);
    }

    private bool IsTimelineZoomed() =>
        _timelineViewEndSec - _timelineViewStartSec < DailyTimelineHelper.FullDaySeconds - 1.0;

    private TimeSpan? GetInspectedSegmentDuration(ArchiveSegment segment)
    {
        var key = $"{segment.FilePath}|{segment.FileSizeBytes}";
        return _aviInspectionCache.TryGetValue(key, out var inspected)
            ? inspected.Duration
            : null;
    }

    private void RedrawDailyTimeline(bool force = false)
    {
        if (TimelineSegmentsCanvas.ActualWidth <= 0)
        {
            return;
        }

        var width = TimelineSegmentsCanvas.ActualWidth;
        var height = TimelineSegmentsCanvas.ActualHeight;
        var currentCamId = _controller.PrimaryCameraId;
        var currentDate = _controller.SelectedDate;

        if (_lastTimelineDate != currentDate)
        {
            _timelineViewStartSec = 0;
            _timelineViewEndSec = DailyTimelineHelper.FullDaySeconds;
        }

        if (!force &&
            _lastTimelineCameraId == currentCamId &&
            _lastTimelineDate == currentDate &&
            Math.Abs(_lastTimelineWidth - width) < 0.5 &&
            Math.Abs(_lastRenderedViewStartSec - _timelineViewStartSec) < 0.1 &&
            Math.Abs(_lastRenderedViewEndSec - _timelineViewEndSec) < 0.1)
        {
            return;
        }

        _lastTimelineCameraId = currentCamId;
        _lastTimelineDate = currentDate;
        _lastTimelineWidth = width;
        _lastRenderedViewStartSec = _timelineViewStartSec;
        _lastRenderedViewEndSec = _timelineViewEndSec;

        TimelineSegmentsCanvas.Children.Clear();
        TimelineScaleCanvas.Children.Clear();
        _dayPlayheadRect = null;
        _dayHoverLine = null;
        _projectedTimelineSegments = Array.Empty<DailyTimelineHelper.ProjectedSegment>();
        TimelineResetZoomButton.Visibility = IsTimelineZoomed() ? Visibility.Visible : Visibility.Collapsed;

        RenderTimelineScaleLabels(width);

        if (currentDate is null)
        {
            HideTimelineCursorLegend();
            return;
        }

        var daySegments = _controller.GetPrimaryDaySegments();
        _projectedTimelineSegments = DailyTimelineHelper.ProjectSegments(
            daySegments,
            currentDate.Value,
            _timelineViewStartSec,
            _timelineViewEndSec,
            width,
            GetInspectedSegmentDuration);

        if (_projectedTimelineSegments.Count > 0 && height > 0)
        {
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                var hasSpan = false;
                double mergedStartX = 0;
                double mergedEndX = 0;

                foreach (var proj in _projectedTimelineSegments)
                {
                    if (!hasSpan)
                    {
                        mergedStartX = proj.StartX;
                        mergedEndX = proj.EndX;
                        hasSpan = true;
                    }
                    else if (proj.StartX <= mergedEndX + 0.5)
                    {
                        if (proj.EndX > mergedEndX)
                        {
                            mergedEndX = proj.EndX;
                        }
                    }
                    else
                    {
                        EmitTimelineSpan(ctx, mergedStartX, mergedEndX, height);
                        mergedStartX = proj.StartX;
                        mergedEndX = proj.EndX;
                    }
                }

                if (hasSpan)
                {
                    EmitTimelineSpan(ctx, mergedStartX, mergedEndX, height);
                }
            }

            geometry.Freeze();
            var path = new System.Windows.Shapes.Path { Data = geometry };
            path.SetResourceReference(Shape.FillProperty, "TimelineSegmentBrush");
            TimelineSegmentsCanvas.Children.Add(path);
        }

        if (_currentDayMotionIntervals.Count > 0 && height > 0)
        {
            var motionSpans = DailyTimelineHelper.ProjectMotionIntervals(
                _currentDayMotionIntervals,
                currentDate.Value,
                _timelineViewStartSec,
                _timelineViewEndSec,
                width);

            if (motionSpans.Count > 0)
            {
                var motionHeight = Math.Max(4.0, height * 0.55);
                var motionGeo = new StreamGeometry();
                using (var ctx = motionGeo.Open())
                {
                    foreach (var (sx, ex) in motionSpans)
                    {
                        EmitTimelineSpan(ctx, sx, ex, motionHeight);
                    }
                }

                motionGeo.Freeze();
                var motionPath = new System.Windows.Shapes.Path
                {
                    Data = motionGeo,
                    Fill = new SolidColorBrush(Color.FromRgb(245, 158, 11)),
                    IsHitTestVisible = false
                };
                TimelineSegmentsCanvas.Children.Add(motionPath);
            }
        }

        _dayHoverLine = new Rectangle
        {
            Width = 1,
            Height = height,
            Opacity = 0.75,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        _dayHoverLine.SetResourceReference(Shape.FillProperty, "TextPrimaryBrush");
        TimelineSegmentsCanvas.Children.Add(_dayHoverLine);

        _dayPlayheadRect = new Rectangle
        {
            Width = 2,
            Height = height,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        _dayPlayheadRect.SetResourceReference(Shape.FillProperty, "AccentBrush");
        TimelineSegmentsCanvas.Children.Add(_dayPlayheadRect);

        if (_lastObservedTimeOfDay.HasValue)
        {
            UpdateDayPlayhead(_lastObservedTimeOfDay.Value.TimeOfDay);
        }

        if (_lastTimelineHoverX >= 0 && TimelineInteractiveArea.IsMouseOver)
        {
            UpdateTimelineCursorLegend(_lastTimelineHoverX);
        }
    }

    private void RenderTimelineScaleLabels(double width)
    {
        var axisLine = new Line
        {
            X1 = 0,
            X2 = width,
            Y1 = 0.5,
            Y2 = 0.5,
            StrokeThickness = 1
        };
        axisLine.SetResourceReference(Shape.StrokeProperty, "HairlineBrush");
        TimelineScaleCanvas.Children.Add(axisLine);

        var ticks = DailyTimelineHelper.BuildTicks(_timelineViewStartSec, _timelineViewEndSec, width);
        var lastLabelRight = double.NegativeInfinity;

        foreach (var tick in ticks)
        {
            var tickLine = new Line
            {
                X1 = tick.X,
                X2 = tick.X,
                Y1 = 1,
                Y2 = tick.IsMajor ? 6 : 3.5,
                StrokeThickness = tick.IsMajor ? 1.2 : 0.8,
                Opacity = tick.IsMajor ? 0.9 : 0.55
            };
            tickLine.SetResourceReference(Shape.StrokeProperty, "TextSecondaryBrush");
            TimelineScaleCanvas.Children.Add(tickLine);

            if (!tick.IsMajor || string.IsNullOrEmpty(tick.Label))
            {
                continue;
            }

            var label = new TextBlock
            {
                Text = tick.Label,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 10
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

            var labelWidth = label.DesiredSize.Width;
            var left = Math.Clamp(tick.X - labelWidth * 0.5, 0.0, Math.Max(0.0, width - labelWidth));
            if (left < lastLabelRight + 6.0)
            {
                continue;
            }

            Canvas.SetLeft(label, left);
            Canvas.SetTop(label, 5.5);
            TimelineScaleCanvas.Children.Add(label);
            lastLabelRight = left + labelWidth;
        }
    }

    private static void EmitTimelineSpan(StreamGeometryContext ctx, double startX, double endX, double height)
    {
        ctx.BeginFigure(new Point(startX, 0), isFilled: true, isClosed: true);
        ctx.LineTo(new Point(endX, 0), isStroked: false, isSmoothJoin: false);
        ctx.LineTo(new Point(endX, height), isStroked: false, isSmoothJoin: false);
        ctx.LineTo(new Point(startX, height), isStroked: false, isSmoothJoin: false);
    }

    private void UpdatePlaybackIndicators(DateTime wallClockTime, TimeSpan clipPos, TimeSpan clipDuration)
    {
        _lastObservedTimeOfDay = wallClockTime;

        var totalSeconds = Math.Max(1.0, clipDuration.TotalSeconds);
        var currentSeconds = Math.Clamp(clipPos.TotalSeconds, 0.0, totalSeconds);

        _isUpdatingSlider = true;
        PlaybackSlider.Minimum = 0;
        PlaybackSlider.Maximum = totalSeconds;
        PlaybackSlider.Value = currentSeconds;
        ClassicPlaybackSlider.Minimum = 0;
        ClassicPlaybackSlider.Maximum = totalSeconds;
        ClassicPlaybackSlider.Value = currentSeconds;
        _isUpdatingSlider = false;

        CurrentTimeText.Text = wallClockTime.TimeOfDay.ToString(@"hh\:mm\:ss");
        ClipProgressText.Text = $"{FormatClipSpan(clipPos)} / {FormatClipSpan(clipDuration)}";
        ClassicLcdDateText.Text = wallClockTime.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        ClassicLcdTimeText.Text = wallClockTime.TimeOfDay.ToString(@"hh\:mm\:ss\.fff");
        ClassicClipProgressText.Text = ClipProgressText.Text;
        UpdateDayPlayhead(wallClockTime.TimeOfDay);
    }

    private void UpdateDayPlayhead(TimeSpan? timeOfDay)
    {
        if (_dayPlayheadRect is null || TimelineSegmentsCanvas.ActualWidth <= 0)
        {
            return;
        }

        if (!timeOfDay.HasValue)
        {
            _dayPlayheadRect.Visibility = Visibility.Collapsed;
            return;
        }

        var sec = timeOfDay.Value.TotalSeconds;
        var span = _timelineViewEndSec - _timelineViewStartSec;
        if (span <= 0 || sec < _timelineViewStartSec || sec > _timelineViewEndSec)
        {
            _dayPlayheadRect.Visibility = Visibility.Collapsed;
            return;
        }

        var ratio = Math.Clamp((sec - _timelineViewStartSec) / span, 0.0, 1.0);
        Canvas.SetLeft(_dayPlayheadRect, ratio * Math.Max(0, TimelineSegmentsCanvas.ActualWidth - _dayPlayheadRect.Width));
        _dayPlayheadRect.Visibility = Visibility.Visible;
    }

    private static string FormatClipSpan(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        return span.TotalHours >= 1
            ? span.ToString(@"hh\:mm\:ss")
            : span.ToString(@"mm\:ss");
    }

    private void Tile_SegmentEnded(object? sender, ArchiveSegment endedSegment)
    {
        if (sender is CameraTileControl tile)
        {
            RememberKeyFrameInterval(tile);
            _consecutiveFailures.Remove(tile);
        }

        AdvanceTileToNext(sender as CameraTileControl, endedSegment, "EndOfArchive");
    }

    private void Tile_SegmentFailed(object? sender, ArchiveSegment failedSegment)
    {
        // A failing streamed segment moves on to the next one; stop after too many failures in a row
        // (for example, the server went offline) instead of walking the whole day.
        if (sender is CameraTileControl tile)
        {
            var failures = _consecutiveFailures.GetValueOrDefault(tile) + 1;
            _consecutiveFailures[tile] = failures;
            AppLog.Warn("tile", $"Tile {_tiles.IndexOf(tile)}: cam {failedSegment.CameraId} {failedSegment.StartTime:yyyy-MM-dd HH:mm:ss} failed " +
                $"({failures} in a row): {tile.LastFailureDetail}");
            if (failures > MaxConsecutiveSegmentFailures)
            {
                AppLog.Warn("tile", $"Tile {_tiles.IndexOf(tile)}: stopped after {MaxConsecutiveSegmentFailures} failed segments in a row");
                _consecutiveFailures.Remove(tile);
                CancelTileLoad(tile);
                FinishNoNextSegment(tile, "CorruptedNoNext");
                return;
            }
        }

        AdvanceTileToNext(sender as CameraTileControl, failedSegment, "CorruptedNoNext");
    }

    private void AdvanceTileToNext(CameraTileControl? tile, ArchiveSegment currentSegment, string endMessageKey)
    {
        if (tile is null)
        {
            return;
        }

        CancelTileLoad(tile);

        var activeDate = _controller.SelectedDate ?? DateOnly.FromDateTime(currentSegment.StartTime);
        const int maxConsecutiveSkips = 20;
        var candidates = new List<ArchiveSegment>(4);
        var next = _controller.GetNextSegmentInDay(currentSegment, activeDate);
        while (next is not null && candidates.Count <= maxConsecutiveSkips)
        {
            candidates.Add(next);
            next = _controller.GetNextSegmentInDay(next, activeDate);
        }

        if (candidates.Count == 0)
        {
            FinishNoNextSegment(tile, endMessageKey);
            return;
        }

        var cts = new CancellationTokenSource();
        _tileLoadCts[tile] = cts;
        _ = AdvanceTileToNextAsync(tile, candidates, activeDate, endMessageKey, cts.Token);
    }

    private async Task AdvanceTileToNextAsync(
        CameraTileControl tile,
        IReadOnlyList<ArchiveSegment> candidates,
        DateOnly activeDate,
        string endMessageKey,
        CancellationToken cancellationToken)
    {
        var source = _archiveSource;
        ArchiveSegment? matched = null;
        var playablePath = string.Empty;

        if (candidates.Count > 0 && CanPlayAsSession(source, candidates[0], out var sessionSource))
        {
            // A failing session raises SegmentFailed, which moves on to the following candidate.
            var first = candidates[0];
            await StartTileSessionAsync(tile, sessionSource, tile.CameraId, first, TimeSpan.Zero, _isPlaying);
            if (tile.CameraId == _controller.PrimaryCameraId && ReferenceEquals(tile.CurrentSegment, first))
            {
                HighlightSegmentInTree(first);
                UpdatePlaybackIndicators(first.StartTime, TimeSpan.Zero, first.Duration);
            }

            return;
        }

        try
        {
            foreach (var candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (source is not null)
                {
                    var (path, valid, _) = await MaterializeAndValidateAsync(source, candidate, cancellationToken);
                    if (valid)
                    {
                        matched = candidate;
                        playablePath = path;
                        break;
                    }
                }
                else
                {
                    var valid = await Task.Run(() => AviHeaderValidator.IsValidAviFile(candidate.FilePath), cancellationToken);
                    if (valid)
                    {
                        matched = candidate;
                        playablePath = candidate.FilePath;
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (matched is null)
        {
            FinishNoNextSegment(tile, endMessageKey);
            return;
        }

        var enableDecoderPreload = _controller.LayoutMode == GridLayoutMode.Single;
        tile.LoadSegment(tile.CameraId, matched, TimeSpan.Zero, _controller.SpeedRatio, _isPlaying, playablePath);
        UpdateSaveClipButtonState();

        if (tile.CameraId == _controller.PrimaryCameraId)
        {
            HighlightSegmentInTree(matched);
            UpdatePlaybackIndicators(matched.StartTime, TimeSpan.Zero, matched.Duration);
        }

        var upcoming = _controller.GetNextSegmentInDay(matched, activeDate);
        if (upcoming is null || CanPlayAsSession(source, upcoming, out _))
        {
            tile.PreloadNext(null);
            TryPrepareNextSession(tile, matched);
            return;
        }

        try
        {
            if (source is not null)
            {
                var (nextPath, nextValid, _) = await MaterializeAndValidateAsync(source, upcoming, cancellationToken);
                if (!cancellationToken.IsCancellationRequested)
                {
                    tile.PreloadNext(nextValid ? upcoming : null, nextPath, enableDecoderPreload);
                }
            }
            else if (enableDecoderPreload)
            {
                var nextValid = await Task.Run(() => AviHeaderValidator.IsValidAviFile(upcoming.FilePath), cancellationToken);
                if (!cancellationToken.IsCancellationRequested)
                {
                    tile.PreloadNext(nextValid ? upcoming : null, upcoming.FilePath, enableDecoderPreload: true);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation when switching clips/cameras.
        }
    }

    private void FinishNoNextSegment(CameraTileControl tile, string endMessageKey)
    {
        AppLog.Info("tile", $"Tile {_tiles.IndexOf(tile)}: cam {tile.CameraId} stopped ({endMessageKey})");
        // After failures the reason of the last one stays visible.
        tile.Clear(tile.CameraId, endMessageKey, endMessageKey == "CorruptedNoNext" ? tile.LastFailureDetail : null);
        if (tile.CameraId == _controller.PrimaryCameraId)
        {
            _isPlaying = false;
            _playbackTimer.Stop();
            UpdatePlayPauseButtonText();
        }
        UpdateSaveClipButtonState();
    }

    private void HighlightSegmentInTree(ArchiveSegment segment)
    {
        var segDate = DateOnly.FromDateTime(segment.StartTime);
        foreach (var dateNode in _treeNodes)
        {
            if (dateNode.Date != segDate)
            {
                continue;
            }

            dateNode.IsExpanded = true;
            var segNode = dateNode.FindSegmentNode(segment);
            if (segNode is not null)
            {
                segNode.IsSelected = true;
            }

            break;
        }
    }

    private CameraTileControl? GetPrimaryTile()
    {
        return _tiles.FirstOrDefault(t =>
            t.Visibility == Visibility.Visible &&
            t.CameraId == _controller.PrimaryCameraId &&
            t.CurrentSegment is not null)
            ?? _tiles.FirstOrDefault(t => t.Visibility == Visibility.Visible && t.CurrentSegment is not null);
    }

    private void PlaybackTimer_Tick(object? sender, EventArgs e)
    {
        if (_isDraggingSlider)
        {
            return;
        }

        foreach (var tile in _tiles)
        {
            if (tile.Visibility == Visibility.Visible && tile.CurrentSegment is not null)
            {
                tile.RefreshPlaybackOverlay();
            }
        }

        var primaryTile = GetPrimaryTile();
        if (primaryTile?.CurrentSegment is null)
        {
            return;
        }

        var pos = primaryTile.CurrentMediaPosition;
        var dur = primaryTile.CurrentMediaDuration;
        var currentTime = primaryTile.CurrentSegment.StartTime + pos;
        UpdatePlaybackIndicators(currentTime, pos, dur);
    }

    private void VideoViewportFrame_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1 && GetPrimaryTile() is not null)
        {
            PlayPauseButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        var primaryTile = GetPrimaryTile();
        if (!_isPlaying && primaryTile is null)
        {
            if (RecordingsTreeView.SelectedItem is SegmentTreeNode selectedSeg && !selectedSeg.IsPlaceholder)
            {
                PlayFromSegment(selectedSeg.Segment, selectedSeg.Date);
                return;
            }

            if (_controller.SelectedDate.HasValue)
            {
                var firstSeg = _controller.GetSegmentsForPrimaryCameraOnDate(_controller.SelectedDate.Value).FirstOrDefault();
                if (firstSeg is not null)
                {
                    PlayFromSegment(firstSeg, _controller.SelectedDate.Value);
                    return;
                }
            }

            return;
        }

        _isPlaying = !_isPlaying;
        UpdatePlayPauseButtonText();

        foreach (var tile in _tiles)
        {
            if (tile.Visibility != Visibility.Visible)
            {
                continue;
            }

            if (_isPlaying)
            {
                tile.Play();
            }
            else
            {
                tile.Pause();
            }
        }

        if (_isPlaying)
        {
            _playbackTimer.Start();
        }
        else
        {
            _playbackTimer.Stop();
        }
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        ClearAllTiles();
    }

    private void Layout1_Click(object sender, RoutedEventArgs e) => SwitchLayout(GridLayoutMode.Single);
    private void Layout4_Click(object sender, RoutedEventArgs e) => SwitchLayout(GridLayoutMode.Quad);
    private void Layout8_Click(object sender, RoutedEventArgs e) => SwitchLayout(GridLayoutMode.Octa);

    private void SwitchLayout(GridLayoutMode mode)
    {
        _controller.SetLayoutMode(mode);
        ApplyLayoutGrid();

        if (_lastObservedTimeOfDay.HasValue && _isPlaying)
        {
            SeekToTime(_lastObservedTimeOfDay.Value);
        }

        // Single view: a tile whose segment is already read prepares the next one now.
        if (mode == GridLayoutMode.Single)
        {
            foreach (var tile in _tiles)
            {
                if (tile.Visibility == Visibility.Visible && tile.IsSessionFullyRead && tile.CurrentSegment is { } current)
                {
                    TryPrepareNextSession(tile, current);
                }
            }
        }
    }

    private void SpeedButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn &&
            double.TryParse(
                btn.CommandParameter?.ToString() ?? btn.Content?.ToString()?.TrimEnd('x'),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var speed))
        {
            ApplySpeedRatio(speed);
        }
    }

    private void ApplySpeedRatio(double speed)
    {
        _controller.SetSpeedRatio(speed);
        foreach (var tile in _tiles)
        {
            tile.SetSpeedRatio(speed);
        }

        UpdateSpeedButtons();
    }

    private void UpdateSpeedButtons()
    {
        SpeedHalfButton.Tag = Math.Abs(_controller.SpeedRatio - 0.5) < 0.01 ? "Active" : null;
        Speed1Button.Tag = Math.Abs(_controller.SpeedRatio - 1.0) < 0.01 ? "Active" : null;
        Speed2Button.Tag = Math.Abs(_controller.SpeedRatio - 2.0) < 0.01 ? "Active" : null;
        Speed4Button.Tag = Math.Abs(_controller.SpeedRatio - 4.0) < 0.01 ? "Active" : null;
        Speed8Button.Tag = Math.Abs(_controller.SpeedRatio - 8.0) < 0.01 ? "Active" : null;
        ClassicLcdSpeedText.Text = $"x {_controller.SpeedRatio:0.##}";
    }

    private void CamerasListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isRefreshingCameras)
        {
            return;
        }

        if (CamerasListBox.SelectedIndex >= 0 && CamerasListBox.SelectedIndex < _controller.AvailableCameras.Count)
        {
            _controller.SelectPrimaryCamera(_controller.AvailableCameras[CamerasListBox.SelectedIndex]);
            ClearAllTiles();
            PopulateRecordingsTreeForPrimaryCamera();
        }
    }

    private void RecordingsTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        DateOnly? newDate = e.NewValue switch
        {
            DateTreeNode dateNode => dateNode.Date,
            SegmentTreeNode segNode when segNode.CanSelect => segNode.Date,
            _ => null
        };

        if (newDate.HasValue && newDate != _controller.SelectedDate)
        {
            CancelMotionAnalysis();
            _controller.SelectDate(newDate.Value);
            RebuildCurrentDayMotionIntervals();
            RedrawDailyTimeline(force: true);
        }
        else if (newDate.HasValue)
        {
            _controller.SelectDate(newDate.Value);
            RedrawDailyTimeline();
        }
    }

    private void RecordingsTreeView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        var item = FindVisualParent<TreeViewItem>(source);
        if (item?.DataContext is SegmentTreeNode segNode && segNode.CanSelect)
        {
            PlayFromSegment(segNode.Segment, segNode.Date);
            e.Handled = true;
        }
    }

    private static T? FindVisualParent<T>(DependencyObject current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingLanguage)
        {
            return;
        }

        if (LanguageComboBox.SelectedItem is ComboBoxItem item && item.Tag is string lang)
        {
            Loc.Instance.SetLanguage(lang);
            SaveSettings(language: Loc.Instance.CurrentLanguageCode);
        }
    }

    private void SelectTheme(AppThemeMode mode)
    {
        ThemeManager.Instance.ApplyTheme(mode);
        SaveSettings(themeMode: ThemeManager.Instance.CurrentTheme);
    }

    private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingTheme)
        {
            return;
        }

        if (ThemeComboBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            Enum.TryParse<AppThemeMode>(tag, out var mode))
        {
            SelectTheme(mode);
        }
    }

    private void ClassicThemeButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = ClassicThemeButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Left
        };

        (AppThemeMode Mode, string Key)[] items =
        [
            (AppThemeMode.System, "ThemeSystem"),
            (AppThemeMode.Light, "ThemeDay"),
            (AppThemeMode.Dark, "ThemeNight"),
            (AppThemeMode.ClassicViewLog, "ThemeClassic")
        ];

        foreach (var (mode, key) in items)
        {
            var menuItem = new MenuItem
            {
                Header = Loc.Instance[key],
                IsCheckable = true,
                IsChecked = ThemeManager.Instance.CurrentTheme == mode
            };
            var selectedMode = mode;
            menuItem.Click += (_, _) => SelectTheme(selectedMode);
            menu.Items.Add(menuItem);
        }

        // Not attached as the button's ContextMenu: a right click would open this menu again with stale checks.
        menu.IsOpen = true;
    }

    private void ClassicLayoutCycleButton_Click(object sender, RoutedEventArgs e)
    {
        var next = _controller.LayoutMode switch
        {
            GridLayoutMode.Single => GridLayoutMode.Quad,
            GridLayoutMode.Quad => GridLayoutMode.Octa,
            _ => GridLayoutMode.Single
        };
        SwitchLayout(next);
    }

    private void ClassicLanguageButton_Click(object sender, RoutedEventArgs e)
    {
        var next = Loc.Instance.CurrentLanguageCode == "uk" ? "en" : "uk";
        _isInitializingLanguage = true;
        LanguageComboBox.SelectedIndex = next == "uk" ? 1 : 0;
        _isInitializingLanguage = false;
        Loc.Instance.SetLanguage(next);
        SaveSettings(language: next);
    }

    private void ClassicExitButton_Click(object sender, RoutedEventArgs e) => Close();

    private void SeekRelative(TimeSpan delta)
    {
        if (!_controller.SelectedDate.HasValue || !_lastObservedTimeOfDay.HasValue)
        {
            return;
        }

        var dayStart = _controller.SelectedDate.Value.ToDateTime(TimeOnly.MinValue);
        var currentSec = (_lastObservedTimeOfDay.Value - dayStart).TotalSeconds;
        var newSec = Math.Clamp(currentSec + delta.TotalSeconds, 0, 86399);
        SeekToTime(dayStart.AddSeconds(newSec));
    }

    private void ClassicSeekBackButton_Click(object sender, RoutedEventArgs e) =>
        SeekRelative(TimeSpan.FromSeconds(-10));

    private void ClassicSeekForwardButton_Click(object sender, RoutedEventArgs e) =>
        SeekRelative(TimeSpan.FromSeconds(10));

    private void ClassicSpeedSlowerButton_Click(object sender, RoutedEventArgs e)
    {
        double[] speeds = [0.5, 1.0, 2.0, 4.0, 8.0];
        var idx = Array.IndexOf(speeds, _controller.SpeedRatio);
        if (idx > 0)
        {
            ApplySpeedRatio(speeds[idx - 1]);
        }
    }

    private void ClassicSpeedFasterButton_Click(object sender, RoutedEventArgs e)
    {
        double[] speeds = [0.5, 1.0, 2.0, 4.0, 8.0];
        var idx = Array.IndexOf(speeds, _controller.SpeedRatio);
        if (idx >= 0 && idx < speeds.Length - 1)
        {
            ApplySpeedRatio(speeds[idx + 1]);
        }
    }

    private void VideoAdjustToggleButton_Click(object sender, RoutedEventArgs e)
    {
        var show = VideoAdjustBar.Visibility != Visibility.Visible;
        VideoAdjustBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        VideoAdjustToggleButton.Tag = show ? "Active" : null;
    }

    private void VideoAdjustmentSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializingVideoAdjustments || _tiles.Count == 0)
        {
            return;
        }

        ApplyVideoAdjustmentsToTiles();
    }

    private void VideoAdjustmentSlider_MouseUp(object sender, MouseButtonEventArgs e) => SaveVideoAdjustments();

    private void VideoAdjustmentSlider_KeyUp(object sender, KeyEventArgs e) => SaveVideoAdjustments();

    private void VideoAdjustToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingVideoAdjustments || _tiles.Count == 0)
        {
            return;
        }

        ApplyVideoAdjustmentsToTiles();
        SaveVideoAdjustments();
    }

    private void VideoAdjustNightButton_Click(object sender, RoutedEventArgs e) => ApplyVideoPreset(VideoAdjustOptions.NightPreset);

    private void VideoAdjustResetButton_Click(object sender, RoutedEventArgs e) => ApplyVideoPreset(VideoAdjustOptions.Default);

    private void ApplyVideoPreset(VideoAdjustOptions preset)
    {
        // Presets change the picture; the boxes of moving objects stay as they are.
        SetVideoAdjustControls(preset with { MotionObjects = MotionObjectsCheck.IsChecked == true });
        ApplyVideoAdjustmentsToTiles();
        SaveVideoAdjustments();
    }

    private VideoAdjustOptions CurrentVideoAdjustments() => new(
        Brightness: BrightnessSlider.Value,
        Contrast: ContrastSlider.Value,
        Smoothness: SmoothnessSlider.Value,
        Enabled: FilterEnabledCheck.IsChecked == true,
        Deinterlace: DeinterlaceCheck.IsChecked == true,
        Sharpness: SharpnessSlider.Value,
        Shadows: ShadowsSlider.Value,
        TemporalDnr: DnrSlider.Value,
        LocalContrast: LocalContrastSlider.Value,
        MotionObjects: MotionObjectsCheck.IsChecked == true);

    private static VideoAdjustOptions VideoAdjustFromSettings(AppSettings s) => new(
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

    private void SetVideoAdjustControls(VideoAdjustOptions options)
    {
        _isInitializingVideoAdjustments = true;
        try
        {
            FilterEnabledCheck.IsChecked = options.Enabled;
            DeinterlaceCheck.IsChecked = options.Deinterlace;
            MotionObjectsCheck.IsChecked = options.MotionObjects;
            LocalContrastSlider.Value = Math.Clamp(options.LocalContrast, 0.0, 1.0);
            DnrSlider.Value = Math.Clamp(options.TemporalDnr, 0.0, 1.0);
            SharpnessSlider.Value = Math.Clamp(options.Sharpness, 0.0, 1.0);
            ShadowsSlider.Value = Math.Clamp(options.Shadows, 0.0, 1.0);
            BrightnessSlider.Value = Math.Clamp(options.Brightness, -0.5, 0.5);
            ContrastSlider.Value = Math.Clamp(options.Contrast, 0.5, 2.0);
            SmoothnessSlider.Value = Math.Clamp(options.Smoothness, 0.0, 1.0);
        }
        finally
        {
            _isInitializingVideoAdjustments = false;
        }
    }

    private void ApplyVideoAdjustmentsToTiles()
    {
        var options = CurrentVideoAdjustments();
        foreach (var tile in _tiles)
        {
            tile.SetVideoAdjustments(options);
        }
    }

    private void SaveVideoAdjustments()
    {
        var options = CurrentVideoAdjustments();
        var updated = _settings with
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
        if (updated != _settings)
        {
            _settings = updated;
            AppSettingsStore.Default.TrySave(_settings);
        }
    }

    private void UpdateSaveClipButtonState()
    {
        var hasActive = GetPrimaryTile()?.CurrentSegment is not null;
        SaveClipButton.IsEnabled = hasActive;
        ClassicSaveClipButton.IsEnabled = hasActive;
    }

    private async void SaveClipButton_Click(object sender, RoutedEventArgs e)
    {
        var segment = GetPrimaryTile()?.CurrentSegment;
        if (segment is null)
        {
            MessageBox.Show(this, Loc.Instance["SaveClipNoActive"], "gv-rv", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var suggestedName = $"Cam{segment.CameraId:D2}_{segment.StartTime:yyyy-MM-dd_HH-mm-ss}.avi";
        var dialog = new SaveFileDialog
        {
            Title = Loc.Instance["SaveClipTitle"],
            Filter = "AVI Video (*.avi)|*.avi|All Files (*.*)|*.*",
            DefaultExt = ".avi",
            FileName = suggestedName
        };

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return;
        }

        SaveClipButton.IsEnabled = false;
        try
        {
            var sourcePath = _archiveSource is not null
                ? await _archiveSource.MaterializeSegmentAsync(segment)
                : segment.FilePath;

            await Task.Run(() => CopyFileAtomic(sourcePath, dialog.FileName));
            ArchiveStatusText.Text = Loc.Instance.Format("SaveClipSavedFormat", System.IO.Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                Loc.Instance.Format("SaveClipErrorFormat", ex.Message),
                "gv-rv",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            UpdateSaveClipButtonState();
        }
    }

    private static void CopyFileAtomic(string sourcePath, string destinationPath)
    {
        const int bufferSize = 65536;
        using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize, FileOptions.SequentialScan);
        using var dst = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize);
        src.CopyTo(dst, bufferSize);
        dst.Flush();
    }

    private void SaveSettings(
        string? language = null,
        bool? isDarkTheme = null,
        string? archiveDirectory = null,
        double? videoBrightness = null,
        double? videoContrast = null,
        double? videoSmoothness = null,
        bool? autoCheckUpdates = null,
        AppThemeMode? themeMode = null,
        string? remoteHost = null,
        int? remoteHttpPort = null,
        int? remoteViewLogPort = null,
        int? remoteDaysToLoad = null,
        string? remoteUsername = null,
        string? remoteEncryptedPassword = null)
    {
        var effectiveTheme = themeMode ?? (isDarkTheme.HasValue
            ? (isDarkTheme.Value ? AppThemeMode.Dark : AppThemeMode.Light)
            : ThemeManager.Instance.CurrentTheme);

        // "with" keeps the settings this method does not name (the picture filter of item 87 and later ones).
        _settings = _settings with
        {
            Language = language ?? Loc.Instance.CurrentLanguageCode,
            IsDarkTheme = effectiveTheme == AppThemeMode.Dark,
            ArchiveDirectory = archiveDirectory ?? _settings.ArchiveDirectory,
            VideoBrightness = videoBrightness ?? _settings.VideoBrightness,
            VideoContrast = videoContrast ?? _settings.VideoContrast,
            VideoSmoothness = videoSmoothness ?? _settings.VideoSmoothness,
            AutoCheckUpdates = autoCheckUpdates ?? _settings.AutoCheckUpdates,
            ThemeMode = effectiveTheme,
            RemoteHost = remoteHost ?? _settings.RemoteHost,
            RemoteHttpPort = remoteHttpPort ?? _settings.RemoteHttpPort,
            RemoteViewLogPort = remoteViewLogPort ?? _settings.RemoteViewLogPort,
            RemoteDaysToLoad = remoteDaysToLoad ?? _settings.RemoteDaysToLoad,
            RemoteUsername = remoteUsername ?? _settings.RemoteUsername,
            RemoteEncryptedPassword = remoteEncryptedPassword ?? _settings.RemoteEncryptedPassword
        };
        AppSettingsStore.Default.TrySave(_settings);
    }

    private void RefreshLocalizedUi()
    {
        Title = AppVersionHelper.FormatWindowTitle(Loc.Instance["AppTitle"], typeof(MainWindow).Assembly);
        UpdateArchiveStatusText();
        UpdatePlayPauseButtonText();
        UpdateThemeButtonText();
        UpdateUpdatesButtonText();
        UpdateMotionButtonsState();
        RefreshCameraList(selectFirst: false);
    }

    private void UpdateArchiveStatusText()
    {
        if (_archiveStatusKey == "ArchiveStatsFormat" && _lastIndexResult is not null)
        {
            ArchiveStatusText.Text = Loc.Instance.Format(
                "ArchiveStatsFormat",
                _lastIndexResult.Segments.Count,
                _controller.AvailableCameras.Count,
                _lastIndexResult.SkippedFiles.Count,
                _lastIndexResult.Elapsed.TotalMilliseconds);
        }
        else
        {
            ArchiveStatusText.Text = Loc.Instance[_archiveStatusKey];
        }
    }

    private void UpdatePlayPauseButtonText()
    {
        PlayPauseButton.Content = Loc.Instance[_isPlaying ? "Pause" : "Play"];
        ClassicPlayPauseGlyph.Text = _isPlaying ? "❚❚" : "▶";
    }

    private void SyncThemeSelectors()
    {
        _isInitializingTheme = true;
        ThemeComboBox.SelectedIndex = ThemeManager.Instance.CurrentTheme switch
        {
            AppThemeMode.System => 0,
            AppThemeMode.Dark => 2,
            AppThemeMode.ClassicViewLog => 3,
            _ => 1
        };
        _isInitializingTheme = false;
    }

    private void UpdateThemeButtonText()
    {
        SyncThemeSelectors();
        ClassicLanguageButton.Content = Loc.Instance.CurrentLanguageCode.ToUpperInvariant();
    }

    private void UpdateUpdatesButtonText()
    {
        if (_latestUpdateCheck is { IsUpdateAvailable: true, LatestRelease: not null })
        {
            CheckUpdatesButton.Content = Loc.Instance.Format(
                "CheckUpdatesAvailableFormat",
                _latestUpdateCheck.LatestRelease.Version.ToString(3));
            CheckUpdatesButton.SetResourceReference(BackgroundProperty, "AccentBrush");
            CheckUpdatesButton.SetResourceReference(ForegroundProperty, "AccentTextBrush");
        }
        else
        {
            CheckUpdatesButton.Content = Loc.Instance["CheckUpdates"];
            CheckUpdatesButton.SetResourceReference(BackgroundProperty, "SurfaceAltBgBrush");
            CheckUpdatesButton.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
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
            // Ignore background startup update check failures.
        }
    }

    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        OpenHelpDialog();
    }

    private void OpenHelpDialog()
    {
        var dialog = new HelpDialog
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        ClassicCheckUpdatesButton.IsEnabled = false;
        try
        {
            var result = await _updateService.CheckForUpdatesAsync();
            _latestUpdateCheck = result;
            UpdateUpdatesButtonText();

            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                MessageBox.Show(
                    this,
                    Loc.Instance.Format("UpdateCheckFailedFormat", result.ErrorMessage),
                    Loc.Instance["UpdateUpToDateTitle"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (result.IsPackagePending)
            {
                MessageBox.Show(
                    this,
                    Loc.Instance.Format(
                        "UpdatePackagePendingFormat",
                        result.LatestRelease!.Version.ToString(3),
                        result.CurrentVersion.ToString(3)),
                    Loc.Instance["UpdateUpToDateTitle"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (!result.IsUpdateAvailable || result.LatestRelease is null)
            {
                MessageBox.Show(
                    this,
                    Loc.Instance.Format("UpdateUpToDateMessageFormat", result.CurrentVersion.ToString(3)),
                    Loc.Instance["UpdateUpToDateTitle"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var dialog = new UpdateDialog(
                _updateService,
                result.CurrentVersion,
                result.LatestRelease,
                _settings.AutoCheckUpdates)
            {
                Owner = this
            };
            dialog.ShowDialog();

            if (dialog.AutoCheckUpdates != _settings.AutoCheckUpdates)
            {
                SaveSettings(autoCheckUpdates: dialog.AutoCheckUpdates);
            }

            if (dialog.InstallerLaunched)
            {
                Application.Current.Shutdown();
            }
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
            ClassicCheckUpdatesButton.IsEnabled = true;
        }
    }

    private async void AnalyzeMotionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isAnalyzingMotion)
        {
            CancelMotionAnalysis();
            return;
        }

        if (_controller.PrimaryCameraId <= 0 || _controller.SelectedDate is null)
        {
            MessageBox.Show(
                this,
                Loc.Instance["MotionSelectCameraAndDate"],
                Loc.Instance["MotionConfirmTitle"],
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var targetCameraId = _controller.PrimaryCameraId;
        var targetDate = _controller.SelectedDate.Value;
        var daySegments = _controller.GetPrimaryDaySegments();
        if (daySegments.Count == 0)
        {
            MessageBox.Show(
                this,
                Loc.Instance["MotionSelectCameraAndDate"],
                Loc.Instance["MotionConfirmTitle"],
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var confirmText = Loc.Instance.Format(
            "MotionConfirmFormat",
            targetCameraId,
            targetDate.ToDateTime(TimeOnly.MinValue),
            daySegments.Count);
        if (MessageBox.Show(
                this,
                confirmText,
                Loc.Instance["MotionConfirmTitle"],
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            return;
        }

        CancelMotionAnalysis();
        _motionCts = new CancellationTokenSource();
        var token = _motionCts.Token;

        _isAnalyzingMotion = true;
        _motionDoneCount = 0;
        _motionTotalCount = daySegments.Count;
        SetDateMotionPending(targetDate, isPending: true, resetHasMotion: true);
        UpdateMotionButtonsState();

        try
        {
            var motionSegmentsCount = 0;
            foreach (var seg in daySegments)
            {
                token.ThrowIfCancellationRequested();
                var inspectedDuration = GetInspectedSegmentDuration(seg);
                var effectiveEnd = inspectedDuration.HasValue && inspectedDuration.Value > TimeSpan.Zero
                    ? seg.StartTime + inspectedDuration.Value
                    : seg.EndTime;

                var result = await _motionAnalyzer.AnalyzeSegmentAsync(seg, effectiveEnd, cancellationToken: token);
                _motionCacheByFile[seg.FilePath] = result;
                _motionDoneCount++;
                if (result.HasMotion)
                {
                    motionSegmentsCount++;
                }

                if (_controller.PrimaryCameraId == targetCameraId && _controller.SelectedDate == targetDate)
                {
                    MarkTreeNodeMotionResult(seg.FilePath, result.HasMotion);
                    if (result.HasMotion)
                    {
                        RebuildCurrentDayMotionIntervals();
                        RedrawDailyTimeline(force: true);
                    }
                    UpdateMotionButtonsState();
                }
            }

            if (_controller.PrimaryCameraId == targetCameraId && _controller.SelectedDate == targetDate)
            {
                MessageBox.Show(
                    this,
                    Loc.Instance.Format("MotionCompletedFormat", motionSegmentsCount, daySegments.Count),
                    Loc.Instance["MotionConfirmTitle"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on user cancel or camera/date switch.
        }
        finally
        {
            _isAnalyzingMotion = false;
            ClearAllMotionPending();
            UpdateMotionButtonsState();
        }
    }

    private void NextMotionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_controller.SelectedDate is null || _currentDayMotionIntervals.Count == 0)
        {
            return;
        }

        var after = _lastObservedTimeOfDay ?? _controller.SelectedDate.Value.ToDateTime(TimeOnly.MinValue).AddSeconds(-1);
        var next = DailyTimelineHelper.FindNextMotionStart(_currentDayMotionIntervals, after);
        if (next.HasValue)
        {
            SeekToTime(next.Value);
        }
    }

    private void CancelMotionAnalysis()
    {
        _motionCts?.Cancel();
        _motionCts?.Dispose();
        _motionCts = null;
        _isAnalyzingMotion = false;
        ClearAllMotionPending();
        UpdateMotionButtonsState();
    }

    private void RebuildCurrentDayMotionIntervals()
    {
        _currentDayMotionIntervals.Clear();
        if (_controller.SelectedDate is not null)
        {
            foreach (var seg in _controller.GetPrimaryDaySegments())
            {
                if (_motionCacheByFile.TryGetValue(seg.FilePath, out var result) && result.HasMotion)
                {
                    _currentDayMotionIntervals.AddRange(result.Intervals);
                }
            }
        }

        UpdateMotionButtonsState();
    }

    private void SetDateMotionPending(DateOnly date, bool isPending, bool resetHasMotion)
    {
        foreach (var dateNode in _treeNodes)
        {
            if (dateNode.Date != date)
            {
                continue;
            }

            foreach (var child in dateNode.Children)
            {
                if (child.IsPlaceholder)
                {
                    continue;
                }

                if (resetHasMotion)
                {
                    child.HasMotion = false;
                }
                child.IsMotionPending = isPending;
            }
        }
    }

    private void ClearAllMotionPending()
    {
        foreach (var dateNode in _treeNodes)
        {
            foreach (var child in dateNode.Children)
            {
                if (!child.IsPlaceholder && child.IsMotionPending)
                {
                    child.IsMotionPending = false;
                }
            }
        }
    }

    private void MarkTreeNodeMotionResult(string filePath, bool hasMotion)
    {
        foreach (var dateNode in _treeNodes)
        {
            foreach (var child in dateNode.Children)
            {
                if (!child.IsPlaceholder &&
                    child.Segment is not null &&
                    string.Equals(child.Segment.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                {
                    child.HasMotion = hasMotion;
                    child.IsMotionPending = false;
                    return;
                }
            }
        }
    }

    private void UpdateMotionButtonsState()
    {
        var hasAnyMotion = _currentDayMotionIntervals.Count > 0;
        var nextVisibility = hasAnyMotion ? Visibility.Visible : Visibility.Collapsed;
        NextMotionButton.IsEnabled = hasAnyMotion;
        NextMotionButton.Visibility = nextVisibility;
        ClassicNextMotionButton.IsEnabled = hasAnyMotion;
        ClassicNextMotionButton.Visibility = nextVisibility;

        if (_isAnalyzingMotion)
        {
            var progressText = Loc.Instance.Format("AnalyzeMotionProgressFormat", _motionDoneCount, _motionTotalCount);
            AnalyzeMotionButton.Content = progressText;
            AnalyzeMotionButton.Tag = "Active";
        }
        else
        {
            AnalyzeMotionButton.Content = Loc.Instance["AnalyzeMotion"];
            AnalyzeMotionButton.Tag = null;
        }
    }

    private void TimelineSegmentsCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawDailyTimeline(force: true);

    private void TimelineSegmentsCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_controller.SelectedDate is null || TimelineSegmentsCanvas.ActualWidth <= 0)
        {
            return;
        }

        var clickX = Math.Clamp(e.GetPosition(TimelineSegmentsCanvas).X, 0, TimelineSegmentsCanvas.ActualWidth);
        if (e.ClickCount >= 2 && IsTimelineZoomed())
        {
            ResetTimelineZoom();
            UpdateTimelineCursorLegend(clickX);
            return;
        }

        var hit = UpdateTimelineCursorLegend(clickX);
        if (hit is null)
        {
            return;
        }

        var seekTime = hit.SeekTime;
        if (hit.IsOnGreenSegment && hit.HitSegment is not null && seekTime >= hit.HitSegment.EndTime)
        {
            seekTime = hit.HitSegment.EndTime > hit.HitSegment.StartTime.Add(TimeSpan.FromMilliseconds(200))
                ? hit.HitSegment.EndTime.AddMilliseconds(-200)
                : hit.HitSegment.StartTime;
        }

        SeekToTime(seekTime);
    }

    private void TimelineInteractiveArea_MouseMove(object sender, MouseEventArgs e)
    {
        if (TimelineSegmentsCanvas.ActualWidth <= 0)
        {
            return;
        }

        var pos = e.GetPosition(TimelineSegmentsCanvas);
        var mouseX = Math.Clamp(pos.X, 0, TimelineSegmentsCanvas.ActualWidth);

        if (_isPanningTimeline)
        {
            var deltaX = mouseX - _timelinePanStartPoint.X;
            (_timelineViewStartSec, _timelineViewEndSec) = DailyTimelineHelper.PanByDeltaRatio(
                _timelinePanStartViewSec,
                _timelinePanEndViewSec,
                deltaX,
                TimelineSegmentsCanvas.ActualWidth);
            _lastTimelineHoverX = mouseX;
            RedrawDailyTimeline(force: true);
            return;
        }

        UpdateTimelineCursorLegend(mouseX);
    }

    private void TimelineInteractiveArea_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_isPanningTimeline)
        {
            HideTimelineCursorLegend();
        }
    }

    private void TimelineInteractiveArea_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_controller.SelectedDate is null || TimelineSegmentsCanvas.ActualWidth <= 0)
        {
            return;
        }

        var width = TimelineSegmentsCanvas.ActualWidth;
        var cursorX = Math.Clamp(e.GetPosition(TimelineSegmentsCanvas).X, 0, width);
        var cursorRatio = cursorX / width;
        var zoomFactor = e.Delta > 0 ? 1.6 : (1.0 / 1.6);

        (_timelineViewStartSec, _timelineViewEndSec) = DailyTimelineHelper.ZoomAroundRatio(
            _timelineViewStartSec,
            _timelineViewEndSec,
            cursorRatio,
            zoomFactor);

        _lastTimelineHoverX = cursorX;
        RedrawDailyTimeline(force: true);
        UpdateTimelineCursorLegend(cursorX);
        e.Handled = true;
    }

    private void TimelineInteractiveArea_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsTimelineZoomed() || TimelineSegmentsCanvas.ActualWidth <= 0)
        {
            return;
        }

        _isPanningTimeline = true;
        _timelinePanStartPoint = e.GetPosition(TimelineSegmentsCanvas);
        _timelinePanStartViewSec = _timelineViewStartSec;
        _timelinePanEndViewSec = _timelineViewEndSec;
        TimelineInteractiveArea.CaptureMouse();
        TimelineSegmentsCanvas.Cursor = Cursors.SizeWE;
        e.Handled = true;
    }

    private void TimelineInteractiveArea_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanningTimeline)
        {
            return;
        }

        _isPanningTimeline = false;
        TimelineInteractiveArea.ReleaseMouseCapture();
        TimelineSegmentsCanvas.Cursor = Cursors.Hand;

        if (TimelineInteractiveArea.IsMouseOver)
        {
            UpdateTimelineCursorLegend(e.GetPosition(TimelineSegmentsCanvas).X);
        }
        else
        {
            HideTimelineCursorLegend();
        }

        e.Handled = true;
    }

    private void TimelineResetZoomButton_Click(object sender, RoutedEventArgs e)
    {
        ResetTimelineZoom();
    }

    private void ResetTimelineZoom()
    {
        _timelineViewStartSec = 0;
        _timelineViewEndSec = DailyTimelineHelper.FullDaySeconds;
        RedrawDailyTimeline(force: true);
    }

    private DailyTimelineHelper.TimelineHoverInfo? UpdateTimelineCursorLegend(double mouseX)
    {
        var width = TimelineSegmentsCanvas.ActualWidth;
        if (_controller.SelectedDate is null || width <= 0)
        {
            HideTimelineCursorLegend();
            return null;
        }

        var clampedX = Math.Clamp(mouseX, 0, width);
        _lastTimelineHoverX = clampedX;

        if (_dayHoverLine is not null)
        {
            Canvas.SetLeft(_dayHoverLine, Math.Clamp(clampedX, 0, Math.Max(0, width - _dayHoverLine.Width)));
            _dayHoverLine.Visibility = Visibility.Visible;
        }

        var hit = DailyTimelineHelper.HitTest(
            _projectedTimelineSegments,
            _controller.SelectedDate.Value,
            _timelineViewStartSec,
            _timelineViewEndSec,
            clampedX,
            width);

        if (hit.IsOnGreenSegment && hit.HitSegment is not null)
        {
            var endTime = hit.HitSegmentEndTime ?? hit.HitSegment.EndTime;
            var duration = endTime > hit.HitSegment.StartTime ? endTime - hit.HitSegment.StartTime : TimeSpan.Zero;
            TimelineLegendDot.Visibility = Visibility.Visible;
            TimelineLegendBorder.SetResourceReference(Border.BorderBrushProperty, "TimelineSegmentBrush");
            TimelineLegendTimeText.Text = hit.SeekTime.TimeOfDay.ToString(@"hh\:mm\:ss");
            TimelineLegendDetailText.Text = $"{Loc.Instance["TimelineLegendHasVideo"]}: {hit.HitSegment.StartTime:HH:mm:ss} – {endTime:HH:mm:ss} ({FormatClipSpan(duration)})";
        }
        else
        {
            TimelineLegendDot.Visibility = Visibility.Collapsed;
            TimelineLegendBorder.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");
            TimelineLegendTimeText.Text = hit.HoverTime.TimeOfDay.ToString(@"hh\:mm\:ss");
            TimelineLegendDetailText.Text = Loc.Instance["TimelineLegendNoVideo"];
        }

        if (!TimelineCursorPopup.IsOpen)
        {
            TimelineCursorPopup.IsOpen = true;
        }

        PositionTimelineCursorPopup();
        return hit;
    }

    private void TimelineLegendBorder_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (TimelineCursorPopup.IsOpen)
        {
            PositionTimelineCursorPopup();
        }
    }

    private void PositionTimelineCursorPopup()
    {
        var areaWidth = TimelineSegmentsCanvas.ActualWidth;
        if (areaWidth <= 0 || _lastTimelineHoverX < 0)
        {
            return;
        }

        var popupWidth = TimelineLegendBorder.ActualWidth > 0 ? TimelineLegendBorder.ActualWidth : 150;
        var popupHeight = TimelineLegendBorder.ActualHeight > 0 ? TimelineLegendBorder.ActualHeight : 40;

        TimelineCursorPopup.HorizontalOffset = Math.Clamp(
            _lastTimelineHoverX - popupWidth * 0.5,
            0.0,
            Math.Max(0.0, areaWidth - popupWidth));
        TimelineCursorPopup.VerticalOffset = -(popupHeight + 6.0);
    }

    private void HideTimelineCursorLegend()
    {
        _lastTimelineHoverX = -1;
        if (_dayHoverLine is not null)
        {
            _dayHoverLine.Visibility = Visibility.Collapsed;
        }

        if (TimelineCursorPopup.IsOpen)
        {
            TimelineCursorPopup.IsOpen = false;
        }
    }

    private void PlaybackSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSlider = true;
    }

    private void PlaybackSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUpdatingSlider)
        {
            return;
        }

        var primaryTile = GetPrimaryTile();
        if (primaryTile?.CurrentSegment is null)
        {
            return;
        }

        var pos = TimeSpan.FromSeconds(e.NewValue);
        var dur = primaryTile.CurrentMediaDuration;
        var wall = primaryTile.CurrentSegment.StartTime + pos;
        CurrentTimeText.Text = wall.TimeOfDay.ToString(@"hh\:mm\:ss");
        ClipProgressText.Text = $"{FormatClipSpan(pos)} / {FormatClipSpan(dur)}";
        ClassicLcdDateText.Text = wall.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        ClassicLcdTimeText.Text = wall.TimeOfDay.ToString(@"hh\:mm\:ss\.fff");
        ClassicClipProgressText.Text = ClipProgressText.Text;
        UpdateDayPlayhead(wall.TimeOfDay);
    }

    private void PlaybackSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSlider = false;

        var primaryTile = GetPrimaryTile();
        if (primaryTile?.CurrentSegment is null)
        {
            return;
        }

        var sliderValue = (sender as Slider)?.Value ?? PlaybackSlider.Value;
        var pos = TimeSpan.FromSeconds(sliderValue);
        primaryTile.SeekWithinCurrent(pos);

        var targetWallTime = primaryTile.CurrentSegment.StartTime + pos;
        foreach (var tile in _tiles)
        {
            if (tile != primaryTile && tile.Visibility == Visibility.Visible && tile.CurrentSegment is not null)
            {
                tile.SeekWithinCurrent(targetWallTime - tile.CurrentSegment.StartTime);
            }
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Space:
                PlayPauseButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;

            case Key.Left:
            case Key.Right:
                var stepSeconds = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 60 : 10;
                SeekRelative(TimeSpan.FromSeconds(e.Key == Key.Left ? -stepSeconds : stepSeconds));
                e.Handled = true;
                break;

            case Key.D1:
            case Key.NumPad1:
                SwitchLayout(GridLayoutMode.Single);
                e.Handled = true;
                break;

            case Key.D4:
            case Key.NumPad4:
                SwitchLayout(GridLayoutMode.Quad);
                e.Handled = true;
                break;

            case Key.D8:
            case Key.NumPad8:
                SwitchLayout(GridLayoutMode.Octa);
                e.Handled = true;
                break;

            case Key.F1:
                OpenHelpDialog();
                e.Handled = true;
                break;

            case Key.Up:
            {
                var speeds = ArchiveSessionController.SupportedSpeeds;
                var idx = Array.IndexOf(speeds, _controller.SpeedRatio);
                if (idx >= 0 && idx < speeds.Length - 1)
                {
                    ApplySpeedRatio(speeds[idx + 1]);
                }
                e.Handled = true;
                break;
            }

            case Key.Down:
            {
                var speeds = ArchiveSessionController.SupportedSpeeds;
                var idx = Array.IndexOf(speeds, _controller.SpeedRatio);
                if (idx > 0)
                {
                    ApplySpeedRatio(speeds[idx - 1]);
                }
                e.Handled = true;
                break;
            }
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _indexCts?.Cancel();
        _indexCts?.Dispose();
        CancelTreeInspection();
        CancelMotionAnalysis();
        CancelAllTileLoads();
        _playbackTimer.Stop();
        _aviRepairService.ClearCache();
        _updateService.Dispose();
        _codecDialogSuppressor.Dispose();
        base.OnClosed(e);
    }
}
