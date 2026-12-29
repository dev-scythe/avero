using System.IO;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.SoundFile;
using NAudio.Wave;
using System.Text.RegularExpressions;

namespace Avero.Services;

public sealed class PlaybackService : IDisposable
{
    private MediaPlayer _player = new();
    private SoundFileReader? _soundFileReader;
    private WaveStream? _decoderReader;
    private WasapiPlayer? _wasapiOutput;
    private Process? _ffmpegProcess;
    private DataReceivedEventHandler? _ffmpegErrorHandler;
    private FfmpegWaveProvider? _ffmpegProvider;
    private Stopwatch? _ffmpegClock;
    private TimeSpan _ffmpegPositionOffset;
    private bool _disposed;
    private bool _hasMedia;
    private bool _isPlaying;
    private bool _isOpening;
    private bool _stoppingFallback;
    private TimeSpan _duration;
    private string? _currentFilePath;
    private PlaybackEngine _engine;
    private double _targetVolume = 0.7;
    private double _wmpFadeGain = 1;
    private double _fallbackFadeGain = 1;
    private DispatcherTimer? _wmpFadeTimer;
    private Stopwatch? _wmpFadeClock;
    private PlaybackDiagnosticsSession? _playbackDiagnostics;

    private enum PlaybackEngine { None, WindowsMediaPlayer, NAudio, Libsndfile, Ffmpeg }

    public static string? DetectedFfmpegPath { get; } = FindFfmpegOnPath();

    public event Action? MediaEnded;
    public event Action<string>? PlaybackFailed;

    public bool HasMedia => _hasMedia;
    public bool IsPlaying => _isPlaying;
    public bool IsOpening => _isOpening;
    public TimeSpan Position => !_hasMedia ? TimeSpan.Zero : _engine switch
    {
        PlaybackEngine.NAudio => _decoderReader?.CurrentTime ?? TimeSpan.Zero,
        PlaybackEngine.Libsndfile => _soundFileReader?.CurrentTime ?? TimeSpan.Zero,
        PlaybackEngine.Ffmpeg => _ffmpegPositionOffset + (_ffmpegClock?.Elapsed ?? TimeSpan.Zero),
        _ => _player.Position
    };
    public TimeSpan Duration => _duration;
    public void RecordDiagnosticPosition(TimeSpan position) => _playbackDiagnostics?.Position(position);
    public double Volume
    {
        get => _targetVolume;
        set
        {
            _targetVolume = Math.Clamp(value, 0, 1);
            _player.Volume = _targetVolume * _wmpFadeGain;
            if (_wasapiOutput is not null) _wasapiOutput.Volume = (float)(_targetVolume * _fallbackFadeGain);
        }
    }

    public PlaybackService()
    {
        AttachMediaPlayer(_player);
        _player.Volume = 0.7;
    }

    public void Open(string filePath)
    {
        ThrowIfDisposed();
        if (!File.Exists(filePath))
            throw new FileNotFoundException("The audio file could not be found.", filePath);

        ReplaceMediaPlayer();
        ReleaseFallback();
        _engine = PlaybackEngine.None;
        _isPlaying = false;
        _hasMedia = false;
        _isOpening = true;
        _duration = TimeSpan.Zero;
        _currentFilePath = Path.GetFullPath(filePath);
        _playbackDiagnostics = new PlaybackDiagnosticsSession(_currentFilePath);
        if (TryOpenNativeDecoder(_currentFilePath)) return;
        _engine = PlaybackEngine.WindowsMediaPlayer;
        AppDiagnostics.LogEvent("AVP-1104", "Preflight before MediaPlayer.Open fallback.", DescribeFile(_currentFilePath));
        _player.Stop();
        _player.Close();
        try
        {
            var mediaUri = new Uri(_currentFilePath, UriKind.Absolute);
            AppDiagnostics.LogEvent("AVP-1105", "Calling MediaPlayer.Open.",
                $"Path: {_currentFilePath}; URI: {mediaUri.AbsoluteUri}; Exists: {File.Exists(_currentFilePath)}; " +
                $"Thread: {Environment.CurrentManagedThreadId}");
            _player.Open(mediaUri);
        }
        catch (Exception ex)
        {
            _isOpening = false;
            AppDiagnostics.LogException("AVP-1100", $"MediaPlayer.Open failed for '{Path.GetFileName(filePath)}'", ex);
            throw;
        }
    }

    public void Play()
    {
        ThrowIfDisposed();
        if (!_hasMedia) return;
        if (_engine is PlaybackEngine.NAudio or PlaybackEngine.Libsndfile or PlaybackEngine.Ffmpeg) { _ffmpegClock?.Start(); _wasapiOutput?.Play(); }
        else _player.Play();
        _isPlaying = true;
    }

