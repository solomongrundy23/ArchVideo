using LibVLCSharp.Platforms.Windows;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;

namespace ArchVideo.Services;

/// <summary>
/// Video playback engine built on libVLC (the engine inside VLC media player).
/// libVLC is the LGPL-licensed core of VLC: it demuxes containers, decodes
/// video/audio/subtitle codecs (via FFmpeg-based modules), and outputs frames
/// through a D3D11 swapchain and audio through WASAPI/HDMI (with SPDIF/HDMI
/// passthrough for Dolby Atmos, DD+, TrueHD and DTS-HD).
/// </summary>
public sealed class PlaybackEngine : IDisposable
{
    private readonly object _seekSync = new();
    private readonly object _playerSync = new();
    private readonly SemaphoreSlim _loadGate = new(1, 1);

    private LibVLC? _libVLC;
    private MediaPlayer? _player;
    private Media? _media;
    private volatile string? _path;
    private volatile string? _subtitlePath;
    private volatile bool _disposed;

    private string? _pendingPath;
    private bool _pendingAutoPlay = true;
    private long? _pendingSeekMs;

    private bool _passthrough;
    private bool _toneMapping = true;
    private int _volume = 80;
    private bool _muted;
    private float _rate = 1f;
    private string _aspectRatio = string.Empty;

    // "Open paused with a visible frame": libVLC does not paint a frame when an
    // input is created with :start-paused, so such a load starts muted, seeks,
    // lets the video output render the frame, then pauses and restores the mute.
    private int _loadGeneration;
    private int _opening;
    private volatile bool _pauseAfterStart;
    private volatile bool _pendingAutoPause;
    private volatile bool _suppressAudio;

    public event EventHandler? Ended;
    public event EventHandler? StateChanged;
    public event EventHandler? MediaReady;
    public event EventHandler? ErrorOccurred;

    public MediaPlayer? Player => _player;
    public bool IsReady => _player != null;
    public bool HasMedia => Volatile.Read(ref _media) != null;
    public bool IsOpening => Volatile.Read(ref _opening) != 0;
    public string? CurrentPath => _path;
    public int LoadGeneration => CurrentLoadGeneration;

    private int CurrentLoadGeneration => Volatile.Read(ref _loadGeneration);

    private int NextLoadGeneration()
    {
        lock (_playerSync)
        {
            return ++_loadGeneration;
        }
    }

    private void SetOpening(bool opening) =>
        Volatile.Write(ref _opening, opening ? 1 : 0);

    public bool IsPlaying => _player?.IsPlaying ?? false;
    public VLCState State => _player?.State ?? VLCState.Stopped;

    public bool IsSeekable => _player?.IsSeekable ?? false;
    public bool CanPause => _player?.CanPause ?? false;

    public TimeSpan Time
    {
        get
        {
            var ms = _player?.Time ?? 0;
            return ms > 0 ? TimeSpan.FromMilliseconds(ms) : TimeSpan.Zero;
        }
    }

    public TimeSpan Length
    {
        get
        {
            var ms = _player?.Length ?? 0;
            return ms > 0 ? TimeSpan.FromMilliseconds(ms) : TimeSpan.Zero;
        }
    }

    public int Volume
    {
        get
        {
            if (_player != null)
            {
                try
                {
                    var current = _player.Volume;
                    if (current >= 0) _volume = Math.Clamp(current, 0, 100);
                }
                catch { }
            }
            return _volume;
        }
        set
        {
            _volume = Math.Clamp(value, 0, 100);
            if (_player == null) return;
            try { _player.Volume = _volume; } catch { }
        }
    }

    public bool Muted
    {
        get => _muted;
        set
        {
            _muted = value;
            if (_player == null) return;
            try { _player.Mute = _suppressAudio || _muted; } catch { }
        }
    }

    public float Rate
    {
        get => _rate;
        set
        {
            _rate = value > 0 ? value : 1f;
            if (_player == null) return;
            try { _player.SetRate(_rate); } catch { }
        }
    }

    public string AspectRatio
    {
        get => _aspectRatio;
        set
        {
            _aspectRatio = value ?? string.Empty;
            if (_player == null || !HasMedia) return;
            try { _player.AspectRatio = _aspectRatio; } catch { }
        }
    }

    /// <summary>Dolby Atmos / DD+ / TrueHD / DTS-HD bitstream passthrough over HDMI/SPDIF.</summary>
    public bool AudioPassthrough
    {
        get => _passthrough;
        set
        {
            if (_passthrough == value) return;
            _passthrough = value;
            ReloadCurrent();
        }
    }

