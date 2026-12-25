namespace Avero.Models;

public sealed class TrackItem
{
    public string Title { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string Format { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public long FileSize { get; init; }
    public string SizeLabel => FileSize < 1024 * 1024
        ? $"{FileSize / 1024d:0} KB"
        : $"{FileSize / (1024d * 1024d):0.0} MB";
}