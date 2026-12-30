using System.IO;
using NAudio.Wave;

namespace Avero.Services;

/// <summary>Low-volume telemetry for one playback operation; records lifecycle checkpoints, never per-sample logs.</summary>
public sealed class PlaybackDiagnosticsSession
{
    private int _firstBufferRecorded, _position250Recorded, _position1000Recorded, _position3000Recorded;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

    public string SessionId { get; } = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
    public string OperationId { get; } = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
    public string TrackName { get; }
    public string Format { get; }

    public PlaybackDiagnosticsSession(string? filePath)
    {
        TrackName = Path.GetFileName(filePath ?? "unknown");
        Format = Path.GetExtension(filePath ?? string.Empty).TrimStart('.').ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(Format)) Format = "UNKNOWN";
        AppDiagnostics.SetPlaybackCorrelation(OperationId, SessionId);
        Record("AVP-1300", "Playback operation created.",
            $"RequestedStartPositionMs=0; Track={TrackName}; Format={Format}");
    }

    public void Record(string code, string message, string? details = null) =>
        AppDiagnostics.LogEvent(code, message,
            $"OperationId={OperationId}; SessionId={SessionId}; ElapsedMs={_clock.Elapsed.TotalMilliseconds:F0}; {details}");

    public void DecoderSelected(string decoder, string format, TimeSpan duration) =>
        Record("AVP-1301", "Playback decoder selected.",
            $"Decoder={decoder}; WaveFormat={format}; DurationMs={duration.TotalMilliseconds:F0}");

    public void OutputInitialized(string output, string mode, int latencyMs) =>
        Record("AVP-1302", "Audio output initialized.",
            $"Output={output}; Mode={mode}; RequestedLatencyMs={latencyMs}");

    public void FirstBuffer(int bytes, TimeSpan sourcePosition, int averageBytesPerSecond, string format)
    {
        if (bytes <= 0 || Interlocked.Exchange(ref _firstBufferRecorded, 1) != 0) return;
        var durationMs = averageBytesPerSecond > 0 ? bytes * 1000d / averageBytesPerSecond : 0;
        Record("AVP-1303", "First decoded audio buffer became available to the output reader.",
            $"Bytes={bytes}; BufferDurationMs={durationMs:F2}; DecoderReadPositionMs={sourcePosition.TotalMilliseconds:F2}; WaveFormat={format}");
    }

    public void Position(TimeSpan position)
    {
        var ms = position.TotalMilliseconds;
        if (ms >= 250 && Interlocked.Exchange(ref _position250Recorded, 1) == 0)
            Record("AVP-1304", "Playback position checkpoint reached.", $"CheckpointMs=250; PositionMs={ms:F0}");
        if (ms >= 1000 && Interlocked.Exchange(ref _position1000Recorded, 1) == 0)
            Record("AVP-1304", "Playback position checkpoint reached.", $"CheckpointMs=1000; PositionMs={ms:F0}");
        if (ms >= 3000 && Interlocked.Exchange(ref _position3000Recorded, 1) == 0)
            Record("AVP-1304", "Playback position checkpoint reached.", $"CheckpointMs=3000; PositionMs={ms:F0}");
    }

    public void End(string reason, TimeSpan finalPosition)
    {
        Record("AVP-1305", "Playback operation ended.",
            $"Reason={reason}; FinalPositionMs={finalPosition.TotalMilliseconds:F0}; DurationMs={_clock.Elapsed.TotalMilliseconds:F0}");
        AppDiagnostics.SetPlaybackCorrelation(null, null);
    }
}

/// <summary>Observes the first decoded buffer passed to the WASAPI output reader.</summary>
public sealed class DiagnosticWaveProvider : IWaveProvider
{
    private readonly IWaveProvider _source;
    private readonly PlaybackDiagnosticsSession _session;
    private readonly Func<TimeSpan> _position;

    public DiagnosticWaveProvider(IWaveProvider source, PlaybackDiagnosticsSession session, Func<TimeSpan> position)
    {
        _source = source;
        _session = session;
        _position = position;
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public int Read(byte[] buffer, int offset, int count)
    {
        var readPosition = SafePosition();
        var read = _source.Read(buffer.AsSpan(offset, count));
        if (read > 0) _session.FirstBuffer(read, readPosition, WaveFormat.AverageBytesPerSecond, WaveFormat.ToString());
        return read;
    }

    public int Read(Span<byte> buffer)
    {
        var readPosition = SafePosition();
        var read = _source.Read(buffer);
        if (read > 0) _session.FirstBuffer(read, readPosition, WaveFormat.AverageBytesPerSecond, WaveFormat.ToString());
        return read;
    }

    private TimeSpan SafePosition()
    {
        try { return _position(); }
        catch { return TimeSpan.Zero; }
    }
}
