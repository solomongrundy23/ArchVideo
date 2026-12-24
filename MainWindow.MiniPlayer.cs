using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace ArchVideo;

public sealed partial class MainWindow
{
    private const int MiniPlayerWidth = 520;
    private const int MiniPlayerHeight = 380;
    private const uint WmWtsSessionChange = 0x02B1;
    private const int WtsSessionLock = 0x7;
    private const int WtsSessionUnlock = 0x8;
    private const int NotifyForThisSession = 0;

    private bool _isMiniPlayer;
    private bool _miniAutoFromLock;
    private IntPtr _sessionHwnd;
    private MiniSubclassProc? _sessionSubclassProc;

    // ===================== Compact mini-player =====================

    private void MiniPlayerToggle_Click(object sender, RoutedEventArgs e)
    {
        _miniAutoFromLock = false;
        SetMiniPlayerMode(MiniPlayerToggle.IsChecked);
    }

    private void MiniRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        _miniAutoFromLock = false;
        SetMiniPlayerMode(false);
    }

    private void ToggleMiniPlayer()
    {
        _miniAutoFromLock = false;
        SetMiniPlayerMode(!_isMiniPlayer);
    }

    private void SetMiniPlayerMode(bool enabled)
    {
        if (_isMiniPlayer == enabled)
        {
            MiniPlayerToggle.IsChecked = enabled;
            return;
        }

        try
        {
            if (enabled)
            {
                if (_isFullscreen) ExitFullscreen();

                var presenter = AppWindow.Presenter as OverlappedPresenter;
                if (presenter?.State == OverlappedPresenterState.Maximized) presenter.Restore();

                var pos = AppWindow.Position;
                var size = AppWindow.Size;
                if (size.Width > 0 && size.Height > 0)
                {
                    _normalBounds = new RectInt32(pos.X, pos.Y, size.Width, size.Height);
                }

                _isMiniPlayer = true;
                if (presenter != null)
                {
                    presenter.IsMaximizable = false;
                    presenter.IsResizable = false;
                    presenter.IsAlwaysOnTop = true;
                }

                TitleBarControls.Visibility = Visibility.Collapsed;
                MiniRestoreButton.Visibility = Visibility.Visible;
                Sidebar.Visibility = Visibility.Collapsed;
                SidebarColumn.Width = new GridLength(0);
                _hideTimer.Stop();
                SetTransportHidden(false);

                var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
                var work = area?.WorkArea ?? new RectInt32(0, 0, 1920, 1080);
                var scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
                var width = Math.Max(1, (int)Math.Round(MiniPlayerWidth * scale));
                var height = Math.Max(1, (int)Math.Round(MiniPlayerHeight * scale));
                var margin = Math.Max(12, (int)Math.Round(24 * scale));
                var x = work.X + Math.Max(12, work.Width - width - margin);
                var y = work.Y + Math.Max(12, work.Height - height - margin);
                AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
            }
            else
            {
                _isMiniPlayer = false;
                if (AppWindow.Presenter is OverlappedPresenter presenter)
                {
                    presenter.IsAlwaysOnTop = false;
                    presenter.IsMaximizable = true;
                    presenter.IsResizable = true;
                }

                TitleBarControls.Visibility = Visibility.Visible;
                MiniRestoreButton.Visibility = Visibility.Collapsed;
                UpdateSidebarVisibility();
                if (_normalBounds.Width > 0 && _normalBounds.Height > 0)
                {
                    AppWindow.MoveAndResize(_normalBounds);
                }
            }

            MiniPlayerToggle.IsChecked = _isMiniPlayer;
            UpdateTitleBarInsets();
            UpdatePlaybackUi();
            ShowTransport();
        }
        catch
        {
            _isMiniPlayer = enabled;
            MiniPlayerToggle.IsChecked = enabled;
        }
    }

    // ===================== Session lock notifications =====================

    private void SetupSessionNotifications()
    {
        try
        {
            _sessionHwnd = WindowNative.GetWindowHandle(this);
            if (_sessionHwnd == IntPtr.Zero) return;
            _sessionSubclassProc = SessionWindowProc;
            SetWindowSubclass(_sessionHwnd, _sessionSubclassProc, 7, IntPtr.Zero);
            WTSRegisterSessionNotification(_sessionHwnd, NotifyForThisSession);
        }
        catch
        {
            // lock notifications are best effort
        }
    }

    private void CleanupSessionNotifications()
    {
        try
        {
            if (_sessionHwnd != IntPtr.Zero)
            {
                WTSUnRegisterSessionNotification(_sessionHwnd);
                if (_sessionSubclassProc != null)
                {
                    RemoveWindowSubclass(_sessionHwnd, _sessionSubclassProc, 7);
                }
            }
        }
        catch { }
        _sessionHwnd = IntPtr.Zero;
        _sessionSubclassProc = null;
    }

    private IntPtr SessionWindowProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data)
    {
        if (message == WmWtsSessionChange)
        {
            var sessionEvent = wParam.ToInt32();
            if (sessionEvent == WtsSessionLock)
            {
                DispatcherQueue.TryEnqueue(HandleSessionLocked);
            }
            else if (sessionEvent == WtsSessionUnlock)
            {
                DispatcherQueue.TryEnqueue(HandleSessionUnlocked);
            }
        }
        return DefSubclassProc(hWnd, message, wParam, lParam);
    }

    private void HandleSessionLocked()
    {
        if (_isClosed || _isMiniPlayer || !_engine.HasMedia || !_engine.IsPlaying) return;
        _miniAutoFromLock = true;
        SetMiniPlayerMode(true);
    }

    private void HandleSessionUnlocked()
    {
        if (!_miniAutoFromLock) return;
        _miniAutoFromLock = false;
        if (_isMiniPlayer) SetMiniPlayerMode(false);
    }

    private delegate IntPtr MiniSubclassProc(
        IntPtr hWnd,
        uint message,
        IntPtr wParam,
        IntPtr lParam,
        UIntPtr id,
        IntPtr data);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(
        IntPtr hWnd,
        MiniSubclassProc subclassProc,
        UIntPtr id,
        IntPtr data);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(
        IntPtr hWnd,
        MiniSubclassProc subclassProc,
        UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(
        IntPtr hWnd,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int flags);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);
}
