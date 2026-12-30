using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using HardwareMonitor.Core;
using Microsoft.Win32;

namespace HardwareMonitor.App;

/// <summary>Swaps the colours and follows Windows while the choice is "System".</summary>
sealed partial class ThemeSwitcher : IDisposable
{
    readonly Window _window;
    Theme _theme;

    public ThemeSwitcher(Window window, Theme theme)
    {
        _window = window;
        _theme = theme;
        _window.SourceInitialized += (_, _) => PaintTitleBar();
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        Apply();
    }

    public Theme Theme
    {
        get => _theme;
        set { _theme = value; Apply(); }
    }

    bool IsDark => _theme == Theme.Dark || _theme == Theme.System && WindowsIsDark;

    static bool WindowsIsDark =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    void Apply()
    {
        Application.Current.Resources.MergedDictionaries[0] =
            new ResourceDictionary { Source = new Uri($"/HardwareMonitor;component/Themes/{(IsDark ? "Dark" : "Light")}.xaml", UriKind.Relative) };
        PaintTitleBar();
    }

    /// <summary>Gives the title bar the window's own colour. Older Windows versions ignore this.</summary>
    void PaintTitleBar()
    {
        nint handle = new WindowInteropHelper(_window).Handle;
        if (handle == 0) return;
        int dark = IsDark ? 1 : 0, caption = ColorRef("Surface"), text = ColorRef("Ink");
        DwmSetWindowAttribute(handle, 20, in dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        DwmSetWindowAttribute(handle, 35, in caption, sizeof(int)); // DWMWA_CAPTION_COLOR
        DwmSetWindowAttribute(handle, 36, in text, sizeof(int)); // DWMWA_TEXT_COLOR
    }

    static int ColorRef(string brush)
    {
        Color c = ((SolidColorBrush)Application.Current.FindResource(brush)).Color;
        return c.R | c.G << 8 | c.B << 16;
    }

    void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General && _theme == Theme.System) _window.Dispatcher.BeginInvoke(Apply);
    }

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);
}
