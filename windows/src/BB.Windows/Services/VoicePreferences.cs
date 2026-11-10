using BB.Infra;

namespace BB.Windows.Services;

/// <summary>
/// Settings → Voice (Mac: BBVoicePreferences): how fast BB talks (0.5× – 1.5×)
/// and whether the spoken words also show as captions in the status island.
/// </summary>
public static class VoicePreferences
{
    public static double SpeedMultiplier
    {
        get => double.TryParse(Settings.Shared.GetString("bbVoiceSpeed", "1.0"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var speed)
            ? Math.Clamp(speed, 0.5, 1.5)
            : 1.0;
        set => Settings.Shared.Set("bbVoiceSpeed", Math.Clamp(value, 0.5, 1.5).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
    }

    public static bool ShowsCaptions
    {
        get => Settings.Shared.GetBool("bbVoiceCaptions", false);
        set => Settings.Shared.Set("bbVoiceCaptions", value);
    }

    /// <summary>BB's natural pace is a touch faster than Azure's default (+6%), scaled by the user's speed.</summary>
    public static string AzureRateText
    {
        get
        {
            var percent = (int)((1.06 * SpeedMultiplier - 1) * 100);
            return percent >= 0 ? $"+{percent}%" : $"{percent}%";
        }
    }
}
