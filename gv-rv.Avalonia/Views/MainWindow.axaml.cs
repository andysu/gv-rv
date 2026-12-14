using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using GvRv.Avalonia.ViewModels;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.Imaging;
using GvRv.Media.FFmpeg;
using GvRv.UI;
using static GvRv.UI.Ui;

namespace GvRv.Avalonia.Views;

/// <summary>
/// Archive window: local folder or server (port 5552), cameras, recordings by date and the camera grid.
/// The same index, selection and playback rules as the WPF gv-rv <c>MainWindow</c>; local files and server
/// segments play through the same <see cref="RemotePlaybackSession"/> pipeline with the FFmpeg decoder.
/// </summary>
public partial class MainWindow : Window
{
    private readonly ArchiveIndexer _indexer = new();
    private readonly AviRepairService _aviRepairService = new();
    private readonly ArchiveSessionController _controller = new();
    private readonly List<ArchiveTile> _tiles = new(ArchiveLayout.MaxTiles);
    private readonly ObservableCollection<ArchiveTreeNode> _treeNodes = new();
    private readonly ConcurrentDictionary<string, SegmentInspection.Result> _inspectionCache =
        new(StringComparer.Ordinal);
    private readonly Dictionary<ArchiveTile, int> _failures = new();
    private readonly Dictionary<int, int> _keyIntervalByCamera = new();
    private readonly DispatcherTimer _positionTimer;
    private readonly AviMotionAnalyzer _motionAnalyzer;
    private readonly Dictionary<string, SegmentMotionResult> _motionByFile = new(StringComparer.Ordinal);
    private IReadOnlyList<MotionInterval> _dayMotion = [];
    private CancellationTokenSource? _motionCts;
    private readonly HashSet<string> _motionPendingFiles = new(StringComparer.Ordinal);
    private readonly RemoteMotionCache _remoteMotionCache = new();
    private readonly HashSet<string> _remoteMotionChecked = new(StringComparer.Ordinal);
    private int _motionDone;
    private int _motionTotal;
    private DateTime? _lastMotionJump;

    private IArchiveSource? _source;
    private bool _savingClip;
    private string? _saveNotice;
    private DispatcherTimer? _saveNoticeTimer;
    private ArchiveIndexResult? _lastIndex;
    private CancellationTokenSource? _indexCts;
    private CancellationTokenSource? _inspectCts;
    private RemoteTimeoutProfile? _timeoutProfile;
    private string? _timeoutHost;
    private readonly VideoAdjustFlyout _videoAdjust = new();
    private string? _pendingSourceTitle;
    private string? _indexError;
    private bool _indexing;
    private bool _refreshingCameras;
    private bool _playing;
    private double _timelineHoverX;

    public MainWindow()
    {
        InitializeComponent();
        MacWindow.ConfigureMainWindow(this, TopToolbar, Sidebar, TransportBar);
        _motionAnalyzer = new AviMotionAnalyzer(_aviRepairService, sessionFactory: AviMotionAnalyzer.DecoderSessionFactory(CreateDecoder));
        _controller.SetLayoutMode(GridLayoutMode.Single);
        for (var i = 0; i < ArchiveLayout.MaxTiles; i++)
        {
            var tile = new ArchiveTile();
            tile.SegmentEnded += OnTileSegmentEnded;
            tile.MotionRecorded += OnTileMotionRecorded;
            tile.SessionFullyRead += (sender, read) => TryPrepareNext((ArchiveTile)sender!, read);
            tile.SegmentFailed += OnTileSegmentFailed;
            tile.TileSelected += (_, _) =>
            {
                if (_tiles.Any(t => t.HasSession))
                {
                    TogglePlay();
                }
            };
            _tiles.Add(tile);
            VideoGrid.Children.Add(tile);
        }

        RecordingsTree.ItemsSource = _treeNodes;
        Timeline.DurationOverride = InspectedDuration;
        Timeline.SeekRequested += (_, time) => PlayAt(time, _playing);
        Timeline.HoverChanged += OnTimelineHoverChanged;
        Timeline.ViewChanged += (_, _) => TimelineResetZoomButton.IsVisible = Timeline.View.IsZoomed;
        TimelineLegend.SizeChanged += (_, _) => PositionTimelineLegend();
        _positionTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => UpdatePositionTexts());
        _positionTimer.Start();
        // Like PreviewKeyDown in WPF: playback keys work wherever the focus is.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        SetupVideoAdjust();
        Loc.Instance.LanguageChanged += (_, _) => ApplyTexts();
        InitializeMacMenu();
        ApplyTexts();
        ApplyGridLayout();
        Opened += OnWindowOpened;
        Closed += (_, _) =>
        {
            _indexCts?.Cancel();
            _inspectCts?.Cancel();
            _motionCts?.Cancel();
            _positionTimer.Stop();
            StopAll();
            (_source as IDisposable)?.Dispose();
        };
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        _ = App.Updates?.CheckOnStartupAsync(this);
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