    /// <summary>HDR (HDR10 / HLG / Dolby Vision) tone mapping to SDR.</summary>
    public bool ToneMapping
    {
        get => _toneMapping;
        set
        {
            if (_toneMapping == value) return;
            _toneMapping = value;
            ReloadCurrent();
        }
    }

    public void Initialize(string[] swapChainOptions)
    {
        if (_libVLC != null) return;

        var options = swapChainOptions.Concat(new[]
        {
            "--avcodec-hw=any",        // hardware decode (D3D11VA / DXVA2)
            "--no-video-title-show",
            "--no-snapshot-preview",   // snapshots for lock-screen previews must not draw PiP on video
            "--no-osd",                // ...nor the snapshot path OSD (the app draws its own UI)
            "--verbose=0",
        }).ToArray();

        _libVLC = new LibVLC(options);
        _player = new MediaPlayer(_libVLC);
        ApplyOutputSettings();

        _player.EndReached += (_, _) =>
        {
            SetOpening(false);
            Ended?.Invoke(this, EventArgs.Empty);
        };
        _player.EncounteredError += (_, _) => ErrorOccurred?.Invoke(this, EventArgs.Empty);
        _player.Opening += (_, _) => RaiseState();
        _player.Playing += (_, _) => OnPlaying();
        _player.Paused += (_, _) =>
        {
            SetOpening(false);
            TryApplyPendingSeek();
            RaiseState();
        };
        _player.Stopped += (_, _) => RaiseState();
    }

    private void RaiseState() => StateChanged?.Invoke(this, EventArgs.Empty);

    private void ApplyOutputSettings()
    {
        if (_player == null) return;
        try
        {
            _player.Volume = _volume;
            _player.Mute = _suppressAudio || _muted;
            _player.SetRate(_rate);
        }
        catch { }
    }

    private void OnPlaying()
    {
        SetOpening(false);
        ApplyOutputSettings();
        try { _player!.AspectRatio = _aspectRatio; } catch { }
        TryApplyPendingSeek();
        RaiseState();

        if (!_pauseAfterStart) return;
        _pauseAfterStart = false;
        _pendingAutoPause = true;
        var generation = CurrentLoadGeneration;
        _ = Task.Run(async () =>
        {
            try
            {
                // Give the seek + video output time to render the target frame.
                await Task.Delay(220);
                if (_disposed || generation != CurrentLoadGeneration || _player == null || !_pendingAutoPause) return;
                _pendingAutoPause = false;
                if (_player.State == VLCState.Playing) _player.SetPause(true);
                _suppressAudio = false;
                _player.Mute = _muted;
                RaiseState();
            }
            catch { }
        });
    }

    private void CancelAutoPause()
    {
        if (!_pendingAutoPause && !_pauseAfterStart && !_suppressAudio) return;
        _pendingAutoPause = false;
        _pauseAfterStart = false;
        _suppressAudio = false;
        if (_player == null) return;
        try { _player.Mute = _muted; } catch { }
    }

    public void AttachTo(VideoView view) => view.MediaPlayer = _player;

    /// <summary>
    /// Starts loading a file without blocking the UI thread. Heavy libVLC calls (Stop, media
    /// creation, Play) run on a background thread; requests are serialized so rapid clicks
    /// simply supersede older loads instead of stuttering the window.
    /// </summary>
    public Task LoadAsync(string path, bool autoPlay = true, TimeSpan? startPosition = null)
    {
        if (_disposed) return Task.CompletedTask;

        if (_player == null)
        {
            _pendingPath = path;
            _pendingAutoPlay = autoPlay;
            lock (_seekSync)
            {
                _pendingSeekMs = startPosition is TimeSpan p0 ? Math.Max(0, (long)p0.TotalMilliseconds) : null;
            }
            if (Interlocked.Exchange(ref _opening, 1) == 0) RaiseState();
            return Task.CompletedTask;
        }

        if (_path != null && !string.Equals(_path, path, StringComparison.OrdinalIgnoreCase))
        {
            // External subtitles belong to the media they were picked for.
            _subtitlePath = null;
        }

        // Reserve the generation synchronously so rapid calls are ordered before they hit the pool.
        var generation = NextLoadGeneration();
        if (Interlocked.Exchange(ref _opening, 1) == 0) RaiseState();
        return Task.Run(() => LoadCoreAsync(generation, path, autoPlay, startPosition));
    }

    private async Task LoadCoreAsync(int generation, string path, bool autoPlay, TimeSpan? startPosition)
    {
        await _loadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || _player == null || generation != CurrentLoadGeneration) return;

