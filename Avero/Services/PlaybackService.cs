using System.IO;
using System.Windows.Media;

namespace Avero.Services;

public sealed class PlaybackService : IDisposable
{
    private readonly MediaPlayer _player = new();
    private bool _disposed;
    private bool _hasMedia;
    private bool _isPlaying;
    private bool _isOpening;
    private TimeSpan _duration;
    private string? _currentFilePath;

    public event Action? MediaEnded;
    public event Action<string>? PlaybackFailed;

    public bool HasMedia => _hasMedia;
    public bool IsPlaying => _isPlaying;
    public bool IsOpening => _isOpening;
    public TimeSpan Position => _hasMedia ? _player.Position : TimeSpan.Zero;
    public TimeSpan Duration => _duration;
    public double Volume
    {
        get => _player.Volume;
        set => _player.Volume = Math.Clamp(value, 0, 1);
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

        _isPlaying = false;
        _hasMedia = false;
        _isOpening = true;
        _duration = TimeSpan.Zero;
        _currentFilePath = Path.GetFullPath(filePath);
        AppDiagnostics.LogEvent("AVP-1104", "Preflight before MediaPlayer.Open.",
            DescribeFile(_currentFilePath));
        _player.Stop();
        _player.Close();
        try
        {
            var mediaUri = new Uri(_currentFilePath, UriKind.Absolute);
            AppDiagnostics.LogEvent("AVP-1105", "Calling MediaPlayer.Open.",
                $"Path: {_currentFilePath}; URI: {mediaUri.AbsoluteUri}; URI scheme: {mediaUri.Scheme}; " +
                $"Exists: {File.Exists(_currentFilePath)}; Thread: {Environment.CurrentManagedThreadId}");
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
        _player.Play();
        _isPlaying = true;
    }

    public void Pause()
    {
        ThrowIfDisposed();
        if (!_hasMedia) return;
        _player.Pause();
        _isPlaying = false;
    }

    public void Stop()
    {
        if (_disposed) return;
        _player.Stop();
        _player.Close();
        _hasMedia = false;
        _isPlaying = false;
        _isOpening = false;
        _duration = TimeSpan.Zero;
    }

    public void Seek(TimeSpan position)
    {
        ThrowIfDisposed();
        if (!_hasMedia) return;
        _player.Position = position < TimeSpan.Zero ? TimeSpan.Zero :
            _duration > TimeSpan.Zero && position > _duration ? _duration : position;
    }

    private void Player_MediaOpened(object? sender, EventArgs e)
    {
        if (_disposed) return;
        try
        {
            _duration = _player.NaturalDuration.HasTimeSpan ? _player.NaturalDuration.TimeSpan : TimeSpan.Zero;
            _hasMedia = true;
            _isOpening = false;
            _player.Play();
            _isPlaying = true;
            AppDiagnostics.LogEvent("AVP-1101", "MediaPlayer reported media opened.",
                $"Path: {_currentFilePath}; Duration: {_duration}; HasTimeSpan: {_player.NaturalDuration.HasTimeSpan}; " +
                $"NaturalDuration: {_player.NaturalDuration}; Thread: {Environment.CurrentManagedThreadId}");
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
        if (_disposed) return;
        _isPlaying = false;
        MediaEnded?.Invoke();
    }

    private void Player_MediaFailed(object? sender, ExceptionEventArgs e)
    {
        if (_disposed) return;
        _hasMedia = false;
        _isPlaying = false;
        _isOpening = false;
        var message = e.ErrorException?.Message ?? "Windows could not decode this audio file.";
        if (e.ErrorException is not null)
            AppDiagnostics.LogException("AVP-1103",
                $"Windows MediaPlayer reported a media failure. {DescribeFile(_currentFilePath)}; " +
                $"HRESULT: 0x{e.ErrorException.HResult:X8}; Thread: {Environment.CurrentManagedThreadId}",
                e.ErrorException);
        else
            AppDiagnostics.LogEvent("AVP-1103", message,
                $"{DescribeFile(_currentFilePath)}; Exception: <none>; Thread: {Environment.CurrentManagedThreadId}");
        PlaybackFailed?.Invoke($"AVP-1103: {message}");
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
                return $"Full path: {fullPath}; Exists: false; Parent directory exists: {directoryExists}; " +
                       $"Extension: {Path.GetExtension(fullPath)}";

            var info = new FileInfo(fullPath);
            return $"Full path: {fullPath}; Exists: true; Length: {info.Length} bytes; " +
                   $"Extension: {info.Extension}; Attributes: {info.Attributes}; " +
                   $"LastWriteUtc: {info.LastWriteTimeUtc:O}; Parent directory exists: {directoryExists}";
        }
        catch (Exception ex)
        {
            return $"Path: {path}; File inspection failed: {ex.GetType().FullName}: {ex.Message}; " +
                   $"HRESULT: 0x{ex.HResult:X8}";
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _player.MediaOpened -= Player_MediaOpened;
        _player.MediaEnded -= Player_MediaEnded;
        _player.MediaFailed -= Player_MediaFailed;
        _player.Stop();
        _player.Close();
    }
}