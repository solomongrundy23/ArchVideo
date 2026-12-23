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
        AddAccelerator(VirtualKey.M, VirtualKeyModifiers.Control, () => { _engine.Muted = !_engine.Muted; UpdateVolumeGlyph(); });
        AddAccelerator(VirtualKey.Left, VirtualKeyModifiers.Control, () => _engine.SeekRelative(-30));
        AddAccelerator(VirtualKey.Right, VirtualKeyModifiers.Control, () => _engine.SeekRelative(30));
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
        _engine.Volume = volume;
        VolumeSlider.Value = volume;
        UpdateVolumeGlyph();
    }

    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (IsTextInputFocused()) return;

        switch (e.Key)
        {
            case VirtualKey.Space:
                if (IsInteractiveFocused()) return;
                if (_engine.HasMedia) _engine.TogglePause();
                e.Handled = true;
                break;

            case VirtualKey.Left:
                if (IsInteractiveFocused()) return;
                _engine.SeekRelative(-5);
                e.Handled = true;
                break;

            case VirtualKey.Right:
                if (IsInteractiveFocused()) return;
                _engine.SeekRelative(5);
                e.Handled = true;
                break;

            case VirtualKey.Up:
                if (IsInteractiveFocused()) return;
                ChangeVolume(5);
                e.Handled = true;
                break;

            case VirtualKey.Down:
                if (IsInteractiveFocused()) return;
                ChangeVolume(-5);
                e.Handled = true;
                break;

            case VirtualKey.Escape:
                if (_isFullscreen) ExitFullscreen();
                e.Handled = true;
                break;
        }
    }

    private bool IsTextInputFocused()
    {
        var element = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(RootGrid.XamlRoot);
        return element is TextBox or RichEditBox or PasswordBox;
    }

    private bool IsInteractiveFocused()
    {
        var element = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(RootGrid.XamlRoot);
        return element is ButtonBase or ToggleButton or ToggleSwitch or Slider or ComboBox;
    }
}
