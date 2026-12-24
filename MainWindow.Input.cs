using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ArchVideo;

public sealed partial class MainWindow
{
    private void SetupAccelerators()
    {
        AddAccelerator(VirtualKey.O, VirtualKeyModifiers.Control, () => { _ = AddFilesAsync(); });
        AddAccelerator(VirtualKey.O, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => { _ = AddFolderAsync(); });
        AddAccelerator(VirtualKey.N, VirtualKeyModifiers.Control, () => PlayNext(fromUser: true));
        AddAccelerator(VirtualKey.P, VirtualKeyModifiers.Control, () => PlayPrevious(fromUser: true));
        AddAccelerator(VirtualKey.M, VirtualKeyModifiers.Control, ToggleMute);
        AddAccelerator(VirtualKey.M, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, ToggleMiniPlayer);
        AddAccelerator(VirtualKey.Left, VirtualKeyModifiers.Control, () => SeekRelativeSeconds(-30));
        AddAccelerator(VirtualKey.Right, VirtualKeyModifiers.Control, () => SeekRelativeSeconds(30));
        AddAccelerator(VirtualKey.Up, VirtualKeyModifiers.Control, () => ChangeVolume(5));
        AddAccelerator(VirtualKey.Down, VirtualKeyModifiers.Control, () => ChangeVolume(-5));
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.None, ToggleFullscreen);
        AddAccelerator(VirtualKey.F11, VirtualKeyModifiers.None, ToggleFullscreen);
    }

    private void AddAccelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            action();
            args.Handled = true;
        };
        RootGrid.KeyboardAccelerators.Add(accelerator);
    }

    private void ChangeVolume(int delta)
    {
        var volume = Math.Clamp(_engine.Volume + delta, 0, 100);
        VolumeSlider.Value = volume;
        _engine.Volume = volume;
        UpdateVolumeGlyph();
    }

    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (IsTextInputFocused()) return;

        var ctrl = IsCtrlDown();
        switch (e.Key)
        {
            case VirtualKey.Space:
                if (ctrl || IsKeyOwnedByDropdown()) return;
                if (_engine.HasMedia)
                {
                    _engine.TogglePause();
                    UpdatePlaybackUi();
                }
                e.Handled = true;
                break;

            case VirtualKey.Left:
                if (ctrl || IsArrowKeyOwnedByFocusedControl()) return;
                SeekRelativeSeconds(-5);
                e.Handled = true;
                break;

            case VirtualKey.Right:
                if (ctrl || IsArrowKeyOwnedByFocusedControl()) return;
                SeekRelativeSeconds(5);
                e.Handled = true;
                break;

            case VirtualKey.Up:
                if (ctrl || IsArrowKeyOwnedByFocusedControl()) return;
                ChangeVolume(5);
                e.Handled = true;
                break;

            case VirtualKey.Down:
                if (ctrl || IsArrowKeyOwnedByFocusedControl()) return;
                ChangeVolume(-5);
                e.Handled = true;
                break;

            case VirtualKey.M:
                if (ctrl) return;
                ToggleMute();
                e.Handled = true;
                break;

            case VirtualKey.Escape:
                if (_isFullscreen)
                {
                    ExitFullscreen();
                    e.Handled = true;
                }
                else if (_isMiniPlayer)
                {
                    _miniAutoFromLock = false;
                    SetMiniPlayerMode(false);
                    e.Handled = true;
                }
                break;
        }
    }

    private static bool IsCtrlDown()
    {
        try
        {
            var state = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
            return (state & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
        }
        catch
        {
            return false;
        }
    }

    private bool IsTextInputFocused()
    {
        var element = FocusManager.GetFocusedElement(RootGrid.XamlRoot);
        return element is TextBox or RichEditBox or PasswordBox or AutoSuggestBox;
    }

    private bool IsKeyOwnedByDropdown()
    {
        var element = FocusManager.GetFocusedElement(RootGrid.XamlRoot);
        return element is ComboBox or ToggleSwitch;
    }

    private bool IsArrowKeyOwnedByFocusedControl()
    {
        var element = FocusManager.GetFocusedElement(RootGrid.XamlRoot);
        return element is ComboBox or ToggleSwitch or Slider;
    }
}