    public void Pause()
    {
        ThrowIfDisposed();
        if (!_hasMedia) return;
        if (_engine is PlaybackEngine.NAudio or PlaybackEngine.Libsndfile or PlaybackEngine.Ffmpeg) { _ffmpegClock?.Stop(); _wasapiOutput?.Pause(); }
        else _player.Pause();
        _isPlaying = false;
    }

    public async Task FadeOutAndStopAsync(TimeSpan duration, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!_hasMedia || !_isPlaying || duration <= TimeSpan.Zero)
        {
            Stop("transition-no-fade");
            return;
        }

        StopWindowsMediaPlayerFadeTimerPreservingGain();
        var startGain = _engine == PlaybackEngine.WindowsMediaPlayer ? _wmpFadeGain : _fallbackFadeGain;
        var clock = Stopwatch.StartNew();
        AppDiagnostics.LogEvent("AVP-1200", "Track transition fade-out started.",
            $"Engine={_engine}; DurationMs={duration.TotalMilliseconds:F0}; File={Path.GetFileName(_currentFilePath)}");

        try
        {
            while (clock.Elapsed < duration)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var gain = startGain * (1d - Math.Clamp(clock.Elapsed.TotalMilliseconds / duration.TotalMilliseconds, 0d, 1d));
                if (_engine == PlaybackEngine.WindowsMediaPlayer)
                {
                    _wmpFadeGain = gain;
                    _player.Volume = _targetVolume * gain;
                }
                else
                {
                    _fallbackFadeGain = gain;
                    if (_wasapiOutput is not null) _wasapiOutput.Volume = (float)(_targetVolume * gain);
                }
                await Task.Delay(8, cancellationToken).ConfigureAwait(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (_engine == PlaybackEngine.WindowsMediaPlayer)
            {
                _wmpFadeGain = 0;
                _player.Volume = 0;
            }
            else
            {
                _fallbackFadeGain = 0;
                if (_wasapiOutput is not null) _wasapiOutput.Volume = 0;
            }
            AppDiagnostics.LogEvent("AVP-1201", "Track transition fade-out completed.",
                $"Engine={_engine}; ElapsedMs={clock.Elapsed.TotalMilliseconds:F0}; File={Path.GetFileName(_currentFilePath)}");
            Stop("track-transition-complete");
        }
        catch (OperationCanceledException)
        {
            AppDiagnostics.LogEvent("AVP-1202", "Track transition fade-out superseded.",
                $"Engine={_engine}; ElapsedMs={clock.Elapsed.TotalMilliseconds:F0}; File={Path.GetFileName(_currentFilePath)}");
            throw;
        }
    }

    public void Stop(string reason = "stop")
    {
        if (_disposed) return;
        var finalPosition = Position;
        _playbackDiagnostics?.End(reason, finalPosition);
        _playbackDiagnostics = null;
        ReplaceMediaPlayer();
        ReleaseFallback();
        _engine = PlaybackEngine.None;
        _hasMedia = false;
        _isPlaying = false;
        _isOpening = false;
        _duration = TimeSpan.Zero;
        LogPlaybackMemorySnapshot("playback-stopped");
    }

    public void Seek(TimeSpan position)
    {
        ThrowIfDisposed();
        if (!_hasMedia) return;
        var target = position < TimeSpan.Zero ? TimeSpan.Zero :
            _duration > TimeSpan.Zero && position > _duration ? _duration : position;
        if (_engine == PlaybackEngine.NAudio && _decoderReader is not null)
            _decoderReader.CurrentTime = target;
        else if (_engine == PlaybackEngine.Libsndfile && _soundFileReader is not null)
            _soundFileReader.CurrentTime = target;
        else if (_engine == PlaybackEngine.Ffmpeg)
            RestartFfmpegAt(target);
        else
            _player.Position = target;
        _playbackDiagnostics?.Record("AVP-1306", "Playback seek requested.", $"RequestedPositionMs={target.TotalMilliseconds:F0}; Engine={_engine}");
    }

