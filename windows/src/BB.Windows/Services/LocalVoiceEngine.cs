using System.Diagnostics;
using BB.Infra;
using BB.Speech;
using SherpaOnnx;

namespace BB.Windows.Services;

public enum VoicePackState { NotInstalled, Downloading, Ready, Unavailable }

/// <summary>Mono float audio at a known sample rate.</summary>
public sealed record AudioClip(float[] Samples, int SampleRate);

/// <summary>
/// BB's free, on-device voices through sherpa-onnx (Mac: LocalVoiceEngine):
///   • English: Kokoro-82M v0.19 — Bella (speaker 1) or Michael (speaker 6), 1.05× speed.
///   • Persian backup: Piper "Gyro" int8 — used only when there's no Azure key.
/// Voices load when a shortcut is pressed, synthesize on one thread (the
/// engines aren't thread-safe) and unload after 3 quiet minutes.
/// </summary>
public sealed class LocalVoiceEngine
{
    public static LocalVoiceEngine Shared { get; } = new();

    private const string ReleaseBaseUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/";
    private const string EnglishFolder = "kokoro-en-v0_19";
    private const string PersianBackupFolder = "vits-piper-fa_IR-gyro-medium-int8";
    private const string PersianBackupModelFile = "fa_IR-gyro-medium.onnx";
    public const string ApproximatePackSizeDescription = "370 MB";
    private static readonly TimeSpan idleUnloadDelay = TimeSpan.FromMinutes(3);

    private readonly SemaphoreSlim synthesisLock = new(1, 1);
    private OfflineTts? englishEngine;
    private OfflineTts? persianBackupEngine;
    private CancellationTokenSource? idleUnloadCancellation;

    public VoicePackState State { get; private set; } = VoicePackState.NotInstalled;
    public double DownloadProgress { get; private set; }
    public string DownloadStepDescription { get; private set; } = "";
    public string? UnavailableReason { get; private set; }
    public event Action? StateChanged;

    public bool IsReadyForSynthesis => State == VoicePackState.Ready;

    /// <summary>The full edition ships the voices in the app folder.</summary>
    private static string VoiceFolder(string folderName)
    {
        var bundledFolder = Path.Combine(AppContext.BaseDirectory, "Voices", folderName);
        return Directory.Exists(bundledFolder) ? bundledFolder : Path.Combine(Paths.VoicesDirectory, folderName);
    }

    private static bool IsEnglishInstalled => File.Exists(Path.Combine(VoiceFolder(EnglishFolder), "voices.bin"));
    private static bool IsPersianBackupInstalled => File.Exists(Path.Combine(VoiceFolder(PersianBackupFolder), PersianBackupModelFile));

    private void SetState(VoicePackState state, string? reason = null)
    {
        State = state;
        UnavailableReason = reason;
        StateChanged?.Invoke();
    }

    /// <summary>Marks the voices available if they're downloaded — doesn't load them yet.</summary>
    public void LoadIfInstalled()
    {
        if (IsEnglishInstalled && IsPersianBackupInstalled) { SetState(VoicePackState.Ready); }
        else if (IsEnglishInstalled) { _ = DownloadAndInstallAsync(); } // fetch just the small Persian backup
        else { SetState(VoicePackState.NotInstalled); }
    }

    public async Task DownloadAndInstallAsync()
    {
        if (State == VoicePackState.Downloading) { return; }
        var downloads = new List<(string Folder, string Description)>();
        if (!IsEnglishInstalled) { downloads.Add((EnglishFolder, "English voice")); }
        if (!IsPersianBackupInstalled) { downloads.Add((PersianBackupFolder, "Persian backup voice")); }
        try
        {
            Directory.CreateDirectory(Paths.VoicesDirectory);
            for (var index = 0; index < downloads.Count; index++)
            {
                var (folder, description) = downloads[index];
                DownloadStepDescription = $"{description} ({index + 1}/{downloads.Count})";
                DownloadProgress = 0;
                SetState(VoicePackState.Downloading);
                var archivePath = Path.Combine(Path.GetTempPath(), folder + ".tar.bz2");
                await Downloader.DownloadFileAsync(ReleaseBaseUrl + folder + ".tar.bz2", archivePath, progress =>
                {
                    DownloadProgress = progress;
                    StateChanged?.Invoke();
                });
                await Downloader.ExtractTarBz2Async(archivePath, Paths.VoicesDirectory);
                try { File.Delete(archivePath); } catch { }
            }
            SetState(VoicePackState.Ready);
        }
        catch (Exception exception)
        {
            Log.Error("Voice download failed", exception);
            SetState(VoicePackState.Unavailable, "Voice download failed: " + exception.Message);
        }
    }

