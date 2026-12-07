using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Nova.Desktop;

internal static class ThemeManager
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;

    public static void Apply(string? theme)
    {
        var application = Application.Current;
        var isDark = !string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase);
        application.Resources["CurrentTheme"] = isDark ? "Dark" : "Light";

        var colors = isDark
            ? new Dictionary<string, Color>
            {
                ["BackgroundBrush"] = Color.FromRgb(16, 15, 24),
                ["SidebarBrush"] = Color.FromRgb(20, 19, 34),
                ["SurfaceBrush"] = Color.FromRgb(23, 22, 37),
                ["InputBrush"] = Color.FromRgb(19, 18, 31),
                ["RaisedBrush"] = Color.FromRgb(37, 34, 56),
                ["BorderBrush"] = Color.FromRgb(48, 43, 66),
                ["TextBrush"] = Color.FromRgb(248, 245, 254),
                ["MutedBrush"] = Color.FromRgb(166, 160, 184),
                ["AccentBrush"] = Color.FromRgb(167, 152, 255),
                ["AccentTextBrush"] = Color.FromRgb(255, 255, 255),
                ["HoverBrush"] = Color.FromRgb(48, 43, 71),
                ["SelectedBrush"] = Color.FromRgb(56, 48, 82),
                ["SelectedTextBrush"] = Color.FromRgb(255, 255, 255),
                ["AssistantBubbleBrush"] = Color.FromRgb(28, 26, 43),
                ["UserBubbleBrush"] = Color.FromRgb(42, 38, 63),
                ["BrandIconBrush"] = Color.FromRgb(36, 31, 57),
                ["BrandIconBorderBrush"] = Color.FromRgb(112, 96, 165),
                ["ComposerBorderBrush"] = Color.FromRgb(58, 51, 79),
                ["ControlGlyphBrush"] = Color.FromRgb(208, 201, 225),
                ["SubtleTextBrush"] = Color.FromRgb(208, 203, 225),
                ["ErrorBrush"] = Color.FromRgb(255, 143, 153)
            }
            : new Dictionary<string, Color>
            {
                ["BackgroundBrush"] = Color.FromRgb(248, 246, 252),
                ["SidebarBrush"] = Color.FromRgb(241, 238, 248),
                ["SurfaceBrush"] = Color.FromRgb(255, 255, 255),
                ["InputBrush"] = Color.FromRgb(255, 255, 255),
                ["RaisedBrush"] = Color.FromRgb(244, 241, 250),
                ["BorderBrush"] = Color.FromRgb(218, 211, 230),
                ["TextBrush"] = Color.FromRgb(33, 29, 43),
                ["MutedBrush"] = Color.FromRgb(103, 94, 121),
                ["AccentBrush"] = Color.FromRgb(111, 92, 219),
                ["AccentTextBrush"] = Color.FromRgb(255, 255, 255),
                ["HoverBrush"] = Color.FromRgb(238, 233, 247),
                ["SelectedBrush"] = Color.FromRgb(232, 224, 248),
                ["SelectedTextBrush"] = Color.FromRgb(40, 31, 66),
                ["AssistantBubbleBrush"] = Color.FromRgb(255, 255, 255),
                ["UserBubbleBrush"] = Color.FromRgb(242, 237, 250),
                ["BrandIconBrush"] = Color.FromRgb(239, 233, 251),
                ["BrandIconBorderBrush"] = Color.FromRgb(202, 189, 229),
                ["ComposerBorderBrush"] = Color.FromRgb(210, 201, 225),
                ["ControlGlyphBrush"] = Color.FromRgb(96, 86, 116),
                ["SubtleTextBrush"] = Color.FromRgb(74, 63, 97),
                ["ErrorBrush"] = Color.FromRgb(180, 35, 48)
            };

        foreach (var (key, color) in colors)
            application.Resources[key] = new SolidColorBrush(color);

        application.Resources["BackgroundBrush"] = isDark
            ? new LinearGradientBrush(Color.FromRgb(16, 15, 24), Color.FromRgb(23, 20, 34), 35)
            : new LinearGradientBrush(Color.FromRgb(248, 246, 252), Color.FromRgb(241, 237, 249), 35);
        application.Resources["AccentBrush"] = isDark
            ? new LinearGradientBrush(Color.FromRgb(137, 118, 234), Color.FromRgb(211, 129, 184), 25)
            : new LinearGradientBrush(Color.FromRgb(111, 92, 219), Color.FromRgb(196, 93, 146), 25);
        application.Resources["AccentTextBrush"] = new SolidColorBrush(Colors.White);

        foreach (Window window in application.Windows)
        {
            window.SetResourceReference(Window.BackgroundProperty, "BackgroundBrush");
            window.SetResourceReference(Window.ForegroundProperty, "TextBrush");
            if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
                ApplyTitleBarTheme(window, isDark);
        }
    }

    public static void TrackWindow(Window window)
    {
        window.SetResourceReference(Window.BackgroundProperty, "BackgroundBrush");
        window.SetResourceReference(Window.ForegroundProperty, "TextBrush");
        window.SourceInitialized += (_, _) =>
        {
            var isDark = string.Equals(
                Application.Current.Resources["CurrentTheme"] as string,
                "Dark",
                StringComparison.Ordinal);
            ApplyTitleBarTheme(window, isDark);
        };
    }

    private static void ApplyTitleBarTheme(Window window, bool isDark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
            return;

        var enabled = isDark ? 1 : 0;
        var result = DwmSetWindowAttribute(
            handle, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int));
        if (result != 0)
            DwmSetWindowAttribute(
                handle, DwmwaUseImmersiveDarkModeLegacy, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        IntPtr windowHandle, int attribute, ref int value, int valueSize);
}