        StopAll();
        CancelMotion();
        _motionByFile.Clear();
        _remoteMotionChecked.Clear();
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
        StopAll();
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
            node.ChildrenLoaded += (_, _) =>
            {
                QueueInspection(node.Segments, token);
                ApplyKnownMotion(node.Segments);
            };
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
        RefreshTimeline();
    }

    /// <summary>
    /// Durations and damage of local files are read in the background; server segments carry them. A damaged file
    /// keeps its mark and plays from the frames it has.
    /// </summary>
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
                node.ApplyInspectionResult(cached.IsDamaged, cached.Duration);
                Timeline.Refresh();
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
                        var result = _inspectionCache.GetOrAdd(InspectionKey(node.Segment), _ => SegmentInspection.Inspect(node.Segment.FilePath));
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!token.IsCancellationRequested)
                            {
                                node.ApplyInspectionResult(result.IsDamaged, result.Duration);
                                Timeline.Refresh();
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

    /// <summary>Duration read from a local file (the index knows only the file times); server segments carry theirs.</summary>
    private TimeSpan? InspectedDuration(ArchiveSegment segment) =>
        !segment.IsRemote && _inspectionCache.TryGetValue(InspectionKey(segment), out var result) ? result.Duration : null;

    private void RefreshTimeline()
    {
        Timeline.SetDay(_controller.SelectedDate, _controller.GetPrimaryDaySegments());
        RefreshDayMotion();
    }

    /// <summary>Motion intervals of the shown camera and day from the searches made so far.</summary>
    private void RefreshDayMotion()
    {
        _dayMotion = _controller.GetPrimaryDaySegments()
            .Where(s => TryGetMotion(s, out var r) && r.HasMotion)
            .SelectMany(s => _motionByFile[s.FilePath].Intervals)
            .OrderBy(i => i.StartTime)
            .ToList();
        Timeline.SetMotion(_dayMotion);
        UpdateMotionControls();
    }

    /// <summary>Marks of recordings shown after the tree was rebuilt or a day was opened: found motion, or still waiting.</summary>
    private void ApplyKnownMotion(IEnumerable<SegmentTreeNode> nodes)
    {
        foreach (var node in nodes)
        {
            var path = node.Segment.FilePath;
            node.HasMotion = TryGetMotion(node.Segment, out var result) && result.HasMotion;
            node.IsMotionPending = _motionPendingFiles.Contains(path);
        }
    }

    /// <summary>Known motion of a recording; for a server recording also from the results of earlier runs.</summary>
    private bool TryGetMotion(ArchiveSegment segment, out SegmentMotionResult result)
    {
        if (_motionByFile.TryGetValue(segment.FilePath, out result!))
        {
            return true;
        }

        if (segment.IsRemote && _remoteMotionChecked.Add(segment.FilePath) &&
            _remoteMotionCache.TryLoad(segment, out result))
        {
            _motionByFile[segment.FilePath] = result;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Motion of a server recording seen while it played: kept when it can be trusted (motion found, or the whole
    /// recording seen), then marked in the list and on the timeline like the result of a search.
    /// </summary>
    private void OnTileMotionRecorded(object? sender, PlaybackMotionRecorder recorder)
    {
        var segment = recorder.Segment;
        var result = recorder.GetResult();
        if (!_remoteMotionCache.ShouldStore(result, recorder.IsComplete))
        {
            return;
        }

        // A partial view must not replace what a whole one found earlier.
        if (!recorder.IsComplete && _motionByFile.TryGetValue(segment.FilePath, out var known) && known.HasMotion)
        {
            return;
        }

        _motionByFile[segment.FilePath] = result;
        _remoteMotionCache.Save(segment, result);
        AppLog.Info("motion", $"cam {segment.CameraId} {segment.StartTime:yyyy-MM-dd HH:mm:ss}: " +
            $"{(result.HasMotion ? "motion" : "no motion")} from {recorder.SampledFrames} shown key frames" +
            (recorder.IsComplete ? string.Empty : " (part of the recording)"));
        ApplyKnownMotion(LoadedSegmentNodes().Where(n => n.Segment.FilePath == segment.FilePath));
        RefreshDayMotion();
    }

    private IEnumerable<SegmentTreeNode> LoadedSegmentNodes() =>
        _treeNodes.OfType<DateTreeNode>().SelectMany(n => n.Children.OfType<SegmentTreeNode>());

    /// <summary>
    /// Searches the recordings of the selected camera and day for motion, as the WPF "Motion search": each file is
    /// marked when done, motion appears on the timeline; a second click stops. Local archive only.
    /// </summary>
    private async void OnMotionClick(object? sender, RoutedEventArgs e)
    {
        if (_motionCts is not null)
        {
            CancelMotion();
            return;
        }

        var loc = Loc.Instance;
        var title = loc["MotionConfirmTitle"];
        var camera = _controller.PrimaryCameraId;
        var day = _controller.GetPrimaryDaySegments();
        if (_controller.SelectedDate is not { } date || day.Count == 0)
        {
            await MessageDialog.ShowAsync(this, title, loc["MotionSelectCameraAndDate"], loc["HelpClose"]);
            return;
        }

        var question = loc.Format("MotionConfirmFormat", camera, date.ToDateTime(TimeOnly.MinValue), day.Count);
        if (!await MessageDialog.AskAsync(this, title, question, loc["MotionStartButton"], loc["RemoteCancelButton"]) ||
            _motionCts is not null)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _motionCts = cts;
        _motionDone = 0;
        _motionTotal = day.Count;
        foreach (var segment in day)
        {
            // A new search replaces what earlier ones found for these recordings.
            _motionByFile.Remove(segment.FilePath);
            _motionPendingFiles.Add(segment.FilePath);
        }

        ApplyKnownMotion(LoadedSegmentNodes());
        RefreshDayMotion();
        var found = 0;
        var notChecked = 0;
        var completed = false;
        try
        {
            foreach (var segment in day)
            {
                if (cts.IsCancellationRequested || _motionCts != cts)
                {
                    break;
                }

                var end = InspectedDuration(segment) is { } duration && duration > TimeSpan.Zero
                    ? segment.StartTime + duration
                    : segment.EndTime;
                SegmentMotionResult? result = null;
                try
                {
                    // Off the UI thread: a cached result is read from disk before the analyzer's first await.
                    result = await Task.Run(() => _motionAnalyzer.AnalyzeSegmentAsync(segment, end, cancellationToken: cts.Token), cts.Token);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    AppLog.Error("motion", $"Motion search failed for {Path.GetFileName(segment.FilePath)}", ex);
                }

                if (cts.IsCancellationRequested || _motionCts != cts)
                {
                    break;
                }

                if (result is not null)
                {
                    _motionByFile[segment.FilePath] = result;
                }

                if (result is null || result.SampledFrames == 0)
                {
                    notChecked++;
                }

                found += result?.HasMotion == true ? 1 : 0;
                _motionDone++;
                _motionPendingFiles.Remove(segment.FilePath);
                ApplyKnownMotion(LoadedSegmentNodes().Where(n => n.Segment.FilePath == segment.FilePath));
                RefreshDayMotion();
            }

            completed = !cts.IsCancellationRequested && _motionCts == cts;
            if (completed)
            {
                AppLog.Info("motion", $"cam {camera} {date:yyyy-MM-dd}: {found} of {day.Count} with motion, {notChecked} not checked");
            }
        }
        finally
        {
            // A search that was stopped has already been cleared by CancelMotion, possibly with a new one started since.
            if (_motionCts == cts)
            {
                _motionCts = null;
                ClearMotionPending();
            }

            cts.Dispose();
        }

        if (completed && IsVisible)
        {
            var message = loc.Format("MotionCompletedFormat", found, day.Count);
            if (notChecked > 0)
            {
                message += Environment.NewLine + loc.Format("MotionNotCheckedFormat", notChecked);
            }

            await MessageDialog.ShowAsync(this, title, message, loc["HelpClose"]);
        }
    }

    private void CancelMotion()
    {
        _motionCts?.Cancel();
        _motionCts = null;
        ClearMotionPending();
    }

    private void ClearMotionPending()
    {
        _motionPendingFiles.Clear();
        foreach (var node in LoadedSegmentNodes())
        {
            node.IsMotionPending = false;
        }

        UpdateMotionControls();
    }

    /// <summary>Opens the next motion after the shown frame (from the start of the day when nothing plays).</summary>
    private void OnNextMotionClick(object? sender, RoutedEventArgs e)
    {
        if (_controller.SelectedDate is not { } date)
        {
            return;
        }

        var after = PrimaryWallClock() ?? date.ToDateTime(TimeOnly.MinValue).AddSeconds(-1);
        if (_lastMotionJump is { } last && last > after)
        {
            after = last; // the picture is still on its way from the key frame to the last motion opened
        }

        if (DailyTimelineHelper.FindNextMotionStart(_dayMotion, after) is { } next)
        {
            PlayAt(next, _playing);
            _lastMotionJump = next;
        }
    }

    private void UpdateMotionControls()
    {
        var loc = Loc.Instance;
        var local = _source is LocalDirectoryArchiveSource && _lastIndex is not null && !_indexing;
        var running = _motionCts is not null;
        MotionButton.IsEnabled = local || running;
        MotionIcon.Text = running ? Icons.StopCircle : Icons.DirectionsRun;
        MotionText.Text = running ? loc.Format("AnalyzeMotionProgressFormat", _motionDone, _motionTotal) : loc["AnalyzeMotion"];
        SetAccessibleName(MotionButton, running ? loc["MotionStopToolTip"]
            : local ? loc["AnalyzeMotionToolTip"]
            : loc["MotionLocalOnly"]);
        NextMotionButton.IsVisible = _dayMotion.Count > 0;
        NextMotionIcon.Text = Icons.SkipNext;
        NextMotionText.Text = loc["NextMotionLabel"];
        SetAccessibleName(NextMotionButton, loc["NextMotionToolTip"]);
        UpdateMacMenu();
    }

    private void OnHelpClick(object? sender, RoutedEventArgs e) => ShowHelp();

    private void OnCheckUpdatesClick(object? sender, RoutedEventArgs e) => _ = App.Updates?.CheckNowAsync(this);

    private void ShowHelp()
    {
        if (OwnedWindows.OfType<HelpDialog>().FirstOrDefault() is { } open)
        {
            open.Activate();
            return;
        }

        new HelpDialog().Show(this);
    }

    private void OnTimelineResetZoomClick(object? sender, RoutedEventArgs e) => Timeline.ResetZoom();

    /// <summary>Legend over the cursor: the time and the recording under it (as in WPF).</summary>
    private void OnTimelineHoverChanged(object? sender, DailyTimelineHelper.TimelineHoverInfo? hit)
    {
        if (hit is null)
        {
            TimelineLegendPopup.IsOpen = false;
            return;
        }

        var onRecording = hit.IsOnGreenSegment && hit.HitSegment is not null;
        TimelineLegendDot.IsVisible = onRecording;
        TimelineLegendTimeText.Text = (onRecording ? hit.SeekTime : hit.HoverTime).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        var time = onRecording ? hit.SeekTime : hit.HoverTime;
        TimelineLegendDetailText.Text = TimelineView.LegendDetail(hit, key => Loc.Instance[key], TimelineView.IsInMotion(_dayMotion, time));
        _timelineHoverX = hit.X;
        TimelineLegendPopup.IsOpen = true;
        PositionTimelineLegend();
    }

    private void PositionTimelineLegend()
    {
        var width = TimelineLegend.Bounds.Width > 0 ? TimelineLegend.Bounds.Width : 160;
        TimelineLegendPopup.HorizontalOffset = Math.Clamp(_timelineHoverX - width / 2, 0, Math.Max(0, Timeline.Bounds.Width - width));
        TimelineLegendPopup.VerticalOffset = -4;
    }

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
            RefreshTimeline();
        }
    }

    private void OnToggleSidebarClick(object? sender, RoutedEventArgs e) => ToggleSidebar();

    private void ToggleSidebar()
    {
        Sidebar.IsVisible = !Sidebar.IsVisible;
        UpdateMacMenu();
    }

    private void OnGridItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && int.TryParse(tag, out var count) && Enum.IsDefined((GridLayoutMode)count))
        {
            SetLayout((GridLayoutMode)count);
        }
    }

    private void SetLayout(GridLayoutMode mode)
    {
        var wall = PrimaryWallClock();
        _controller.SetLayoutMode(mode);
        ApplyGridLayout();
        UpdateSelectionStyles();
        if (wall is { } time)
        {
            // The new grid continues at the same moment (as in WPF).
            PlayAt(time, _playing);
        }

        // Back in single view: a recording already read prepares the next one now.
        foreach (var tile in _tiles.Where(t => t.IsVisible && t.IsFullyRead))
        {
            if (tile.Segment is { } current)
            {
                TryPrepareNext(tile, current);
            }
        }
    }

    /// <summary>Tiles show the visible cameras; a tile whose camera changes stops its playback.</summary>
    private void ApplyGridLayout()
    {
        (VideoGrid.Rows, VideoGrid.Columns) = ArchiveLayout.Shape(_controller.LayoutMode);
        var visible = (int)_controller.LayoutMode;
        IReadOnlyList<int> cameras = _lastIndex is null ? [] : _controller.GetVisibleCameraIds();
        for (var i = 0; i < _tiles.Count; i++)
        {
            var tile = _tiles[i];
            tile.IsVisible = i < visible;
            int? camera = i < visible && i < cameras.Count ? cameras[i] : null;
            if (tile.CameraId != camera || i >= visible && tile.HasSession)
            {
                tile.Assign(camera);
            }
        }
    }

    private static IVideoFrameDecoder? CreateDecoder(byte[] bitmapInfoHeader) => FfmpegFrameDecoder.TryCreate(bitmapInfoHeader, out _);

    private void OnRecordingDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (RecordingsTree.SelectedItem is SegmentTreeNode { CanPlay: true } node)
        {
            PlayFromSegment(node);
            e.Handled = true;
        }
    }

    /// <summary>All visible cameras start at the start of the chosen segment (as in WPF).</summary>
    private void PlayFromSegment(SegmentTreeNode node)
    {
        _controller.SelectDate(node.Date);
        RefreshTimeline();
        _playing = true;
        PlayAt(node.Segment.StartTime, autoPlay: true);
    }

    /// <summary>Every visible tile plays its camera from the recording at (or after) <paramref name="target"/>.</summary>
    private void PlayAt(DateTime target, bool autoPlay)
    {
        _lastMotionJump = null;
        if (_lastIndex is null)
        {
            return;
        }

        var positions = _controller.ResolvePositionsAt(target);
        var cameras = _controller.GetVisibleCameraIds();
        for (var i = 0; i < cameras.Count && i < _tiles.Count; i++)
        {
            var tile = _tiles[i];
            if (positions.TryGetValue(cameras[i], out var position) && position is not null)
            {
                LoadTile(tile, cameras[i], position.Segment, position.Offset, autoPlay);
            }
            else
            {
                tile.Assign(cameras[i], "NoRecording");
            }
        }

        UpdateTransport();
    }

    private void LoadTile(ArchiveTile tile, int cameraId, ArchiveSegment segment, TimeSpan offset, bool autoPlay)
    {
        if (tile.TrySeek(segment, offset))
        {
            if (autoPlay)
            {
                tile.Play();
            }
            else
            {
                tile.Pause();
            }

            return;
        }

        if (tile.TryTakePrepared(segment, out var prepared, out var preparedSlot, out var preparedOpen))
        {
            // Opened while the previous recording played: it follows without a pause (a jump into it seeks there).
            _ = tile.LoadAsync(cameraId, segment, prepared, preparedSlot, offset, autoPlay, preparedOpen, _controller.SpeedRatio);
            return;
        }

        var options = new RemotePlaybackOptions
        {
            InitialSpeed = _controller.SpeedRatio,
            StartPaused = !autoPlay,
            KeyIntervalHint = _keyIntervalByCamera.TryGetValue(cameraId, out var interval) ? interval : null
        };

        try
        {
            RemotePlaybackSession session;
            var slot = -1;
            if (_source is RemoteViewLogArchiveSource remote && remote.SupportsSessionPlayback &&
                !remote.TryGetLocalSegmentPath(segment, out _))
            {
                // Two server connections per tile: the new session avoids the one still in use — by the prepared next
                // recording if there is one (it is discarded now), else by the closing session unless it was read to the end.
                var baseSlot = _tiles.IndexOf(tile) * 2;
                var busy = tile.PreparedSlot ?? (tile.IsFullyRead ? -1 : tile.SessionSlot);
                slot = busy == baseSlot ? baseSlot + 1 : baseSlot;
                session = remote.CreatePlaybackSession(segment, slot, options, CreateDecoder);
            }
            else
            {
                var path = _source is RemoteViewLogArchiveSource cached && cached.TryGetLocalSegmentPath(segment, out var local)
                    ? local
                    : segment.FilePath;
                // Local files are read fast enough to show every frame up to 4x; key frames only from 8x.
                session = new RemotePlaybackSession(new LocalAviFrameSource(path), options with { KeyFramesOnlyFromSpeed = 8.0 }, CreateDecoder);
            }

            _ = tile.LoadAsync(cameraId, segment, session, slot, offset, autoPlay);
        }
        catch (Exception ex)
        {
            AppLog.Warn("tile", $"Session start failed: cam {segment.CameraId} {segment.StartTime:yyyy-MM-dd HH:mm:ss}", ex);
            tile.Assign(cameraId, "InvalidAvi");
        }
    }

    /// <summary>
    /// Single view, server recordings: once the shown recording is read to the end, the next one is opened (paused) on
    /// the tile's other connection, as in WPF. Measured on 9 transitions: the picture stood still 0.33–1.1 s without it,
    /// 0.05–0.07 s with it.
    /// </summary>
    private void TryPrepareNext(ArchiveTile tile, ArchiveSegment current)
    {
        if (_controller.LayoutMode != GridLayoutMode.Single || tile.CameraId is null ||
            _source is not RemoteViewLogArchiveSource { SupportsSessionPlayback: true } remote)
        {
            return;
        }

        var next = _controller.GetNextSegmentInDay(current, DateOnly.FromDateTime(current.StartTime));
        if (next is null || tile.HasPrepared(next) || remote.TryGetLocalSegmentPath(next, out _))
        {
            return; // a cached recording opens from disk at once
        }

        try
        {
            var baseSlot = _tiles.IndexOf(tile) * 2;
            var slot = tile.SessionSlot == baseSlot ? baseSlot + 1 : baseSlot;
            var options = new RemotePlaybackOptions
            {
                InitialSpeed = _controller.SpeedRatio,
                StartPaused = true,
                KeyIntervalHint = tile.SessionKeyFrameInterval
                    ?? (_keyIntervalByCamera.TryGetValue(next.CameraId, out var interval) ? interval : null)
            };
            tile.PrepareNext(next, remote.CreatePlaybackSession(next, slot, options, CreateDecoder), slot, _controller.SpeedRatio);
        }
        catch (Exception ex)
        {
            // Without a prepared session the next recording opens when it starts.
            AppLog.Warn("tile", $"Preparing the next recording failed: cam {next.CameraId} {next.StartTime:yyyy-MM-dd HH:mm:ss}", ex);
        }
    }

    /// <summary>The next recording of the camera on the same day follows without a gap (as in WPF).</summary>
    private void OnTileSegmentEnded(object? sender, ArchiveSegment ended)
    {
        if (sender is ArchiveTile tile)
        {
            _failures.Remove(tile);
            AdvanceToNext(tile, ended, "EndOfArchive");
        }
    }

    /// <summary>A file that cannot be played is skipped; after three in a row the tile stops.</summary>
    private void OnTileSegmentFailed(object? sender, ArchiveSegment failed)
    {
        if (sender is not ArchiveTile tile)
        {
            return;
        }

        var count = _failures.GetValueOrDefault(tile) + 1;
        _failures[tile] = count;
        if (count < 3)
        {
            AdvanceToNext(tile, failed, "CorruptedNoNext");
        }
    }

    private void AdvanceToNext(ArchiveTile tile, ArchiveSegment current, string endMessageKey)
    {
        var date = DateOnly.FromDateTime(current.StartTime);
        var next = _controller.GetNextSegmentInDay(current, date);
        if (next is null || tile.CameraId is not { } cameraId)
        {
            tile.ShowMessage(endMessageKey);
            UpdateTransport();
            return;
        }

        LoadTile(tile, cameraId, next, TimeSpan.Zero, autoPlay: _playing);
    }

    private ArchiveTile? PrimaryTile() => _tiles.Take((int)_controller.LayoutMode).FirstOrDefault(t => t.IsOpen);

    private DateTime? PrimaryWallClock() => PrimaryTile()?.WallClock;

    private void OnPlayPauseClick(object? sender, RoutedEventArgs e) => TogglePlay();

    private void TogglePlay()
    {
        if (!_tiles.Any(t => t.HasSession))
        {
            // Nothing loaded: start the selected recording, or the first one of the selected day.
            if (RecordingsTree.SelectedItem is SegmentTreeNode { CanPlay: true } node)
            {
                PlayFromSegment(node);
            }
            else if (_controller.GetPrimaryDaySegments() is { Count: > 0 } day)
            {
                _playing = true;
                PlayAt(day[0].StartTime, autoPlay: true);
            }

            return;
        }

        _playing = !_playing;
        foreach (var tile in _tiles.Where(t => t.HasSession))
        {
            if (_playing)
            {
                tile.Play();
            }
            else
            {
                tile.Pause();
            }
        }

        UpdateTransport();
    }

    private void OnStopClick(object? sender, RoutedEventArgs e) => StopAll();

    private void StopAll()
    {
        _playing = false;
        _lastMotionJump = null;
        foreach (var tile in _tiles)
        {
            if (tile.HasSession || tile.Segment is not null)
            {
                tile.Stop();
            }
        }

        _failures.Clear();
        UpdateTransport();
    }

    private void OnSeekBackClick(object? sender, RoutedEventArgs e) => SeekRelative(TimeSpan.FromSeconds(-10));

    private void OnSeekForwardClick(object? sender, RoutedEventArgs e) => SeekRelative(TimeSpan.FromSeconds(10));

    /// <summary>All tiles move to the primary tile's time plus <paramref name="delta"/>, across segment borders.</summary>
    private void SeekRelative(TimeSpan delta)
    {
        if (PrimaryWallClock() is { } wall)
        {
            PlayAt(wall + delta, _playing);
        }
    }

    private void OnSpeedItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } &&
            double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed))
        {
            SetSpeed(speed);
        }
    }

    private void SetSpeed(double speed)
    {
        _controller.SetSpeedRatio(speed);
        foreach (var tile in _tiles.Where(t => t.IsOpen))
        {
            _ = tile.SetSpeedAsync(speed);
        }

        UpdateTransport();
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        // Ctrl+S on Linux; on macOS Cmd+S comes from the top menu.
        if (e.Key == Key.S && e.KeyModifiers == KeyModifiers.Control && !OperatingSystem.IsMacOS())
        {
            SaveClip();
            e.Handled = true;
            return;
        }

        if ((e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control | KeyModifiers.Alt)) != 0)
        {
            return;
        }

        var speeds = ArchiveSessionController.SupportedSpeeds;
        var speedIndex = Array.IndexOf(speeds, _controller.SpeedRatio);
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down && !_tiles.Any(t => t.HasSession))
        {
            return; // without playback the arrows move through the camera list and the tree
        }

        switch (e.Key)
        {
            case Key.F1:
                ShowHelp();
                break;
            case Key.Space:
                TogglePlay();
                break;
            case Key.Left or Key.Right:
                var seconds = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 60 : 10;
                SeekRelative(TimeSpan.FromSeconds(e.Key == Key.Left ? -seconds : seconds));
                break;
            case Key.Up when speedIndex >= 0 && speedIndex < speeds.Length - 1:
                SetSpeed(speeds[speedIndex + 1]);
                break;
            case Key.Down when speedIndex > 0:
                SetSpeed(speeds[speedIndex - 1]);
                break;
            case Key.D1 or Key.NumPad1:
                SetLayout(GridLayoutMode.Single);
                break;
            case Key.D4 or Key.NumPad4:
                SetLayout(GridLayoutMode.Quad);
                break;
            case Key.D8 or Key.NumPad8:
                SetLayout(GridLayoutMode.Octa);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void UpdatePositionTexts()
    {
        var tile = PrimaryTile();
        Timeline.SetPlayhead(tile?.WallClock);
        WallClockText.Text = tile?.WallClock is { } wall
            ? wall.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture)
            : string.Empty;
        ClipPositionText.Text = tile is { WallClock: { } shown, Segment: { } playing, Duration: { } duration }
            ? $"{ArchiveLayout.ClipTime(shown - playing.StartTime)} / {ArchiveLayout.ClipTime(duration)}"
            : string.Empty;
        foreach (var t in _tiles)
        {
            if (t.SessionKeyFrameInterval is { } interval && t.Segment is { } segment)
            {
                _keyIntervalByCamera[segment.CameraId] = interval;
            }
        }
    }

    private void UpdateTransport()
    {
        var loc = Loc.Instance;
        SetIcon(PlayPauseButton, _playing ? Icons.Pause : Icons.PlayArrow, _playing ? loc["ActionPause"] : loc["ActionPlay"]);
        SetIcon(StopButton, Icons.Stop, loc["ActionStop"]);
        SetIcon(SeekBackButton, Icons.Replay10, loc["ClassicSeekBackToolTip"]);
        SetIcon(SeekForwardButton, Icons.Forward10, loc["ClassicSeekForwardToolTip"]);
        SetIcon(SaveClipButton, Icons.Save, loc["SaveRecordingButton"]);
        SetAccessibleName(SaveFrameButton, loc["SaveFrame"]);
        SaveClipButton.IsEnabled = !_savingClip;
        SaveFrameButton.IsEnabled = !_savingFrame;
        SpeedIcon.Text = Icons.Speed;
        SpeedExpandIcon.Text = Icons.ExpandMore;
        SpeedText.Text = ArchiveLayout.SpeedText(_controller.SpeedRatio);
        SetAccessibleName(SpeedButton, loc.Format("SpeedMenuFormat", SpeedText.Text));
        Speed05Item.IsChecked = _controller.SpeedRatio == 0.5;
        Speed1Item.IsChecked = _controller.SpeedRatio == 1.0;
        Speed2Item.IsChecked = _controller.SpeedRatio == 2.0;
        Speed4Item.IsChecked = _controller.SpeedRatio == 4.0;
        Speed8Item.IsChecked = _controller.SpeedRatio == 8.0;
        UpdateMacMenu();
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
        UpdateMacMenu();
    }

    private void ApplyTexts()
    {
        var loc = Loc.Instance;
        Title = AppVersionHelper.FormatWindowTitle(loc["AppTitle"], typeof(MainWindow).Assembly);
        SetIcon(SidebarButton, Icons.Videocam, loc["SidebarToolTip"]);
        SetIcon(VideoAdjustButton, Icons.Tune, loc["VideoAdjust"]);
        _videoAdjust.ApplyTexts(loc["VideoAdjust"], loc["BrightnessLabel"], loc["ContrastLabel"], loc["SmoothnessLabel"], loc["Reset"], loc.CurrentLanguageCode);
        SetIcon(MoreButton, Icons.MoreVert, loc["MoreMenu"]);
        GridIcon.Text = Icons.GridView;
        GridExpandIcon.Text = Icons.ExpandMore;
        SetAccessibleName(GridButton, loc["GridLabel"]);
        GridHeader.Header = loc["GridLabel"];

        SourceIcon.Text = _source?.Kind == ArchiveSourceKind.RemoteViewLogServer ? Icons.Dns : Icons.FolderOpen;
        SourceExpandIcon.Text = Icons.ExpandMore;
        UpdateSourceStatus();
        OpenFolderItem.Header = loc["OpenFolderMenu"];
        OpenFolderItem.Icon = MenuIcon(Icons.FolderOpen);
        OpenServerItem.Header = loc["OpenServerMenu"];
        OpenServerItem.Icon = MenuIcon(Icons.Dns);
        SaveClipItem.Header = loc["SaveClip"];
        SaveClipItem.InputGesture = new KeyGesture(Key.S, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
        SaveClipItem.Icon = MenuIcon(Icons.Save);

        ThemeMenu.Header = loc["ThemeLabel"];
        ThemeMenu.Icon = MenuIcon(Icons.Contrast);
        ThemeSystemItem.Header = loc["ThemeSystem"];
        ThemeDayItem.Header = loc["MenuThemeDay"];
        ThemeNightItem.Header = loc["MenuThemeNight"];
        LanguageMenu.Header = loc["MenuLanguage"];
        LanguageMenu.Icon = MenuIcon(Icons.Language);
        CheckUpdatesItem.Header = UpdateTexts.CheckMenu(Loc.Instance.CurrentLanguageCode);
        HelpItem.Header = loc["HelpMenu"];
        HelpItem.Icon = MenuIcon(Icons.Help);
        UpdateMotionControls();

        CamerasLabel.Text = loc["CamerasHeader"];
        RecordingsLabel.Text = loc["RecordingsHeader"];
        NoRecordingsText.Text = loc["NoRecordingsForCamera"];
        TimelineResetZoomButton.Content = loc["TimelineResetZoom"];
        SetAccessibleName(TimelineResetZoomButton, loc["TimelineResetZoomToolTip"]);
        if (CameraListBox.ItemsSource is not null)
        {
            RefreshCameraList();
        }

        UpdateSelectionStyles();
        UpdateTransport();
        foreach (var tile in _tiles)
        {
            tile.ApplyTexts();
        }
    }

    private void UpdateSourceStatus()
    {
        SourceStatusText.Text = SourceStatus(out var details);
        SourceStatusText.Classes.Set("error", _indexError is not null);
        SetAccessibleName(SourceButton, $"{Loc.Instance["OpenSourceToolTip"]}: {details}");
    }

    /// <summary>
    /// The tile whose recording "Save..." writes: the main camera's tile, else the first visible tile with a recording,
    /// as in the Windows application. A recording that failed to open can be saved too.
    /// </summary>
    private ArchiveTile? ClipTile()
    {
        var visible = _tiles.Take((int)_controller.LayoutMode).ToList();
        return visible.FirstOrDefault(t => t.Segment is not null && t.CameraId == _controller.PrimaryCameraId)
               ?? visible.FirstOrDefault(t => t.Segment is not null);
    }

    private bool _savingFrame;

    private bool CanSaveClip => !_savingClip && ClipTile() is not null;

    private void OnSourceMenuOpening(object? sender, EventArgs e)
    {
        SaveClipItem.IsEnabled = CanSaveClip;
        // The source is not replaced while its recording is being saved.
        OpenFolderItem.IsEnabled = !_savingClip;
        OpenServerItem.IsEnabled = !_savingClip;
    }

    private void OnSaveClipClick(object? sender, RoutedEventArgs e) => SaveClip();

    /// <summary>
    /// Saves the recording shown in the main tile as .avi, as "Save..." in the Windows application: a server recording
    /// is downloaded (or taken from the cache), a damaged local file is repaired first
    /// (<see cref="IArchiveSource.MaterializeSegmentAsync"/>), then the file is copied where the user chose.
    /// </summary>
    private async void SaveClip()
    {
        var loc = Loc.Instance;
        var segment = ClipTile()?.Segment;
        var source = _source;
        if (_savingClip)
        {
            return;
        }

        if (segment is null || source is null)
        {
            await MessageDialog.ShowAsync(this, loc["SaveClip"], loc["SaveClipNoActive"], loc["HelpClose"]);
            return;
        }

        // Set before the dialog: a second Ctrl+S while it is open does nothing.
        _savingClip = true;
        UpdateMacMenu();
        UpdateTransport();

        var name = ArchiveLayout.ClipFileName(segment.CameraId, segment.StartTime);
        IStorageFile? file;
        try
        {
            file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = loc["SaveClipTitle"],
                SuggestedFileName = name,
                DefaultExtension = "avi",
                ShowOverwritePrompt = true,
                FileTypeChoices =
                [
                    new FilePickerFileType("AVI") { Patterns = ["*.avi"], MimeTypes = ["video/x-msvideo"] },
                    FilePickerFileTypes.All
                ]
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("save", "Save dialog failed", ex);
            file = null;
        }

        if (file is null)
        {
            _savingClip = false;
            UpdateMacMenu();
            UpdateTransport();
            return;
        }

        var targetOpened = false;
        ShowSaveNotice(loc.Format("SaveClipSavingFormat", file.Name), clearAfter: null);
        try
        {
            var path = await source.MaterializeSegmentAsync(segment);
            if (file.TryGetLocalPath() is { } target &&
                string.Equals(Path.GetFullPath(target), Path.GetFullPath(path), StringComparison.Ordinal))
            {
                // The archive file itself was chosen: it already holds the recording, and opening it for writing would empty it.
                ShowSaveNotice(loc.Format("SaveClipSavedFormat", file.Name), clearAfter: TimeSpan.FromSeconds(8));
                return;
            }

            await using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = await file.OpenWriteAsync())
            {
                targetOpened = true;
                output.SetLength(0);
                await input.CopyToAsync(output);
            }

            ShowSaveNotice(loc.Format("SaveClipSavedFormat", file.Name), clearAfter: TimeSpan.FromSeconds(8));
        }
        catch (Exception ex)
        {
            AppLog.Warn("save", $"Saving {name} failed", ex);
            ShowSaveNotice(null, clearAfter: null);
            if (targetOpened)
            {
                try
                {
                    await file.DeleteAsync(); // no half-written file is left behind
                }
                catch (Exception)
                {
                    // The error below is what matters.
                }
            }

            await MessageDialog.ShowAsync(this, loc["SaveClip"], loc.Format("SaveClipErrorFormat", ex.Message), loc["HelpClose"]);
        }
        finally
        {
            _savingClip = false;
            file.Dispose();
            UpdateMacMenu();
            UpdateTransport();
        }
    }

    private void OnSaveFrameClick(object? sender, RoutedEventArgs e) => SaveFrame();

    /// <summary>
    /// Saves the frame shown in the main tile as PNG, as it is on screen (picture filter and boxes of moving objects).
    /// The picture is taken when the command is given, before the dialog, so playback does not change it.
    /// </summary>
    private async void SaveFrame()
    {
        var loc = Loc.Instance;
        if (_savingFrame)
        {
            return;
        }

        var tile = ClipTile();
        byte[]? png = null;
        try
        {
            png = tile?.EncodeShownFrame();
        }
        catch (Exception ex)
        {
            AppLog.Warn("save", "Taking the shown frame failed", ex);
        }

        if (tile?.Segment is not { } segment || png is null)
        {
            await MessageDialog.ShowAsync(this, loc["SaveFrame"], loc["SaveFrameNoActive"], loc["HelpClose"]);
            return;
        }

        _savingFrame = true;
        UpdateMacMenu();
        UpdateTransport();
        var name = ArchiveLayout.FrameFileName(segment.CameraId, tile.PictureTime ?? segment.StartTime);
        IStorageFile? file = null;
        var targetOpened = false;
        try
        {
            file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = loc["SaveFrameTitle"],
                SuggestedFileName = name,
                DefaultExtension = "png",
                ShowOverwritePrompt = true,
                FileTypeChoices = [FilePickerFileTypes.ImagePng, FilePickerFileTypes.All]
            });
            if (file is null)
            {
                return;
            }

            await using (var output = await file.OpenWriteAsync())
            {
                targetOpened = true;
                output.SetLength(0);
                await output.WriteAsync(png);
            }

            if (!_savingClip)
            {
                // A recording still being saved keeps its state next to the archive name.
                ShowSaveNotice(loc.Format("SaveClipSavedFormat", file.Name), clearAfter: TimeSpan.FromSeconds(8));
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("save", $"Saving {name} failed", ex);
            if (targetOpened && file is not null)
            {
                try
                {
                    await file.DeleteAsync(); // no half-written file is left behind
                }
                catch (Exception)
                {
                    // The error below is what matters.
                }
            }

            await MessageDialog.ShowAsync(this, loc["SaveFrame"], loc.Format("SaveFrameErrorFormat", ex.Message), loc["HelpClose"]);
        }
        finally
        {
            _savingFrame = false;
            file?.Dispose();
            UpdateMacMenu();
            UpdateTransport();
        }
    }

    /// <summary>Shows the saving state after the archive summary in the source button; null hides it.</summary>
    private void ShowSaveNotice(string? notice, TimeSpan? clearAfter)
    {
        _saveNotice = notice;
        _saveNoticeTimer?.Stop();
        if (clearAfter is { } delay)
        {
            _saveNoticeTimer ??= new DispatcherTimer();
            _saveNoticeTimer.Interval = delay;
            _saveNoticeTimer.Tick -= OnSaveNoticeTimer;
            _saveNoticeTimer.Tick += OnSaveNoticeTimer;
            _saveNoticeTimer.Start();
        }

        UpdateSourceStatus();
    }

    private void OnSaveNoticeTimer(object? sender, EventArgs e) => ShowSaveNotice(null, clearAfter: null);

    /// <summary>Toolbar text: what is open and its size; <paramref name="details"/> is the full line for the tooltip.</summary>
    private string SourceStatus(out string details)
    {
        var summary = BaseSourceStatus(out details);
        if (_saveNotice is null)
        {
            return summary;
        }

        details = $"{details} · {_saveNotice}";
        return $"{summary} · {_saveNotice}";
    }

    private string BaseSourceStatus(out string details)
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
        ApplyThemeAndSave(mode);
    }

    private void ApplyThemeAndSave(AppThemeMode mode)
    {
        App.ApplyTheme(mode);
        App.SaveSettings(App.CurrentSettings with { ThemeMode = mode, IsDarkTheme = mode == AppThemeMode.Dark });
        UpdateSelectionStyles();
    }

    private void OnLanguageItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string code })
        {
            SetLanguageAndSave(code);
        }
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
        _videoAdjust.SetValues(initial);
        ApplyVideoAdjust(initial);

        VideoAdjustButton.Flyout = _videoAdjust.Flyout;
        _videoAdjust.Adjusted += (_, options) => ApplyVideoAdjust(options);
        _videoAdjust.Committed += (_, options) => App.SaveSettings(App.CurrentSettings with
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
        });
    }

    private void ApplyVideoAdjust(VideoAdjustOptions options)
    {
        if ((!options.IsIdentity || options.MotionObjects) && this.TryFindResource("AccentBrush", ActualThemeVariant, out var accent) && accent is global::Avalonia.Media.IBrush brush)
        {
            VideoAdjustButton.Foreground = brush;
        }
        else
        {
            VideoAdjustButton.ClearValue(ForegroundProperty);
        }

        foreach (var tile in _tiles)
        {
            tile.SetVideoAdjustments(options);
        }
    }

    private void SetLanguageAndSave(string code)
    {
        Loc.Instance.SetLanguage(code);
        App.SaveSettings(App.CurrentSettings with { Language = code });
        UpdateSelectionStyles();
    }
}