    private bool TryOpenNativeDecoder(string path)
    {
        Exception? lastFailure = null;
        foreach (var decoder in PlaybackDecoderPolicy.GetPreferredDecoders(Path.GetExtension(path)))
        {
            WaveStream? reader = null;
            WasapiPlayer? output = null;
            try
            {
                reader = decoder switch
                {
                    PlaybackDecoderKind.Libsndfile => new SoundFileReader(path),
                    PlaybackDecoderKind.MediaFoundation => new MediaFoundationReader(path),
                    _ => throw new NotSupportedException($"Unknown decoder: {decoder}")
                };
                output = new WasapiPlayerBuilder().WithSharedMode().WithLatency(100).Build();
                output.Init(new DiagnosticWaveProvider(reader, _playbackDiagnostics ?? new PlaybackDiagnosticsSession(path), () => reader.CurrentTime));
                _playbackDiagnostics?.OutputInitialized("WASAPI", "Shared", 100);
                _fallbackFadeGain = 1;
                output.Volume = (float)(_targetVolume * _fallbackFadeGain);
                output.PlaybackStopped += NativeDecoder_PlaybackStopped;

                _decoderReader = reader;
                _wasapiOutput = output;
                _engine = PlaybackEngine.NAudio;
                _duration = reader.TotalTime;
                _hasMedia = true;
                _isOpening = false;
                _isPlaying = true;
                output.Play();
                LogPlaybackMemorySnapshot($"{decoder.ToString().ToLowerInvariant()}-start");
                _playbackDiagnostics?.DecoderSelected(decoder.ToString(), reader.WaveFormat.ToString(), _duration);
                AppDiagnostics.LogEvent("AVP-1140", "Native NAudio decoder started.",
                    $"Decoder={decoder}; Path={path}; Format={reader.WaveFormat}; Duration={_duration}");
                return true;
            }
            catch (Exception ex)
            {
                lastFailure = ex;
                if (output is not null)
                {
                    output.PlaybackStopped -= NativeDecoder_PlaybackStopped;
                    if (ReferenceEquals(_wasapiOutput, output)) _wasapiOutput = null;
                    try { output.Dispose(); }
                    catch (Exception disposeException)
                    {
                        AppDiagnostics.LogException("AVP-1114", "Disposing a decoder output after an unsuccessful open.", disposeException);
                    }
                }
                if (ReferenceEquals(_decoderReader, reader)) _decoderReader = null;
                if (ReferenceEquals(_soundFileReader, reader)) _soundFileReader = null;
                if (reader is not null)
                {
                    try { reader.Dispose(); }
                    catch (Exception disposeException)
                    {
                        AppDiagnostics.LogException("AVP-1144", "Disposing a decoder reader after an unsuccessful open.", disposeException);
                    }
                }
                _engine = PlaybackEngine.None;
                _hasMedia = false;
                _isPlaying = false;
                _duration = TimeSpan.Zero;
                AppDiagnostics.LogException("AVP-1141", $"{decoder} could not open '{Path.GetFileName(path)}'; trying the next decoder.", ex);
            }
        }

        if (lastFailure is not null)
            AppDiagnostics.LogEvent("AVP-1142", "Built-in decoder paths were exhausted; trying the Windows media fallback.",
                $"File={Path.GetFileName(path)}; LastFailure={lastFailure.GetType().Name}: {lastFailure.Message}");
        return false;
    }