    /// <summary>Called when a voice shortcut is pressed: load the voices while the user is still talking.</summary>
    public void Preload()
    {
        if (!IsReadyForSynthesis) { return; }
        ScheduleIdleUnload();
        _ = Task.Run(async () =>
        {
            await synthesisLock.WaitAsync();
            try { LoadEnginesIfNeeded(); }
            finally { synthesisLock.Release(); }
        });
    }

    private void LoadEnginesIfNeeded()
    {
        if (englishEngine is not null && persianBackupEngine is not null) { return; }
        var stopwatch = Stopwatch.StartNew();
        try
        {
            if (englishEngine is null && IsEnglishInstalled)
            {
                var folder = VoiceFolder(EnglishFolder);
                var config = new OfflineTtsConfig();
                config.Model.Kokoro.Model = Path.Combine(folder, "model.onnx");
                config.Model.Kokoro.Voices = Path.Combine(folder, "voices.bin");
                config.Model.Kokoro.Tokens = Path.Combine(folder, "tokens.txt");
                config.Model.Kokoro.DataDir = Path.Combine(folder, "espeak-ng-data");
                config.Model.Kokoro.LengthScale = 1.0f;
                config.Model.NumThreads = 3;
                config.Model.Provider = "cpu";
                config.MaxNumSentences = 1;
                config.SilenceScale = 0.2f;
                englishEngine = new OfflineTts(config);
            }
            if (persianBackupEngine is null && IsPersianBackupInstalled)
            {
                var folder = VoiceFolder(PersianBackupFolder);
                var config = new OfflineTtsConfig();
                config.Model.Vits.Model = Path.Combine(folder, PersianBackupModelFile);
                config.Model.Vits.Tokens = Path.Combine(folder, "tokens.txt");
                config.Model.Vits.DataDir = Path.Combine(folder, "espeak-ng-data");
                config.Model.Vits.NoiseScale = 0.667f;
                config.Model.Vits.NoiseScaleW = 0.8f;
                config.Model.Vits.LengthScale = 1.0f;
                config.Model.NumThreads = 3;
                config.Model.Provider = "cpu";
                config.MaxNumSentences = 1;
                config.SilenceScale = 0.2f;
                persianBackupEngine = new OfflineTts(config);
            }
            Log.Info($"🗣️ Local voices loaded in {stopwatch.Elapsed.TotalSeconds:0.0}s (english: {englishEngine is not null}, persian backup: {persianBackupEngine is not null})");
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't load the voices", exception);
        }
    }

    private void ScheduleIdleUnload()
    {
        idleUnloadCancellation?.Cancel();
        var cancellation = idleUnloadCancellation = new CancellationTokenSource();
        _ = Task.Delay(idleUnloadDelay, cancellation.Token).ContinueWith(async task =>
        {
            if (task.IsCanceled) { return; }
            await synthesisLock.WaitAsync();
            try { UnloadEngines(); }
            finally { synthesisLock.Release(); }
        }, TaskScheduler.Default);
    }

    private void UnloadEngines()
    {
        if (englishEngine is null && persianBackupEngine is null) { return; }
        englishEngine?.Dispose();
        persianBackupEngine?.Dispose();
        englishEngine = null;
        persianBackupEngine = null;
        Log.Info("💤 Local voices unloaded to free memory");
    }

