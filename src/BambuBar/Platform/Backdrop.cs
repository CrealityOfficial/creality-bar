using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace BambuBar.Platform;

/// <summary>System backdrop and caption appearance. On Windows 10 windows keep their solid background.</summary>
public static class Backdrop
{
    public enum Kind { Mica, Acrylic }

    /// <summary>Applies the backdrop once the window has a handle. Returns false where it isn't supported.</summary>
    public static bool Apply(Window window, Kind kind)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        if (!Native.IsWindows11 || SystemParameters.HighContrast) return false;
        var corner = Native.DWMWCP_ROUND;
        Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        var type = kind == Kind.Mica ? Native.DWMSBT_MAINWINDOW : Native.DWMSBT_TRANSIENTWINDOW;
        if (Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int)) != 0) return false;
        // The backdrop shows through wherever WPF draws nothing.
        if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: { } target }) target.BackgroundColor = Colors.Transparent;
        var margins = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        Native.DwmExtendFrameIntoClientArea(hwnd, ref margins);
        window.Background = Brushes.Transparent;
        return true;
    }

    public static void SetDark(IntPtr hwnd, bool dark)
    {
        var value = dark ? 1 : 0;
        if (Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int)) != 0 && !Native.IsWindows11)
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE_LEGACY, ref value, sizeof(int));
    }

    public static void SetCaptionTheme(IntPtr hwnd, bool dark)
    {
        SetDark(hwnd, dark);
        if (Native.IsWindows11)
        {
            // Set explicit dark colours even when Windows itself uses a light app theme.
            var caption = dark ? 0x000000 : Native.DWMWA_COLOR_DEFAULT;
            var text = dark ? 0xFFFFFF : Native.DWMWA_COLOR_DEFAULT;
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_TEXT_COLOR, ref text, sizeof(int));
        }

        // DWM can otherwise keep the previous caption until activation or resize repaints the frame.
        Native.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_FRAMECHANGED | Native.SWP_NOMOVE |
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }
}
