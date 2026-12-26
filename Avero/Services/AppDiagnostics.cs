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
                      $"{message}{Environment.NewLine}{new string('-', 72)}{Environment.NewLine}";
        Write(details);
    }

    public static void LogRaw(string record) => Write(record + Environment.NewLine);

    private static void Write(string record)
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            lock (Sync)
                File.AppendAllText(CurrentLogPath, record, Encoding.UTF8);
        }
        catch
        {
            // Diagnostics must never become a second failure that takes down the player.
            Debug.WriteLine(record);
        }
    }
}