    /// <summary>Speech for one sentence, or null if the voice isn't available.</summary>
    public async Task<AudioClip?> SynthesizeAsync(string text, SpokenLanguage language, bool isMaleVoice, CancellationToken cancellationToken)
    {
        if (!IsReadyForSynthesis) { return null; }
        ScheduleIdleUnload();
        await synthesisLock.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() =>
            {
                LoadEnginesIfNeeded();
                var engine = language == SpokenLanguage.Persian ? persianBackupEngine : englishEngine;
                if (engine is null) { return null; }
                var speakerId = language == SpokenLanguage.Persian ? 0 : (isMaleVoice ? 6 : 1);
                var speed = (language == SpokenLanguage.Persian ? 1.0f : 1.05f) * (float)VoicePreferences.SpeedMultiplier;
                var stopwatch = Stopwatch.StartNew();
                var combinedSamples = new List<float>();
                var sampleRate = 0;
                // The models crash (uncatchable native abort) on over-long input,
                // so long sentences are spoken in safe-sized pieces.
                foreach (var chunk in SafeSynthesisChunks(SanitizedForVoice(PronunciationFriendlyText(text, language))))
                {
                    if (cancellationToken.IsCancellationRequested) { return null; }
                    var generatedAudio = engine.Generate(chunk, speed, speakerId);
                    try
                    {
                        if (generatedAudio.NumSamples > 0)
                        {
                            combinedSamples.AddRange(generatedAudio.Samples);
                            sampleRate = generatedAudio.SampleRate;
                        }
                    }
                    finally
                    {
                        generatedAudio.Dispose();
                    }
                }
                if (combinedSamples.Count == 0 || sampleRate == 0) { return null; }
                var trimmedSamples = TrimmingEdgeSilence(combinedSamples.ToArray(), sampleRate);
                Log.Info($"🗣️ Local voice: {trimmedSamples.Length / (double)sampleRate:0.00}s audio in {stopwatch.Elapsed.TotalSeconds:0.00}s");
                return new AudioClip(trimmedSamples, sampleRate);
            }, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            synthesisLock.Release();
        }
    }

    /// <summary>Keeps 30 ms before and 90 ms after each sentence so they flow into each other.</summary>
    public static float[] TrimmingEdgeSilence(float[] samples, int sampleRate)
    {
        const float silenceThreshold = 0.015f;
        var firstSoundIndex = Array.FindIndex(samples, sample => Math.Abs(sample) > silenceThreshold);
        var lastSoundIndex = Array.FindLastIndex(samples, sample => Math.Abs(sample) > silenceThreshold);
        if (firstSoundIndex < 0 || lastSoundIndex < 0) { return samples; }
        var startIndex = Math.Max(0, firstSoundIndex - sampleRate * 30 / 1000);
        var endIndex = Math.Min(samples.Length, lastSoundIndex + sampleRate * 90 / 1000);
        return samples[startIndex..endIndex];
    }

    /// <summary>Pieces of at most ~200 characters, split at word boundaries.</summary>
    public static List<string> SafeSynthesisChunks(string text)
    {
        const int maximumChunkLength = 200;
        var trimmedText = text.Trim();
        if (trimmedText.Length <= maximumChunkLength) { return trimmedText.Length == 0 ? new() : new() { trimmedText }; }
        var chunks = new List<string>();
        var currentChunk = "";
        foreach (var rawWord in trimmedText.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var word = rawWord.Length > maximumChunkLength ? rawWord[..maximumChunkLength] : rawWord;
            if (currentChunk.Length + word.Length + 1 > maximumChunkLength && currentChunk.Length > 0)
            {
                chunks.Add(currentChunk);
                currentChunk = "";
            }
            currentChunk += currentChunk.Length == 0 ? word : " " + word;
        }
        if (currentChunk.Length > 0) { chunks.Add(currentChunk); }
        return chunks;
    }

    /// <summary>
    /// Keeps only letters, digits, punctuation and spaces: emoji and symbols
    /// can make the native voice engine abort, which would close BB.
    /// </summary>
    public static string SanitizedForVoice(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var category = System.Text.Rune.GetUnicodeCategory(rune);
            var isAllowed = System.Text.Rune.IsLetterOrDigit(rune) || System.Text.Rune.IsWhiteSpace(rune) || System.Text.Rune.IsPunctuation(rune)
                || category is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark
                || rune.Value == 0x200C;
            builder.Append(isAllowed ? rune.ToString() : " ");
        }
        return System.Text.RegularExpressions.Regex.Replace(builder.ToString(), @"\s{2,}", " ").Trim();
    }

    /// <summary>Spell out things the voices mispronounce (e.g. "BB" → "Bee Bee").</summary>
    private static string PronunciationFriendlyText(string text, SpokenLanguage language)
    {
        if (language == SpokenLanguage.Persian)
        {
            return System.Text.RegularExpressions.Regex.Replace(text, @"\bBB\b", "برینز", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }
        var speakableText = System.Text.RegularExpressions.Regex.Replace(text, @"\bBB\b", "Bee Bee", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return System.Text.RegularExpressions.Regex.Replace(speakableText, "BrainsBalance", "Brains Balance", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    public void Shutdown()
    {
        synthesisLock.Wait(TimeSpan.FromSeconds(3));
        UnloadEngines();
    }
}
