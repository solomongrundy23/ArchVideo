using Windows.Media;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace ArchVideo;

public sealed partial class MainWindow
{
    private SystemMediaTransportControls? _smtc;
    private string? _smtcPath;
    private MediaPlaybackStatus _smtcStatus = MediaPlaybackStatus.Closed;
    private DateTime _smtcLastTimeline = DateTime.MinValue;
    private DateTime? _smtcThumbDue;
    private bool _smtcThumbBusy;
    private int _smtcThumbVersion;

    // ===================== System media controls (lock screen / media keys) =====================

    private void SetupMediaControls()
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            _smtc = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
            _smtc.IsEnabled = true;
            _smtc.IsPlayEnabled = true;
            _smtc.IsPauseEnabled = true;
            _smtc.IsStopEnabled = true;
            _smtc.IsNextEnabled = true;
            _smtc.IsPreviousEnabled = true;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
            _smtc.PlaybackRate = 1.0;
            _smtc.DisplayUpdater.Type = MediaPlaybackType.Video;
            _smtc.ButtonPressed += OnMediaButtonPressed;
            _smtc.PlaybackPositionChangeRequested += OnPositionChangeRequested;
        }
        catch
        {
            _smtc = null;
        }
    }

    private void CleanupMediaControls()
    {
        _smtcThumbVersion++;
        if (_smtc == null) return;

        try
        {
            _smtc.ButtonPressed -= OnMediaButtonPressed;
            _smtc.PlaybackPositionChangeRequested -= OnPositionChangeRequested;
            _smtc.DisplayUpdater.ClearAll();
            _smtc.DisplayUpdater.Update();
            _smtc.IsEnabled = false;
        }
        catch { }
        _smtc = null;
    }

    private void OnMediaButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        Dispatch(() =>
        {
            switch (args.Button)
            {
                case SystemMediaTransportControlsButton.Play:
                    if (_engine.HasMedia)
                    {
                        if (!_engine.IsPlaying)
                        {
                            _engine.TogglePause();
                            UpdatePlaybackUi();
                        }
                    }
                    else if (_view.Count > 0)
                    {
                        PlayAt(0, autoPlay: true);
                    }
                    break;

                case SystemMediaTransportControlsButton.Pause:
                    if (_engine.HasMedia && _engine.IsPlaying)
                    {
                        _engine.Pause();
                        UpdatePlaybackUi();
                    }
                    break;

                case SystemMediaTransportControlsButton.Stop:
                    StopPlayback();
                    break;

                case SystemMediaTransportControlsButton.Next:
                    PlayNext(fromUser: true);
                    break;

                case SystemMediaTransportControlsButton.Previous:
                    PlayPrevious(fromUser: true);
                    break;
            }
        });
    }

    private void OnPositionChangeRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
    {
        Dispatch(() =>
        {
            if (!_engine.HasMedia) return;
            SeekTo(args.RequestedPlaybackPosition);
            UpdatePlaybackUi();
        });
    }

    /// <summary>Called from the UI timer: keeps the system media card in sync with playback.</summary>
    private void UpdateMediaSession()
    {
        if (_smtc == null || _isClosed) return;

        try
        {
            var path = _engine.CurrentPath;
            if (_engine.HasMedia && path != null)
            {
                if (!string.Equals(_smtcPath, path, StringComparison.OrdinalIgnoreCase))
                {
                    _smtcPath = path;
                    UpdateSmtcMetadata(path);
                    _smtcLastTimeline = DateTime.MinValue;
                    _smtcThumbDue = DateTime.UtcNow.AddMilliseconds(900);
                }

                var now = DateTime.UtcNow;
                if (now - _smtcLastTimeline >= TimeSpan.FromMilliseconds(950))
                {
                    _smtcLastTimeline = now;
                    UpdateSmtcTimeline();
                }

                if (_smtcThumbDue is DateTime due && now >= due && !_smtcThumbBusy)
                {
                    _smtcThumbDue = null;
                    _ = CaptureSmtcThumbnailAsync();
                }
            }
            else if (_smtcPath != null)
            {
                _smtcPath = null;
                ClearSmtcDisplay();
            }
        }
        catch
        {
            // media session is optional
        }
    }

    private void UpdateSmtcMetadata(string path)
    {
        if (_smtc == null) return;

        try
        {
            var updater = _smtc.DisplayUpdater;
            updater.ClearAll();
            updater.Type = MediaPlaybackType.Video;
            var title = Path.GetFileNameWithoutExtension(path);
            updater.VideoProperties.Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileName(path) : title;
            var format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            updater.VideoProperties.Subtitle = string.IsNullOrEmpty(format) ? "ArchVideo" : $"ArchVideo · {format}";
            updater.Update();
        }
        catch
        {
            // metadata is optional
        }
    }

    private void UpdateSmtcPlaybackStatus()
    {
        if (_smtc == null) return;

        try
        {
            var hasMedia = _engine.HasMedia;
            var status = hasMedia
                ? (_engine.IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused)
                : MediaPlaybackStatus.Closed;

            _smtc.IsNextEnabled = _view.Count > 1;
            _smtc.IsPreviousEnabled = _view.Count > 1;
            _smtc.IsStopEnabled = hasMedia;
            _smtc.PlaybackRate = _engine.Rate;

            if (_smtcStatus != status)
            {
                _smtcStatus = status;
                _smtc.PlaybackStatus = status;
                if (hasMedia)
                {
                    _smtcLastTimeline = DateTime.MinValue;
                    ScheduleSmtcThumbnail(350);
                }
            }
        }
        catch
        {
            // media session is optional
        }
    }

    private void UpdateSmtcPlaybackRate()
    {
        if (_smtc == null) return;
        try { _smtc.PlaybackRate = _engine.Rate; } catch { }
    }

    private void UpdateSmtcTimeline()
    {
        if (_smtc == null || !_engine.HasMedia) return;

        try
        {
            var length = _engine.Length;
            if (length <= TimeSpan.Zero) return;

            var position = _seekTargetSeconds is double target && _seekLockUntil > DateTime.UtcNow
                ? TimeSpan.FromSeconds(target)
                : _engine.Time;
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;
            if (position > length) position = length;

            var props = new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                EndTime = length,
                Position = position,
                MinSeekTime = TimeSpan.Zero,
                MaxSeekTime = length,
            };
            _smtc.UpdateTimelineProperties(props);
        }
        catch
        {
            // timeline is optional
        }
    }

    private void ScheduleSmtcThumbnail(int delayMs)
    {
        if (_smtc == null || !_engine.HasMedia) return;
        var due = DateTime.UtcNow.AddMilliseconds(Math.Max(50, delayMs));
        if (_smtcThumbDue == null || due < _smtcThumbDue) _smtcThumbDue = due;
    }

    private async Task CaptureSmtcThumbnailAsync()
    {
        if (_smtc == null || _isClosed || !_engine.HasMedia) return;

        _smtcThumbBusy = true;
        var version = ++_smtcThumbVersion;
        string? file = null;
        var success = false;

        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "ArchVideo");
            Directory.CreateDirectory(dir);
            CleanupOldSmtcThumbnails(dir);
            file = Path.Combine(dir, $"smtc-{Environment.ProcessId}-{version}.png");

            if (!_engine.TakeSnapshot(file, 480)) return;

            // libVLC writes the snapshot asynchronously on its video thread.
            for (var i = 0; i < 40; i++)
            {
                await Task.Delay(40);
                if (_isClosed || version != _smtcThumbVersion) return;
                if (File.Exists(file) && new FileInfo(file).Length > 0) break;
            }
            if (!File.Exists(file)) return;

            var bytes = await File.ReadAllBytesAsync(file);
            if (bytes.Length == 0 || _isClosed || version != _smtcThumbVersion || _smtc == null) return;

            var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }
            stream.Seek(0);

            _smtc.DisplayUpdater.Thumbnail = RandomAccessStreamReference.CreateFromStream(stream);
            _smtc.DisplayUpdater.Update();
            success = true;
        }
        catch
        {
            // thumbnail is optional
        }
        finally
        {
            _smtcThumbBusy = false;
            if (file != null)
            {
                try { File.Delete(file); } catch { }
            }
            if (success && !_isClosed && _engine.HasMedia && _engine.IsPlaying)
            {
                // Keep the lock-screen preview close to what is currently on screen.
                _smtcThumbDue = DateTime.UtcNow.AddSeconds(10);
            }
        }
    }

    private static void CleanupOldSmtcThumbnails(string dir)
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(dir, "smtc-*.png"))
            {
                try
                {
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromMinutes(1))
                    {
                        File.Delete(path);
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    private void ClearSmtcDisplay()
    {
        _smtcThumbDue = null;
        _smtcThumbVersion++;
        try
        {
            if (_smtc != null)
            {
                _smtcStatus = MediaPlaybackStatus.Closed;
                _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
                _smtc.DisplayUpdater.ClearAll();
                _smtc.DisplayUpdater.Update();
            }
        }
        catch
        {
            // media session is optional
        }
    }
}
