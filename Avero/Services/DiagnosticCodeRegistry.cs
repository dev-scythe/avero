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
        new("AVO-9002", "Playback history", "Warning", "Playback history could not be read", "The local playback history could not be loaded; playback itself is unaffected.", "Refresh the history panel. If the problem repeats, check access to the local Avero Logs folder."),
        new("AVO-9010", "Startup", "Info", "Application startup entered", "Avero recorded entry into application startup.", "Informational event; compare with startup completion to identify slow initialization stages."),
        new("AVO-9011", "Startup", "Info", "Application startup completed", "Avero recorded total startup initialization duration.", "Informational event; use elapsed time when comparing startup performance across builds."),
        new("AVO-9012", "Shutdown", "Info", "Application shutdown entered", "Avero began its orderly shutdown sequence.", "Informational event; inspect later cleanup warnings if shutdown appears incomplete."),
        new("AVO-9013", "Shutdown", "Info", "Application shutdown completed", "Avero recorded shutdown completion and elapsed duration.", "Informational event; compare with shutdown-entry time if the application takes unusually long to close."),
        new("AVO-9014", "Startup", "Info", "Main window load started", "The main window began loading its initial library view.", "Compare with database initialization and first-page completion to locate slow startup stages."),
        new("AVO-9015", "Library", "Info", "Library database initialized", "The local library database initialization duration was recorded.", "Informational event; compare durations if startup becomes slower."),
        new("AVO-9016", "Library", "Info", "Main window ready", "The initial library page became ready and its visible and total track counts were recorded.", "Use this as the user-visible startup completion checkpoint."),
        new("AVO-9017", "Library", "Error", "Initial library load failed", "The initial library view could not be loaded.", "Review the incident exception and database access details in the log."),
        new("AVO-9018", "Startup", "Info", "Main window load sequence finished", "The initial main-window loading sequence ended and its total duration was recorded.", "Compare with the main-window-ready checkpoint to identify delayed UI work."),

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
        new("AVP-1005", "Playback", "Warning", "Playback position stalled", "Playback remained marked active but its reported position did not advance for the warning interval.", "Check whether audio is still audible and whether the Windows output device is responsive. Pause and resume or stop playback; export diagnostics if it repeats."),
        new("AVP-1100", "Windows Media Player", "Error", "Media open call failed", "The Windows Media Player open call threw an exception before playback began.", "Check file access and Windows media components. Avero may attempt a fallback decoder when applicable."),
        new("AVP-1101", "Windows Media Player", "Info", "Track opened", "Windows Media Player opened the selected track and began playback.", "Informational event; no action is normally required."),
        new("AVP-1102", "Windows Media Player", "Error", "Media-open callback failed", "An exception occurred while handling the Windows Media Player media-open callback.", "Review the exception details and check whether the selected output device is available."),
        new("AVP-1103", "Windows Media Player", "Warning", "Media playback failed", "Windows Media Player reported that it could not play the selected track; Avero may attempt a fallback decoder.", "Check the file and Windows media components. Review adjacent entries for fallback success or failure."),
        new("AVP-1104", "Playback", "Info", "Playback preflight", "Avero is preparing the Windows Media Player path before opening a track.", "Informational event; no action is normally required."),
        new("AVP-1105", "Playback", "Info", "Media open requested", "Avero called the Windows Media Player open operation for the selected track.", "Informational event; check nearby entries if the media-open operation fails."),
        new("AVP-1110", "Decoder", "Info", "libsndfile fallback started", "The libsndfile decoder and audio output initialized successfully after the primary path failed.", "Informational recovery event; check adjacent entries for the primary engine failure."),
        new("AVP-1111", "Decoder", "Warning", "libsndfile fallback failed", "The libsndfile fallback could not initialize; Avero will check the optional FFmpeg path.", "Review the exception details. If FFmpeg is unavailable or also fails, try another file or format."),
        new("AVP-1112", "Audio output", "Error", "libsndfile output stopped with an error", "The WASAPI output associated with libsndfile stopped because of an exception.", "Check the Windows output device and review the exception details. Retry after confirming the device is available."),
        new("AVP-1113", "Audio output", "Warning", "Could not stop fallback output", "Avero encountered an exception while stopping a fallback audio output.", "Close Avero normally. If the issue repeats, include the playback log and note whether FFmpeg or libsndfile was active."),
        new("AVP-1114", "Audio output", "Warning", "Could not dispose fallback output", "Avero encountered an exception while disposing a fallback audio output.", "Close Avero normally and check whether audio continues after Stop. Include diagnostics if the output remains active."),
        new("AVP-1115", "Decoder", "Warning", "Could not dispose libsndfile reader", "Avero encountered an exception while disposing the libsndfile decoder reader.", "Retry playback and check whether the same file or format consistently triggers the issue. Include diagnostics if it repeats."),
        new("AVP-1120", "FFmpeg", "Warning", "FFmpeg fallback skipped", "The FFmpeg fallback could not be attempted because FFmpeg was unavailable or the playback request was no longer active.", "If FFmpeg was expected, confirm ffmpeg.exe is available on PATH. Otherwise no action is required."),
        new("AVP-1121", "FFmpeg", "Info", "FFmpeg fallback started", "The FFmpeg decoder process and audio output initialized successfully.", "Informational recovery event; no action is normally required."),
        new("AVP-1122", "FFmpeg", "Error", "FFmpeg fallback failed", "The FFmpeg fallback could not initialize after the earlier playback paths failed.", "Review the FFmpeg exception and stderr details. Confirm the executable and selected file are accessible."),
        new("AVP-1123", "FFmpeg", "Info", "FFmpeg decoder message", "A line of diagnostic output was received from the FFmpeg process.", "Informational event; inspect adjacent messages if decoding fails."),
        new("AVP-1124", "FFmpeg", "Warning", "FFmpeg seek failed", "A seek operation could not restart the FFmpeg decoding stream.", "Retry playback from the beginning. If repeatable, include the track format and log."),
        new("AVP-1125", "FFmpeg", "Warning", "FFmpeg audio output stopped", "The audio output associated with FFmpeg stopped.", "Check the Windows audio output device and review the underlying exception."),
        new("AVP-1126", "FFmpeg", "Info", "FFmpeg duration detected", "A duration value was parsed from FFmpeg diagnostic output.", "Informational event; no action is normally required."),
        new("AVP-1127", "FFmpeg", "Warning", "FFmpeg stop error", "A Windows process-control error occurred while stopping FFmpeg.", "Close Avero normally and check whether ffmpeg.exe remains. Export diagnostics if it repeats."),
        new("AVP-1128", "FFmpeg", "Warning", "FFmpeg process cleanup timed out", "FFmpeg did not confirm process exit within the bounded cleanup wait after termination was requested.", "Check Task Manager for a remaining ffmpeg.exe process. Export diagnostics if it repeats; include the recorded process ID."),
        new("AVP-1129", "FFmpeg", "Warning", "FFmpeg resource disposal failed", "Avero encountered an error while disposing the FFmpeg stream or process handle.", "Retry playback and close Avero normally. If the warning repeats, export diagnostics and include the FFmpeg process ID if available."),
        new("AVP-1130", "Resource diagnostics", "Info", "Playback resource snapshot", "A resource snapshot was recorded at a playback lifecycle checkpoint.", "Informational event; compare snapshots across idle, playback, stop, and shutdown."),
        new("AVP-1131", "Resource diagnostics", "Warning", "Playback resource snapshot incomplete", "A playback resource snapshot could not collect all requested process metrics.", "Some process metrics may be unavailable temporarily or due to platform permissions."),
        new("AVP-1200", "Track transitions", "Info", "Fade-out started", "A controlled fade-out began before stopping the current track.", "Informational event; check duration and session details if a transition sounds abrupt."),
        new("AVP-1201", "Track transitions", "Info", "Fade-out completed", "The controlled fade-out reached silence and the old playback session was stopped.", "Informational event; no action is normally required."),
        new("AVP-1202", "Track transitions", "Info", "Fade-out superseded", "A newer playback request cancelled an in-progress fade-out.", "Expected during rapid track selection. Repeated rapid requests should still leave the latest selected track playing."),
        new("AVP-1140", "Decoder", "Info", "NAudio decoder started", "A native NAudio decoder opened the track and initialized WASAPI output.", "Informational event; inspect the decoder and format fields if the track sounds incorrect."),
        new("AVP-1141", "Decoder", "Warning", "NAudio decoder open failed", "A native decoder could not open the selected file; Avero will try the next decoder.", "Review the exception and adjacent decoder attempts. This may be expected when a codec is not available in the installed native library."),
        new("AVP-1142", "Decoder", "Info", "Native decoders exhausted", "The preferred native decoder paths failed and Avero is moving to its compatibility fallback.", "Informational recovery event; inspect AVP-1141 records for the specific decoder failures."),
        new("AVP-1143", "Audio output", "Error", "NAudio playback stopped with an error", "The native NAudio playback stream stopped because of an output or decoder exception.", "Check the Windows output device and review the exception. Retry after confirming the device is available."),
        new("AVP-1144", "Decoder", "Warning", "NAudio decoder disposal failed", "A native NAudio decoder reader could not be disposed cleanly.", "Close Avero normally and include the diagnostic log if the warning repeats."),
        new("AVP-1145", "Playback controls", "Warning", "Seek request failed", "A request to change the current playback position could not be completed.", "Try seeking again. If the failure repeats, include the track format and diagnostic log."),
        new("AVP-1300", "Playback diagnostics", "Info", "Playback operation created", "A playback operation was assigned correlation identifiers and its requested start position was recorded.", "Use the operation and session identifiers to follow this track through the log."),
        new("AVP-1301", "Playback diagnostics", "Info", "Playback decoder selected", "The selected decoder, format and duration were recorded.", "Compare this entry with fallback records if playback fails."),
        new("AVP-1302", "Playback diagnostics", "Info", "Audio output initialized", "Shared-mode WASAPI output initialization was recorded.", "Inspect nearby decoder and output errors if playback is silent."),
        new("AVP-1303", "Playback diagnostics", "Info", "First decoded buffer available", "The first decoded audio buffer reached the output reader; its duration and decoder position were recorded.", "Compare read position and buffer duration with the requested start position if opening audio is missing."),
        new("AVP-1304", "Playback diagnostics", "Info", "Playback position checkpoint", "A low-frequency playback position checkpoint was reached.", "Use 250 ms, 1 s and 3 s checkpoints to diagnose startup delays."),
        new("AVP-1305", "Playback diagnostics", "Info", "Playback operation ended", "The playback operation ended and its final position and reason were recorded.", "Compare with unexpected-stop and playback-failure records."),
        new("AVP-1306", "Playback diagnostics", "Info", "Seek request recorded", "A seek request and target position were recorded.", "Compare with subsequent position checkpoints to verify seek completion."),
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
