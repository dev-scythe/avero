using System.IO;
using Avero.Models;
using TagLib;

namespace Avero.Services;

public sealed class LibraryScanner
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wma", ".aiff", ".aif", ".alac"
    };

    public async Task<ScanResult> ScanAsync(string rootFolder, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(rootFolder))
            throw new DirectoryNotFoundException($"The selected folder does not exist: {rootFolder}");

        return await Task.Run(() =>
        {
            var tracks = new List<TrackItem>();
            var skipped = 0;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false
            };

            foreach (var path in Directory.EnumerateFiles(rootFolder, "*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!SupportedExtensions.Contains(Path.GetExtension(path)))
                    continue;

                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists) continue;
                    tracks.Add(ReadTrack(info));
                    progress?.Report(tracks.Count);
                }
                catch (IOException) { skipped++; }
                catch (UnauthorizedAccessException) { skipped++; }
            }

            return new ScanResult(tracks, skipped);
        }, cancellationToken);
    }

    private static TrackItem ReadTrack(FileInfo info)
    {
        var title = Path.GetFileNameWithoutExtension(info.Name);
        var artist = "Unknown artist";
        var album = "Unknown album";
        var duration = 0;
        uint trackNumber = 0;
        uint year = 0;

        try
        {
            using var file = TagLib.File.Create(info.FullName);
            title = Fallback(file.Tag.Title, title);
            artist = Fallback(file.Tag.FirstPerformer, artist);
            album = Fallback(file.Tag.Album, album);
            duration = (int)Math.Clamp(file.Properties.Duration.TotalSeconds, 0, int.MaxValue);
            trackNumber = file.Tag.Track;
            year = file.Tag.Year;
        }
        catch (Exception ex) when (ex is TagLib.CorruptFileException
            or TagLib.UnsupportedFormatException or IOException or UnauthorizedAccessException)
        {
            // Keep files discoverable even when their tags cannot be read.
        }

        return new TrackItem
        {
            Title = title, Artist = artist, Album = album,
            FileName = info.Name, Format = info.Extension.TrimStart('.').ToUpperInvariant(),
            FilePath = info.FullName, FileSize = info.Length,
            LastWriteUtcTicks = info.LastWriteTimeUtc.Ticks,
            DurationSeconds = duration, TrackNumber = trackNumber, Year = year
        };
    }

    private static string Fallback(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}

public sealed record ScanResult(IReadOnlyList<TrackItem> Tracks, int SkippedEntries)
{
    public int TrackCount => Tracks.Count;
}