using System.Collections.ObjectModel;
using System.Diagnostics;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Avero.Models;
using Avero.Services;
using Microsoft.Win32;
using System.IO;

namespace Avero;

public partial class MainWindow : Window
{
    private const int PageSize = 200;
    private readonly ObservableCollection<TrackItem> _tracks = [];
    private readonly LibraryScanner _scanner = new();
    private readonly LibraryRepository _repository = new();
    private readonly PlaybackService _playback = new();
    private readonly PlaybackSessionHistory _playbackHistory = new();
    private readonly DispatcherTimer _searchTimer;
    private readonly DispatcherTimer _playbackTimer;
    private readonly List<TrackItem> _playQueue = [];
    private CancellationTokenSource? _scanCancellation;
    private CancellationTokenSource? _pageCancellation;
    private string _sortColumn = "Title";
    private bool _sortDescending;
    private int _page;
    private int _totalTracks;
    private int _queueIndex = -1;
    private bool _closing;
    private int _trackRequestVersion;
    private CancellationTokenSource? _trackTransitionCancellation;
    private TimeSpan _lastObservedPlaybackPosition;
    private DateTime _lastPlaybackProgressUtc = DateTime.UtcNow;
    private bool _playbackStallWarningLogged;
    private bool _seekCommitPending;
    private PerformanceDiagnostics Diagnostics => Application.Current.Properties["PerformanceDiagnostics"] as PerformanceDiagnostics
        ?? throw new InvalidOperationException("Performance diagnostics were not initialized during application startup.");
    private DiagnosticsPreferences _diagnosticsPreferences = new();

