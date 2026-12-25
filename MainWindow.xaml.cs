using System.Collections.ObjectModel;
using System.Globalization;
using ArchVideo.Models;
using ArchVideo.Services;
using LibVLCSharp.Platforms.Windows;
using LibVLCSharp.Shared;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace ArchVideo;

public sealed partial class MainWindow : Window
{
    private const string PlayGlyphConst = "\uE768";
    private const string PauseGlyphConst = "\uE769";
    private const string VolumeGlyphConst = "\uE767";
    private const string MuteGlyphConst = "\uE74F";
    private const string FullscreenGlyphConst = "\uE740";
    private const string ExitFullscreenGlyphConst = "\uE73F";

    private readonly PlaybackEngine _engine = new();
    private readonly ObservableCollection<VideoItem> _view = new();
    private readonly List<VideoItem> _shuffleBag = new();
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _hideTimer;
    private readonly DispatcherTimer _resizeTimer;

    private AppSettings _settings;
    private VideoItem? _current;
    private bool _isSeeking;
    private bool _suppressSeek;
    private bool _suppressTracks;
    private bool _isClosed;
    private bool _isFullscreen;
    private bool _transportHidden;
    private bool _pointerOverTransport;
    private double? _pendingSeekSeconds;
    private double? _seekTargetSeconds;
    private DateTime _seekLockUntil;
    private string? _comboPath;
    private int _comboAudioCount = -1;
    private int _comboSubCount = -1;
    private RectInt32 _normalBounds;

