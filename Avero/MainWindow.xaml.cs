using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using Avero.Models;
using Avero.Services;
using Microsoft.Win32;

namespace Avero;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<TrackItem> _tracks = [];
    private readonly LibraryScanner _scanner = new();
    private CancellationTokenSource? _scanCancellation;

    public MainWindow()
    {
        InitializeComponent();
        SongsList.ItemsSource = _tracks;
        UpdateEmptyState();
    }

    private async void AddFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog
        {
            Title = "Choose your music folder",
            Multiselect = false
        };

        if (picker.ShowDialog(this) != true)
            return;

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
        ScanStatusText.Text = "Scanning…";
        _tracks.Clear();
        UpdateEmptyState();

        var found = 0;
        var errors = 0;
        var progress = new Progress<TrackItem>(track =>
        {
            if (token.IsCancellationRequested)
                return;

            _tracks.Add(track);
            found++;
            if (found % 25 == 0)
                ScanStatusText.Text = $"Scanning… {found:N0} tracks";
            LibrarySummaryText.Text = $"{found:N0} tracks found";
            UpdateEmptyState();
        });

        try
        {
            var result = await _scanner.ScanAsync(folderPath, progress, token);
            errors = result.SkippedEntries;
            ScanStatusText.Text = token.IsCancellationRequested ? "Scan cancelled" : "Scan complete";
            LibrarySummaryText.Text = $"{found:N0} tracks found";
            if (errors > 0)
                ScanStatusText.Text += $" · {errors:N0} inaccessible items skipped";
        }
        catch (OperationCanceledException)
        {
            ScanStatusText.Text = "Scan cancelled";
            LibrarySummaryText.Text = $"{found:N0} tracks found";
        }
        catch (Exception ex)
        {
            ScanStatusText.Text = "Scan failed";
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

    private void UpdateEmptyState()
    {
        EmptyLibraryText.Visibility = _tracks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _scanCancellation?.Cancel();
        base.OnClosing(e);
    }
}