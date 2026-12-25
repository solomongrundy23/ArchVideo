using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace ArchVideo;

public sealed partial class MainWindow
{
    private string _theme = "Dark";

    private void ApplyTheme(string theme)
    {
        _theme = theme;

        RootGrid.RequestedTheme = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" or "Amoled" or "NewYear" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        ApplyBackground();
        ApplySurfaceTheme();
        ApplyTitleBarColors();
        UpdateThemeChecks();
        UpdateWindowIcon();
        _settings.Theme = theme;
    }

    private void ApplyBackground()
    {
        try
        {
            if (_theme == "Amoled")
            {
                RootGrid.Background = new SolidColorBrush(ColorFromHex("#FF000000"));
                return;
            }
            if (_theme == "NewYear")
            {
                RootGrid.Background = new SolidColorBrush(ColorFromHex("#FF061009"));
                return;
            }

            if (MicaController.IsSupported())
            {
                SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
                RootGrid.Background = new SolidColorBrush(Colors.Transparent);
                return;
            }

            SystemBackdrop = null;
            RootGrid.Background = new SolidColorBrush(IsDarkTheme()
                ? Windows.UI.Color.FromArgb(255, 0, 0, 0)
                : Windows.UI.Color.FromArgb(255, 243, 243, 243));
        }
        catch
        {
            try { RootGrid.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 24, 24, 28)); } catch { }
        }
    }

    // Brushes from ThemeResources are frozen, so themed surfaces use their own brushes
    // instead of mutating shared resources.
    private void ApplySurfaceTheme()
    {
        var dark = IsDarkTheme();

        var sidebarColor = _theme switch
        {
            "Amoled" => "#FF000000",
            "NewYear" => "#FF0B1F13",
            _ when !dark => "#FFF7F7F7",
            _ => "#FF080808",
        };
        Sidebar.Background = new SolidColorBrush(ColorFromHex(sidebarColor));

        var titleColor = _theme switch
        {
            "NewYear" => "#FF8FC9A6",
            "Amoled" => "#FFE8E8E8",
            _ when !dark => "#FF000000",
            _ => "#FFFFFFFF",
        };
        AppTitleText.Foreground = new SolidColorBrush(ColorFromHex(titleColor));
        PlaylistHeader.Foreground = new SolidColorBrush(ColorFromHex(titleColor));

        TransportTintLayer.Background = new SolidColorBrush(ColorFromHex(_theme == "NewYear" ? "#B30A1A10" : "#B3000000"));
        if (_theme == "NewYear")
        {
            TransportBar.BorderBrush = new SolidColorBrush(ColorFromHex("#FF1E5A36"));
            TransportBar.BorderThickness = new Thickness(0, 1, 0, 0);
        }
        else
        {
            TransportBar.BorderBrush = null;
            TransportBar.BorderThickness = new Thickness(0);
        }

        PlayButton.Background = _theme == "NewYear"
            ? new SolidColorBrush(ColorFromHex("#FFC62828"))
            : new SolidColorBrush(Colors.Transparent);
    }

    private void ApplyTitleBarColors()
    {
        try
        {
            var bar = AppWindow.TitleBar;
            var dark = IsDarkTheme();
            var foreground = dark ? Colors.White : Colors.Black;
            bar.ButtonBackgroundColor = Colors.Transparent;
            bar.ButtonInactiveBackgroundColor = Colors.Transparent;
            bar.ButtonForegroundColor = foreground;
            bar.ButtonInactiveForegroundColor = dark
                ? Windows.UI.Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)
                : Windows.UI.Color.FromArgb(0x99, 0x00, 0x00, 0x00);
            bar.ButtonHoverForegroundColor = foreground;
            bar.ButtonPressedForegroundColor = foreground;
            bar.ButtonHoverBackgroundColor = dark
                ? Windows.UI.Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)
                : Windows.UI.Color.FromArgb(0x18, 0x00, 0x00, 0x00);
            bar.ButtonPressedBackgroundColor = dark
                ? Windows.UI.Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)
                : Windows.UI.Color.FromArgb(0x28, 0x00, 0x00, 0x00);
        }
        catch
        {
            // caption button theming is best effort
        }
    }

    private static Windows.UI.Color ColorFromHex(string hex) =>
        Windows.UI.Color.FromArgb(
            Convert.ToByte(hex.Substring(1, 2), 16),
            Convert.ToByte(hex.Substring(3, 2), 16),
            Convert.ToByte(hex.Substring(5, 2), 16),
            Convert.ToByte(hex.Substring(7, 2), 16));

    private bool IsDarkTheme() =>
        _theme is "Dark" or "Amoled" or "NewYear" ||
        (_theme != "Light" && SystemUsesDarkTheme());

    private static bool SystemUsesDarkTheme()
    {
        try
        {
            var background = new UISettings().GetColorValue(UIColorType.Background);
            return background.R < 128 && background.G < 128 && background.B < 128;
        }
        catch
        {
            return true;
        }
    }

    private void UpdateWindowIcon()
    {
        try
        {
            var iconName = IsDarkTheme() ? "AppIconDark.ico" : "AppIconLight.ico";
            var icon = Path.Combine(AppContext.BaseDirectory, "Assets", iconName);
            if (File.Exists(icon)) AppWindow.SetIcon(icon);
        }
        catch
        {
            // icon is best effort
        }
    }

    private void UpdateThemeChecks()
    {
        ThemeSystemItem.Icon = _theme == "System" ? CheckIcon() : null;
        ThemeLightItem.Icon = _theme == "Light" ? CheckIcon() : null;
        ThemeDarkItem.Icon = _theme == "Dark" ? CheckIcon() : null;
        ThemeAmoledItem.Icon = _theme == "Amoled" ? CheckIcon() : null;
        ThemeNewYearItem.Icon = _theme == "NewYear" ? CheckIcon() : null;
    }

    private static FontIcon CheckIcon() => new() { Glyph = "\uE73E", FontSize = 12 };

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string theme })
        {
            ApplyTheme(theme);
        }
    }
}
