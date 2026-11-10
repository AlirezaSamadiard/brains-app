using System.Text.Json;
using System.Text.Json.Nodes;

namespace BB.Infra;

/// <summary>
/// BB's preferences — the Windows stand-in for the Mac's UserDefaults, with
/// the same key names (bbAppearance, bbCursorColor, buddyVoiceGender,
/// bbPersianVoice, buddyListeningLanguage, bbLastAgent, …) in
/// %APPDATA%\BB\settings.json.
/// </summary>
public sealed class Settings
{
    public static Settings Shared { get; } = new();

    private readonly object valuesLock = new();
    private JsonObject values;

    /// <summary>Raised (with the key) whenever a value changes.</summary>
    public event Action<string>? Changed;

    private Settings()
    {
        values = Load();
    }

    private static JsonObject Load()
    {
        try
        {
            if (File.Exists(Paths.SettingsFile) && JsonNode.Parse(File.ReadAllText(Paths.SettingsFile)) is JsonObject storedValues)
            {
                return storedValues;
            }
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't read settings", exception);
        }
        return new JsonObject();
    }

    /// <summary>Reloads from disk (used by tests that override the data folder).</summary>
    public void Reload()
    {
        lock (valuesLock) { values = Load(); }
    }

    public string GetString(string key, string defaultValue = "")
    {
        lock (valuesLock)
        {
            return values[key] is JsonValue value && value.TryGetValue(out string? text) ? text : defaultValue;
        }
    }

    public bool GetBool(string key, bool defaultValue)
    {
        lock (valuesLock)
        {
            return values[key] is JsonValue value && value.TryGetValue(out bool flag) ? flag : defaultValue;
        }
    }

    public bool Contains(string key)
    {
        lock (valuesLock) { return values.ContainsKey(key); }
    }

    public List<string> GetStringList(string key)
    {
        lock (valuesLock)
        {
            return values[key] is JsonArray array
                ? array.Select(item => item?.GetValue<string>() ?? "").Where(item => item.Length > 0).ToList()
                : new List<string>();
        }
    }

    public void Set(string key, string value) => SetNode(key, JsonValue.Create(value));
    public void Set(string key, bool value) => SetNode(key, JsonValue.Create(value));
    public void Set(string key, IEnumerable<string> value) => SetNode(key, new JsonArray(value.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray()));

    private void SetNode(string key, JsonNode? node)
    {
        string serializedValues;
        lock (valuesLock)
        {
            values[key] = node;
            serializedValues = values.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        try
        {
            Directory.CreateDirectory(Paths.RoamingDirectory);
            var temporaryFile = Paths.SettingsFile + ".tmp";
            File.WriteAllText(temporaryFile, serializedValues);
            File.Move(temporaryFile, Paths.SettingsFile, overwrite: true);
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't save settings", exception);
        }
        Changed?.Invoke(key);
    }
}