    public MainWindow()
    {
        InitializeComponent();
        InitializeAnimations();
        _settings = SettingsStore.Load();
        _theme = _settings.Theme;

        ConfigureWindow();
        ApplyTheme(_theme);

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _uiTimer.Tick += (_, _) =>
        {
            UpdatePlaybackUi();
            TickTransportBlur();
        };

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _saveTimer.Tick += (_, _) => SaveState();

        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _hideTimer.Tick += (_, _) =>
        {
            if (_settings.AutoHideTransport && !_isMiniPlayer && _engine.IsPlaying && !_isSeeking && !_pointerOverTransport)
            {
                SetTransportHidden(true);
            }
            _hideTimer.Stop();
        };

        _resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _resizeTimer.Tick += (_, _) =>
        {
            _resizeTimer.Stop();
            _engine.RefreshFrame();
        };

        _engine.Ended += (_, _) => Dispatch(() =>
        {
            // Ignore EndReached left over from a media that was already superseded.
            if (_isClosed || _engine.IsOpening) return;
            HandleEnded();
        });
        _engine.MediaReady += (_, _) => Dispatch(() =>
        {
            RefreshTrackCombos();
            ScheduleSmtcThumbnail(500);
            UpdateSmtcTimeline();
        });
        _engine.ErrorOccurred += (_, _) => Dispatch(HandleEngineError);
        _engine.StateChanged += (_, _) => Dispatch(UpdateTransportState);

        // Slider handles PointerPressed/PointerReleased internally, so a plain XAML
        // event handler never fires. Attach with handledEventsToo: true.
        SeekSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(SeekSlider_PointerPressed), true);
        SeekSlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(SeekSlider_PointerReleased), true);
        SeekSlider.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(SeekSlider_PointerReleased), true);
        SeekSlider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(SeekSlider_PointerReleased), true);

        RootGrid.Loaded += (_, _) =>
        {
            UpdateTitleBarInsets();
            FocusKeySink();
        };
        // Pointer moves over the libVLC swapchain are handled by VideoView, so a plain
        // XAML PointerMoved handler never fires there. Listen with handledEventsToo.
        RootGrid.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(RootGrid_PointerMoved), true);
        RootGrid.SizeChanged += (_, _) =>
        {
            UpdateTitleBarInsets();
            _resizeTimer.Stop();
            _resizeTimer.Start();
        };
        VideoArea.SizeChanged += (_, _) =>
        {
            try { if (_transportBlurBitmap != null) TransportBlurCanvas.Invalidate(); } catch { }
        };
        Activated += MainWindow_Activated;

        PlaylistList.ItemsSource = _view;
        PlayerView.Initialized += PlayerView_Initialized;

        RestoreState();
        LoadStartupArgs();
        SetupAccelerators();
        SetupMediaControls();
        SetupSessionNotifications();
        RootGrid.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(RootGrid_PreviewKeyDown), true);
        RootGrid.AllowDrop = true;
        RootGrid.DragOver += RootGrid_DragOver;
        RootGrid.Drop += RootGrid_Drop;
        RootGrid.DragLeave += RootGrid_DragLeave;

        _uiTimer.Start();
        _saveTimer.Start();

        Closed += MainWindow_Closed;
    }

    private void ConfigureWindow()
    {
        Title = "ArchVideo";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        try
        {
            const int width = 1280;
            const int height = 760;
            AppWindow.Resize(new SizeInt32(width, height));
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
            if (area != null)
            {
                var work = area.WorkArea;
                var x = work.X + Math.Max(0, (work.Width - width) / 2);
                var y = work.Y + Math.Max(0, (work.Height - height) / 2);
                AppWindow.Move(new PointInt32(x, y));
                _normalBounds = new RectInt32(x, y, width, height);
            }

            var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIconDark.ico");
            if (File.Exists(icon)) AppWindow.SetIcon(icon);
        }
        catch
        {
            // window geometry is best effort
        }
    }

    private void UpdateTitleBarInsets()
    {
        try
        {
            var scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
            if (scale <= 0) scale = 1.0;
            var right = AppWindow.TitleBar.RightInset / scale;
            TitleBarControls.Margin = new Thickness(0, 0, Math.Max(8, right + 4), 0);
        }
        catch
        {
            // keep the XAML fallback margin
        }
    }

    private void PlayerView_Initialized(object? sender, InitializedEventArgs e)
    {
        try
        {
            _engine.Initialize(e.SwapChainOptions);
            _engine.AttachTo(PlayerView);

            _engine.Volume = _settings.Volume;
            _engine.Muted = _settings.Muted;
            _engine.Rate = (float)_settings.Speed;
            _engine.AudioPassthrough = _settings.AudioPassthrough;
            _engine.ToneMapping = _settings.ToneMapping;
            _engine.AspectRatio = AspectRatioValue(_settings.AspectRatio);

            _engine.FlushPendingLoad();
        }
        catch (Exception ex)
        {
            ShowInitError(ex.Message);
        }
    }

    private void ShowInitError(string message)
    {
        try
        {
            var cd = new ContentDialog
            {
                Title = "Не удалось инициализировать движок",
                Content = "libVLC не загрузился. Проверьте установку.\n\n" + message,
                CloseButtonText = "OK",
                XamlRoot = RootGrid.XamlRoot,
            };
            _ = cd.ShowAsync();
        }
        catch { }
    }

    private void RestoreState()
    {
        VolumeSlider.Value = Math.Clamp(_settings.Volume, 0, 100);
        UpdateSpeedChecks();
        SidebarToggle.IsChecked = _settings.ShowSidebar;
        LoopToggle.IsChecked = _settings.Loop;
        ShuffleToggle.IsChecked = _settings.Shuffle;
        AutoHideToggle.IsChecked = _settings.AutoHideTransport;
        PassthroughToggle.IsChecked = _settings.AudioPassthrough;
        ToneMappingToggle.IsChecked = _settings.ToneMapping;
        UpdateSidebarVisibility(animate: false);

        foreach (var path in _settings.Playlist)
        {
            if (File.Exists(path)) _view.Add(new VideoItem(path));
        }
        UpdatePlaylistCount();

        if (!string.IsNullOrWhiteSpace(_settings.LastFile) && File.Exists(_settings.LastFile))
        {
            var index = FindIndexByPath(_settings.LastFile);
            if (index < 0)
            {
                _view.Add(new VideoItem(_settings.LastFile));
                UpdatePlaylistCount();
                index = _view.Count - 1;
            }

            PlayAt(index, autoPlay: false);
            if (_settings.LastPosition > 1)
            {
                _pendingSeekSeconds = _settings.LastPosition;
            }
        }
    }

    private void SaveState()
    {
        if (_isClosed) return;
        try
        {
            _settings.Volume = _engine.Volume;
            _settings.Muted = _engine.Muted;
            _settings.Speed = _engine.Rate;
            _settings.Theme = _theme;
            _settings.AudioPassthrough = _engine.AudioPassthrough;
            _settings.ToneMapping = _engine.ToneMapping;
            _settings.ShowSidebar = SidebarToggle.IsChecked == true;
            _settings.Loop = LoopToggle.IsChecked == true;
            _settings.Shuffle = ShuffleToggle.IsChecked == true;
            _settings.AutoHideTransport = AutoHideToggle.IsChecked == true;

            if (_engine.HasMedia && _engine.CurrentPath != null)
            {
                _settings.LastFile = _engine.CurrentPath;
                if (_engine.Length > TimeSpan.Zero)
                {
                    var position = _seekTargetSeconds is double target && _seekLockUntil > DateTime.UtcNow
                        ? target
                        : _engine.Time.TotalSeconds;
                    _settings.LastPosition = Math.Max(0, position);
                }
            }

            _settings.Playlist = _view.Select(v => v.FilePath).ToList();
            _settings.PlaylistIndex = _current != null ? _view.IndexOf(_current) : 0;

            SettingsStore.Save(_settings);
        }
        catch
        {
            // save is best effort
        }
    }

    private void UpdatePlaybackUi()
    {
        if (!_engine.IsReady) return;

        _engine.ApplyPendingSeek();

        var playing = _engine.IsPlaying;
        PlayGlyph.Glyph = playing ? PauseGlyphConst : PlayGlyphConst;

        var opening = _engine.IsOpening || _prepareBusy > 0;
        UpdateLoadingOverlay(opening);

        var hasMedia = _engine.HasMedia;
        SetPlaceholderVisible(!hasMedia && !opening);
        VideoCover.Visibility = hasMedia ? Visibility.Collapsed : Visibility.Visible;
        TransportBar.Visibility = hasMedia ? Visibility.Visible : Visibility.Collapsed;

        if (hasMedia && _pendingSeekSeconds.HasValue)
        {
            var length = _engine.Length;
            if (length > TimeSpan.Zero)
            {
                var target = _pendingSeekSeconds.Value;
                _pendingSeekSeconds = null;
                if (target > 1 && target < length.TotalSeconds - 3)
                {
                    SeekTo(TimeSpan.FromSeconds(target));
                }
            }
        }

        var len = _engine.Length;
        var displayTime = _engine.Time;

        if (len > TimeSpan.Zero)
        {
            if (!_isSeeking)
            {
                _suppressSeek = true;
                var max = Math.Max(1.0, len.TotalSeconds);
                if (Math.Abs(SeekSlider.Maximum - max) > 0.5) SeekSlider.Maximum = max;

                var sec = displayTime.TotalSeconds;
                if (_seekTargetSeconds is double target && _seekLockUntil > DateTime.UtcNow)
                {
                    if (Math.Abs(sec - target) > 1.0)
                    {
                        sec = target;
                    }
                    else
                    {
                        _seekTargetSeconds = null;
                        _seekLockUntil = default;
                    }
                }
                else
                {
                    _seekTargetSeconds = null;
                }

                SeekSlider.Value = Math.Clamp(sec, 0, SeekSlider.Maximum);
                _suppressSeek = false;
                displayTime = TimeSpan.FromSeconds(sec);
            }
        }
        else if (!_isSeeking)
        {
            _suppressSeek = true;
            SeekSlider.Maximum = 1;
            SeekSlider.Value = 0;
            _suppressSeek = false;
        }

        if (!_isSeeking)
        {
            TimeLabel.Text = FormatTime(displayTime);
            DurationLabel.Text = "/ " + FormatTime(len);
        }

        if (hasMedia)
        {
            var audioCount = _engine.AudioTracks.Count;
            var subCount = _engine.SubtitleTracks.Count;
            if (_comboPath != _engine.CurrentPath || audioCount != _comboAudioCount || subCount != _comboSubCount)
            {
                RefreshTrackCombos();
            }
        }
        else if (AudioTrackCombo.Items.Count > 0 || SubtitleTrackCombo.Items.Count > 0)
        {
            ClearTrackCombos();
        }

        UpdateVolumeGlyph();
        UpdateMediaSession();
    }

    private void UpdateTransportState()
    {
        if (!_engine.IsPlaying || _isMiniPlayer)
        {
            _hideTimer.Stop();
            SetTransportHidden(false);
        }
        else if (_settings.AutoHideTransport && !_isSeeking && !_pointerOverTransport)
        {
            _hideTimer.Stop();
            _hideTimer.Start();
        }
        UpdateSmtcPlaybackStatus();
        UpdatePlaybackUi();
    }

    private void HandleEnded()
    {
        if (_settings.Loop && _current != null)
        {
            var index = _view.IndexOf(_current);
            if (index >= 0)
            {
                PlayAt(index, autoPlay: true);
                return;
            }
        }
        PlayNext(fromUser: false);
    }

    private async void HandleEngineError()
    {
        // libVLC can report an error from a media that was stopped during a rapid file switch.
        // Give the current load a moment to settle and ignore stale errors from superseded loads.
        var generation = _engine.LoadGeneration;
        await Task.Delay(220);
        if (_isClosed || generation != _engine.LoadGeneration) return;
        if (_engine.IsPlaying || _engine.State is VLCState.Paused or VLCState.Opening or VLCState.Buffering) return;
        MarkCurrentUnplayable();
    }

    private void MarkCurrentUnplayable()
    {
        if (_current == null) return;
        _current.MarkUnplayable();
        _current.IsPlaying = false;
        var failedIndex = _view.IndexOf(_current);

        _engine.Unload();
        _current = null;
        _pendingSeekSeconds = null;
        _seekTargetSeconds = null;
        _comboPath = null;
        UpdatePlaybackUi();

        var playable = _view.Where(v => !v.IsUnplayable).ToList();
        if (playable.Count == 0) return;

        VideoItem next;
        if (_settings.Shuffle)
        {
            next = playable[Random.Shared.Next(playable.Count)];
        }
        else
        {
            next = playable[0];
            for (var i = 0; i < _view.Count; i++)
            {
                var idx = (failedIndex + 1 + i) % _view.Count;
                if (!_view[idx].IsUnplayable)
                {
                    next = _view[idx];
                    break;
                }
            }
        }

        var nextIndex = _view.IndexOf(next);
        if (nextIndex >= 0) PlayAt(nextIndex, autoPlay: true);
    }

    // ===================== Transport =====================

    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_engine.HasMedia)
        {
            if (_view.Count > 0) PlayAt(0, autoPlay: true);
            return;
        }
        _engine.TogglePause();
        UpdatePlaybackUi();
    }

    private void StopButton_Click(object sender, RoutedEventArgs e) => StopPlayback();

    private void StopPlayback()
    {
        _engine.Unload();
        if (_current != null) _current.IsPlaying = false;
        _current = null;
        _pendingSeekSeconds = null;
        _seekTargetSeconds = null;
        _comboPath = null;
        _hideTimer.Stop();
        SetTransportHidden(false);
        _transportHidden = false;
        _seekLockUntil = default;
        try { PlaylistList.SelectedIndex = -1; } catch { }
        UpdateSmtcPlaybackStatus();
        UpdatePlaybackUi();
    }

    private void PrevButton_Click(object sender, RoutedEventArgs e) => PlayPrevious(fromUser: true);

    private void NextButton_Click(object sender, RoutedEventArgs e) => PlayNext(fromUser: true);

    private void SeekSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_engine.HasMedia) return;
        _isSeeking = true;
        _hideTimer.Stop();
        SetTransportHidden(false);
    }

    private void SeekSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isSeeking) return;
        _isSeeking = false;
        if (_engine.HasMedia)
        {
            SeekTo(TimeSpan.FromSeconds(SeekSlider.Value));
        }
        ShowTransport();
    }

    private void SeekSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressSeek) return;
        var target = TimeSpan.FromSeconds(e.NewValue);
        if (_isSeeking)
        {
            TimeLabel.Text = FormatTime(target);
            return;
        }
        if (_engine.HasMedia) SeekTo(target);
    }

    private void SeekTo(TimeSpan target)
    {
        if (!_engine.HasMedia) return;

        var length = _engine.Length;
        var seconds = Math.Max(0, target.TotalSeconds);
        if (length > TimeSpan.Zero)
        {
            seconds = Math.Min(seconds, Math.Max(0, length.TotalSeconds - 0.3));
        }

        _engine.Seek(TimeSpan.FromSeconds(seconds));
        _seekTargetSeconds = seconds;
        _seekLockUntil = DateTime.UtcNow.AddMilliseconds(800);
        TimeLabel.Text = FormatTime(TimeSpan.FromSeconds(seconds));
        ScheduleSmtcThumbnail(450);
        UpdateSmtcTimeline();

        if (length > TimeSpan.Zero)
        {
            _suppressSeek = true;
            var max = Math.Max(1.0, length.TotalSeconds);
            if (Math.Abs(SeekSlider.Maximum - max) > 0.5) SeekSlider.Maximum = max;
            SeekSlider.Value = Math.Clamp(seconds, 0, SeekSlider.Maximum);
            _suppressSeek = false;
        }
    }

    private void SeekRelativeSeconds(double deltaSeconds)
    {
        if (!_engine.HasMedia) return;
        var baseSeconds = _seekTargetSeconds is double target && _seekLockUntil > DateTime.UtcNow
            ? target
            : _engine.Time.TotalSeconds;
        SeekTo(TimeSpan.FromSeconds(baseSeconds + deltaSeconds));
        ShowTransport();
    }

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        _engine.Volume = (int)e.NewValue;
        UpdateVolumeGlyph();
    }

    private void VolumeButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleMute();
    }

    private void ToggleMute()
    {
        _engine.Muted = !_engine.Muted;
        UpdateVolumeGlyph();
    }

    private void UpdateVolumeGlyph()
    {
        VolumeGlyph.Glyph = _engine.Muted || _engine.Volume == 0 ? MuteGlyphConst : VolumeGlyphConst;
    }

    private void Speed_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } &&
            double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed) &&
            speed > 0)
        {
            SetSpeed(speed);
        }
    }

    private void SetSpeed(double speed)
    {
        _engine.Rate = (float)speed;
        _settings.Speed = speed;
        UpdateSpeedChecks();
        UpdateSmtcPlaybackRate();
    }

    private void UpdateSpeedChecks()
    {
        Speed025Item.Icon = Math.Abs(_settings.Speed - 0.25) < 0.001 ? CheckIcon() : null;
        Speed05Item.Icon = Math.Abs(_settings.Speed - 0.5) < 0.001 ? CheckIcon() : null;
        Speed075Item.Icon = Math.Abs(_settings.Speed - 0.75) < 0.001 ? CheckIcon() : null;
        Speed1Item.Icon = Math.Abs(_settings.Speed - 1.0) < 0.001 ? CheckIcon() : null;
        Speed125Item.Icon = Math.Abs(_settings.Speed - 1.25) < 0.001 ? CheckIcon() : null;
        Speed15Item.Icon = Math.Abs(_settings.Speed - 1.5) < 0.001 ? CheckIcon() : null;
        Speed2Item.Icon = Math.Abs(_settings.Speed - 2.0) < 0.001 ? CheckIcon() : null;
    }

    private void FullscreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    // ===================== Tracks =====================

    private void RefreshTrackCombos()
    {
        _suppressTracks = true;
        try
        {
            var audio = _engine.AudioTracks;
            var subs = _engine.SubtitleTracks;
            _comboPath = _engine.CurrentPath;
            _comboAudioCount = audio.Count;
            _comboSubCount = subs.Count;

            AudioTrackCombo.Items.Clear();
            AudioTrackCombo.Items.Add(new ComboBoxItem { Content = "Аудио: выкл", Tag = -1 });
            foreach (var t in audio)
            {
                if (t.Id < 0) continue;
                AudioTrackCombo.Items.Add(new ComboBoxItem { Content = t.Name ?? "Дорожка", Tag = t.Id });
            }
            AudioTrackCombo.SelectedIndex = Math.Max(0, IndexOfTag(AudioTrackCombo, _engine.CurrentAudioTrack));

            SubtitleTrackCombo.Items.Clear();
            SubtitleTrackCombo.Items.Add(new ComboBoxItem { Content = "Субтитры: выкл", Tag = -1 });
            foreach (var t in subs)
            {
                if (t.Id < 0) continue;
                SubtitleTrackCombo.Items.Add(new ComboBoxItem { Content = t.Name ?? "Субтитры", Tag = t.Id });
            }
            SubtitleTrackCombo.SelectedIndex = Math.Max(0, IndexOfTag(SubtitleTrackCombo, _engine.CurrentSubtitle));
        }
        finally
        {
            _suppressTracks = false;
        }
    }

    private void ClearTrackCombos()
    {
        _suppressTracks = true;
        try
        {
            _comboPath = null;
            _comboAudioCount = 0;
            _comboSubCount = 0;
            AudioTrackCombo.Items.Clear();
            SubtitleTrackCombo.Items.Clear();
        }
        finally
        {
            _suppressTracks = false;
        }
    }

    private static int IndexOfTag(ComboBox box, int id)
    {
        for (var i = 0; i < box.Items.Count; i++)
        {
            if (box.Items[i] is ComboBoxItem { Tag: int tag } && tag == id) return i;
        }
        return -1;
    }

    private void AudioTrackCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressTracks) return;
        if (AudioTrackCombo.SelectedItem is ComboBoxItem { Tag: int id })
        {
            _engine.SetAudioTrack(id);
        }
    }

    private void SubtitleTrackCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressTracks) return;
        if (SubtitleTrackCombo.SelectedItem is ComboBoxItem { Tag: int id })
        {
            _engine.SetSubtitle(id);
        }
    }

    // ===================== Settings =====================

    private void SidebarToggle_Click(object sender, RoutedEventArgs e)
    {
        UpdateSidebarVisibility();
    }

    private void LoopToggle_Click(object sender, RoutedEventArgs e) => _settings.Loop = LoopToggle.IsChecked == true;

    private void ShuffleToggle_Click(object sender, RoutedEventArgs e) => _settings.Shuffle = ShuffleToggle.IsChecked == true;

    private void AutoHideToggle_Click(object sender, RoutedEventArgs e)
    {
        _settings.AutoHideTransport = AutoHideToggle.IsChecked == true;
        if (!_settings.AutoHideTransport)
        {
            _hideTimer.Stop();
            SetTransportHidden(false);
        }
        else
        {
            ShowTransport();
        }
    }

    private void PassthroughToggle_Click(object sender, RoutedEventArgs e)
    {
        _engine.AudioPassthrough = PassthroughToggle.IsChecked == true;
    }

    private void ToneMappingToggle_Click(object sender, RoutedEventArgs e)
    {
        _engine.ToneMapping = ToneMappingToggle.IsChecked == true;
    }

    private void AspectRatio_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string tag })
        {
            _settings.AspectRatio = tag;
            _engine.AspectRatio = AspectRatioValue(tag);
        }
    }

    private static string AspectRatioValue(string tag) => tag switch
    {
        "16:9" => "16:9",
        "4:3" => "4:3",
        "21:9" => "21:9",
        "1:1" => "1:1",
        _ => string.Empty,
    };

    private void SnapshotMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (!_engine.HasMedia) return;
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ArchVideo");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"snapshot-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        var saved = _engine.TakeSnapshot(path);
        ShowDialog(
            saved ? "Снимок сохранён" : "Не удалось сохранить снимок",
            saved ? path : "Движок не смог сохранить кадр.");
    }

    private void InfoMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var info = _engine.BuildMediaInfo();
        ShowDialog("Информация о файле", string.IsNullOrEmpty(info) ? "Файл не загружен." : info);
    }

    private void ShowDialog(string title, string content)
    {
        try
        {
            _ = new ContentDialog
            {
                Title = title,
                Content = content,
                CloseButtonText = "OK",
                XamlRoot = RootGrid.XamlRoot,
            }.ShowAsync();
        }
        catch { }
    }

    // ===================== Transport auto-hide =====================

    private void VideoArea_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        ShowTransport();
    }

    private bool IsPointerOverTransport(PointerRoutedEventArgs e)
    {
        try
        {
            if (TransportBar.Visibility != Visibility.Visible || _transportHidden) return false;
            var p = e.GetCurrentPoint(TransportBar).Position;
            return p.X >= 0 && p.Y >= 0 && p.X <= TransportBar.ActualWidth && p.Y <= TransportBar.ActualHeight;
        }
        catch
        {
            return false;
        }
    }

    private void RootGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        ShowTransport();

        // Child controls (sliders, buttons) are the actual hit-test targets, so parent
        // PointerEntered/Exited events are not reliable for keeping the bar visible.
        _pointerOverTransport = IsPointerOverTransport(e);
        if (_pointerOverTransport) _hideTimer.Stop();
    }

    private void VideoArea_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && IsInsideElement(source, TransportBar)) return;
        ShowTransport();
        FocusKeySink();
    }

    private static bool IsInsideElement(DependencyObject? child, DependencyObject ancestor)
    {
        while (child != null)
        {
            if (ReferenceEquals(child, ancestor)) return true;
            child = VisualTreeHelper.GetParent(child);
        }
        return false;
    }

    private void FocusKeySink()
    {
        try { KeyFocusSink.Focus(FocusState.Programmatic); } catch { }
    }

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated) return;

        // Windows may leave keyboard focus on the non-client system menu when the
        // window is activated. Once activation settles, move focus into the content
        // (unless the user already focused a control inside the window).
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            try
            {
                var focused = FocusManager.GetFocusedElement(RootGrid.XamlRoot);
                if (focused is DependencyObject element && IsInsideElement(element, RootGrid)) return;
                FocusKeySink();
            }
            catch { }
        });
    }

    private void VideoArea_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        // Moving onto a control inside the transport bar can raise VideoArea.PointerExited;
        // don't treat that as leaving the bar.
        if (IsPointerOverTransport(e))
        {
            _pointerOverTransport = true;
            _hideTimer.Stop();
            return;
        }

        _pointerOverTransport = false;
        if (_settings.AutoHideTransport && !_isMiniPlayer && _engine.IsPlaying && !_isSeeking)
        {
            _hideTimer.Stop();
            _hideTimer.Start();
        }
    }

    private void ShowTransport()
    {
        SetTransportHidden(false);
        if (_settings.AutoHideTransport && !_isMiniPlayer && _engine.IsPlaying && !_isSeeking)
        {
            _hideTimer.Stop();
            _hideTimer.Start();
        }
    }

    private void SetTransportHidden(bool hidden)
    {
        if (_transportHidden == hidden)
        {
            if (hidden) _pointerOverTransport = false;
            return;
        }

        if (hidden) _pointerOverTransport = false;
        _transportHidden = hidden;
        TransportBar.IsHitTestVisible = !hidden;
        AnimateTransportBar(hidden);
    }

    // ===================== Fullscreen =====================

    private void ToggleFullscreen()
    {
        if (_isFullscreen) ExitFullscreen();
        else EnterFullscreen();
    }

    private void EnterFullscreen()
    {
        try
        {
            if (_isMiniPlayer) SetMiniPlayerMode(false);
            var pos = AppWindow.Position;
            var size = AppWindow.Size;
            if (size.Width > 0 && size.Height > 0)
            {
                _normalBounds = new RectInt32(pos.X, pos.Y, size.Width, size.Height);
            }

            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            _isFullscreen = true;
            TitleBarRoot.Visibility = Visibility.Collapsed;
            FullscreenGlyph.Glyph = ExitFullscreenGlyphConst;
            SetTransportHidden(false);
            ShowTransport();
        }
        catch
        {
            _isFullscreen = false;
        }
    }

    private void ExitFullscreen()
    {
        try
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            _isFullscreen = false;
            if (_normalBounds.Width > 0 && _normalBounds.Height > 0)
            {
                AppWindow.MoveAndResize(_normalBounds);
            }
            TitleBarRoot.Visibility = Visibility.Visible;
            FullscreenGlyph.Glyph = FullscreenGlyphConst;
            UpdateTitleBarInsets();
            ShowTransport();
        }
        catch
        {
            // fullscreen is best effort
        }
    }

    // ===================== Helpers =====================

    private static string FormatTime(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    private void Dispatch(Action action)
    {
        if (DispatcherQueue.HasThreadAccess) action();
        else _ = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () => action());
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        SaveState();
        _isClosed = true;
        _uiTimer.Stop();
        _saveTimer.Stop();
        _hideTimer.Stop();
        _resizeTimer.Stop();
        StopAllAnimations();
        CleanupMediaControls();
        CleanupSessionNotifications();
        CleanupTransportBlur();
        try { PlayerView.MediaPlayer = null; } catch { }
        _engine.Dispose();
    }
}