    public MainWindow()
    {
        InitializeComponent();
        RefreshDiagnosticCodeLookup();
        RefreshPlaybackHistory();
        SongsList.ItemsSource = _tracks;
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchTimer.Tick += async (_, _) =>
        {
            _searchTimer.Stop();
            _page = 0;
            await LoadPageAsync();
        };
        _playbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _playbackTimer.Tick += (_, _) => UpdatePlaybackProgress();
        _playback.MediaEnded += Playback_MediaEnded;
        _playback.PlaybackFailed += Playback_PlaybackFailed;
        Loaded += MainWindow_Loaded;
        Activated += (_, _) => Diagnostics.SetForeground(true);
        Deactivated += (_, _) => Diagnostics.SetForeground(false);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var loadClock = Stopwatch.StartNew();
        AppDiagnostics.LogEvent("AVO-9014", "Main window load started.");
        _diagnosticsPreferences = DiagnosticsPreferences.Load();
        StartLoggingOnStartupCheckBox.IsChecked = _diagnosticsPreferences.StartLoggingOnStartup;
        LogLocationText.Text = $"Log folder: {AppDiagnostics.LogDirectoryPath}";
        RefreshDiagnosticsControls();
        AddFolderButton.IsEnabled = false;
        ScanStatusText.Text = "Loading library…";
        try
        {
            await _repository.InitializeAsync();
            AppDiagnostics.LogEvent("AVO-9015", "Library database initialization completed.", $"ElapsedMs={loadClock.Elapsed.TotalMilliseconds:F0}");
            await LoadPageAsync();
            var folders = await _repository.LoadFolderPathsAsync();
            LibraryPathText.Text = folders.Count == 0
                ? "Your library is stored locally on this device."
                : folders.Count == 1 ? folders[0] : $"{folders.Count:N0} music folders indexed";
            ScanStatusText.Text = "Library loaded";
            AppDiagnostics.LogEvent("AVO-9016", "Main window and initial library page are ready.", $"ElapsedMs={loadClock.Elapsed.TotalMilliseconds:F0}; VisibleTracks={_tracks.Count}; TotalTracks={_totalTracks}");
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogException("AVO-9017", "Loading the initial library view", ex);
            ScanStatusText.Text = "Library unavailable";
            MessageBox.Show(this, ex.Message, "Avero library", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            AppDiagnostics.LogEvent("AVO-9018", "Main window load sequence finished.", $"ElapsedMs={loadClock.Elapsed.TotalMilliseconds:F0}");
            AddFolderButton.IsEnabled = true;
            UpdateEmptyState();
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        LibraryPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Visible;
        RefreshDiagnosticsControls();
        RefreshFfmpegStatus();
        RefreshPlaybackHistory();
    }

    private void RefreshFfmpegStatus()
    {
        var path = PlaybackService.DetectedFfmpegPath;
        FfmpegStatusPanel.Visibility = path is null ? Visibility.Collapsed : Visibility.Visible;
        if (path is not null) FfmpegPathText.Text = path;
    }

    private void SongsButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsPage.Visibility = Visibility.Collapsed;
        LibraryPage.Visibility = Visibility.Visible;
    }

    private void StartLoggingOnStartup_Changed(object sender, RoutedEventArgs e)
    {
        if (StartLoggingOnStartupCheckBox is null) return;
        _diagnosticsPreferences.StartLoggingOnStartup = StartLoggingOnStartupCheckBox.IsChecked == true;
        try { _diagnosticsPreferences.Save(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Avero settings", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void StartLoggingButton_Click(object sender, RoutedEventArgs e)
    {
        Diagnostics.Start("manual");
        Diagnostics.LogStorageSnapshot();
        RefreshDiagnosticsControls();
    }

    private void StopLoggingButton_Click(object sender, RoutedEventArgs e)
    {
        Diagnostics.Stop("manual");
        RefreshDiagnosticsControls();
    }

    private void SnapshotButton_Click(object sender, RoutedEventArgs e)
    {
        Diagnostics.Snapshot();
        Diagnostics.LogStorageSnapshot();
        RefreshDiagnosticsControls();
    }

    private void SaveLogsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var directory = AppDiagnostics.LogDirectoryPath;
            if (!Directory.Exists(directory) || !Directory.EnumerateFiles(directory, "*.log").Any())
            {
                MessageBox.Show(this, "There are no log files to export yet.", "Save logs", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var picker = new SaveFileDialog
            {
                Title = "Save Avero diagnostics",
                FileName = $"Avero-logs-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                Filter = "ZIP archive (*.zip)|*.zip"
            };
            if (picker.ShowDialog(this) != true) return;
            if (File.Exists(picker.FileName)) File.Delete(picker.FileName);
            System.IO.Compression.ZipFile.CreateFromDirectory(directory, picker.FileName);
            MessageBox.Show(this, "Logs exported successfully.", "Save logs", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Save logs", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void RefreshPlaybackHistory_Click(object sender, RoutedEventArgs e) => RefreshPlaybackHistory();

    private void RefreshPlaybackHistory()
    {
        if (PlaybackHistoryList is null) return;
        PlaybackHistoryList.ItemsSource = _playbackHistory.LoadRecent();
    }

    private void DiagnosticCodeSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshDiagnosticCodeLookup();
    }

    private void DiagnosticCodeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DiagnosticCodeList.SelectedItem is not DiagnosticCodeInfo selected)
        {
            DiagnosticCodeTitleText.Text = "Select a diagnostic code";
            DiagnosticCodeMetaText.Text = string.Empty;
            DiagnosticCodeDescriptionText.Text = string.Empty;
            DiagnosticCodeGuidanceText.Text = string.Empty;
            return;
        }

        DiagnosticCodeTitleText.Text = selected.Title;
        DiagnosticCodeMetaText.Text = $"{selected.Code}  ·  {selected.Component}  ·  {selected.Severity}";
        DiagnosticCodeDescriptionText.Text = selected.Description;
        DiagnosticCodeGuidanceText.Text = selected.Guidance;
    }

    private void RefreshDiagnosticCodeLookup()
    {
        if (DiagnosticCodeList is null) return;

        var matches = DiagnosticCodeRegistry.Search(DiagnosticCodeSearchBox.Text).ToList();
        DiagnosticCodeList.ItemsSource = matches;
        DiagnosticCodeCountText.Text = $"{matches.Count:N0} matching codes · {DiagnosticCodeRegistry.All.Count:N0} registered";

        if (matches.Count > 0)
            DiagnosticCodeList.SelectedIndex = 0;
        else
        {
            DiagnosticCodeTitleText.Text = "No matching diagnostic codes";
            DiagnosticCodeMetaText.Text = string.Empty;
            DiagnosticCodeDescriptionText.Text = "Try searching by code, component, severity, or a keyword from the error message.";
            DiagnosticCodeGuidanceText.Text = string.Empty;
        }
    }

    private void RefreshDiagnosticsControls()
    {
        if (LoggingStatusText is null) return;
        var running = Diagnostics.IsRunning;
        LoggingStatusText.Text = running ? "Performance logging is active" : "Performance logging is inactive";
        StartLoggingButton.IsEnabled = !running;
        StopLoggingButton.IsEnabled = running;
    }

    private async void AddFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "Choose your music folder", Multiselect = false };
        if (picker.ShowDialog(this) == true)
            await ScanFolderAsync(picker.FolderName);
    }

    private async Task ScanFolderAsync(string folderPath)
    {
        _scanCancellation?.Cancel();
        _scanCancellation?.Dispose();
        _scanCancellation = new CancellationTokenSource();
        var token = _scanCancellation.Token;

        AddFolderButton.IsEnabled = false;
        SearchBox.IsEnabled = false;
        CancelScanButton.Visibility = Visibility.Visible;
        LibraryPathText.Text = folderPath;
        ScanStatusText.Text = "Scanning and reading tags…";

        var progress = new Progress<int>(count =>
        {
            if (!token.IsCancellationRequested && !_closing)
            {
                LibrarySummaryText.Text = $"{count:N0} tracks found";
                if (count % 25 == 0) ScanStatusText.Text = $"Reading metadata… {count:N0}";
            }
        });

        try
        {
            Diagnostics.RecordOperation("library-scan", "start", folderPath);
            var result = await _scanner.ScanAsync(folderPath, progress, token);
            Diagnostics.RecordOperation("library-scan", "complete", $"tracks={result.Tracks.Count} skipped={result.SkippedEntries}");
            token.ThrowIfCancellationRequested();
            await _repository.ReplaceFolderScanAsync(folderPath, result.Tracks, result.SkippedEntries > 0, token);
            token.ThrowIfCancellationRequested();

            _page = 0;
            await LoadPageAsync();
            var folders = await _repository.LoadFolderPathsAsync();
            LibraryPathText.Text = folders.Count == 1 ? folders[0] : $"{folders.Count:N0} music folders indexed";
            ScanStatusText.Text = result.SkippedEntries > 0
                ? $"Scan complete · {result.SkippedEntries:N0} inaccessible entries skipped"
                : "Scan complete";
        }
        catch (OperationCanceledException)
        {
            ScanStatusText.Text = "Scan cancelled · previous library kept";
            await LoadPageAsync();
        }
        catch (Exception ex)
        {
            ScanStatusText.Text = "Scan failed · previous library kept";
            MessageBox.Show(this, ex.Message, "Avero library scan", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            AddFolderButton.IsEnabled = !_closing;
            SearchBox.IsEnabled = !_closing;
            CancelScanButton.Visibility = Visibility.Collapsed;
            UpdateEmptyState();
        }
    }

    private async Task LoadPageAsync()
    {
        if (_closing) return;
        _pageCancellation?.Cancel();
        _pageCancellation?.Dispose();
        _pageCancellation = new CancellationTokenSource();
        var token = _pageCancellation.Token;
        var query = SearchBox.Text.Trim();

        try
        {
            var result = await _repository.LoadTracksPageAsync(query, _sortColumn, _sortDescending, _page, PageSize, token);
            if (token.IsCancellationRequested || _closing) return;
            _totalTracks = result.TotalCount;
            _tracks.Clear();
            foreach (var track in result.Tracks) _tracks.Add(track);

            var pageCount = Math.Max(1, (int)Math.Ceiling(_totalTracks / (double)PageSize));
            if (_page >= pageCount) _page = pageCount - 1;
            LibrarySummaryText.Text = query.Length == 0
                ? $"{_totalTracks:N0} tracks in your library"
                : $"{_totalTracks:N0} matching tracks";
            var first = _totalTracks == 0 ? 0 : _page * PageSize + 1;
            var last = Math.Min((_page + 1) * PageSize, _totalTracks);
            PageInfoText.Text = _totalTracks == 0 ? "0 songs" : $"{first:N0}–{last:N0} of {_totalTracks:N0} songs";
            PreviousPageButton.IsEnabled = _page > 0;
            NextPageButton.IsEnabled = (_page + 1) * PageSize < _totalTracks;
            UpdateEmptyState();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ScanStatusText.Text = "Could not load library";
            MessageBox.Show(this, ex.Message, "Avero library", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_searchTimer is null || _closing) return;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private async void SongsList_HeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader header || header.Role == GridViewColumnHeaderRole.Padding)
            return;
        var column = header.Column?.Header?.ToString() switch
        {
            "TITLE" => "Title",
            "ARTIST" => "Artist",
            "ALBUM" => "Album",
            "FORMAT" => "Format",
            "LENGTH" => "DurationSeconds",
            "SIZE" => "FileSize",
            _ => null
        };
        if (column is null) return;
        if (_sortColumn == column) _sortDescending = !_sortDescending;
        else { _sortColumn = column; _sortDescending = false; }
        _page = 0;
        await LoadPageAsync();
    }

    private async void PreviousPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_page <= 0) return;
        _page--;
        await LoadPageAsync();
    }

    private async void NextPageButton_Click(object sender, RoutedEventArgs e)
    {
        if ((_page + 1) * PageSize >= _totalTracks) return;
        _page++;
        await LoadPageAsync();
    }

    private void CancelScanButton_Click(object sender, RoutedEventArgs e)
    {
        _scanCancellation?.Cancel();
        ScanStatusText.Text = "Cancelling…";
    }

    private void SongsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(SongsList, source) is not ListViewItem item ||
            item.DataContext is not TrackItem selected) return;
        var selectedIndex = _tracks.IndexOf(selected);
        if (selectedIndex < 0) return;

