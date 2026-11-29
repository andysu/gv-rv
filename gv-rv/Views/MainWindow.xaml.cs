using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using GvRv.Core.Models;
using GvRv.Core.Services;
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
    private readonly ArchiveSessionController _controller = new();
    private readonly List<CameraTileControl> _tiles = new(8);
    private readonly ObservableCollection<DateTreeNode> _treeNodes = new();
    private readonly DispatcherTimer _playbackTimer;

    private CancellationTokenSource? _indexCts;
    private ArchiveIndexResult? _lastIndexResult;
    private Rectangle? _dayPlayheadRect;
    private string _archiveStatusKey = "ArchiveNotSelected";
    private DateTime? _lastObservedTimeOfDay;
    private bool _isPlaying;
    private bool _isUpdatingSlider;
    private bool _isDraggingSlider;
    private bool _isRefreshingCameras;
    private bool _isInitializingLanguage;

    public MainWindow()
    {
        InitializeComponent();
        RecordingsTreeView.ItemsSource = _treeNodes;

        _controller.SetLayoutMode(GridLayoutMode.Single);

        _isInitializingLanguage = true;
        LanguageComboBox.SelectedIndex = Loc.Instance.CurrentLanguageCode == "uk" ? 1 : 0;
        _isInitializingLanguage = false;

        Loc.Instance.LanguageChanged += (_, _) => RefreshLocalizedUi();
        ThemeManager.Instance.PropertyChanged += (_, _) => UpdateThemeButtonText();

        for (var i = 0; i < 8; i++)
        {
            var tile = new CameraTileControl();
            tile.SegmentEnded += Tile_SegmentEnded;
            tile.SegmentFailed += Tile_SegmentFailed;
            _tiles.Add(tile);
            VideoGrid.Children.Add(tile);
        }

        _playbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _playbackTimer.Tick += PlaybackTimer_Tick;

        ApplyLayoutGrid();
        UpdateSpeedButtons();
        RefreshLocalizedUi();
    }

    private async void OpenArchiveButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Loc.Instance["SelectArchiveFolderTitle"]
        };

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        _indexCts?.Cancel();
        _indexCts = new CancellationTokenSource();

        OpenArchiveButton.IsEnabled = false;
        _lastIndexResult = null;
        _archiveStatusKey = "IndexingArchive";
        UpdateArchiveStatusText();

        try
        {
            var result = await _indexer.IndexAsync(dialog.FolderName, _indexCts.Token);
            _controller.LoadIndex(result);
            _lastIndexResult = result;
            _archiveStatusKey = "ArchiveStatsFormat";
            UpdateArchiveStatusText();

            ClearAllTiles();
            RefreshCameraList(selectFirst: true);
            PopulateRecordingsTreeForPrimaryCamera();
        }
        catch (OperationCanceledException)
        {
            _lastIndexResult = null;
            _archiveStatusKey = "IndexingCancelled";
            UpdateArchiveStatusText();
        }
        catch (Exception ex)
        {
            _lastIndexResult = null;
            _archiveStatusKey = "IndexingError";
            UpdateArchiveStatusText();
            MessageBox.Show(this, ex.Message, "gv-rv", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            OpenArchiveButton.IsEnabled = true;
        }
    }

    private void RefreshCameraList(bool selectFirst)
    {
        var previousIndex = CamerasListBox.SelectedIndex;
        _isRefreshingCameras = true;
        CamerasListBox.ItemsSource = _controller.AvailableCameras
            .Select(static c => Loc.Instance.Format("CameraItemFormat", c))
            .ToList();

        if (CamerasListBox.Items.Count > 0)
        {
            CamerasListBox.SelectedIndex = selectFirst || previousIndex < 0 || previousIndex >= CamerasListBox.Items.Count
                ? 0
                : previousIndex;
        }
        _isRefreshingCameras = false;
    }

    private void PopulateRecordingsTreeForPrimaryCamera()
    {
        _treeNodes.Clear();

        var dates = _controller.GetAvailableDatesForPrimaryCamera();
        if (dates.Count == 0)
        {
            RedrawDailyTimeline();
            return;
        }

        // Show newest date first and expand it immediately so recordings are one double-click away.
        var orderedDates = dates.OrderByDescending(static d => d).ToList();
        _controller.SelectDate(orderedDates[0]);

        for (var i = 0; i < orderedDates.Count; i++)
        {
            var date = orderedDates[i];
            var segments = _controller.GetSegmentsForPrimaryCameraOnDate(date);
            _treeNodes.Add(new DateTreeNode(date, segments, expandInitially: i == 0));
        }

        RedrawDailyTimeline();
    }

    private void ClearAllTiles()
    {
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
    }

    private void ResetPlaybackIndicators()
    {
        _isUpdatingSlider = true;
        PlaybackSlider.Minimum = 0;
        PlaybackSlider.Maximum = 180;
        PlaybackSlider.Value = 0;
        _isUpdatingSlider = false;

        CurrentTimeText.Text = "00:00:00";
        ClipProgressText.Text = "00:00 / 00:00";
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
                    _tiles[i].LoadSegment(camId, segment, TimeSpan.Zero, _controller.SpeedRatio, autoPlay: true);
                    _tiles[i].PreloadNext(_controller.GetNextSegmentInDay(segment, date));
                }
                else
                {
                    var pos = positions.GetValueOrDefault(camId);
                    _tiles[i].LoadSegment(
                        camId,
                        pos?.Segment,
                        pos?.Offset ?? TimeSpan.Zero,
                        _controller.SpeedRatio,
                        autoPlay: true);
                    _tiles[i].PreloadNext(
                        pos?.Segment is not null ? _controller.GetNextSegmentInDay(pos.Segment, date) : null);
                }
            }
            else
            {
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
                _tiles[i].LoadSegment(
                    camId,
                    pos?.Segment,
                    pos?.Offset ?? TimeSpan.Zero,
                    _controller.SpeedRatio,
                    _isPlaying);
                _tiles[i].PreloadNext(
                    pos?.Segment is not null ? _controller.GetNextSegmentInDay(pos.Segment, activeDate) : null);
            }
            else
            {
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

    private void ApplyLayoutGrid()
    {
        switch (_controller.LayoutMode)
        {
            case GridLayoutMode.Single:
                VideoGrid.Rows = 1;
                VideoGrid.Columns = 1;
                break;
            case GridLayoutMode.Quad:
                VideoGrid.Rows = 2;
                VideoGrid.Columns = 2;
                break;
            case GridLayoutMode.Octa:
                VideoGrid.Rows = 2;
                VideoGrid.Columns = 4;
                break;
        }

        Layout1Button.Tag = _controller.LayoutMode == GridLayoutMode.Single ? "Active" : null;
        Layout4Button.Tag = _controller.LayoutMode == GridLayoutMode.Quad ? "Active" : null;
        Layout8Button.Tag = _controller.LayoutMode == GridLayoutMode.Octa ? "Active" : null;

        var visible = _controller.GetVisibleCameraIds();
        for (var i = 0; i < _tiles.Count; i++)
        {
            if (i < visible.Count)
            {
                _tiles[i].Visibility = Visibility.Visible;
            }
            else
            {
                _tiles[i].Clear(i + 1);
                _tiles[i].Visibility = Visibility.Collapsed;
            }
        }
    }

    private void RedrawDailyTimeline()
    {
        TimelineSegmentsCanvas.Children.Clear();
        _dayPlayheadRect = null;

        if (_controller.SelectedDate is null || TimelineSegmentsCanvas.ActualWidth <= 0)
        {
            return;
        }

        var dayStart = _controller.SelectedDate.Value.ToDateTime(TimeOnly.MinValue);
        const double totalSeconds = 86400.0;
        var width = TimelineSegmentsCanvas.ActualWidth;
        var height = TimelineSegmentsCanvas.ActualHeight;

        foreach (var seg in _controller.GetPrimaryDaySegments())
        {
            var startSec = Math.Max(0, (seg.StartTime - dayStart).TotalSeconds);
            var endSec = Math.Min(totalSeconds, (seg.EndTime - dayStart).TotalSeconds);
            if (endSec <= startSec)
            {
                continue;
            }

            var x = (startSec / totalSeconds) * width;
            var w = Math.Max(1.0, ((endSec - startSec) / totalSeconds) * width);

            var rect = new Rectangle
            {
                Width = w,
                Height = height
            };
            rect.SetResourceReference(Shape.FillProperty, "TimelineSegmentBrush");
            Canvas.SetLeft(rect, x);
            TimelineSegmentsCanvas.Children.Add(rect);
        }

        _dayPlayheadRect = new Rectangle
        {
            Width = 2,
            Height = height,
            Visibility = Visibility.Collapsed
        };
        _dayPlayheadRect.SetResourceReference(Shape.FillProperty, "AccentBrush");
        TimelineSegmentsCanvas.Children.Add(_dayPlayheadRect);

        if (_lastObservedTimeOfDay.HasValue)
        {
            UpdateDayPlayhead(_lastObservedTimeOfDay.Value.TimeOfDay);
        }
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
        _isUpdatingSlider = false;

        CurrentTimeText.Text = wallClockTime.TimeOfDay.ToString(@"hh\:mm\:ss");
        ClipProgressText.Text = $"{FormatClipSpan(clipPos)} / {FormatClipSpan(clipDuration)}";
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

        var ratio = Math.Clamp(timeOfDay.Value.TotalSeconds / 86400.0, 0.0, 1.0);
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
        AdvanceTileToNext(sender as CameraTileControl, endedSegment, "EndOfArchive");
    }

    private void Tile_SegmentFailed(object? sender, ArchiveSegment failedSegment)
    {
        AdvanceTileToNext(sender as CameraTileControl, failedSegment, "CorruptedNoNext");
    }

    private void AdvanceTileToNext(CameraTileControl? tile, ArchiveSegment currentSegment, string endMessageKey)
    {
        if (tile is null)
        {
            return;
        }

        var activeDate = _controller.SelectedDate ?? DateOnly.FromDateTime(currentSegment.StartTime);
        const int maxConsecutiveSkips = 20;
        var candidate = _controller.GetNextSegmentInDay(currentSegment, activeDate);
        var skipped = 0;

        while (candidate is not null && !AviHeaderValidator.IsValidAviFile(candidate.FilePath) && skipped < maxConsecutiveSkips)
        {
            candidate = _controller.GetNextSegmentInDay(candidate, activeDate);
            skipped++;
        }

        if (candidate is not null && AviHeaderValidator.IsValidAviFile(candidate.FilePath))
        {
            tile.LoadSegment(tile.CameraId, candidate, TimeSpan.Zero, _controller.SpeedRatio, _isPlaying);
            tile.PreloadNext(_controller.GetNextSegmentInDay(candidate, activeDate));

            if (tile.CameraId == _controller.PrimaryCameraId)
            {
                HighlightSegmentInTree(candidate);
                UpdatePlaybackIndicators(candidate.StartTime, TimeSpan.Zero, candidate.Duration);
            }
        }
        else
        {
            tile.Clear(tile.CameraId, endMessageKey);
            if (tile.CameraId == _controller.PrimaryCameraId)
            {
                _isPlaying = false;
                _playbackTimer.Stop();
                UpdatePlayPauseButtonText();
            }
        }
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
    }

    private void SpeedButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn &&
            double.TryParse(btn.Content?.ToString()?.TrimEnd('x'), out var speed))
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
        Speed1Button.Tag = Math.Abs(_controller.SpeedRatio - 1.0) < 0.01 ? "Active" : null;
        Speed2Button.Tag = Math.Abs(_controller.SpeedRatio - 2.0) < 0.01 ? "Active" : null;
        Speed4Button.Tag = Math.Abs(_controller.SpeedRatio - 4.0) < 0.01 ? "Active" : null;
        Speed8Button.Tag = Math.Abs(_controller.SpeedRatio - 8.0) < 0.01 ? "Active" : null;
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
        if (e.NewValue is DateTreeNode dateNode)
        {
            _controller.SelectDate(dateNode.Date);
            RedrawDailyTimeline();
        }
        else if (e.NewValue is SegmentTreeNode segNode && !segNode.IsPlaceholder)
        {
            _controller.SelectDate(segNode.Date);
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
        if (item?.DataContext is SegmentTreeNode segNode && !segNode.IsPlaceholder)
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
        }
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        ThemeManager.Instance.ToggleTheme();
    }

    private void RefreshLocalizedUi()
    {
        UpdateArchiveStatusText();
        UpdatePlayPauseButtonText();
        UpdateThemeButtonText();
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
    }

    private void UpdateThemeButtonText()
    {
        ThemeToggleButton.Content = Loc.Instance[ThemeManager.Instance.IsDark ? "ThemeNight" : "ThemeDay"];
    }

    private void TimelineSegmentsCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawDailyTimeline();

    private void TimelineSegmentsCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_controller.SelectedDate is null || TimelineSegmentsCanvas.ActualWidth <= 0)
        {
            return;
        }

        var clickX = Math.Clamp(e.GetPosition(TimelineSegmentsCanvas).X, 0, TimelineSegmentsCanvas.ActualWidth);
        var seconds = (clickX / TimelineSegmentsCanvas.ActualWidth) * 86399.0;
        var target = _controller.SelectedDate.Value.ToDateTime(TimeOnly.MinValue).AddSeconds(seconds);
        SeekToTime(target);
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

        var pos = TimeSpan.FromSeconds(PlaybackSlider.Value);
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
                if (_controller.SelectedDate.HasValue && _lastObservedTimeOfDay.HasValue)
                {
                    var stepSeconds = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 60 : 10;
                    var delta = e.Key == Key.Left ? -stepSeconds : stepSeconds;
                    var dayStart = _controller.SelectedDate.Value.ToDateTime(TimeOnly.MinValue);
                    var currentSec = (_lastObservedTimeOfDay.Value - dayStart).TotalSeconds;
                    var newSec = Math.Clamp(currentSec + delta, 0, 86399);
                    SeekToTime(dayStart.AddSeconds(newSec));
                }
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
}