    private void NativeDecoder_PlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (_disposed || _stoppingFallback || _engine != PlaybackEngine.NAudio) return;
        _isPlaying = false;
        if (e.Exception is not null)
        {
            AppDiagnostics.LogException("AVP-1143", "NAudio/WASAPI playback stopped with an error.", e.Exception);
            PlaybackFailed?.Invoke($"Audio playback error: {e.Exception.Message}");
        }
        else
        {
            MediaEnded?.Invoke();
        }
    }

    private void Player_MediaOpened(object? sender, EventArgs e)
    {
        if (_disposed || !ReferenceEquals(sender, _player)) return;
        try
        {
            _duration = _player.NaturalDuration.HasTimeSpan ? _player.NaturalDuration.TimeSpan : TimeSpan.Zero;
            _hasMedia = true;
            _isOpening = false;
            _engine = PlaybackEngine.WindowsMediaPlayer;
            StartWindowsMediaPlayerFadeIn();
            _player.Play();
            _isPlaying = true;
            LogPlaybackMemorySnapshot("windows-media-player-start");
            _playbackDiagnostics?.DecoderSelected("Windows Media Player", "Media Foundation", _duration);
            AppDiagnostics.LogEvent("AVP-1101", "MediaPlayer opened track.",
                $"Engine: Windows MediaPlayer; Path: {_currentFilePath}; Duration: {_duration}");
        }
        catch (Exception ex)
        {
            _hasMedia = false;
            _isOpening = false;
            _isPlaying = false;
            AppDiagnostics.LogException("AVP-1102", "Handling MediaPlayer.MediaOpened", ex);
            PlaybackFailed?.Invoke($"AVP-1102: {ex.Message}");
        }
    }

    private void Player_MediaEnded(object? sender, EventArgs e)
    {
        if (_disposed || !ReferenceEquals(sender, _player) || _engine != PlaybackEngine.WindowsMediaPlayer) return;
        _isPlaying = false;
        MediaEnded?.Invoke();
    }

    private void Player_MediaFailed(object? sender, ExceptionEventArgs e)
    {
        if (_disposed || !ReferenceEquals(sender, _player) || _engine != PlaybackEngine.WindowsMediaPlayer) return;
        var message = e.ErrorException?.Message ?? "Windows could not decode this audio file.";
        if (e.ErrorException is not null)
            AppDiagnostics.LogException("AVP-1103",
                $"Windows MediaPlayer failed; attempting libsndfile fallback. {DescribeFile(_currentFilePath)}; " +
                $"HRESULT: 0x{e.ErrorException.HResult:X8}", e.ErrorException);
        else
            AppDiagnostics.LogEvent("AVP-1103", "MediaPlayer failed; attempting libsndfile fallback.",
                $"{message}; {DescribeFile(_currentFilePath)}");
        TryOpenLibsndfileFallback(message);
    }

    private void TryOpenLibsndfileFallback(string primaryFailure)
    {
        if (_disposed || string.IsNullOrWhiteSpace(_currentFilePath)) return;
        _isOpening = true;
        _hasMedia = false;
        _isPlaying = false;
        _player.Stop();
        _player.Close();

        try
        {
            var reader = new SoundFileReader(_currentFilePath);
            var output = new WasapiPlayerBuilder().WithSharedMode().WithLatency(100).Build();
            try
            {
                output.Init(new DiagnosticWaveProvider(new FloatFadeInWaveProvider(reader, TimeSpan.FromMilliseconds(15)), _playbackDiagnostics ?? new PlaybackDiagnosticsSession(_currentFilePath), () => reader.CurrentTime));
                _playbackDiagnostics?.OutputInitialized("WASAPI", "Shared", 100);
                _fallbackFadeGain = 1;
                output.Volume = (float)(_targetVolume * _fallbackFadeGain);
                output.PlaybackStopped += Fallback_PlaybackStopped;
                _soundFileReader = reader;
                _wasapiOutput = output;
                _engine = PlaybackEngine.Libsndfile;
                _duration = reader.TotalTime;
                _hasMedia = true;
                _isOpening = false;
                _isPlaying = true;
                output.Play();
                LogPlaybackMemorySnapshot("libsndfile-start");
                AppDiagnostics.LogEvent("AVP-1110", "Fallback decoder started.",
                    $"Engine: libsndfile via NAudio; Path: {_currentFilePath}; Format: {reader.WaveFormat}; " +
                    $"Duration: {_duration}; Primary failure: {primaryFailure}");
            }
            catch
            {
                output.PlaybackStopped -= Fallback_PlaybackStopped;
                if (ReferenceEquals(_wasapiOutput, output)) _wasapiOutput = null;
                if (ReferenceEquals(_soundFileReader, reader)) _soundFileReader = null;
                try { output.Dispose(); }
                catch (Exception disposeException)
                {
                    AppDiagnostics.LogException("AVP-1114", "Disposing a failed libsndfile output.", disposeException);
                }
                try { reader.Dispose(); }
                catch (Exception disposeException)
                {
                    AppDiagnostics.LogException("AVP-1115", "Disposing a failed libsndfile reader.", disposeException);
                }
                throw;
            }
        }
        catch (Exception fallbackException)
        {
            _isOpening = false;
            _hasMedia = false;
            _isPlaying = false;
            _engine = PlaybackEngine.None;
            AppDiagnostics.LogException("AVP-1111", "libsndfile fallback failed; checking FFmpeg.", fallbackException);
            TryOpenFfmpegFallback(primaryFailure, fallbackException);
        }
    }

    private void TryOpenFfmpegFallback(string primaryFailure, Exception libsndfileFailure)
    {
        var executable = DetectedFfmpegPath;
        if (_disposed || string.IsNullOrWhiteSpace(_currentFilePath) || executable is null)
        {
            _isOpening = false;
            AppDiagnostics.LogEvent("AVP-1120", "FFmpeg fallback skipped.", executable is null ? "ffmpeg.exe was not found on PATH." : "Playback is no longer active.");
            PlaybackFailed?.Invoke($"Windows MediaPlayer: {primaryFailure}\nlibsndfile: {libsndfileFailure.Message}");
            return;
        }
        try
        {
            _duration = TimeSpan.Zero;
            StartFfmpegProcess(executable, TimeSpan.Zero);
            var output = new WasapiPlayerBuilder().WithSharedMode().WithLatency(100).Build();
            try
            {
                output.Init(new DiagnosticWaveProvider(_ffmpegProvider!, _playbackDiagnostics ?? new PlaybackDiagnosticsSession(_currentFilePath), () => _ffmpegPositionOffset + (_ffmpegClock?.Elapsed ?? TimeSpan.Zero)));
                _playbackDiagnostics?.OutputInitialized("WASAPI", "Shared", 100);
                _fallbackFadeGain = 1;
                output.Volume = (float)(_targetVolume * _fallbackFadeGain);
                output.PlaybackStopped += Ffmpeg_PlaybackStopped;
                _wasapiOutput = output;
                _engine = PlaybackEngine.Ffmpeg;
                _hasMedia = true;
                _isOpening = false;
                _isPlaying = true;
                _ffmpegClock = Stopwatch.StartNew();
                output.Play();
                LogPlaybackMemorySnapshot("ffmpeg-start");
                AppDiagnostics.LogEvent("AVP-1121", "FFmpeg fallback started.", $"Executable: {executable}; File: {_currentFilePath}; Output: 48000 Hz stereo float PCM.");
            }
            catch
            {
                output.PlaybackStopped -= Ffmpeg_PlaybackStopped;
                if (ReferenceEquals(_wasapiOutput, output)) _wasapiOutput = null;
                try { output.Dispose(); }
                catch (Exception disposeException)
                {
                    AppDiagnostics.LogException("AVP-1114", "Disposing a failed FFmpeg output.", disposeException);
                }
                ReleaseFfmpegProcess();
                throw;
            }
        }
        catch (Exception ex)
        {
            _isOpening = false; _hasMedia = false; _isPlaying = false; _engine = PlaybackEngine.None;
            AppDiagnostics.LogException("AVP-1122", "FFmpeg fallback failed.", new AggregateException("All available decoders failed.", libsndfileFailure, ex));
            PlaybackFailed?.Invoke($"Windows MediaPlayer: {primaryFailure}\nlibsndfile: {libsndfileFailure.Message}\nFFmpeg: {ex.Message}");
        }
    }

    private void StartFfmpegProcess(string executable, TimeSpan seek)
    {
        ReleaseFfmpegProcess();
        var start = new ProcessStartInfo { FileName = executable, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-nostdin"); start.ArgumentList.Add("-hide_banner"); start.ArgumentList.Add("-loglevel"); start.ArgumentList.Add("info"); start.ArgumentList.Add("-nostats");
        if (seek > TimeSpan.Zero) { start.ArgumentList.Add("-ss"); start.ArgumentList.Add(seek.TotalSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)); }
        start.ArgumentList.Add("-i"); start.ArgumentList.Add(_currentFilePath!);
        start.ArgumentList.Add("-map"); start.ArgumentList.Add("0:a:0"); start.ArgumentList.Add("-vn"); start.ArgumentList.Add("-sn"); start.ArgumentList.Add("-dn");
        start.ArgumentList.Add("-ac"); start.ArgumentList.Add("2"); start.ArgumentList.Add("-ar"); start.ArgumentList.Add("48000");
        start.ArgumentList.Add("-f"); start.ArgumentList.Add("f32le"); start.ArgumentList.Add("-acodec"); start.ArgumentList.Add("pcm_f32le"); start.ArgumentList.Add("pipe:1");
        var process = new Process { StartInfo = start };
        _ffmpegErrorHandler = FfmpegProcess_ErrorDataReceived;
        process.ErrorDataReceived += _ffmpegErrorHandler;
        try
        {
            if (!process.Start())
                throw new InvalidOperationException("The detected FFmpeg executable could not be started.");
            _ffmpegProcess = process;
            _ffmpegPositionOffset = seek;
            _ffmpegClock = new Stopwatch();
            _ffmpegProvider = new FfmpegWaveProvider(process.StandardOutput.BaseStream,
                WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), fadeInDuration: TimeSpan.FromMilliseconds(15));
            process.BeginErrorReadLine();
        }
        catch
        {
            process.ErrorDataReceived -= _ffmpegErrorHandler;
            _ffmpegErrorHandler = null;
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            process.Dispose();
            throw;
        }
    }

    private void RestartFfmpegAt(TimeSpan target)
    {
        if (DetectedFfmpegPath is null || _currentFilePath is null) return;

        var resume = _isPlaying;
        WasapiPlayer? replacementOutput = null;
        _stoppingFallback = true;
        try
        {
            var previousOutput = _wasapiOutput;
            _wasapiOutput = null;
            if (previousOutput is not null)
            {
                previousOutput.PlaybackStopped -= Ffmpeg_PlaybackStopped;
                try { previousOutput.Stop(); }
                finally { previousOutput.Dispose(); }
            }

            ReleaseFfmpegProcess();
            StartFfmpegProcess(DetectedFfmpegPath, target);
            replacementOutput = new WasapiPlayerBuilder().WithSharedMode().WithLatency(100).Build();
            replacementOutput.Init(_ffmpegProvider!);
            _fallbackFadeGain = 1;
            replacementOutput.Volume = (float)(_targetVolume * _fallbackFadeGain);
            replacementOutput.PlaybackStopped += Ffmpeg_PlaybackStopped;

            _wasapiOutput = replacementOutput;
            replacementOutput = null;
            _ffmpegClock ??= new Stopwatch();
            if (resume)
            {
                _ffmpegClock.Start();
                _wasapiOutput.Play();
            }
            _hasMedia = true;
            _isPlaying = resume;
        }
        catch (Exception ex)
        {
            if (replacementOutput is not null)
            {
                replacementOutput.PlaybackStopped -= Ffmpeg_PlaybackStopped;
                try { replacementOutput.Stop(); } catch { }
                try { replacementOutput.Dispose(); } catch { }
            }

            _wasapiOutput = null;
            ReleaseFfmpegProcess();
            _hasMedia = false;
            _isPlaying = false;
            _engine = PlaybackEngine.None;
            _duration = TimeSpan.Zero;
            AppDiagnostics.LogException("AVP-1124", "FFmpeg seek failed; released the failed replacement stream.", ex);
            PlaybackFailed?.Invoke($"FFmpeg seek failed: {ex.Message}");
        }
        finally
        {
            _stoppingFallback = false;
        }
    }

    private void Ffmpeg_PlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (_disposed || _stoppingFallback || _engine != PlaybackEngine.Ffmpeg) return;
        _isPlaying = false; _ffmpegClock?.Stop();
        if (e.Exception is not null) { AppDiagnostics.LogException("AVP-1125", "FFmpeg output stopped with an error.", e.Exception); PlaybackFailed?.Invoke($"FFmpeg playback error: {e.Exception.Message}"); }
        else MediaEnded?.Invoke();
    }

    private void LogPlaybackMemorySnapshot(string phase)
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            process.Refresh();
            var child = "none";
            if (_ffmpegProcess is not null)
            {
                try
                {
                    _ffmpegProcess.Refresh();
                    child = $"pid={_ffmpegProcess.Id};workingSetMB={_ffmpegProcess.WorkingSet64 / 1048576d:F1};privateMB={_ffmpegProcess.PrivateMemorySize64 / 1048576d:F1};cpuMs={_ffmpegProcess.TotalProcessorTime.TotalMilliseconds:F0}";
                }
                catch (Exception ex) { child = $"unavailable={ex.GetType().Name}"; }
            }
            AppDiagnostics.LogEvent("AVP-1130", "Playback resource snapshot",
                $"Phase={phase};Engine={_engine};AppWorkingSetMB={process.WorkingSet64 / 1048576d:F1};" +
                $"AppPrivateMB={process.PrivateMemorySize64 / 1048576d:F1};ManagedHeapMB={GC.GetTotalMemory(false) / 1048576d:F1};" +
                $"Threads={process.Threads.Count};Handles={process.HandleCount};FFmpeg={child}");
        }
        catch (Exception ex) { AppDiagnostics.LogException("AVP-1131", $"Capturing playback resources ({phase})", ex); }
    }
    private static string? FindFfmpegOnPath()
    {
        var value = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(value)) return null;
        foreach (var dir in value.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try { var candidate = Path.Combine(dir.Trim('"'), "ffmpeg.exe"); if (File.Exists(candidate)) return Path.GetFullPath(candidate); }
            catch { }
        }
        return null;
    }

    private void FfmpegProcess_ErrorDataReceived(object sender, DataReceivedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Data)) return;
        var match = Regex.Match(e.Data, @"Duration:\s*(\d{2}):(\d{2}):(\d{2}(?:\.\d+)?)");
        if (match.Success && double.TryParse(match.Groups[3].Value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var seconds))
        {
            var hours = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var minutes = int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            _duration = TimeSpan.FromHours(hours) + TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds);
            AppDiagnostics.LogEvent("AVP-1126", "FFmpeg duration detected.",
                $"Duration: {_duration}; File: {_currentFilePath}");
        }
        AppDiagnostics.LogEvent("AVP-1123", "FFmpeg decoder message.", e.Data);
    }

    private void ReleaseFfmpegProcess()
    {
        _ffmpegClock?.Stop();
        _ffmpegClock = null;

        var provider = _ffmpegProvider;
        _ffmpegProvider = null;
        try { provider?.Dispose(); }
        catch (Exception ex) { AppDiagnostics.LogException("AVP-1129", "Disposing the FFmpeg PCM stream.", ex); }

        var process = _ffmpegProcess;
        _ffmpegProcess = null;
        if (process is null) return;

        var processId = -1;
        try
        {
            try { processId = process.Id; } catch { }
            if (_ffmpegErrorHandler is not null)
                process.ErrorDataReceived -= _ffmpegErrorHandler;
            try { process.CancelErrorRead(); } catch (InvalidOperationException) { }

            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    if (!process.WaitForExit(1500) && !process.HasExited)
                        AppDiagnostics.LogEvent("AVP-1128", "FFmpeg process did not exit within the cleanup timeout.",
                            $"PID={processId}; TimeoutMs=1500; TreeKillRequested=true");
                }
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception ex)
            {
                AppDiagnostics.LogException("AVP-1127", $"Stopping FFmpeg process PID={processId}.", ex);
            }
            catch (Exception ex)
            {
                AppDiagnostics.LogException("AVP-1127", $"Verifying FFmpeg process cleanup PID={processId}.", ex);
            }

            try { process.StandardOutput.BaseStream.Dispose(); } catch (Exception) { }
            try { process.StandardError.Dispose(); } catch (Exception) { }
        }
        finally
        {
            _ffmpegErrorHandler = null;
            try { process.Dispose(); }
            catch (Exception ex) { AppDiagnostics.LogException("AVP-1129", "Disposing the FFmpeg process handle.", ex); }
        }
    }

    private sealed class FloatFadeInWaveProvider : IWaveProvider
    {
        private readonly IWaveProvider _source;
        private readonly long _fadeInFramesTotal;
        private long _fadeInFramesRemaining;

        public FloatFadeInWaveProvider(IWaveProvider source, TimeSpan fadeInDuration)
        {
            var format = source.WaveFormat;
            if (format.Encoding != WaveFormatEncoding.IeeeFloat || format.BitsPerSample != 32)
                throw new ArgumentException("The fade provider requires 32-bit float PCM.", nameof(source));

            _source = source;
            WaveFormat = format;
            _fadeInFramesTotal = Math.Max(1, (long)Math.Ceiling(fadeInDuration.TotalSeconds * format.SampleRate));
            _fadeInFramesRemaining = _fadeInFramesTotal;
        }

        public WaveFormat WaveFormat { get; }

        public int Read(byte[] buffer, int offset, int count)
        {
            var read = _source.Read(buffer.AsSpan(offset, count));
            ApplyFade(buffer.AsSpan(offset, read));
            return read;
        }

        public int Read(Span<byte> buffer)
        {
            var read = _source.Read(buffer);
            ApplyFade(buffer[..read]);
            return read;
        }

        private void ApplyFade(Span<byte> bytes)
        {
            var sampleCount = bytes.Length / sizeof(float);
            var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes[..(sampleCount * sizeof(float))]);
            var channels = Math.Max(1, WaveFormat.Channels);
            for (var i = 0; i < samples.Length && _fadeInFramesRemaining > 0; i++)
            {
                var frame = _fadeInFramesTotal - _fadeInFramesRemaining;
                samples[i] *= (float)Math.Clamp((double)frame / _fadeInFramesTotal, 0d, 1d);
                if ((i + 1) % channels == 0) _fadeInFramesRemaining--;
            }
        }
    }

    private sealed class FfmpegWaveProvider : IWaveProvider, IDisposable
    {
        private Stream? _stream;
        private long _fadeInFramesRemaining;
        private readonly long _fadeInFramesTotal;

        public FfmpegWaveProvider(Stream stream, WaveFormat format, TimeSpan fadeInDuration)
        {
            if (format.Encoding != WaveFormatEncoding.IeeeFloat || format.BitsPerSample != 32)
                throw new ArgumentException("The FFmpeg fade provider requires 32-bit float PCM.", nameof(format));
            _stream = stream;
            WaveFormat = format;
            _fadeInFramesTotal = Math.Max(1, (long)Math.Ceiling(fadeInDuration.TotalSeconds * format.SampleRate));
            _fadeInFramesRemaining = _fadeInFramesTotal;
        }

        public WaveFormat WaveFormat { get; }

        public int Read(byte[] buffer, int offset, int count)
        {
            var read = (_stream ?? Stream.Null).Read(buffer, offset, count);
            ApplyFade(buffer.AsSpan(offset, read));
            return read;
        }

        public int Read(Span<byte> buffer)
        {
            var read = (_stream ?? Stream.Null).Read(buffer);
            ApplyFade(buffer[..read]);
            return read;
        }

        private void ApplyFade(Span<byte> bytes)
        {
            var sampleCount = bytes.Length / sizeof(float);
            var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes[..(sampleCount * sizeof(float))]);
            var channels = Math.Max(1, WaveFormat.Channels);
            for (var i = 0; i < samples.Length; i++)
            {
                if (_fadeInFramesRemaining <= 0) break;
                var frame = _fadeInFramesTotal - _fadeInFramesRemaining;
                var gain = Math.Clamp((double)frame / _fadeInFramesTotal, 0d, 1d);
                samples[i] *= (float)gain;
                if ((i + 1) % channels == 0) _fadeInFramesRemaining--;
            }
        }

        public void Dispose()
        {
            var stream = Interlocked.Exchange(ref _stream, null);
            stream?.Dispose();
        }
    }

    private void Fallback_PlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (_disposed || _stoppingFallback || _engine != PlaybackEngine.Libsndfile) return;
        _isPlaying = false;
        if (e.Exception is not null)
        {
            AppDiagnostics.LogException("AVP-1112", "libsndfile audio output stopped with an error.", e.Exception);
            PlaybackFailed?.Invoke($"libsndfile playback error: {e.Exception.Message}");
        }
        else
        {
            MediaEnded?.Invoke();
        }
    }

    private void ReleaseFallback()
    {
        var output = _wasapiOutput;
        var reader = _soundFileReader;
        var decoderReader = _decoderReader;
        var ffmpegActive = _engine == PlaybackEngine.Ffmpeg;
        _wasapiOutput = null;
        _soundFileReader = null;
        _decoderReader = null;

        if (output is not null)
        {
            _stoppingFallback = true;
            output.PlaybackStopped -= Fallback_PlaybackStopped;
            output.PlaybackStopped -= Ffmpeg_PlaybackStopped;
            output.PlaybackStopped -= NativeDecoder_PlaybackStopped;
            try
            {
                try { output.Stop(); }
                catch (Exception ex) { AppDiagnostics.LogException("AVP-1113", "Stopping fallback output.", ex); }
            }
            finally
            {
                try { output.Dispose(); }
                catch (Exception ex) { AppDiagnostics.LogException("AVP-1114", "Disposing fallback output.", ex); }
                _stoppingFallback = false;
            }
        }

        try { reader?.Dispose(); }
        catch (Exception ex) { AppDiagnostics.LogException("AVP-1115", "Disposing libsndfile reader.", ex); }
        try { decoderReader?.Dispose(); }
        catch (Exception ex) { AppDiagnostics.LogException("AVP-1144", "Disposing the active NAudio decoder reader.", ex); }

        if (ffmpegActive) ReleaseFfmpegProcess();
    }

    private static string DescribeFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "File path: <not set>";
        try
        {
            var fullPath = Path.GetFullPath(path);
            var exists = File.Exists(fullPath);
            var directory = Path.GetDirectoryName(fullPath);
            var directoryExists = !string.IsNullOrEmpty(directory) && Directory.Exists(directory);
            if (!exists)
                return $"Full path: {fullPath}; Exists: false; Parent directory exists: {directoryExists}; Extension: {Path.GetExtension(fullPath)}";
            var info = new FileInfo(fullPath);
            return $"Full path: {fullPath}; Exists: true; Length: {info.Length} bytes; Extension: {info.Extension}; " +
                   $"LastWriteUtc: {info.LastWriteTimeUtc:O}; Parent directory exists: {directoryExists}";
        }
        catch (Exception ex)
        {
            return $"Path: {path}; File inspection failed: {ex.GetType().FullName}: {ex.Message}; HRESULT: 0x{ex.HResult:X8}";
        }
    }

    private void StartWindowsMediaPlayerFadeIn()
    {
        CancelWindowsMediaPlayerFade();
        _wmpFadeGain = 0;
        _player.Volume = 0;
        _wmpFadeClock = Stopwatch.StartNew();
        _wmpFadeTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(10)
        };
        _wmpFadeTimer.Tick += WindowsMediaPlayerFade_Tick;
        _wmpFadeTimer.Start();
    }

    private void WindowsMediaPlayerFade_Tick(object? sender, EventArgs e)
    {
        var elapsed = _wmpFadeClock?.Elapsed ?? TimeSpan.FromMilliseconds(120);
        _wmpFadeGain = Math.Clamp(elapsed.TotalMilliseconds / 120d, 0d, 1d);
        _player.Volume = _targetVolume * _wmpFadeGain;
        if (_wmpFadeGain >= 1) CancelWindowsMediaPlayerFade();
    }

    private void StopWindowsMediaPlayerFadeTimerPreservingGain()
    {
        if (_wmpFadeTimer is not null)
        {
            _wmpFadeTimer.Stop();
            _wmpFadeTimer.Tick -= WindowsMediaPlayerFade_Tick;
            _wmpFadeTimer = null;
        }
        _wmpFadeClock?.Stop();
        _wmpFadeClock = null;
    }

    private void CancelWindowsMediaPlayerFade()
    {
        if (_wmpFadeTimer is not null)
        {
            _wmpFadeTimer.Stop();
            _wmpFadeTimer.Tick -= WindowsMediaPlayerFade_Tick;
            _wmpFadeTimer = null;
        }
        _wmpFadeClock?.Stop();
        _wmpFadeClock = null;
        _wmpFadeGain = 1;
        if (!_disposed) _player.Volume = _targetVolume;
    }

    private void AttachMediaPlayer(MediaPlayer player)
    {
        player.MediaOpened += Player_MediaOpened;
        player.MediaEnded += Player_MediaEnded;
        player.MediaFailed += Player_MediaFailed;
    }

    private void DetachMediaPlayer(MediaPlayer player)
    {
        player.MediaOpened -= Player_MediaOpened;
        player.MediaEnded -= Player_MediaEnded;
        player.MediaFailed -= Player_MediaFailed;
    }

    private void ReplaceMediaPlayer()
    {
        CancelWindowsMediaPlayerFade();
        var previous = _player;
        DetachMediaPlayer(previous);
        try { previous.Stop(); } catch { }
        try { previous.Close(); } catch { }
        _player = new MediaPlayer { Volume = _targetVolume };
        AttachMediaPlayer(_player);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
        DetachMediaPlayer(_player);
        try { _player.Close(); }
        catch (Exception ex) { AppDiagnostics.LogException("AVO-0002", "Closing the final media player during disposal.", ex); }
        ReleaseFfmpegProcess();
    }
}