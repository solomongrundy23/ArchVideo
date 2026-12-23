using LibVLCSharp.Platforms.Windows;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;

namespace ArchVideo.Services;

/// <summary>
/// Video playback engine built on libVLC (the engine inside VLC media player).
/// libVLC is the LGPL-licensed core of VLC: it demuxes containers, decodes
/// video/audio/subtitle codecs (via FFmpeg-based modules), and outputs frames
/// through a D3D11 swapchain (HDR-capable) and audio through WASAPI/HDMI
/// (with SPDIF/HDMI passthrough for Dolby Atmos, DD+, TrueHD and DTS-HD).
/// </summary>
public sealed class PlaybackEngine : IDisposable
{
    private LibVLC? _libVLC;
    private MediaPlayer? _player;
    private Media? _media;
    private string? _path;
    private string? _subtitlePath;

    private bool _passthrough;
    private bool _toneMapping = true;

    public event EventHandler? Ended;
    public event EventHandler? StateChanged;
    public event EventHandler? MediaReady;
    public event EventHandler? ErrorOccurred;

    public MediaPlayer? Player => _player;
    public bool IsReady => _player != null;
    public bool HasMedia => _media != null;
    public string? CurrentPath => _path;

    public bool IsPlaying => _player?.IsPlaying ?? false;
    public VLCState State => _player?.State ?? VLCState.Stopped;

    public bool IsSeekable => _player?.IsSeekable ?? false;
    public bool CanPause => _player?.CanPause ?? false;

    public TimeSpan Time => _player != null ? TimeSpan.FromMilliseconds(_player.Time) : TimeSpan.Zero;
    public TimeSpan Length => _player != null && _player.Length >= 0 ? TimeSpan.FromMilliseconds(_player.Length) : TimeSpan.Zero;
    public float Position => _player?.Position ?? 0f;

    public int Volume
    {
        get => _player?.Volume ?? 100;
        set { if (_player != null) _player.Volume = Math.Clamp(value, 0, 100); }
    }

    public bool Muted
    {
        get => _player?.Mute ?? false;
        set { if (_player != null) _player.Mute = value; }
    }

    public float Rate
    {
        get => _player?.Rate ?? 1f;
        set { if (_player != null) _player.SetRate(value); }
    }

    public string AspectRatio
    {
        get => _player?.AspectRatio ?? string.Empty;
        set { if (_player != null) _player.AspectRatio = value; }
    }

    /// <summary>Dolby Atmos / DD+ / TrueHD / DTS-HD bitstream passthrough over HDMI/SPDIF.</summary>
    public bool AudioPassthrough
    {
        get => _passthrough;
        set { if (_passthrough == value) return; _passthrough = value; ReloadCurrent(); }
    }

    /// <summary>HDR (HDR10 / HLG / Dolby Vision) tone mapping to SDR.</summary>
    public bool ToneMapping
    {
        get => _toneMapping;
        set { if (_toneMapping == value) return; _toneMapping = value; ReloadCurrent(); }
    }

