using System.IO;
using System.Windows.Media;
using NAudio.CoreAudioApi;
using NAudio.SoundFile;
using NAudio.Wave;

namespace Avero.Services;

public sealed class PlaybackService : IDisposable
{
    private readonly MediaPlayer _player = new();
    private SoundFileReader? _soundFileReader;
    private WasapiPlayer? _wasapiOutput;
    private bool _disposed;
    private bool _hasMedia;
    private bool _isPlaying;
    private bool _isOpening;
    private bool _stoppingFallback;
    private TimeSpan _duration;
    private string? _currentFilePath;
    private PlaybackEngine _engine;

    private enum PlaybackEngine { None, WindowsMediaPlayer, Libsndfile }

    public event Action? MediaEnded;
    public event Action<string>? PlaybackFailed;

    public bool HasMedia => _hasMedia;
    public bool IsPlaying => _isPlaying;
    public bool IsOpening => _isOpening;
    public TimeSpan Position => !_hasMedia ? TimeSpan.Zero :
        _engine == PlaybackEngine.Libsndfile ? _soundFileReader?.CurrentTime ?? TimeSpan.Zero : _player.Position;
    public TimeSpan Duration => _duration;
    public double Volume
    {
        get => _engine == PlaybackEngine.Libsndfile ? _wasapiOutput?.Volume ?? 0.7f : _player.Volume;
        set
        {
            var volume = (float)Math.Clamp(value, 0, 1);
            _player.Volume = volume;
            if (_wasapiOutput is not null) _wasapiOutput.Volume = volume;
        }
    }

    public PlaybackService()
    {
        _player.MediaOpened += Player_MediaOpened;
        _player.MediaEnded += Player_MediaEnded;
        _player.MediaFailed += Player_MediaFailed;
        _player.Volume = 0.7;
    }

    public void Open(string filePath)
    {
        ThrowIfDisposed();
        if (!File.Exists(filePath))
            throw new FileNotFoundException("The audio file could not be found.", filePath);

        ReleaseFallback();
        _isPlaying = false;
        _hasMedia = false;
        _isOpening = true;
        _duration = TimeSpan.Zero;
        _engine = PlaybackEngine.WindowsMediaPlayer;
        _currentFilePath = Path.GetFullPath(filePath);
        AppDiagnostics.LogEvent("AVP-1104", "Preflight before MediaPlayer.Open.", DescribeFile(_currentFilePath));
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
        if (_engine == PlaybackEngine.Libsndfile) _wasapiOutput?.Play();
        else _player.Play();
        _isPlaying = true;
    }

    public void Pause()
    {
        ThrowIfDisposed();
        if (!_hasMedia) return;
        if (_engine == PlaybackEngine.Libsndfile) _wasapiOutput?.Pause();
        else _player.Pause();
        _isPlaying = false;
    }

    public void Stop()
    {
        if (_disposed) return;
        _player.Stop();
        _player.Close();
        ReleaseFallback();
        _engine = PlaybackEngine.None;
        _hasMedia = false;
        _isPlaying = false;
        _isOpening = false;
        _duration = TimeSpan.Zero;
    }

    public void Seek(TimeSpan position)
    {
        ThrowIfDisposed();
        if (!_hasMedia) return;
        var target = position < TimeSpan.Zero ? TimeSpan.Zero :
            _duration > TimeSpan.Zero && position > _duration ? _duration : position;
        if (_engine == PlaybackEngine.Libsndfile && _soundFileReader is not null)
            _soundFileReader.CurrentTime = target;
        else
            _player.Position = target;
    }

    private void Player_MediaOpened(object? sender, EventArgs e)
    {
        if (_disposed) return;
        try
        {
            _duration = _player.NaturalDuration.HasTimeSpan ? _player.NaturalDuration.TimeSpan : TimeSpan.Zero;
            _hasMedia = true;
            _isOpening = false;
            _engine = PlaybackEngine.WindowsMediaPlayer;
            _player.Play();
            _isPlaying = true;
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
        if (_disposed || _engine != PlaybackEngine.WindowsMediaPlayer) return;
        _isPlaying = false;
        MediaEnded?.Invoke();
    }

    private void Player_MediaFailed(object? sender, ExceptionEventArgs e)
    {
        if (_disposed || _engine != PlaybackEngine.WindowsMediaPlayer) return;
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
                output.Init(reader);
                output.Volume = (float)Math.Clamp(_player.Volume, 0, 1);
                output.PlaybackStopped += Fallback_PlaybackStopped;
                _soundFileReader = reader;
                _wasapiOutput = output;
                _engine = PlaybackEngine.Libsndfile;
                _duration = reader.TotalTime;
                _hasMedia = true;
                _isOpening = false;
                _isPlaying = true;
                output.Play();
                AppDiagnostics.LogEvent("AVP-1110", "Fallback decoder started.",
                    $"Engine: libsndfile via NAudio; Path: {_currentFilePath}; Format: {reader.WaveFormat}; " +
                    $"Duration: {_duration}; Primary failure: {primaryFailure}");
            }
            catch
            {
                output.Dispose();
                reader.Dispose();
                throw;
            }
        }
        catch (Exception fallbackException)
        {
            _isOpening = false;
            _hasMedia = false;
            _isPlaying = false;
            _engine = PlaybackEngine.None;
            AppDiagnostics.LogException("AVP-1111", "libsndfile fallback failed.",
                new AggregateException("Both Windows MediaPlayer and libsndfile failed.", fallbackException));
            PlaybackFailed?.Invoke($"Windows MediaPlayer: {primaryFailure}\nlibsndfile fallback: {fallbackException.Message}");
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
        _wasapiOutput = null;
        _soundFileReader = null;
        if (output is not null)
        {
            _stoppingFallback = true;
            output.PlaybackStopped -= Fallback_PlaybackStopped;
            try { output.Stop(); } catch (Exception ex) { AppDiagnostics.LogException("AVP-1113", "Stopping fallback output.", ex); }
            output.Dispose();
            _stoppingFallback = false;
        }
        reader?.Dispose();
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

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
        _player.MediaOpened -= Player_MediaOpened;
        _player.MediaEnded -= Player_MediaEnded;
        _player.MediaFailed -= Player_MediaFailed;
    }
}