            try { _player.Stop(); } catch { }
            if (_disposed || generation != CurrentLoadGeneration) return;

            DisposeMedia();
            if (_disposed || generation != CurrentLoadGeneration) return;

            lock (_playerSync)
            {
                if (_disposed || generation != CurrentLoadGeneration) return;
                _pauseAfterStart = !autoPlay;
                _pendingAutoPause = false;
                _suppressAudio = !autoPlay;
                lock (_seekSync)
                {
                    _pendingSeekMs = startPosition is TimeSpan p ? Math.Max(0, (long)p.TotalMilliseconds) : null;
                }
            }

            var media = CreateMedia(path);
            if (_disposed || generation != CurrentLoadGeneration)
            {
                media.ParsedChanged -= Media_ParsedChanged;
                try { media.Dispose(); } catch { }
                return;
            }

            var stale = false;
            lock (_playerSync)
            {
                if (_disposed || _player == null || generation != CurrentLoadGeneration)
                {
                    stale = true;
                }
                else
                {
                    _path = path;
                    Volatile.Write(ref _media, media);
                    try
                    {
                        _player.Play(media);
                    }
                    catch
                    {
                        Volatile.Write(ref _media, null);
                        stale = true;
                    }
                }
            }

            if (stale)
            {
                media.ParsedChanged -= Media_ParsedChanged;
                try { media.Dispose(); } catch { }
                return;
            }

