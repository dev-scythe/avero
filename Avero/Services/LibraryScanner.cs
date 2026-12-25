using System.IO;
using Avero.Models;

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

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(rootFolder, "*", options);
            }
            catch (UnauthorizedAccessException)
            {
                return new ScanResult(0, 1);
            }

            foreach (var path in files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!SupportedExtensions.Contains(Path.GetExtension(path)))
                    continue;

                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists)
                        continue;

                    progress.Report(new TrackItem
                    {
                        Title = Path.GetFileNameWithoutExtension(info.Name),
                        FileName = info.Name,
                        Format = info.Extension.TrimStart('.').ToUpperInvariant(),
                        FilePath = info.FullName,
                        FileSize = info.Length
                    });
                    count++;
                }
                catch (IOException)
                {
                    skipped++;
                }
                catch (UnauthorizedAccessException)
                {
                    skipped++;
                }
            }

            return new ScanResult(count, skipped);
        }, cancellationToken);
    }
}

public sealed record ScanResult(int TrackCount, int SkippedEntries);