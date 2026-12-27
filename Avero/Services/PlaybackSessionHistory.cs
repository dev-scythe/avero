using System.IO;
using System.Text;
using System.Text.Json;

namespace Avero.Services;

public sealed record PlaybackHistoryEntry(
    DateTimeOffset Timestamp,
    string SessionId,
    string Event,
    string? ErrorCode,
    string FileName,
    string Format,
    string Message);

/// <summary>
/// Small, bounded local history for playback sessions and recovery outcomes.
/// It deliberately stores file names only, never full music-library paths.
/// </summary>
public sealed class PlaybackSessionHistory
{
    private const int MaximumEntries = 500;
    private static readonly object Sync = new();
    private readonly string _historyPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Avero", "Logs", "playback-history.jsonl");

    private string? _currentSessionId;

    public string Begin(string fileName, string format)
    {
        var sessionId = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        lock (Sync)
        {
            _currentSessionId = sessionId;
            Append(new PlaybackHistoryEntry(DateTimeOffset.Now, sessionId, "Started", null,
                SafeName(fileName), SafeFormat(format), "Playback session started."));
        }
        return sessionId;
    }

    public void Record(string eventName, string fileName, string format, string message, string? errorCode = null)
    {
        lock (Sync)
        {
            var sessionId = _currentSessionId ?? "NO-SESSION";
            Append(new PlaybackHistoryEntry(DateTimeOffset.Now, sessionId, eventName, errorCode,
                SafeName(fileName), SafeFormat(format), message));
        }
    }

    public void End(string reason, string fileName, string format)
    {
        lock (Sync)
        {
            if (_currentSessionId is null) return;
            Append(new PlaybackHistoryEntry(DateTimeOffset.Now, _currentSessionId, "Ended", null,
                SafeName(fileName), SafeFormat(format), reason));
            _currentSessionId = null;
        }
    }

    public IReadOnlyList<PlaybackHistoryEntry> LoadRecent(int count = 100)
    {
        lock (Sync)
        {
            try
            {
                if (!File.Exists(_historyPath)) return [];
                return File.ReadLines(_historyPath)
                    .Reverse()
                    .Take(Math.Clamp(count, 1, MaximumEntries))
                    .Select(line => JsonSerializer.Deserialize<PlaybackHistoryEntry>(line))
                    .Where(entry => entry is not null)
                    .Cast<PlaybackHistoryEntry>()
                    .ToList();
            }
            catch (Exception ex)
            {
                AppDiagnostics.LogException("AVD-1002", "Reading playback session history", ex);
                return [];
            }
        }
    }

    private void Append(PlaybackHistoryEntry entry)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_historyPath)!);
            var line = JsonSerializer.Serialize(entry);
            File.AppendAllText(_historyPath, line + Environment.NewLine, Encoding.UTF8);

            var info = new FileInfo(_historyPath);
            if (info.Length <= 256 * 1024) return;

            var recent = File.ReadLines(_historyPath).TakeLast(MaximumEntries);
            File.WriteAllLines(_historyPath, recent, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogException("AVO-9000", "Writing playback session history", ex);
        }
    }

    private static string SafeName(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "Unknown track" : Path.GetFileName(value);

    private static string SafeFormat(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "Unknown" : value.Trim().ToUpperInvariant();
}
