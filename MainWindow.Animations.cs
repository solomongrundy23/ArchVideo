using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace ArchVideo;

public sealed partial class MainWindow
{
    private sealed class MotionState
    {
        public TranslateTransform Transform = null!;
        public Storyboard? Storyboard;
        public bool TargetVisible;
    }

    private MotionState _transportMotion = null!;
    private MotionState _placeholderMotion = null!;
    private MotionState _sidebarMotion = null!;
    private MotionState _loadingMotion = null!;
    private MotionState _dragMotion = null!;
    private MotionState _miniMotion = null!;

    private int _prepareBusy;
    private bool _openingWasActive;
    private DateTime _openingSinceUtc;
    private static readonly TimeSpan LoadingDelay = TimeSpan.FromMilliseconds(120);

    // ===================== Setup =====================

    private void InitializeAnimations()
    {
        _transportMotion = CreateMotion(TransportBar, 0, 18, initiallyVisible: true);
        _placeholderMotion = CreateMotion(Placeholder, 0, 10, initiallyVisible: true);
        _sidebarMotion = CreateMotion(Sidebar, 18, 0, initiallyVisible: false);
        _loadingMotion = CreateMotion(LoadingOverlay, 0, 10, initiallyVisible: false);
        _dragMotion = CreateMotion(DragOverlay, 0, 6, initiallyVisible: false);
        _miniMotion = CreateMotion(MiniRestoreButton, 0, -8, initiallyVisible: false);

        TransportBar.Opacity = 1;
        Placeholder.Opacity = 1;
        Sidebar.Opacity = 0;
        Sidebar.Visibility = Visibility.Collapsed;
        SidebarColumn.Width = new GridLength(0);
        LoadingOverlay.Opacity = 0;
        LoadingOverlay.Visibility = Visibility.Collapsed;
        DragOverlay.Opacity = 0;
        DragOverlay.Visibility = Visibility.Collapsed;
        MiniRestoreButton.Opacity = 0;
        MiniRestoreButton.Visibility = Visibility.Collapsed;
    }

    private static MotionState CreateMotion(FrameworkElement element, double hiddenX, double hiddenY, bool initiallyVisible)
    {
        var transform = new TranslateTransform
        {
            X = initiallyVisible ? 0 : hiddenX,
            Y = initiallyVisible ? 0 : hiddenY,
        };
        element.RenderTransform = transform;
        return new MotionState { Transform = transform, TargetVisible = initiallyVisible };
    }

    private static CubicEase EaseOut() => new() { EasingMode = EasingMode.EaseOut };
    private static CubicEase EaseIn() => new() { EasingMode = EasingMode.EaseIn };

    // ===================== Core helpers =====================

    /// <summary>
    /// Fades and slides an element in/out. Base property values are set to the destination
    /// before the storyboard starts, so interrupting an animation with the opposite one is smooth
    /// and a canceled hide never leaves a half-visible element behind.
    /// </summary>
    private void AnimateVisibility(
        MotionState state,
        FrameworkElement element,
        bool show,
        double hiddenX,
        double hiddenY,
        bool useX,
        int durationMs,
        Action? onHidden = null)
    {
        var fromOpacity = element.Opacity;
        var fromX = state.Transform.X;
        var fromY = state.Transform.Y;
        state.Storyboard?.Stop();

        if (show)
        {
            element.Visibility = Visibility.Visible;
            element.Opacity = 1;
            state.Transform.X = 0;
            state.Transform.Y = 0;
        }
        else
        {
            element.Opacity = 0;
            state.Transform.X = hiddenX;
            state.Transform.Y = hiddenY;
        }

        var duration = new Duration(TimeSpan.FromMilliseconds(durationMs));
        var ease = show ? EaseOut() : EaseIn();
        var sb = new Storyboard();

        var fade = new DoubleAnimation
        {
            From = fromOpacity,
            To = show ? 1 : 0,
            Duration = duration,
            EasingFunction = ease,
        };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");
        sb.Children.Add(fade);

        var slide = new DoubleAnimation
        {
            From = useX ? fromX : fromY,
            To = show ? 0 : (useX ? hiddenX : hiddenY),
            Duration = duration,
            EasingFunction = ease,
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(slide, state.Transform);
        Storyboard.SetTargetProperty(slide, useX ? "X" : "Y");
        sb.Children.Add(slide);

        sb.Completed += (_, _) =>
        {
            if (!ReferenceEquals(state.Storyboard, sb)) return;
            state.Storyboard = null;

            if (show)
            {
                element.Opacity = 1;
                state.Transform.X = 0;
                state.Transform.Y = 0;
            }
            else if (!state.TargetVisible)
            {
                element.Opacity = 0;
                state.Transform.X = hiddenX;
                state.Transform.Y = hiddenY;
                element.Visibility = Visibility.Collapsed;
                onHidden?.Invoke();
            }
        };

        state.Storyboard = sb;
        sb.Begin();
    }

    private void StopAllAnimations()
    {
        foreach (var state in new[] { _transportMotion, _placeholderMotion, _sidebarMotion, _loadingMotion, _dragMotion, _miniMotion })
        {
            try { state?.Storyboard?.Stop(); } catch { }
            if (state != null) state.Storyboard = null;
        }
    }

    // ===================== Transport bar =====================

    private void AnimateTransportBar(bool hidden)
    {
        var fromOpacity = TransportBar.Opacity;
        var fromY = _transportMotion.Transform.Y;
        _transportMotion.Storyboard?.Stop();

        TransportBar.Opacity = hidden ? 0 : 1;
        _transportMotion.Transform.Y = hidden ? 18 : 0;

        var duration = new Duration(TimeSpan.FromMilliseconds(hidden ? 170 : 220));
        var ease = hidden ? EaseIn() : EaseOut();
        var sb = new Storyboard();

        var fade = new DoubleAnimation
        {
            From = fromOpacity,
            To = hidden ? 0 : 1,
            Duration = duration,
            EasingFunction = ease,
        };
        Storyboard.SetTarget(fade, TransportBar);
        Storyboard.SetTargetProperty(fade, "Opacity");
        sb.Children.Add(fade);

        var slide = new DoubleAnimation
        {
            From = fromY,
            To = hidden ? 18 : 0,
            Duration = duration,
            EasingFunction = ease,
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(slide, _transportMotion.Transform);
        Storyboard.SetTargetProperty(slide, "Y");
        sb.Children.Add(slide);

        sb.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_transportMotion.Storyboard, sb)) return;
            _transportMotion.Storyboard = null;
            if (hidden && _transportHidden)
            {
                TransportBar.Opacity = 0;
                _transportMotion.Transform.Y = 18;
                ClearTransportBlur();
            }
            else if (!hidden && !_transportHidden)
            {
                TransportBar.Opacity = 1;
                _transportMotion.Transform.Y = 0;
            }
        };

