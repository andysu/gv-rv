using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using GvRv.Core.Models;
using GvRv.Core.Services;
using GvRv.Localization;
using Microsoft.Win32;

namespace GvRv.Views;

/// <summary>
/// Main application window: archive indexing, 1/4/8 camera grid, daily timeline, and seamless playback.
/// </summary>
public partial class MainWindow : Window
{
    private readonly ArchiveIndexer _indexer = new();
    private readonly ArchiveSessionController _controller = new();
    private readonly List<CameraTileControl> _tiles = new(8);
    private readonly DispatcherTimer _playbackTimer;

    private CancellationTokenSource? _indexCts;
    private ArchiveIndexResult? _lastIndexResult;
    private string _archiveStatusKey = "ArchiveNotSelected";
    private bool _isPlaying = true;
    private bool _isUpdatingSlider;
    private bool _isRefreshingCameras;
    private bool _isInitializingLanguage;

    public MainWindow()
    {
        InitializeComponent();

        _isInitializingLanguage = true;
        LanguageComboBox.SelectedIndex = Loc.Instance.CurrentLanguageCode == "uk" ? 1 : 0;
        _isInitializingLanguage = false;
        Loc.Instance.LanguageChanged += (_, _) => RefreshLocalizedUi();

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

            PopulateFilters();
            SeekToDayStart();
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

    private void PopulateFilters()
    {
        DatesListBox.ItemsSource = _controller.AvailableDates
            .Select(static d => d.ToString("yyyy-MM-dd"))
            .ToList();

        if (_controller.SelectedDate.HasValue && DatesListBox.Items.Count > 0)
        {
            DatesListBox.SelectedIndex = DatesListBox.Items.Count - 1;
        }

        RefreshCameraList(selectFirst: true);
        RedrawDailyTimeline();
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

    private void SeekToDayStart()
    {
        if (_controller.SelectedDate is null)
        {
            return;
        }

        var daySegments = _controller.GetPrimaryDaySegments();
        var targetTime = daySegments.Count > 0
            ? daySegments[0].StartTime
            : _controller.SelectedDate.Value.ToDateTime(TimeOnly.MinValue);

        SeekToTime(targetTime);
    }

    private void SeekToTime(DateTime targetTime)
    {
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
                _tiles[i].PreloadNext(pos?.Segment is not null ? _controller.GetNextSegment(pos.Segment) : null);
            }
            else
            {
                _tiles[i].Clear(i + 1);
                _tiles[i].Visibility = Visibility.Collapsed;
            }
        }

        UpdateTimelineSlider(targetTime.TimeOfDay);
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
        if (_controller.SelectedDate is null || TimelineSegmentsCanvas.ActualWidth <= 0)
        {
            return;
        }

        var dayStart = _controller.SelectedDate.Value.ToDateTime(TimeOnly.MinValue);
        var totalSeconds = 86400.0;
        var width = TimelineSegmentsCanvas.ActualWidth;
        var height = TimelineSegmentsCanvas.ActualHeight;
        var brush = new SolidColorBrush(Color.FromRgb(46, 160, 67));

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
                Height = height,
                Fill = brush
            };
            Canvas.SetLeft(rect, x);
            TimelineSegmentsCanvas.Children.Add(rect);
        }
    }

    private void UpdateTimelineSlider(TimeSpan timeOfDay)
    {
        _isUpdatingSlider = true;
        TimelineSlider.Value = Math.Clamp(timeOfDay.TotalSeconds, 0, 86399);
        CurrentTimeText.Text = timeOfDay.ToString(@"hh\:mm\:ss");
        _isUpdatingSlider = false;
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

        const int maxConsecutiveSkips = 20;
        var candidate = _controller.GetNextSegment(currentSegment);
        var skipped = 0;

        while (candidate is not null && !AviHeaderValidator.IsValidAviFile(candidate.FilePath) && skipped < maxConsecutiveSkips)
        {
            candidate = _controller.GetNextSegment(candidate);
            skipped++;
        }

        if (candidate is not null && AviHeaderValidator.IsValidAviFile(candidate.FilePath))
        {
            tile.LoadSegment(tile.CameraId, candidate, TimeSpan.Zero, _controller.SpeedRatio, _isPlaying);
            tile.PreloadNext(_controller.GetNextSegment(candidate));
        }
        else
        {
            tile.Clear(tile.CameraId, endMessageKey);
        }
    }

    private void PlaybackTimer_Tick(object? sender, EventArgs e)
    {
        var primaryTile = _tiles.FirstOrDefault(t => t.Visibility == Visibility.Visible && t.CurrentSegment is not null);
        if (primaryTile?.CurrentSegment is null)
        {
            return;
        }

        var currentTime = primaryTile.CurrentSegment.StartTime + primaryTile.CurrentMediaPosition;
        UpdateTimelineSlider(currentTime.TimeOfDay);
    }

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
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

    private void Layout1_Click(object sender, RoutedEventArgs e) => SwitchLayout(GridLayoutMode.Single);
    private void Layout4_Click(object sender, RoutedEventArgs e) => SwitchLayout(GridLayoutMode.Quad);
    private void Layout8_Click(object sender, RoutedEventArgs e) => SwitchLayout(GridLayoutMode.Octa);

    private void SwitchLayout(GridLayoutMode mode)
    {
        _controller.SetLayoutMode(mode);
        ApplyLayoutGrid();

        if (_controller.SelectedDate.HasValue)
        {
            var targetTime = _controller.SelectedDate.Value.ToDateTime(TimeOnly.MinValue)
                .AddSeconds(TimelineSlider.Value);
            SeekToTime(targetTime);
        }
    }

    private void SpeedComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SpeedComboBox.SelectedItem is ComboBoxItem item &&
            double.TryParse(item.Tag?.ToString(), out var speed))
        {
            _controller.SetSpeedRatio(speed);
            foreach (var tile in _tiles)
            {
                tile.SetSpeedRatio(speed);
            }
        }
    }

    private void DatesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DatesListBox.SelectedItem is string dateText && DateOnly.TryParse(dateText, out var date))
        {
            _controller.SelectDate(date);
            RedrawDailyTimeline();
            SeekToDayStart();
        }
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
            RedrawDailyTimeline();
            SeekToDayStart();
        }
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

    private void RefreshLocalizedUi()
    {
        UpdateArchiveStatusText();
        UpdatePlayPauseButtonText();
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

    private void TimelineSegmentsCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawDailyTimeline();

    private void TimelineSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isUpdatingSlider)
        {
            CurrentTimeText.Text = TimeSpan.FromSeconds(e.NewValue).ToString(@"hh\:mm\:ss");
        }
    }

    private void TimelineSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_controller.SelectedDate is null)
        {
            return;
        }

        var target = _controller.SelectedDate.Value.ToDateTime(TimeOnly.MinValue)
            .AddSeconds(TimelineSlider.Value);
        SeekToTime(target);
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
                if (_controller.SelectedDate.HasValue)
                {
                    var stepSeconds = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 60 : 10;
                    var delta = e.Key == Key.Left ? -stepSeconds : stepSeconds;
                    var newSeconds = Math.Clamp(TimelineSlider.Value + delta, 0, 86399);
                    var target = _controller.SelectedDate.Value.ToDateTime(TimeOnly.MinValue).AddSeconds(newSeconds);
                    SeekToTime(target);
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
                if (SpeedComboBox.SelectedIndex < SpeedComboBox.Items.Count - 1)
                {
                    SpeedComboBox.SelectedIndex++;
                }
                e.Handled = true;
                break;

            case Key.Down:
                if (SpeedComboBox.SelectedIndex > 0)
                {
                    SpeedComboBox.SelectedIndex--;
                }
                e.Handled = true;
                break;
        }
    }
}
