namespace Avero.Services;

public enum PlaybackDecoderKind
{
    Libsndfile,
    MediaFoundation
}

/// <summary>
/// Orders decoders by the formats each backend is intended to cover.
/// libsndfile handles the broad cross-format path; Media Foundation is the
/// Windows-native compatibility fallback for formats such as AAC and WMA.
/// </summary>
public static class PlaybackDecoderPolicy
{
    private static readonly PlaybackDecoderKind[] GeneralPurpose =
    [
        PlaybackDecoderKind.Libsndfile,
        PlaybackDecoderKind.MediaFoundation
    ];

    private static readonly PlaybackDecoderKind[] WindowsNativeFirst =
    [
        PlaybackDecoderKind.MediaFoundation,
        PlaybackDecoderKind.Libsndfile
    ];

    public static IReadOnlyList<PlaybackDecoderKind> GetPreferredDecoders(string? extension)
    {
        var normalized = extension?.Trim().ToLowerInvariant();
        return normalized switch
        {
            ".aac" or ".m4a" or ".m4b" or ".mp4" or ".wma" or ".asf" =>
                WindowsNativeFirst,
            ".wav" or ".wave" or ".aif" or ".aiff" or ".flac" or ".ogg" or ".opus" or ".mp3" =>
                GeneralPurpose,
            _ => GeneralPurpose
        };
    }
}