        _transportMotion.Storyboard = sb;
        sb.Begin();
    }

    // ===================== Placeholder / loading =====================

    private void SetPlaceholderVisible(bool visible)
    {
        if (_placeholderMotion.TargetVisible == visible) return;
        _placeholderMotion.TargetVisible = visible;
        AnimateVisibility(_placeholderMotion, Placeholder, visible, 0, 10, useX: false, visible ? 220 : 150);
    }

    private void BeginPreparing()
    {
        if (_prepareBusy == 0 && !_engine.IsOpening)
        {
            LoadingDetail.Text = "Подготовка файлов";
        }
        _prepareBusy++;
    }

    private void EndPreparing()
    {
        if (_prepareBusy > 0) _prepareBusy--;
    }

    private void UpdateLoadingOverlay(bool opening)
    {
        var now = DateTime.UtcNow;
        if (opening && !_openingWasActive) _openingSinceUtc = now;
        _openingWasActive = opening;

        var visible = opening && now - _openingSinceUtc >= LoadingDelay;
        if (_loadingMotion.TargetVisible == visible) return;

        _loadingMotion.TargetVisible = visible;
        if (visible)
        {
            LoadingRing.IsActive = true;
            AnimateVisibility(_loadingMotion, LoadingOverlay, true, 0, 10, useX: false, 200);
        }
        else
        {
            AnimateVisibility(_loadingMotion, LoadingOverlay, false, 0, 10, useX: false, 150, () =>
            {
                if (!_loadingMotion.TargetVisible) LoadingRing.IsActive = false;
            });
        }
    }

    // ===================== Sidebar =====================

    private void UpdateSidebarVisibility(bool animate = true)
    {
        var show = SidebarToggle.IsChecked == true;

        if (!animate)
        {
            _sidebarMotion.TargetVisible = show;
            _sidebarMotion.Storyboard?.Stop();
            _sidebarMotion.Storyboard = null;
            SidebarColumn.Width = show ? new GridLength(320) : new GridLength(0);
            Sidebar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Sidebar.Opacity = show ? 1 : 0;
            _sidebarMotion.Transform.X = show ? 0 : 18;
            return;
        }

        if (show == _sidebarMotion.TargetVisible)
        {
            if (show) return;
            if (Sidebar.Visibility != Visibility.Visible) return;
        }

        _sidebarMotion.TargetVisible = show;
        if (show)
        {
            SidebarColumn.Width = new GridLength(320);
            AnimateVisibility(_sidebarMotion, Sidebar, true, 18, 0, useX: true, 240);
        }
        else
        {
            AnimateVisibility(_sidebarMotion, Sidebar, false, 18, 0, useX: true, 160, () =>
            {
                if (_sidebarMotion.TargetVisible) return;
                Sidebar.Visibility = Visibility.Collapsed;
                SidebarColumn.Width = new GridLength(0);
            });
        }
    }

    private void CollapseSidebarImmediate()
    {
        _sidebarMotion.TargetVisible = false;
        _sidebarMotion.Storyboard?.Stop();
        _sidebarMotion.Storyboard = null;
        Sidebar.Visibility = Visibility.Collapsed;
        Sidebar.Opacity = 0;
        _sidebarMotion.Transform.X = 18;
        SidebarColumn.Width = new GridLength(0);
    }

    // ===================== Drag overlay / mini restore =====================

    private void SetDragOverlayVisible(bool visible)
    {
        if (_dragMotion.TargetVisible == visible) return;
        _dragMotion.TargetVisible = visible;
        AnimateVisibility(_dragMotion, DragOverlay, visible, 0, 6, useX: false, visible ? 170 : 120);
    }

    private void SetMiniRestoreVisible(bool visible)
    {
        if (_miniMotion.TargetVisible == visible) return;
        _miniMotion.TargetVisible = visible;
        AnimateVisibility(_miniMotion, MiniRestoreButton, visible, 0, -8, useX: false, visible ? 190 : 140);
    }
}
