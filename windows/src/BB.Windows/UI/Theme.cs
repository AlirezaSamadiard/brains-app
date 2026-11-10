using System.Windows;
using System.Windows.Media;
using BB.Infra;
using Microsoft.Win32;

namespace BB.Windows.UI;

public enum BBAppearance { System, Light, Dark }

/// <summary>
/// BB's light and dark palettes — exactly the Mac's BuddyWindowPalette tokens
/// (BB-Design.md §2). Every window uses DynamicResource keys, so switching
/// theme repaints everything at once.
/// </summary>
public static class Theme
{
    public static event Action? Changed;
    public static bool IsDark { get; private set; }

    public static BBAppearance Appearance
    {
        get => Settings.Shared.GetString("bbAppearance", "system") switch
        {
            "light" => BBAppearance.Light,
            "dark" => BBAppearance.Dark,
            _ => BBAppearance.System,
        };
        set
        {
            Settings.Shared.Set("bbAppearance", value.ToString().ToLowerInvariant());
            Apply();
        }
    }

    public static string DisplayName(BBAppearance appearance) => appearance switch
    {
        BBAppearance.Light => "Light",
        BBAppearance.Dark => "Dark",
        _ => "Auto",
    };

    /// <summary>One tap cycles Auto → Light → Dark.</summary>
    public static BBAppearance Next(BBAppearance appearance) => appearance switch
    {
        BBAppearance.System => BBAppearance.Light,
        BBAppearance.Light => BBAppearance.Dark,
        _ => BBAppearance.System,
    };

    private static ResourceDictionary? activeDictionary;

    public static void Initialize()
    {
        SystemEvents.UserPreferenceChanged += (_, eventArgs) =>
        {
            if (eventArgs.Category == UserPreferenceCategory.General && Appearance == BBAppearance.System)
            {
                Application.Current.Dispatcher.BeginInvoke(Apply);
            }
        };
        Apply();
    }

    public static bool SystemUsesDarkApps()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int useLight && useLight == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool SystemTaskbarIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is not int useLight || useLight == 0;
        }
        catch
        {
            return true;
        }
    }

    public static void Apply()
    {
        IsDark = Appearance switch
        {
            BBAppearance.Dark => true,
            BBAppearance.Light => false,
            _ => SystemUsesDarkApps(),
        };
        var dictionary = Build(IsDark);
        var mergedDictionaries = Application.Current.Resources.MergedDictionaries;
        if (activeDictionary is not null) { mergedDictionaries.Remove(activeDictionary); }
        mergedDictionaries.Add(dictionary);
        activeDictionary = dictionary;
        Changed?.Invoke();
    }

    public static Color Hex(string hex, double opacity = 1)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        color.A = (byte)Math.Round(255 * opacity);
        return color;
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static ResourceDictionary Build(bool dark)
    {
        Color Pick(string lightHex, string darkHex) => Hex(dark ? darkHex : lightHex);
        Color Ink(double lightOpacity, double darkOpacity) => dark ? Hex("#FFFFFF", darkOpacity) : Hex("#000000", lightOpacity);

        var pillTop = Pick("#2A2A31", "#FFFFFF");
        var pillBottom = Pick("#0B0B0E", "#DCDCE3");
        var pillGradient = new LinearGradientBrush(pillTop, pillBottom, 90);
        pillGradient.Freeze();
        var brainGradient = new LinearGradientBrush(Pick("#26262E", "#FFFFFF"), Pick("#3A3A44", "#E4E4EC"), new Point(0, 0), new Point(0, 1));
        brainGradient.Freeze();

        return new ResourceDictionary
        {
            ["WindowBackground"] = Frozen(Pick("#F6F6F8", "#0E0E10")),
            ["SidebarBackground"] = Frozen(Pick("#EDEDF1", "#18181B")),
            ["CardBackground"] = Frozen(Pick("#FFFFFF", "#1F1F23")),
            ["TextPrimary"] = Frozen(Pick("#111114", "#F2F2F5")),
            ["TextSecondary"] = Frozen(Pick("#52525C", "#A1A1AA")),
            ["TextTertiary"] = Frozen(Pick("#8A8A96", "#6B6B75")),
            ["PillTop"] = Frozen(pillTop),
            ["PillBottom"] = Frozen(pillBottom),
            ["PillGradient"] = pillGradient,
            ["PillTopTint"] = Frozen(Color.FromArgb(31, pillTop.R, pillTop.G, pillTop.B)),
            ["ButtonLabel"] = Frozen(Pick("#FFFFFF", "#0B0B0E")),
            ["AccentText"] = Frozen(Pick("#111114", "#FFFFFF")),
            ["AccentTextFaint"] = Frozen(dark ? Hex("#FFFFFF", 0.6) : Hex("#111114", 0.6)),
            ["UserBubble"] = Frozen(Pick("#111114", "#F2F2F5")),
            ["UserBubbleText"] = Frozen(Pick("#FFFFFF", "#0B0B0E")),
            ["RowSelected"] = Frozen(Ink(0.07, 0.07)),
            ["RowHover"] = Frozen(Ink(0.04, 0.04)),
            ["Hairline"] = Frozen(Ink(0.09, 0.07)),
            ["SubtleFill"] = Frozen(Ink(0.05, 0.06)),
            ["SubtleFillStrong"] = Frozen(Ink(0.09, 0.10)),
            ["SubtleStroke"] = Frozen(Ink(0.12, 0.14)),
            ["ButtonGlowColor"] = Ink(0.25, 0.25),
            ["BrainGradient"] = brainGradient,
            ["BrainGlow"] = Frozen(Pick("#9A9AA8", "#C8C8D4")),
            // macOS switches and segmented controls use the system accent blue.
            ["SwitchOn"] = Frozen(Pick("#007AFF", "#0A84FF")),
            ["SwitchOff"] = Frozen(Ink(0.12, 0.18)),
            ["SegmentSelected"] = Frozen(Pick("#FFFFFF", "#5B5B63")),
            ["Success"] = Frozen(Hex("#34D399")),
            ["SuccessSoft"] = Frozen(Hex("#34D399", 0.85)),
            ["Warning"] = Frozen(Hex("#FFB224")),
            ["WarningText"] = Frozen(Hex("#F1A10D")),
            ["Destructive"] = Frozen(Hex("#E5484D")),
            ["CodeBackground"] = Frozen(Hex("#16161A")),
            ["CodeText"] = Frozen(Hex("#E6E6EA")),
            ["SwatchBackground"] = Frozen(Hex("#202024")),
            ["Transparent"] = Brushes.Transparent,
        };
    }
}
