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
        _player.Stop();
        _player.Close();
        try
        {
            _player.Open(new Uri(Path.GetFullPath(filePath), UriKind.Absolute));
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
                $"Duration: {_duration}; HasTimeSpan: {_player.NaturalDuration.HasTimeSpan}");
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
            AppDiagnostics.LogException("AVP-1103", "Windows MediaPlayer reported a media failure", e.ErrorException);
        else
            AppDiagnostics.LogEvent("AVP-1103", message);
        PlaybackFailed?.Invoke($"AVP-1103: {message}");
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