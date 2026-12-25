using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Avero.Models;
using Avero.Services;
using Microsoft.Win32;

namespace Avero;

public partial class MainWindow : Window
{
    private const int PageSize = 200;
    private readonly ObservableCollection<TrackItem> _tracks = [];
    private readonly LibraryScanner _scanner = new();
    private readonly LibraryRepository _repository = new();
    private readonly DispatcherTimer _searchTimer;
    private CancellationTokenSource? _scanCancellation;
    private CancellationTokenSource? _pageCancellation;
    private string _sortColumn = "Title";
    private bool _sortDescending;
    private int _page;
    private int _totalTracks;
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();
        SongsList.ItemsSource = _tracks;
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchTimer.Tick += async (_, _) =>
        {
            _searchTimer.Stop();
            _page = 0;
            await LoadPageAsync();
        };
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        AddFolderButton.IsEnabled = false;
        ScanStatusText.Text = "Loading library…";
        try
        {
            await _repository.InitializeAsync();
            await LoadPageAsync();
            var folders = await _repository.LoadFolderPathsAsync();
            LibraryPathText.Text = folders.Count == 0
                ? "Your library is stored locally on this device."
                : folders.Count == 1 ? folders[0] : $"{folders.Count:N0} music folders indexed";
            ScanStatusText.Text = "Library loaded";
        }
        catch (Exception ex)
        {
            ScanStatusText.Text = "Library unavailable";
            MessageBox.Show(this, ex.Message, "Avero library", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            AddFolderButton.IsEnabled = true;
            UpdateEmptyState();
        }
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
            var result = await _scanner.ScanAsync(folderPath, progress, token);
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

    private void UpdateEmptyState() =>
        EmptyLibraryText.Visibility = _tracks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    protected override void OnClosing(CancelEventArgs e)
    {
        _closing = true;
        _searchTimer.Stop();
        _scanCancellation?.Cancel();
        _pageCancellation?.Cancel();
        base.OnClosing(e);
    }
}