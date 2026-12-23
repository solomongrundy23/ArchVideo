using System.Collections.ObjectModel;
using ArchVideo.Models;
using ArchVideo.Services;
using LibVLCSharp.Platforms.Windows;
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

    private readonly PlaybackEngine _engine = new();
    private readonly ObservableCollection<VideoItem> _view = new();
    private readonly List<VideoItem> _shuffleBag = new();
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _hideTimer;

    private AppSettings _settings;
    private VideoItem? _current;
    private bool _isSeeking;
    private bool _suppressSeek;
    private bool _suppressTracks;
    private bool _isClosed;
    private bool _isFullscreen;
    private bool _transportHidden;
    private double? _pendingSeekSeconds;
    private string? _comboPath;
    private RectInt32 _normalBounds;

    public MainWindow()
    {
        InitializeComponent();
        _settings = SettingsStore.Load();

        ConfigureWindow();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _uiTimer.Tick += (_, _) => UpdatePlaybackUi();

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _saveTimer.Tick += (_, _) => SaveState();

        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _hideTimer.Tick += (_, _) => { if (_settings.AutoHideTransport && _engine.IsPlaying) SetTransportHidden(true); _hideTimer.Stop(); };

        _engine.Ended += (_, _) => Dispatch(HandleEnded);
        _engine.MediaReady += (_, _) => Dispatch(RefreshTrackCombos);
        _engine.ErrorOccurred += (_, _) => Dispatch(() => MarkCurrentUnplayable());
        _engine.StateChanged += (_, _) => Dispatch(UpdateTransportState);

        PlaylistList.ItemsSource = _view;
        PlayerView.Initialized += PlayerView_Initialized;

        RestoreState();
        LoadStartupArgs();
        SetupAccelerators();
        RootGrid.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(RootGrid_KeyDown), true);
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

        ApplyBackdrop();
    }

    private void ApplyBackdrop()
    {
        try
        {
            if (MicaController.IsSupported())
            {
                SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
            }
        }
        catch
        {
            // backdrop is best effort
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
        VolumeSlider.Value = _settings.Volume;
        SpeedCombo.SelectedIndex = SpeedToIndex(_settings.Speed);
        SidebarToggle.IsChecked = _settings.ShowSidebar;
        LoopToggle.IsChecked = _settings.Loop;
        ShuffleToggle.IsChecked = _settings.Shuffle;
        AutoHideToggle.IsChecked = _settings.AutoHideTransport;
        PassthroughToggle.IsChecked = _settings.AudioPassthrough;
        ToneMappingToggle.IsChecked = _settings.ToneMapping;
        UpdateSidebarVisibility();

        foreach (var path in _settings.Playlist)
        {
            if (File.Exists(path)) _view.Add(new VideoItem(path));
        }
        UpdatePlaylistCount();

        if (!string.IsNullOrWhiteSpace(_settings.LastFile) && File.Exists(_settings.LastFile))
        {
            _pendingSeekSeconds = _settings.LastPosition;
            var index = FindIndexByPath(_settings.LastFile);
            if (index >= 0)
            {
                _current = _view[index];
                PlayAt(index, autoPlay: false);
            }
            else
            {
                PlayFile(_settings.LastFile, autoPlay: false);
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
                    _settings.LastPosition = _engine.Time.TotalSeconds;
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

        var playing = _engine.IsPlaying;
        PlayGlyph.Glyph = playing ? PauseGlyphConst : PlayGlyphConst;

        Placeholder.Visibility = _engine.HasMedia ? Visibility.Collapsed : Visibility.Visible;
        TransportBar.Visibility = _engine.HasMedia ? Visibility.Visible : Visibility.Collapsed;

        if (!_isSeeking)
        {
            _suppressSeek = true;
            var len = _engine.Length;
            if (len > TimeSpan.Zero)
            {
                SeekSlider.Maximum = 1000;
                SeekSlider.Value = Math.Clamp(_engine.Time.TotalSeconds / len.TotalSeconds * 1000.0, 0, 1000);
            }
            else
            {
                SeekSlider.Value = 0;
            }
            _suppressSeek = false;
        }

        TimeLabel.Text = FormatTime(_engine.Time);
        DurationLabel.Text = "/ " + FormatTime(_engine.Length);

        if (_pendingSeekSeconds.HasValue && _engine.HasMedia && _engine.Length > TimeSpan.Zero)
        {
            _engine.Seek(TimeSpan.FromSeconds(_pendingSeekSeconds.Value));
            _pendingSeekSeconds = null;
        }

        if (_engine.HasMedia && _comboPath != _engine.CurrentPath)
        {
            _comboPath = _engine.CurrentPath;
            RefreshTrackCombos();
        }

        UpdateVolumeGlyph();
    }

    private void UpdateTransportState() => UpdatePlaybackUi();

    private void HandleEnded()
    {
        if (_settings.Loop)
        {
            _engine.Seek(TimeSpan.Zero);
            _engine.Play();
            return;
        }
        PlayNext(fromUser: false);
    }

    private void MarkCurrentUnplayable()
    {
        if (_current != null)
        {
            _current.MarkUnplayable();
            if (!_engine.HasMedia) PlayNext(fromUser: false);
        }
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
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        _engine.Stop();
        _engine.Unload();
        if (_current != null) _current.IsPlaying = false;
        _current = null;
        UpdatePlaybackUi();
    }

    private void PrevButton_Click(object sender, RoutedEventArgs e) => PlayPrevious(fromUser: true);

    private void NextButton_Click(object sender, RoutedEventArgs e) => PlayNext(fromUser: true);

    private void SeekSlider_PointerPressed(object sender, PointerRoutedEventArgs e) => _isSeeking = true;

    private void SeekSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _isSeeking = false;
        ApplySeekFromSlider();
        ShowTransport();
    }

    private void SeekSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressSeek) return;
        if (_isSeeking && _engine.HasMedia && _engine.Length > TimeSpan.Zero)
        {
            _engine.Seek(TimeSpan.FromSeconds(e.NewValue / 1000.0 * _engine.Length.TotalSeconds));
        }
    }

    private void ApplySeekFromSlider()
    {
        if (_engine.HasMedia && _engine.Length > TimeSpan.Zero)
        {
            _engine.Seek(TimeSpan.FromSeconds(SeekSlider.Value / 1000.0 * _engine.Length.TotalSeconds));
        }
    }

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        _engine.Volume = (int)e.NewValue;
        UpdateVolumeGlyph();
    }

    private void VolumeButton_Click(object sender, RoutedEventArgs e)
    {
        _engine.Muted = !_engine.Muted;
        UpdateVolumeGlyph();
    }

    private void UpdateVolumeGlyph()
    {
        VolumeGlyph.Glyph = _engine.Muted || _engine.Volume == 0 ? MuteGlyphConst : VolumeGlyphConst;
    }

    private void SpeedCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var speed = SpeedFromIndex(SpeedCombo.SelectedIndex);
        if (speed <= 0) return;
        _engine.Rate = speed;
        _settings.Speed = speed;
    }

    private void FullscreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    // ===================== Tracks =====================

    private void RefreshTrackCombos()
    {
        _suppressTracks = true;
        try
        {
            AudioTrackCombo.Items.Clear();
            foreach (var t in _engine.AudioTracks)
            {
                AudioTrackCombo.Items.Add(new ComboBoxItem { Content = t.Name ?? "Track", Tag = t.Id });
            }
            AudioTrackCombo.SelectedIndex = IndexOfTag(AudioTrackCombo, _engine.CurrentAudioTrack);

            SubtitleTrackCombo.Items.Clear();
            SubtitleTrackCombo.Items.Add(new ComboBoxItem { Content = "Субтитры: выкл", Tag = -1 });
            foreach (var t in _engine.SubtitleTracks)
            {
                SubtitleTrackCombo.Items.Add(new ComboBoxItem { Content = t.Name ?? "Subtitle", Tag = t.Id });
            }
            SubtitleTrackCombo.SelectedIndex = IndexOfTag(SubtitleTrackCombo, _engine.CurrentSubtitle);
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

    private void UpdateSidebarVisibility()
    {
        var show = SidebarToggle.IsChecked == true;
        SidebarColumn.Width = show ? new GridLength(320) : new GridLength(0);
    }

    private void LoopToggle_Click(object sender, RoutedEventArgs e) => _settings.Loop = LoopToggle.IsChecked == true;

    private void ShuffleToggle_Click(object sender, RoutedEventArgs e) => _settings.Shuffle = ShuffleToggle.IsChecked == true;

    private void AutoHideToggle_Click(object sender, RoutedEventArgs e)
    {
        _settings.AutoHideTransport = AutoHideToggle.IsChecked == true;
        if (!_settings.AutoHideTransport) SetTransportHidden(false);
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
        if (_engine.TakeSnapshot(path))
        {
            _ = new ContentDialog
            {
                Title = "Снимок сохранён",
                Content = path,
                CloseButtonText = "OK",
                XamlRoot = RootGrid.XamlRoot,
            }.ShowAsync();
        }
    }

    private void InfoMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var info = _engine.BuildMediaInfo();
        _ = new ContentDialog
        {
            Title = "Информация о файле",
            Content = string.IsNullOrEmpty(info) ? "Файл не загружен." : info,
            CloseButtonText = "OK",
            XamlRoot = RootGrid.XamlRoot,
        }.ShowAsync();
    }

    // ===================== Transport auto-hide =====================

    private void VideoArea_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        ShowTransport();
    }

    private void VideoArea_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_settings.AutoHideTransport && _engine.IsPlaying)
        {
            _hideTimer.Stop();
            _hideTimer.Start();
        }
    }

    private void ShowTransport()
    {
        SetTransportHidden(false);
        if (_settings.AutoHideTransport && _engine.IsPlaying)
        {
            _hideTimer.Stop();
            _hideTimer.Start();
        }
    }

    private void SetTransportHidden(bool hidden)
    {
        _transportHidden = hidden;
        TransportBar.Opacity = hidden ? 0 : 1;
        TransportBar.IsHitTestVisible = !hidden;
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
            _normalBounds = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
            }
            _isFullscreen = true;
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
            if (area != null) AppWindow.MoveAndResize(area.WorkArea);
            AppTitleBar.Visibility = Visibility.Collapsed;
            FullscreenButton.Content = new FontIcon { Glyph = "\uE73F", FontSize = 16 };
        }
        catch
        {
            // fullscreen is best effort
        }
    }

    private void ExitFullscreen()
    {
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(true, true);
            }
            _isFullscreen = false;
            AppWindow.MoveAndResize(_normalBounds);
            AppTitleBar.Visibility = Visibility.Visible;
            FullscreenButton.Content = new FontIcon { Glyph = "\uE740", FontSize = 16 };
        }
        catch
        {
            // fullscreen is best effort
        }
    }

    // ===================== Helpers =====================

    private static string FormatTime(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    private static int SpeedToIndex(double speed) => speed switch
    {
        0.25 => 0, 0.5 => 1, 0.75 => 2, 1.0 => 3, 1.25 => 4, 1.5 => 5, 2.0 => 6,
        _ => 3,
    };

    private static float SpeedFromIndex(int index) => index switch
    {
        0 => 0.25f, 1 => 0.5f, 2 => 0.75f, 3 => 1f, 4 => 1.25f, 5 => 1.5f, 6 => 2f,
        _ => 1f,
    };

    private void Dispatch(Action action)
    {
        if (DispatcherQueue.HasThreadAccess) action();
        else _ = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () => action());
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        SaveState();
        _isClosed = true;
        try { PlayerView.MediaPlayer = null; } catch { }
        _engine.Dispose();
    }
}