    public void Initialize(string[] swapChainOptions)
    {
        if (_libVLC != null) return;

        var options = swapChainOptions.Concat(new[]
        {
            "--avcodec-hw=any",        // hardware decode (D3D11VA / DXVA2)
            "--no-video-title-show",
            "--verbose=0",
        }).ToArray();

        _libVLC = new LibVLC(options);
        _player = new MediaPlayer(_libVLC);

        _player.EndReached += (_, _) => Ended?.Invoke(this, EventArgs.Empty);
        _player.EncounteredError += (_, _) => ErrorOccurred?.Invoke(this, EventArgs.Empty);
        _player.Opening += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);
        _player.Playing += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);
        _player.Paused += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);
        _player.Stopped += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void AttachTo(VideoView view) => view.MediaPlayer = _player;

    public void Load(string path, bool autoPlay = true)
    {
        if (_player == null) { _pendingPath = path; _pendingAutoPlay = autoPlay; return; }

        Stop();
        _media?.Dispose();
        _media = CreateMedia(path);
        _path = path;

        _player.Play(_media);
        if (!autoPlay) _player.SetPause(true);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private Media CreateMedia(string path)
    {
        var media = new Media(_libVLC!, path);
        if (_passthrough) media.AddOption(":spdif");
        media.AddOption(_toneMapping ? ":tone-mapping=auto" : ":tone-mapping=clipped");
        if (!string.IsNullOrWhiteSpace(_subtitlePath))
        {
            media.AddSlave(MediaSlaveType.Subtitle, 0, _subtitlePath);
        }

        media.ParsedChanged += Media_ParsedChanged;
        return media;
    }

    private void Media_ParsedChanged(object? sender, MediaParsedChangedEventArgs e)
    {
        if (e.ParsedStatus == MediaParsedStatus.Done)
        {
            MediaReady?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Play()
    {
        if (_player == null || _media == null) return;
        _player.Play();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Pause()
    {
        if (_player == null) return;
        _player.Pause();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void TogglePause()
    {
        if (_player == null || _media == null) return;
        _player.SetPause(_player.IsPlaying);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        if (_player == null) return;
        _player.Stop();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Unload()
    {
        if (_player == null) return;
        _player.Stop();
        _media?.Dispose();
        _media = null;
        _path = null;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Seek(TimeSpan position)
    {
        if (_player == null || _media == null) return;
        var ms = (long)position.TotalMilliseconds;
        if (ms < 0) ms = 0;
        var length = _player.Length;
        if (length > 0 && ms > length) ms = length;
        _player.Time = ms;
    }

    public void SeekRelative(double seconds) => Seek(Time + TimeSpan.FromSeconds(seconds));

    public void AddSubtitle(string path)
    {
        _subtitlePath = path;
        if (_media != null) ReloadCurrent();
    }

    public void ClearSubtitle()
    {
        _subtitlePath = null;
        if (_media != null) ReloadCurrent();
    }

    private void ReloadCurrent()
    {
        if (_player == null || _media == null || _path == null) return;
        var position = _player.Time;
        var wasPlaying = _player.IsPlaying;
        Load(_path, wasPlaying);
        Seek(TimeSpan.FromMilliseconds(position));
    }

    public IReadOnlyList<TrackDescription> AudioTracks => _player?.AudioTrackDescription ?? Array.Empty<TrackDescription>();
    public IReadOnlyList<TrackDescription> SubtitleTracks => _player?.SpuDescription ?? Array.Empty<TrackDescription>();
    public IReadOnlyList<TrackDescription> VideoTracks => _player?.VideoTrackDescription ?? Array.Empty<TrackDescription>();

    public int CurrentAudioTrack => _player?.AudioTrack ?? -1;
    public int CurrentSubtitle => _player?.Spu ?? -1;
    public int CurrentVideoTrack => _player?.VideoTrack ?? -1;

    public void SetAudioTrack(int id) => _player?.SetAudioTrack(id);
    public void SetSubtitle(int id) => _player?.SetSpu(id);
    public void SetVideoTrack(int id) => _player?.SetVideoTrack(id);

    public bool TakeSnapshot(string path)
    {
        if (_player == null || _media == null) return false;
        return _player.TakeSnapshot(0, path, 0, 0);
    }

    /// <summary>Builds a human-readable summary of the current media tracks (codecs, resolution, channels).</summary>
    public string BuildMediaInfo()
    {
        if (_media == null || _path == null) return string.Empty;

        var lines = new List<string>
        {
            $"Файл: {Path.GetFileName(_path)}",
            $"Контейнер: {Path.GetExtension(_path).TrimStart('.').ToUpperInvariant()}",
        };

        var tracks = _media.Tracks;
        if (tracks.Length == 0)
        {
            lines.Add("Треки: ещё не разобраны");
        }
        else
        {
            foreach (var track in tracks)
            {
                var prefix = track.TrackType switch
                {
                    TrackType.Video => "Видео",
                    TrackType.Audio => "Аудио",
                    TrackType.Text => "Субтитры",
                    _ => "Трек",
                };
                lines.Add($"{prefix}: {CodecInfo.Describe(track)}");
            }
        }

        if (Length > TimeSpan.Zero)
        {
            lines.Add($"Длительность: {FormatDuration(Length)}");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatDuration(TimeSpan d) =>
        d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss") : d.ToString(@"m\:ss");

    private string? _pendingPath;
    private bool _pendingAutoPlay;

    public void FlushPendingLoad()
    {
        if (_pendingPath == null || _player == null) return;
        var path = _pendingPath;
        var auto = _pendingAutoPlay;
        _pendingPath = null;
        Load(path, auto);
    }

    public void Dispose()
    {
        if (_player != null)
        {
            try { _player.Stop(); } catch { }
            _player.Dispose();
            _player = null;
        }
        _media?.Dispose();
        _media = null;
        _libVLC?.Dispose();
        _libVLC = null;
    }
}
