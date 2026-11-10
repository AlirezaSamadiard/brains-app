using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using BB.Infra;
using BB.Windows.Native;
using Drawing = System.Drawing;

namespace BB.Windows.Overlays;

public enum BBCursorColor { Blue, Red, Green, Purple, Yellow, Black }

/// <summary>The pointer colors from Settings › Cursor (Mac: BBCursorColor).</summary>
public static class CursorColors
{
    public static BBCursorColor Current => Settings.Shared.GetString("bbCursorColor", "blue") switch
    {
        "red" => BBCursorColor.Red,
        "green" => BBCursorColor.Green,
        "purple" => BBCursorColor.Purple,
        "yellow" => BBCursorColor.Yellow,
        "black" => BBCursorColor.Black,
        _ => BBCursorColor.Blue,
    };

    public static string DisplayName(BBCursorColor color) => color.ToString();

    public static Color ColorOf(BBCursorColor color) => color switch
    {
        BBCursorColor.Red => UI.Theme.Hex("#FF3B4E"),
        BBCursorColor.Green => UI.Theme.Hex("#22C55E"),
        BBCursorColor.Purple => UI.Theme.Hex("#A855F7"),
        BBCursorColor.Yellow => UI.Theme.Hex("#F5B400"),
        BBCursorColor.Black => UI.Theme.Hex("#111114"),
        _ => UI.Theme.Hex("#3380FF"),
    };

    /// <summary>Black would vanish on dark screens, so it glows white.</summary>
    public static Color GlowOf(BBCursorColor color) => color == BBCursorColor.Black ? UI.Theme.Hex("#FFFFFF", 0.9) : ColorOf(color);

    /// <summary>Readable text on top of the color (label bubbles).</summary>
    public static Color LabelOf(BBCursorColor color) => color == BBCursorColor.Yellow ? UI.Theme.Hex("#1A1400") : Colors.White;
}

/// <summary>
/// Base for BB's system-wide drawing windows: borderless, transparent,
/// click-through (unless <see cref="IsClickThrough"/> is false), never takes
/// focus, stays out of Alt+Tab and out of screenshots.
/// </summary>
public class OverlayWindow : Window
{
    protected virtual bool IsClickThrough => true;
    public IntPtr Handle { get; private set; }

    public OverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        SourceInitialized += (_, _) =>
        {
            Handle = new WindowInteropHelper(this).Handle;
            var extendedStyle = (long)Win32.GetWindowLongPtr(Handle, Win32.GWL_EXSTYLE);
            extendedStyle |= Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_LAYERED;
            if (IsClickThrough) { extendedStyle |= Win32.WS_EX_TRANSPARENT; }
            Win32.SetWindowLongPtr(Handle, Win32.GWL_EXSTYLE, new IntPtr(extendedStyle));
            Win32.SetWindowDisplayAffinity(Handle, Win32.WDA_EXCLUDEFROMCAPTURE);
        };
    }

    /// <summary>Makes sure the native window exists (so it can be placed before showing).</summary>
    public void EnsureHandle()
    {
        if (Handle == IntPtr.Zero) { new WindowInteropHelper(this).EnsureHandle(); }
    }

    /// <summary>Places the window on exact physical pixels (per-monitor DPI safe).</summary>
    public void PlacePhysical(Drawing.Rectangle bounds)
    {
        EnsureHandle();
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, bounds.Left, bounds.Top, bounds.Width, bounds.Height, Win32.SWP_NOACTIVATE);
    }

    public void MovePhysical(int left, int top)
    {
        EnsureHandle();
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, left, top, 0, 0, Win32.SWP_NOACTIVATE | Win32.SWP_NOSIZE);
    }

    public void ShowWithoutActivating()
    {
        if (!IsVisible) { Show(); }
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOACTIVATE | Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_SHOWWINDOW);
    }
}

/// <summary>A transparent window covering exactly one monitor; draws in that monitor's DIPs.</summary>
public class MonitorOverlayWindow : OverlayWindow
{
    public Drawing.Rectangle MonitorBounds { get; }
    public double Scale { get; }

    public MonitorOverlayWindow(Drawing.Rectangle monitorBounds)
    {
        MonitorBounds = monitorBounds;
        Scale = Win32.ScaleAt(monitorBounds.Left + monitorBounds.Width / 2, monitorBounds.Top + monitorBounds.Height / 2);
        Width = monitorBounds.Width / Scale;
        Height = monitorBounds.Height / Scale;
        DpiChanged += (_, _) => PlacePhysical(MonitorBounds);
    }

    /// <summary>A physical screen point in this window's DIP space.</summary>
    public Point ToLocal(Drawing.Point physicalPoint) => new((physicalPoint.X - MonitorBounds.Left) / Scale, (physicalPoint.Y - MonitorBounds.Top) / Scale);

    public Rect ToLocal(Drawing.Rectangle physicalRect) => new(
        (physicalRect.Left - MonitorBounds.Left) / Scale, (physicalRect.Top - MonitorBounds.Top) / Scale,
        physicalRect.Width / Scale, physicalRect.Height / Scale);

    public void ShowOnMonitor()
    {
        PlacePhysical(MonitorBounds);
        ShowWithoutActivating();
        PlacePhysical(MonitorBounds);
    }
}
