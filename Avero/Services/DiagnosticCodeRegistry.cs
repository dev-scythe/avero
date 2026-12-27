namespace Avero.Services;

public sealed record DiagnosticCodeInfo(
    string Code,
    string Component,
    string Severity,
    string Title,
    string Description,
    string Guidance);

/// <summary>
/// Canonical, source-controlled descriptions for diagnostic codes.
/// Occurrences belong in the log; this registry remains small and immutable.
/// </summary>
public static class DiagnosticCodeRegistry
{
    private static readonly DiagnosticCodeInfo[] Entries =
    [
        new("AVO-0001", "Startup", "Error", "Application startup failed", "Avero could not complete application initialization.", "Review the incident details and inner exception in the log. Check that the app files and local data folder are accessible."),
        new("AVO-0002", "Shutdown", "Warning", "Application shutdown issue", "A problem occurred while Avero was closing or releasing application resources.", "Close Avero and reopen it. If it repeats, export the log and include the incident ID."),
        new("AVO-0003", "Application", "Error", "Unhandled application error", "An exception reached the application's top-level error handler.", "Record the incident ID, note what you were doing, and export the diagnostics log."),
        new("AVO-9000", "Diagnostics", "Warning", "Diagnostic write failed", "A diagnostic record could not be written to its normal destination.", "Check available disk space and access to the local Avero app-data folder. Diagnostics fall back to the debugger where possible."),
        new("AVO-9001", "Diagnostics", "Warning", "Diagnostic initialization issue", "Avero could not fully initialize an optional diagnostic component.", "Playback may still work. Review the log for the affected component and exception."),

        new("AVD-0001", "Diagnostics settings", "Warning", "Could not load diagnostics preferences", "Saved diagnostic preferences could not be read; defaults were used.", "Check whether the diagnostics-settings.json file is readable. Avero can recreate preferences when saved again."),
        new("AVD-0002", "Diagnostics settings", "Error", "Could not save diagnostics preferences", "A change to diagnostic preferences could not be persisted.", "Check folder permissions and available disk space, then retry."),
        new("AVD-1000", "Performance diagnostics", "Warning", "Performance sampler issue", "The optional performance sampler encountered an error.", "Stop and restart performance logging. Essential error logging is separate."),
        new("AVD-1001", "Performance diagnostics", "Warning", "Performance snapshot incomplete", "A resource snapshot could not collect every requested metric.", "Some process or system metrics may be unavailable due to permissions or platform support."),
        new("AVD-1002", "Performance diagnostics", "Warning", "Performance log write issue", "A buffered performance record could not be persisted.", "Check disk space and local app-data folder permissions."),
        new("AVD-1003", "Performance diagnostics", "Warning", "Performance diagnostics stopped unexpectedly", "The optional performance diagnostics session stopped before its requested end.", "Restart logging and export the log if the problem repeats."),

        new("AVP-1000", "Playback", "Info", "Playback operation", "A playback operation was recorded for diagnostic correlation.", "Informational event; no action is normally required."),
        new("AVP-1001", "Playback", "Error", "Could not open track", "A track could not be opened by the selected playback path.", "Check that the file exists, is readable, and is not exclusively locked. Try another track to distinguish a file issue from an engine issue."),
        new("AVP-1002", "Playback", "Warning", "Primary playback engine failed", "The primary Windows playback engine could not play the selected track.", "Avero may try a compatible fallback decoder. If no fallback succeeds, check Windows media components and the file format."),
        new("AVP-1003", "Playback", "Error", "Fallback playback failed", "A fallback decoder could not play the selected track.", "Check that the format is supported and that any optional decoder dependency is available. Try another file of the same format."),
        new("AVP-1004", "Library / playback", "Warning", "Selected track is missing", "The selected track file no longer exists at its indexed location, so Avero skipped it.", "Restore or rescan the folder containing the track. If several tracks are missing, check whether the drive is connected."),
        new("AVP-1100", "Playback engine", "Info", "Playback engine selected", "A playback engine was selected for the current session.", "Informational event; useful when diagnosing decoder selection."),
        new("AVP-1101", "Playback engine", "Warning", "Windows Media Player engine issue", "The Windows Media Player playback path reported an issue.", "Check Windows media components and retry with another supported file."),
        new("AVP-1102", "Playback engine", "Warning", "libsndfile decoder issue", "The libsndfile decoder path reported an issue.", "Try another file of the same format. If only one file fails, it may be damaged or unusual."),
        new("AVP-1103", "Playback engine", "Warning", "FFmpeg decoder issue", "The FFmpeg decoder path reported an issue.", "Confirm FFmpeg is available on PATH and can read the file. Review the captured FFmpeg error output."),
        new("AVP-1104", "Playback", "Warning", "Playback state transition issue", "A playback state transition did not complete as expected.", "Retry the action. If it repeats, note whether it happened during play, pause, seek, stop, or track change."),
        new("AVP-1105", "Playback", "Warning", "Playback callback issue", "A playback callback could not be processed normally.", "This can occur during rapid track changes or shutdown. If repeatable, export logs with the incident context."),
        new("AVP-1110", "Audio output", "Warning", "Audio output stopped", "The audio output stopped while a fallback decoder session was active.", "Check the Windows output device and whether it was disconnected or changed during playback."),
        new("AVP-1111", "Audio output", "Warning", "Audio output recovery issue", "A fallback audio output could not be recovered cleanly.", "Stop playback, verify the Windows output device, and retry."),
        new("AVP-1112", "Decoder", "Warning", "Decoder stream ended", "The decoder stream ended or returned no further audio data.", "If this happens before the track ends, the file may be damaged or the decoder may have stalled."),
        new("AVP-1113", "Decoder", "Warning", "Decoder stream read issue", "Reading decoded audio data failed.", "Try the track again and compare with another file of the same format. Include the log if reproducible."),
        new("AVP-1114", "Playback", "Warning", "Playback session superseded", "A newer playback request replaced an older session.", "Usually expected during rapid track changes; no action is required."),
        new("AVP-1115", "Playback", "Warning", "Playback session cleanup issue", "A playback session could not be fully released.", "Stop playback and close Avero normally. If processes remain after closing, include a process list and diagnostics log."),
        new("AVP-1120", "FFmpeg", "Warning", "FFmpeg process start failed", "Avero could not start the FFmpeg process.", "Confirm FFmpeg is installed and discoverable on PATH. Check security software and file permissions."),
        new("AVP-1121", "FFmpeg", "Warning", "FFmpeg process exited unexpectedly", "The FFmpeg decoder process exited before normal completion.", "Review FFmpeg stderr in the log and verify the file can be decoded independently."),
        new("AVP-1122", "FFmpeg", "Warning", "FFmpeg process cleanup issue", "Avero encountered a problem while stopping or disposing the FFmpeg process.", "Close Avero normally and check whether ffmpeg.exe remains. Export logs if it repeats."),
        new("AVP-1123", "Decoder", "Warning", "Decoder initialization issue", "A decoder could not be initialized for the current track.", "Try another file and verify that the selected decoder supports the format."),
        new("AVP-1124", "FFmpeg", "Warning", "FFmpeg seek failed", "A seek operation could not restart the FFmpeg decoding stream.", "Retry playback from the beginning. If repeatable, include the track format and log."),
        new("AVP-1125", "FFmpeg", "Warning", "FFmpeg audio output stopped", "The audio output associated with FFmpeg stopped.", "Check the Windows audio output device and review the underlying exception."),
        new("AVP-1126", "Playback", "Warning", "Playback operation cancelled", "A playback operation was cancelled because it was no longer current.", "Usually expected when a newer request replaces an earlier one."),
        new("AVP-1127", "Playback", "Warning", "Playback operation timed out", "A playback operation did not complete within its expected time.", "Retry once. If it repeats, note the track and action and export diagnostics."),
        new("AVP-1130", "Decoder", "Warning", "Decoder fallback selected", "A fallback decoder was selected after another playback path was unavailable or failed.", "Informational recovery event; check adjacent log entries for the original reason."),
        new("AVP-1131", "Decoder", "Error", "No compatible decoder available", "Avero could not find a usable decoder for the selected file.", "Install or repair the relevant Windows media component or optional FFmpeg dependency, then retry."),
        new("AVP-1200", "Track transitions", "Info", "Fade-out started", "A controlled fade-out began before stopping the current track.", "Informational event; check duration and session details if a transition sounds abrupt."),
        new("AVP-1201", "Track transitions", "Info", "Fade-out completed", "The controlled fade-out reached silence and the old playback session was stopped.", "Informational event; no action is normally required."),
        new("AVP-1202", "Track transitions", "Info", "Fade-out superseded", "A newer playback request cancelled an in-progress fade-out.", "Expected during rapid track selection. Repeated rapid requests should still leave the latest selected track playing.")
    ];

    private static readonly IReadOnlyDictionary<string, DiagnosticCodeInfo> ByCode =
        Entries.ToDictionary(entry => entry.Code, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<DiagnosticCodeInfo> All => Entries;

    public static bool TryGet(string? code, out DiagnosticCodeInfo info)
    {
        if (!string.IsNullOrWhiteSpace(code) && ByCode.TryGetValue(code.Trim(), out var found))
        {
            info = found;
            return true;
        }

        info = null!;
        return false;
    }

    public static IEnumerable<DiagnosticCodeInfo> Search(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return Entries;

        var term = query.Trim();
        return Entries.Where(entry =>
            entry.Code.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            entry.Component.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            entry.Severity.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            entry.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            entry.Description.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            entry.Guidance.Contains(term, StringComparison.OrdinalIgnoreCase));
    }
}