        _playQueue.Clear();
        _playQueue.AddRange(_tracks);
        _queueIndex = selectedIndex;
        PlayQueueItem(_queueIndex);
    }

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_playback.IsOpening) return;
        if (_playback.IsPlaying)
        {
            try { _playback.Pause(); }
            catch (Exception ex)
            {
                HandlePlaybackControlFailure("pause", ex);
                return;
            }
            var pausedTrack = _queueIndex >= 0 && _queueIndex < _playQueue.Count ? _playQueue[_queueIndex] : null;
            if (pausedTrack is not null)
                _playbackHistory.Record("Paused", pausedTrack.FileName, pausedTrack.Format, "Playback paused by user.");
            RefreshPlaybackHistory();
            PlayPauseButton.Content = "▶";
            PlayPauseButton.ToolTip = "Play";
            PlaybackStatusText.Text = "PAUSED";
            return;
        }

        if (_playback.HasMedia)
        {
            try { _playback.Play(); }
            catch (Exception ex)
            {
                HandlePlaybackControlFailure("resume", ex);
                return;
            }
            var resumedTrack = _queueIndex >= 0 && _queueIndex < _playQueue.Count ? _playQueue[_queueIndex] : null;
            if (resumedTrack is not null)
                _playbackHistory.Record("Resumed", resumedTrack.FileName, resumedTrack.Format, "Playback resumed.");
            RefreshPlaybackHistory();
            PlayPauseButton.Content = "Ⅱ";
            PlayPauseButton.ToolTip = "Pause";
            PlaybackStatusText.Text = "PLAYING";
            _playbackTimer.Start();
            return;
        }

        if (_queueIndex >= 0 && _queueIndex < _playQueue.Count)
            PlayQueueItem(_queueIndex);
        else if (_tracks.Count > 0)
        {
            _playQueue.Clear();
            _playQueue.AddRange(_tracks);
            _queueIndex = 0;
            PlayQueueItem(_queueIndex);
        }
    }

    private void HandlePlaybackControlFailure(string operation, Exception exception)
    {
        var incident = AppDiagnostics.LogException("AVP-1002", $"Executing playback {operation} command", exception);
        Playback_PlaybackFailed($"AVP-1002: Playback {operation} failed. Incident: {incident}. {exception.Message}");
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        Interlocked.Increment(ref _trackRequestVersion);
        _trackTransitionCancellation?.Cancel();
        EndPlaybackHistory("Stopped by user");
        _playback.Stop();
        _playbackTimer.Stop();
        PlayPauseButton.Content = "▶";
        PlayPauseButton.ToolTip = "Play";
        PlaybackStatusText.Text = "STOPPED";
        PlaybackProgress.Value = 0;
        ElapsedText.Text = "0:00";
    }

    private void PreviousTrackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_playQueue.Count == 0) return;
        if (_playback.Position.TotalSeconds > 3)
        {
            PlayQueueItem(_queueIndex);
            return;
        }
        _queueIndex = Math.Max(0, _queueIndex - 1);
        PlayQueueItem(_queueIndex);
    }

    private void NextTrackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_playQueue.Count == 0) return;
        _queueIndex = Math.Min(_playQueue.Count - 1, _queueIndex + 1);
        PlayQueueItem(_queueIndex);
    }

    private async void PlayQueueItem(int index)
    {
        if (_closing || index < 0 || index >= _playQueue.Count) return;
        var requestVersion = Interlocked.Increment(ref _trackRequestVersion);
        _trackTransitionCancellation?.Cancel();
        var transitionCancellation = new CancellationTokenSource();
        _trackTransitionCancellation = transitionCancellation;
        var track = _playQueue[index];

        try
        {
            if (!System.IO.File.Exists(track.FilePath))
            {
                PlaybackStatusText.Text = "FILE MISSING";
                NowPlayingTitleText.Text = track.Title;
                NowPlayingArtistText.Text = "File is no longer available";
                AppDiagnostics.LogEvent("AVP-1004", "Selected track no longer exists.",
                    $"File: {track.FileName}; Format: {track.Format}");
                TryNextAvailableTrack(index + 1);
                return;
            }

            if (_playback.IsPlaying)
                await _playback.FadeOutAndStopAsync(TimeSpan.FromMilliseconds(90), transitionCancellation.Token);
            else if (_playback.HasMedia)
                _playback.Stop();

            if (_closing || transitionCancellation.IsCancellationRequested || requestVersion != _trackRequestVersion)
                return;

            EndPlaybackHistory("Track changed");
            _playbackHistory.Begin(track.FileName, track.Format);
            RefreshPlaybackHistory();
            _queueIndex = index;
            NowPlayingTitleText.Text = track.Title;
            NowPlayingArtistText.Text = track.Artist;
            DurationText.Text = track.DurationLabel;
            ElapsedText.Text = "0:00";
            PlaybackProgress.Value = 0;
            PlaybackStatusText.Text = "LOADING";
            PlayPauseButton.Content = "Ⅱ";
            PlayPauseButton.ToolTip = "Pause";

            Diagnostics.RecordOperation("playback-open", "start", $"format={track.Format} file={track.FileName}");
            _lastObservedPlaybackPosition = TimeSpan.Zero;
            _lastPlaybackProgressUtc = DateTime.UtcNow;
            _playbackStallWarningLogged = false;
            _playback.Open(track.FilePath);
            _playback.Volume = VolumeSlider.Value / 100d;
            _playbackTimer.Start();
            AppDiagnostics.LogEvent("AVP-1000", "Playback open requested.",
                $"File: {track.FileName}; Format: {track.Format}; Indexed duration: {track.DurationSeconds}s");
        }
        catch (OperationCanceledException) when (transitionCancellation.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            if (requestVersion != _trackRequestVersion) return;
            _playbackTimer.Stop();
            _playbackHistory.Record("Failed", track.FileName, track.Format, "Track could not be opened; see the diagnostic log for details.", "AVP-1001");
            _playbackHistory.End("Track could not be opened", track.FileName, track.Format);
            RefreshPlaybackHistory();
            _playback.Stop();
            PlayPauseButton.Content = "▶";
            PlayPauseButton.ToolTip = "Play";
            PlaybackStatusText.Text = "PLAYBACK ERROR";
            var incident = AppDiagnostics.LogException("AVP-1001",
                $"Preparing/opening track '{track.FileName}' (format {track.Format})", ex);
            MessageBox.Show(this,
                $"Avero couldn't start this track. The problem has been recorded.\n\nError: AVP-1001\nIncident: {incident}\n\nLog: {AppDiagnostics.CurrentLogPath}",
                "Playback error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (ReferenceEquals(_trackTransitionCancellation, transitionCancellation))
                _trackTransitionCancellation = null;
            transitionCancellation.Dispose();
        }
    }

    private void TryNextAvailableTrack(int startIndex)
    {
        for (var i = startIndex; i < _playQueue.Count; i++)
        {
            if (!System.IO.File.Exists(_playQueue[i].FilePath)) continue;
            _queueIndex = i;
            PlayQueueItem(i);
            return;
        }
        EndPlaybackHistory("No available track in queue");
        _playback.Stop();
        PlaybackStatusText.Text = "NO PLAYABLE TRACK";
        PlayPauseButton.Content = "▶";
    }


    private void EndPlaybackHistory(string reason)
    {
        var track = _queueIndex >= 0 && _queueIndex < _playQueue.Count ? _playQueue[_queueIndex] : null;
        if (track is not null)
            _playbackHistory.End(reason, track.FileName, track.Format);
        RefreshPlaybackHistory();
    }

    private void Playback_MediaEnded()
    {
        if (_closing) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                Dispatcher.BeginInvoke(new Action(Playback_MediaEnded));
            return;
        }
        if (_queueIndex + 1 < _playQueue.Count)
        {
            _queueIndex++;
            PlayQueueItem(_queueIndex);
        }
        else
        {
            EndPlaybackHistory("Track finished");
            _playback.Stop();
            _playbackTimer.Stop();
            PlayPauseButton.Content = "▶";
            PlayPauseButton.ToolTip = "Play";
            PlaybackStatusText.Text = "FINISHED";
            PlaybackProgress.Value = 100;
        }
    }

    private void Playback_PlaybackFailed(string message)
    {
        if (_closing) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                Dispatcher.BeginInvoke(new Action(() => Playback_PlaybackFailed(message)));
            return;
        }
        PlaybackStatusText.Text = "PLAYBACK ERROR";
        PlayPauseButton.Content = "▶";
        PlayPauseButton.ToolTip = "Play";
        _playbackTimer.Stop();
        ScanStatusText.Text = "Could not play track";
        var track = _queueIndex >= 0 && _queueIndex < _playQueue.Count ? _playQueue[_queueIndex] : null;
        if (track is not null)
        {
            _playbackHistory.Record("Playback error", track.FileName, track.Format, "Playback engine reported an error; see the diagnostic log for details.", "AVP-1002");
            _playbackHistory.End("Playback stopped after engine failure", track.FileName, track.Format);
            RefreshPlaybackHistory();
        }
        _playback.Stop();
        PlayPauseButton.Content = "▶";
        PlayPauseButton.ToolTip = "Play";
        AppDiagnostics.LogEvent("AVP-1002", message,
            track is null
                ? $"No active track; Queue index: {_queueIndex}; Queue count: {_playQueue.Count}"
                : $"File: {track.FileName}; Full path: {track.FilePath}; Format: {track.Format}; " +
                  $"Exists now: {System.IO.File.Exists(track.FilePath)}; Queue index: {_queueIndex}; " +
                  $"Queue count: {_playQueue.Count}; Automatic advance: disabled");
        MessageBox.Show(this,
            $"Avero couldn't play this track. Playback has stopped to prevent repeated failures.\n\nError: AVP-1002\n{message}\n\nLog: {AppDiagnostics.CurrentLogPath}",
            "Playback stopped", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void PlaybackProgress_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_playback.HasMedia || _playback.Duration <= TimeSpan.Zero)
            return;

        // A click on the track is not guaranteed to be treated as a value change
        // by every Slider template/input path. Resolve the track click explicitly.
        if (!IsPlaybackProgressThumbSource(e.OriginalSource as DependencyObject))
        {
            PlaybackProgress.ApplyTemplate();
            if (PlaybackProgress.Template.FindName("PART_Track", PlaybackProgress) is Track track &&
                track.ActualWidth > 0)
            {
                var thumbWidth = track.Thumb?.ActualWidth ?? 0;
                var usableWidth = Math.Max(1, track.ActualWidth - thumbWidth);
                var clickX = e.GetPosition(track).X - thumbWidth / 2d;
                var fraction = Math.Clamp(clickX / usableWidth, 0d, 1d);
                PlaybackProgress.Value = PlaybackProgress.Minimum +
                    fraction * (PlaybackProgress.Maximum - PlaybackProgress.Minimum);
                _seekCommitPending = false;
                AppDiagnostics.LogEvent("AVP-1146", "Playback progress track clicked.",
                    $"ClickX={clickX:F1}; TrackWidth={track.ActualWidth:F1}; Value={PlaybackProgress.Value:F2}; Duration={_playback.Duration}");
                SeekToProgressValue();
                e.Handled = true;
                return;
            }
        }

        // Thumb clicks/drags continue through the normal Slider interaction path.
        _seekCommitPending = true;
    }

    private static bool IsPlaybackProgressThumbSource(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is Thumb)
                return true;
            source = System.Windows.Media.VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private void PlaybackProgress_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Let the Slider finish applying the click/drag value before seeking. Keep the
        // playback timer from replacing that value while this deferred commit is queued.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _seekCommitPending = false;
            if (!_closing) SeekToProgressValue();
        }));
    }

    private void PlaybackProgress_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            SeekToProgressValue();
    }

    private void SeekToProgressValue()
    {
        if (!_playback.HasMedia || _playback.Duration <= TimeSpan.Zero) return;
        try
        {
            var seconds = _playback.Duration.TotalSeconds * Math.Clamp(PlaybackProgress.Value, 0, 100) / 100d;
            _playback.Seek(TimeSpan.FromSeconds(seconds));
            _lastObservedPlaybackPosition = TimeSpan.FromSeconds(seconds);
            _lastPlaybackProgressUtc = DateTime.UtcNow;
            _playbackStallWarningLogged = false;
        }
        catch (Exception ex)
        {
            var incident = AppDiagnostics.LogException("AVP-1145", "Seeking within the active track", ex);
            PlaybackStatusText.Text = "SEEK FAILED";
            AppDiagnostics.LogEvent("AVP-1145", "Playback seek request failed.",
                $"Incident={incident}; RequestedPercent={PlaybackProgress.Value:F1}; Duration={_playback.Duration}");
        }
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_playback is not null) _playback.Volume = e.NewValue / 100d;
    }

    private void UpdatePlaybackProgress()
    {
        if (!_playback.HasMedia) return;
        try
        {
            var position = _playback.Position;
            var duration = _playback.Duration;
            _playback.RecordDiagnosticPosition(position);
            CheckPlaybackProgress(position);
            ElapsedText.Text = DurationFormatter.Format(position);
            if (duration > TimeSpan.Zero)
            {
                DurationText.Text = DurationFormatter.Format(duration);
                if (!_seekCommitPending && !PlaybackProgress.IsMouseCaptureWithin)
                    PlaybackProgress.Value = Math.Clamp(position.TotalSeconds / duration.TotalSeconds * 100, 0, 100);
            }
        }
        catch (Exception ex)
        {
            _playbackTimer.Stop();
            var incident = AppDiagnostics.LogException("AVP-1003", "Updating playback progress display", ex);
            PlaybackStatusText.Text = "PLAYBACK ERROR";
            MessageBox.Show(this,
                $"Avero encountered a problem updating playback information.\n\nError: AVP-1003\nIncident: {incident}\n\nLog: {AppDiagnostics.CurrentLogPath}",
                "Playback error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CheckPlaybackProgress(TimeSpan position)
    {
        if (!_playback.IsPlaying || _playback.IsOpening || _closing)
        {
            _lastObservedPlaybackPosition = position;
            _lastPlaybackProgressUtc = DateTime.UtcNow;
            _playbackStallWarningLogged = false;
            return;
        }

        var now = DateTime.UtcNow;
        if (position > _lastObservedPlaybackPosition + TimeSpan.FromMilliseconds(150))
        {
            _lastObservedPlaybackPosition = position;
            _lastPlaybackProgressUtc = now;
            _playbackStallWarningLogged = false;
            return;
        }

        if (!_playbackStallWarningLogged && now - _lastPlaybackProgressUtc >= TimeSpan.FromSeconds(12))
        {
            _playbackStallWarningLogged = true;
            var track = _queueIndex >= 0 && _queueIndex < _playQueue.Count ? _playQueue[_queueIndex] : null;
            AppDiagnostics.LogEvent("AVP-1005", "Playback position has not advanced while playback is marked active.",
                $"Engine position={position}; Last progress UTC={_lastPlaybackProgressUtc:O}; " +
                $"Queue track={track?.FileName ?? "unknown"}; Warning threshold seconds=12; Automatic recovery=false");
            PlaybackStatusText.Text = "PLAYBACK MAY BE STALLED";
        }
    }

    private void UpdateEmptyState() =>
        EmptyLibraryText.Visibility = _tracks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    protected override void OnClosing(CancelEventArgs e)
    {
        _closing = true;
        Interlocked.Increment(ref _trackRequestVersion);
        _trackTransitionCancellation?.Cancel();
        Diagnostics.SetForeground(false);
        _searchTimer.Stop();
        _playbackTimer.Stop();
        _scanCancellation?.Cancel();
        _pageCancellation?.Cancel();
        Diagnostics.RecordOperation("shutdown", "begin");
        EndPlaybackHistory("Application closed");
        _playback.Stop("application-shutdown");
        _playback.Dispose();
        base.OnClosing(e);
    }
}