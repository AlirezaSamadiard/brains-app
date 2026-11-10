using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BB.Infra;

namespace BB.Windows.Services;

public enum ApiKeyKind { Zai, AzureSpeech, AzureSpeechRegion, ElevenLabs, OpenRouter }

/// <summary>
/// The user's own API keys (nothing secret ships in BB). Stored in
/// %APPDATA%\BB\keys.dat, encrypted with Windows DPAPI so only this Windows
/// account can read it, and unlocked once per launch with Windows Hello —
/// the Windows version of the Mac's 0600 file + Touch ID.
/// </summary>
public sealed class KeyStore
{
    public static KeyStore Shared { get; } = new();

    private Dictionary<string, string> values = new();
    private bool hasLoadedValues;

    public event Action? Changed;

    public bool IsUnlocked { get; private set; }

    public bool IsHelloLockEnabled
    {
        get => Settings.Shared.GetBool("isTouchIDLockEnabled", true);
        set { Settings.Shared.Set("isTouchIDLockEnabled", value); Changed?.Invoke(); }
    }

    private static string StorageName(ApiKeyKind kind) => kind switch
    {
        ApiKeyKind.Zai => "zai-api-key",
        ApiKeyKind.AzureSpeech => "azure-speech-key",
        ApiKeyKind.AzureSpeechRegion => "azure-speech-region",
        ApiKeyKind.ElevenLabs => "elevenlabs-api-key",
        ApiKeyKind.OpenRouter => "openrouter-api-key",
        _ => kind.ToString(),
    };

    /// <summary>Which keys exist — readable while locked (names only).</summary>
    public bool HasValue(ApiKeyKind kind)
    {
        LoadIfNeeded();
        return values.ContainsKey(StorageName(kind)) || BuiltInKeys.Value(StorageName(kind)) is not null;
    }

    /// <summary>The key's value, or null while locked or missing.</summary>
    public string? Value(ApiKeyKind kind)
    {
        // The user's own key wins; otherwise the key that came with the app.
        if (!IsUnlocked) { return BuiltInKeys.Value(StorageName(kind)); }
        LoadIfNeeded();
        return values.TryGetValue(StorageName(kind), out var value) && value.Length > 0 ? value : BuiltInKeys.Value(StorageName(kind));
    }

    public void Save(ApiKeyKind kind, string value)
    {
        LoadIfNeeded();
        var trimmedValue = value.Trim();
        if (trimmedValue.Length == 0) { values.Remove(StorageName(kind)); } else { values[StorageName(kind)] = trimmedValue; }
        Persist();
        Changed?.Invoke();
    }

    /// <summary>Unlocks once per launch: Windows Hello if enabled, otherwise straight away.</summary>
    public async Task<bool> UnlockIfNeededAsync(IntPtr ownerWindow)
    {
        if (IsUnlocked) { return true; }
        LoadIfNeeded();
        if (values.Count == 0 || !IsHelloLockEnabled)
        {
            IsUnlocked = true;
            Changed?.Invoke();
            return true;
        }
        var isVerified = await WindowsHello.VerifyAsync(ownerWindow, "Unlock Brains to use your API keys");
        IsUnlocked = isVerified;
        Changed?.Invoke();
        return isVerified;
    }

    private void LoadIfNeeded()
    {
        if (hasLoadedValues) { return; }
        hasLoadedValues = true;
        try
        {
            if (!File.Exists(Paths.KeysFile)) { return; }
            var plainBytes = ProtectedData.Unprotect(File.ReadAllBytes(Paths.KeysFile), null, DataProtectionScope.CurrentUser);
            values = JsonSerializer.Deserialize<Dictionary<string, string>>(Encoding.UTF8.GetString(plainBytes)) ?? new();
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't read the saved keys", exception);
            values = new();
        }
    }

    private void Persist()
    {
        try
        {
            Directory.CreateDirectory(Paths.RoamingDirectory);
            var plainBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(values));
            File.WriteAllBytes(Paths.KeysFile, ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser));
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't save the keys", exception);
        }
    }
}

/// <summary>Windows Hello (face, fingerprint or PIN), falling back to "allowed" when Hello isn't set up.</summary>
public static class WindowsHello
{
    public static async Task<bool> VerifyAsync(IntPtr ownerWindow, string message)
    {
        try
        {
            var availability = await global::Windows.Security.Credentials.UI.UserConsentVerifier.CheckAvailabilityAsync();
            if (availability != global::Windows.Security.Credentials.UI.UserConsentVerifierAvailability.Available)
            {
                // No Hello on this PC — DPAPI already ties the keys to this Windows account.
                return true;
            }
            var result = await global::Windows.Security.Credentials.UI.UserConsentVerifierInterop.RequestVerificationForWindowAsync(ownerWindow, message);
            return result == global::Windows.Security.Credentials.UI.UserConsentVerificationResult.Verified;
        }
        catch (Exception exception)
        {
            Log.Error("Windows Hello failed", exception);
            return true;
        }
    }
}

/// <summary>
/// The owner's keys, sealed into the app at build time (Mac: BuiltInKeys), so testers
/// use Brains straight away without a key of their own. Never in the source code.
/// Sealing only hides them from a casual look: anyone determined can recover them.
/// </summary>
public static class BuiltInKeys
{
    private static readonly byte[] pad = System.Text.Encoding.UTF8.GetBytes("brains-balance:sealed:v1:7c3e19a4f0d2b856");
    private static readonly Lazy<Dictionary<string, string>> values = new(() =>
    {
        try
        {
            using var stream = typeof(BuiltInKeys).Assembly.GetManifestResourceStream("brains.bin");
            if (stream is null) { return new(); }
            using var memory = new System.IO.MemoryStream();
            stream.CopyTo(memory);
            var opened = memory.ToArray().Select((value, index) => (byte)(value ^ pad[index % pad.Length])).ToArray();
            return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(opened) ?? new();
        }
        catch (Exception) { return new(); }
    });

    public static string? Value(string storageName) => values.Value.TryGetValue(storageName, out var value) && value.Length > 0 ? value : null;

    /// <summary>The main brain comes with the app: no key screen, no key settings.</summary>
    public static bool HasBrain => Value("zai-api-key") is not null;
}
