using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;

namespace Avero.Services;

/// <summary>
/// Writes compact, timestamped diagnostic records to the user's local Avero log.
/// Error codes are stable identifiers that make reports easier to correlate with source code.
/// </summary>
public static class AppDiagnostics
{
    private static readonly object Sync = new();
    private static string? _activePlaybackOperationId;
    private static string? _activePlaybackSessionId;
    public static void SetPlaybackCorrelation(string? operationId, string? sessionId)
    {
        Volatile.Write(ref _activePlaybackOperationId, operationId);
        Volatile.Write(ref _activePlaybackSessionId, sessionId);
    }

    public static string LogDirectoryPath => LogDirectory;
    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Avero", "Logs");

    public static string CurrentLogPath
    {
        get
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                return Path.Combine(LogDirectory, $"avero-{DateTime.Now:yyyyMMdd}.log");
            }
            catch
            {
                return "Avero log directory is unavailable.";
            }
        }
    }

    public static string LogException(string errorCode, string context, Exception exception)
    {
        var incidentId = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var details = new StringBuilder()
            .AppendLine($"[{DateTimeOffset.Now:O}] ERROR {errorCode} Incident={incidentId}")
            .AppendLine($"Context: {context}")
            .AppendLine($"PlaybackOperationId={Volatile.Read(ref _activePlaybackOperationId) ?? "none"}; PlaybackSessionId={Volatile.Read(ref _activePlaybackSessionId) ?? "none"}")
            .AppendLine($"OS: {Environment.OSVersion}; Runtime: {Environment.Version}; Process: {(Environment.Is64BitProcess ? "x64" : "x86")}")
            .AppendLine(exception.ToString())
            .AppendLine(new string('-', 72))
            .ToString();
        Write(details);
        return incidentId;
    }

    public static void LogEvent(string errorCode, string message, string? context = null)
    {
        var details = $"[{DateTimeOffset.Now:O}] EVENT {errorCode}{Environment.NewLine}" +
                      (context is null ? string.Empty : $"Context: {context}{Environment.NewLine}") +
                      $"PlaybackOperationId={Volatile.Read(ref _activePlaybackOperationId) ?? "none"}; PlaybackSessionId={Volatile.Read(ref _activePlaybackSessionId) ?? "none"}{Environment.NewLine}" +
                      $"{message}{Environment.NewLine}{new string('-', 72)}{Environment.NewLine}";
        Write(details);
    }

    public static void LogRaw(string record) => Write(record + Environment.NewLine);


    private static void RotateIfNeeded(string path, long incomingBytes)
    {
        const long maxFileBytes = 4 * 1024 * 1024;
        const int retainedRollovers = 3;
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length + incomingBytes <= maxFileBytes) return;
            for (var index = retainedRollovers; index >= 1; index--)
            {
                var source = index == 1 ? path : path + "." + (index - 1);
                var destination = path + "." + index;
                if (File.Exists(destination)) File.Delete(destination);
                if (File.Exists(source)) File.Move(source, destination);
            }
        }
        catch (Exception ex) { Debug.WriteLine($"Avero log rotation failed: {ex.Message}"); }
    }

    private static DateTime _lastCleanupUtc = DateTime.MinValue;

    private static void CleanupOldLogs()
    {
        try
        {
            var now = DateTime.UtcNow;
            if (now - _lastCleanupUtc < TimeSpan.FromHours(12)) return;
            _lastCleanupUtc = now;
            if (!Directory.Exists(LogDirectory)) return;
            foreach (var file in Directory.EnumerateFiles(LogDirectory, "avero-*.log*"))
            {
                try { if (File.GetLastWriteTimeUtc(file) < now.AddDays(-14)) File.Delete(file); }
                catch { }
            }
        }
        catch (Exception ex) { Debug.WriteLine($"Avero old-log cleanup failed: {ex.Message}"); }
    }

    private static void Write(string record)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            lock (Sync)
            {
                var path = CurrentLogPath;
                RotateIfNeeded(path, record.Length * sizeof(char));
                File.AppendAllText(path, record, Encoding.UTF8);
                CleanupOldLogs();
            }
        }
        catch
        {
            // Diagnostics must never become a second failure that takes down the player.
            Debug.WriteLine(record);
        }
    }
}
