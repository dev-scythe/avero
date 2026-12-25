namespace Avero.Models;

public sealed class TrackItem
{
    public string Title { get; init; } = string.Empty;
    public string Artist { get; init; } = "Unknown artist";
    public string Album { get; init; } = "Unknown album";
    public string FileName { get; init; } = string.Empty;
    public string Format { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public long FileSize { get; init; }
    public long LastWriteUtcTicks { get; init; }
    public int DurationSeconds { get; init; }
    public uint TrackNumber { get; init; }
    public uint Year { get; init; }
    public string SizeLabel => FileSize < 1024 * 1024
        ? $"{FileSize / 1024d:0} KB"
        : $"{FileSize / (1024d * 1024d):0.0} MB";
    public string DurationLabel => DurationSeconds <= 0
        ? "—"
        : TimeSpan.FromSeconds(DurationSeconds).ToString(DurationSeconds >= 3600 ? @"h:mm:ss" : @"m:ss");
}