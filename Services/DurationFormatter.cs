using System.Globalization;

namespace Avero.Services;

/// <summary>Centralises safe, invariant duration formatting for library and playback UI.</summary>
public static class DurationFormatter
{
    public static string FormatSeconds(int seconds)
    {
        if (seconds <= 0) return "—";
        return Format(TimeSpan.FromSeconds(seconds));
    }

    public static string Format(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        return duration.TotalHours >= 1
            ? duration.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : duration.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }
}
