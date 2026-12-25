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

    public async Task<ScanResult> ScanAsync(
        string rootFolder,
        IProgress<TrackItem> progress,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(rootFolder))
            throw new DirectoryNotFoundException($"The selected folder does not exist: {rootFolder}");

        return await Task.Run(() =>
        {
            var count = 0;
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
                    if (!info.Exists)
                        continue;

                    var track = ReadTrack(info);
                    progress.Report(track);
                    count++;
                }
                catch (IOException) { skipped++; }
                catch (UnauthorizedAccessException) { skipped++; }
                catch (CorruptFileException) { skipped++; }
                catch (UnsupportedFormatException) { skipped++; }
                catch (TagLibException) { skipped++; }
            }

            return new ScanResult(count, skipped);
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
            title = FirstOrFallback(file.Tag.Title, title);
            artist = FirstOrFallback(file.Tag.FirstPerformer, artist);
            album = FirstOrFallback(file.Tag.Album, album);
            duration = (int)Math.Clamp(file.Properties.Duration.TotalSeconds, 0, int.MaxValue);
            trackNumber = file.Tag.Track;
            year = file.Tag.Year;
        }
        catch (TagLibException)
        {
            // Keep the file in the library with its filename as a fallback title.
        }
        catch (UnsupportedFormatException)
        {
            // Some containers may be discoverable before a metadata parser exists.
        }

        return new TrackItem
        {
            Title = title,
            Artist = artist,
            Album = album,
            FileName = info.Name,
            Format = info.Extension.TrimStart('.').ToUpperInvariant(),
            FilePath = info.FullName,
            FileSize = info.Length,
            LastWriteUtcTicks = info.LastWriteTimeUtc.Ticks,
            DurationSeconds = duration,
            TrackNumber = trackNumber,
            Year = year
        };
    }

    private static string FirstOrFallback(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}

public sealed record ScanResult(int TrackCount, int SkippedEntries);