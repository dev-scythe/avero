using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using Avero.Models;
using Avero.Services;
using Microsoft.Win32;

namespace Avero;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<TrackItem> _tracks = [];
    private readonly LibraryScanner _scanner = new();
    private readonly LibraryRepository _repository = new();
    private CancellationTokenSource? _scanCancellation;

    public MainWindow()
    {
        InitializeComponent();
        SongsList.ItemsSource = _tracks;
        UpdateEmptyState();
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        AddFolderButton.IsEnabled = false;
        ScanStatusText.Text = "Loading library…";
        try
        {
            await _repository.InitializeAsync();
            var savedTracks = await _repository.LoadTracksAsync();
            foreach (var track in savedTracks)
                _tracks.Add(track);
            LibrarySummaryText.Text = $"{_tracks.Count:N0} tracks in your library";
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
        CancelScanButton.Visibility = Visibility.Visible;
        LibraryPathText.Text = folderPath;
        ScanStatusText.Text = "Scanning and reading tags…";

        var progress = new Progress<int>(count =>
        {
            if (token.IsCancellationRequested) return;
            LibrarySummaryText.Text = $"{count:N0} tracks found";
            if (count % 25 == 0)
                ScanStatusText.Text = $"Reading metadata… {count:N0}";
        });

        try
        {
            var result = await _scanner.ScanAsync(folderPath, progress, token);
            token.ThrowIfCancellationRequested();

            // Persist only after a complete scan; a cancelled scan never replaces the saved library.
            await _repository.SaveFolderScanAsync(folderPath, result.Tracks, token);
            token.ThrowIfCancellationRequested();

            _tracks.Clear();
            foreach (var track in result.Tracks.OrderBy(t => t.Title, StringComparer.OrdinalIgnoreCase))
                _tracks.Add(track);

            ScanStatusText.Text = result.SkippedEntries > 0
                ? $"Scan complete · {result.SkippedEntries:N0} inaccessible files skipped"
                : "Scan complete";
            LibrarySummaryText.Text = $"{result.TrackCount:N0} tracks saved";
        }
        catch (OperationCanceledException)
        {
            ScanStatusText.Text = "Scan cancelled · previous library kept";
            LibrarySummaryText.Text = $"{_tracks.Count:N0} tracks in your library";
        }
        catch (Exception ex)
        {
            ScanStatusText.Text = "Scan failed · previous library kept";
            MessageBox.Show(this, ex.Message, "Avero library scan", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            AddFolderButton.IsEnabled = true;
            CancelScanButton.Visibility = Visibility.Collapsed;
            UpdateEmptyState();
        }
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
        _scanCancellation?.Cancel();
        base.OnClosing(e);
    }
}