            ApplyOutputSettings();
            RaiseState();
        }
        catch
        {
            if (!_disposed && generation == CurrentLoadGeneration)
            {
                SetOpening(false);
                ErrorOccurred?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            try { _loadGate.Release(); } catch (ObjectDisposedException) { }
        }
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

    private void DisposeMedia()
    {
        var media = Interlocked.Exchange(ref _media, null);
        if (media == null) return;
        media.ParsedChanged -= Media_ParsedChanged;
        try { media.Dispose(); } catch { }
    }

    private void Media_ParsedChanged(object? sender, MediaParsedChangedEventArgs e)
    {
        if (e.ParsedStatus == MediaParsedStatus.Done && ReferenceEquals(sender, Volatile.Read(ref _media)))
        {
            MediaReady?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Play()
    {
        if (_player == null || _media == null) return;
        CancelAutoPause();
        _player.Play();
        RaiseState();
    }

    public void Pause()
    {
        if (_player == null) return;
        CancelAutoPause();
        _player.Pause();
        RaiseState();
    }

    public void TogglePause()
    {
        if (_player == null || _media == null) return;
        CancelAutoPause();
        _player.SetPause(_player.IsPlaying);
        RaiseState();
    }

    public void Stop()
    {
        if (_player == null) return;
        lock (_playerSync)
        {
            _loadGeneration++;
            _pauseAfterStart = false;
            _pendingAutoPause = false;
            _suppressAudio = false;
        }
        SetOpening(false);
        try { _player.Stop(); } catch { }
        try { _player.Mute = _muted; } catch { }
        lock (_seekSync) { _pendingSeekMs = null; }
        RaiseState();
    }

    public void Unload()
    {
        if (_player == null) return;
        lock (_playerSync)
        {
            _loadGeneration++;
            _pauseAfterStart = false;
            _pendingAutoPause = false;
            _suppressAudio = false;
        }
        SetOpening(false);
        try { _player.Stop(); } catch { }
        try { _player.Mute = _muted; } catch { }
        DisposeMedia();
        _path = null;
        _subtitlePath = null;
        lock (_seekSync) { _pendingSeekMs = null; }
        RaiseState();
    }

    /// <summary>
    /// Requests a seek. libVLC can only seek once the input is playing or paused and
    /// its length is known, so requests made earlier are queued and applied as soon
    /// as the player is ready.
    /// </summary>
    public void Seek(TimeSpan position)
    {
        if (_player == null || _media == null) return;
        lock (_seekSync)
        {
            _pendingSeekMs = Math.Max(0, (long)position.TotalMilliseconds);
        }
        TryApplyPendingSeek();
    }

    public void SeekRelative(double seconds)
    {
        if (_player == null || _media == null) return;
        long baseMs;
        lock (_seekSync)
        {
            baseMs = _pendingSeekMs ?? Math.Max(0, _player.Time);
        }
        Seek(TimeSpan.FromMilliseconds(baseMs + seconds * 1000.0));
    }

    /// <summary>Applies a queued seek once the player is ready (call periodically from the UI timer).</summary>
    public void ApplyPendingSeek() => TryApplyPendingSeek();

    /// <summary>
    /// Re-displays the current frame. libVLC's swapchain output only re-lays out the
    /// paused picture on a new frame, so a repaint is needed after the view is resized.
    /// </summary>
    public void RefreshFrame()
    {
        if (_player == null || _media == null) return;
        try
        {
            if (_player.State != VLCState.Paused) return;
            lock (_seekSync)
            {
                if (_pendingSeekMs.HasValue) return;
            }
            var ms = _player.Time;
            if (ms < 0) return;
            _player.Time = ms;
        }
        catch { }
    }

    private void TryApplyPendingSeek()
    {
        lock (_seekSync)
        {
            if (_player == null || _pendingSeekMs is not long ms) return;

            var state = _player.State;
            if (state != VLCState.Playing && state != VLCState.Paused) return;

            var length = _player.Length;
            if (length <= 0) return;

            if (!_player.IsSeekable)
            {
                _pendingSeekMs = null;
                return;
            }

            // Never seek all the way to the very end: that triggers EndReached immediately.
            if (ms > length - 500) ms = Math.Max(0, length - 500);
            _pendingSeekMs = null;
            _player.Time = ms;
        }
    }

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
        if (_player == null || _media == null || _path is not string path) return;

        long positionMs;
        lock (_seekSync)
        {
            positionMs = _pendingSeekMs ?? _player.Time;
        }
        var wasPlaying = _player.IsPlaying;
        _ = LoadAsync(path, wasPlaying, positionMs > 500 ? TimeSpan.FromMilliseconds(positionMs) : null);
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

    public bool TakeSnapshot(string path) => TakeSnapshot(path, 0);

    /// <summary>
    /// Takes a snapshot. When <paramref name="maxDimension"/> is non-zero the snapshot is scaled
    /// down so its larger side equals that value (used for the lock-screen media thumbnail).
    /// </summary>
    public bool TakeSnapshot(string path, uint maxDimension)
    {
        if (_player == null || Volatile.Read(ref _media) == null) return false;
        try
        {
            if (maxDimension == 0) return _player.TakeSnapshot(0, path, 0, 0);

            uint width = 0, height = 0;
            if (_player.Size(0, ref width, ref height) && width > 0 && height > 0)
            {
                return width >= height
                    ? _player.TakeSnapshot(0, path, maxDimension, 0)
                    : _player.TakeSnapshot(0, path, 0, maxDimension);
            }

            return _player.TakeSnapshot(0, path, maxDimension, 0);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Builds a human-readable summary of the current media tracks (codecs, resolution, channels).</summary>
    public string BuildMediaInfo()
    {
        var media = Volatile.Read(ref _media);
        var path = _path;
        if (media == null || path == null) return string.Empty;

        var lines = new List<string>
        {
            $"Файл: {Path.GetFileName(path)}",
            $"Контейнер: {Path.GetExtension(path).TrimStart('.').ToUpperInvariant()}",
        };

        var tracks = media.Tracks;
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

    public void FlushPendingLoad()
    {
        if (_pendingPath == null || _player == null) return;
        var path = _pendingPath;
        var auto = _pendingAutoPlay;
        TimeSpan? start = null;
        lock (_seekSync)
        {
            if (_pendingSeekMs is long ms && ms > 0) start = TimeSpan.FromMilliseconds(ms);
            _pendingSeekMs = null;
        }
        _pendingPath = null;
        _ = LoadAsync(path, auto, start);
    }

    public void Dispose()
    {
        if (_disposed) return;

        lock (_playerSync)
        {
            _loadGeneration++;
            _disposed = true;
            _pauseAfterStart = false;
            _pendingAutoPause = false;
            _suppressAudio = false;
        }
        SetOpening(false);

        // Let an in-flight background load finish before tearing down libVLC objects.
        var gateTaken = false;
        try { gateTaken = _loadGate.Wait(TimeSpan.FromSeconds(15)); } catch { }
        // If a background load is still stuck after the timeout, leave libVLC objects alive
        // rather than disposing them under the worker's feet; the OS reclaims on exit.
        if (!gateTaken) return;
        try
        {
            if (_player != null)
            {
                try { _player.Stop(); } catch { }
                try { _player.Dispose(); } catch { }
                _player = null;
            }
            DisposeMedia();
            try { _libVLC?.Dispose(); } catch { }
            _libVLC = null;
        }
        finally
        {
            if (gateTaken)
            {
                try { _loadGate.Release(); } catch { }
            }
        }
    }
}
