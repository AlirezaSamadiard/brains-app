using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using BB.Infra;
using BB.Speech;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace BB.Windows.Services;

public enum PersianVoice { Dilara, Farid }

/// <summary>
/// Speaks BB's replies sentence by sentence while the AI is still writing
/// (Mac: SpeechOutputEngine). Each sentence starts synthesizing as soon as
/// it's queued, and the audio is played back to back with no gaps.
///
/// Persian: Microsoft Dilara / Farid (Azure, the user's free key); without a
/// key, BB's on-device backup voice. English: Azure → Kokoro (unless an
/// ElevenLabs key is set) → ElevenLabs → the Windows voice.
/// </summary>
public sealed class SpeechOutputEngine
{
    public static SpeechOutputEngine Shared { get; } = new();

    private static readonly HttpClient httpClient = new() { Timeout = TimeSpan.FromSeconds(45) };
    private readonly GaplessSpeechPlayer player = new();
    private readonly Queue<(string Text, Task<AudioClip?> Audio)> queuedSegments = new();
    private CancellationTokenSource playbackCancellation = new();
    private bool isPlaybackLoopRunning;
    private bool hasReportedFirstAudio;

    /// <summary>A short explanation for the status pill when BB can't speak a reply.</summary>
    public static event Action<string>? VoiceNotice;

    /// <summary>Called once per reply, when the first audio actually starts.</summary>
    public event Action? FirstAudioStarted;
    /// <summary>The sentence being heard now and how long it lasts (for captions); null when stopped.</summary>
    public event Action<string?, double>? CaptionChanged;
    /// <summary>When the audio queued so far finishes, so each caption can wait for its own sentence.</summary>
    private DateTime queuedAudioEndsAt = DateTime.MinValue;

    public bool IsPlaying => queuedSegments.Count > 0 || isPlaybackLoopRunning || player.IsPlaying;

    public static bool IsMaleVoice => Settings.Shared.GetString("buddyVoiceGender", "female") == "male";

    public static PersianVoice CurrentPersianVoice =>
        Settings.Shared.GetString(PersianVoiceSettingKey, IsMaleVoice ? "farid" : "dilara") == "farid" ? PersianVoice.Farid : PersianVoice.Dilara;

    public const string PersianVoiceSettingKey = "bbPersianVoice";

    /// <summary>Queues one sentence; synthesis starts right away in the background.</summary>
    public void EnqueueSentence(string rawText)
    {
        var text = rawText.Trim();
        if (!text.Any(char.IsLetter)) { return; }
        var language = SpokenLanguageDetector.Detect(text);
        var cancellationToken = playbackCancellation.Token;
        var audioTask = Task.Run(() => SynthesizeAsync(text, language, cancellationToken), cancellationToken);
        queuedSegments.Enqueue((text, audioTask));
        RunPlaybackLoopIfNeeded();
    }

    public void SpeakText(string text)
    {
        StopPlayback();
        EnqueueSentence(text);
    }

    /// <summary>Stops immediately and drops anything queued.</summary>
    public void StopPlayback()
    {
        playbackCancellation.Cancel();
        playbackCancellation = new CancellationTokenSource();
        queuedSegments.Clear();
        player.Stop();
        isPlaybackLoopRunning = false;
        hasReportedFirstAudio = false;
        queuedAudioEndsAt = DateTime.MinValue;
        CaptionChanged?.Invoke(null, 0);
    }

    private async Task ShowCaptionAtAsync(DateTime startsAt, string text, double seconds, CancellationToken cancellationToken)
    {
        try
        {
            var delay = startsAt - DateTime.UtcNow;
            if (delay > TimeSpan.Zero) { await Task.Delay(delay, cancellationToken); }
            if (!cancellationToken.IsCancellationRequested) { CaptionChanged?.Invoke(text, seconds); }
        }
        catch (OperationCanceledException) { }
    }

    private async void RunPlaybackLoopIfNeeded()
    {
        if (isPlaybackLoopRunning) { return; }
        isPlaybackLoopRunning = true;
        var cancellationToken = playbackCancellation.Token;
        try
        {
            while (!cancellationToken.IsCancellationRequested && queuedSegments.Count > 0)
            {
                var (segmentText, audioTask) = queuedSegments.Dequeue();
                AudioClip? clip;
                try { clip = await audioTask; }
                catch (OperationCanceledException) { break; }
                catch (Exception exception)
                {
                    Log.Error("Speech failed", exception);
                    continue;
                }
                if (cancellationToken.IsCancellationRequested) { break; }
                if (clip is null) { continue; }
                if (!player.Enqueue(clip)) { continue; }
                // The speaker may still be playing earlier sentences: show this
                // sentence's caption when its own audio begins, not when it's queued.
                var startsAt = queuedAudioEndsAt > DateTime.UtcNow ? queuedAudioEndsAt : DateTime.UtcNow;
                var clipSeconds = clip.Samples.Length / (double)clip.SampleRate;
                queuedAudioEndsAt = startsAt.AddSeconds(clipSeconds);
                var captionText = segmentText;
                _ = ShowCaptionAtAsync(startsAt, captionText, clipSeconds, cancellationToken);
                if (!hasReportedFirstAudio)
                {
                    hasReportedFirstAudio = true;
                    FirstAudioStarted?.Invoke();
                }
            }
        }
        catch (Exception exception)
        {
            // Never let an audio problem take BB down.
            Log.Error("Playback failed", exception);
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested) { isPlaybackLoopRunning = false; }
        }
    }

    private static async Task<AudioClip?> SynthesizeAsync(string text, SpokenLanguage language, CancellationToken cancellationToken)
    {
        var keyStore = KeyStore.Shared;
        var azureKey = keyStore.Value(ApiKeyKind.AzureSpeech);
        if (azureKey is not null)
        {
            try
            {
                var region = keyStore.Value(ApiKeyKind.AzureSpeechRegion) ?? "eastus";
                return await SynthesizeWithAzureAsync(text, language, CurrentPersianVoice, IsMaleVoice, azureKey, region, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Log.Error("Azure TTS error", exception);
            }
        }

        // No Azure key: Persian falls back to BB's on-device backup voice.
        if (language == SpokenLanguage.Persian)
        {
            if (!LocalVoiceEngine.Shared.IsReadyForSynthesis)
            {
                VoiceNotice?.Invoke(LocalVoiceEngine.Shared.State == VoicePackState.Downloading
                    ? "Persian voice is still downloading — the answer is in the chat"
                    : "No Persian voice yet — add an Azure key or download Brains' voices");
                return null;
            }
            return await LocalVoiceEngine.Shared.SynthesizeAsync(text, language, IsMaleVoice, cancellationToken);
        }

        var elevenLabsKey = keyStore.Value(ApiKeyKind.ElevenLabs);
        if (elevenLabsKey is null && LocalVoiceEngine.Shared.IsReadyForSynthesis)
        {
            var localClip = await LocalVoiceEngine.Shared.SynthesizeAsync(text, language, IsMaleVoice, cancellationToken);
            if (localClip is not null) { return localClip; }
        }
        if (elevenLabsKey is not null)
        {
            try { return await SynthesizeWithElevenLabsAsync(text, elevenLabsKey, cancellationToken); }
            catch (Exception exception) when (exception is not OperationCanceledException) { Log.Error("ElevenLabs TTS error", exception); }
        }
        return await SynthesizeWithWindowsVoiceAsync(text);
    }

    private static string AzureVoiceName(SpokenLanguage language, PersianVoice persianVoice, bool isMaleVoice) => language switch
    {
        SpokenLanguage.Persian => persianVoice == PersianVoice.Farid ? "fa-IR-FaridNeural" : "fa-IR-DilaraNeural",
        _ => isMaleVoice ? "en-US-AndrewMultilingualNeural" : "en-US-AvaMultilingualNeural",
    };

    private static async Task<AudioClip> SynthesizeWithAzureAsync(string text, SpokenLanguage language, PersianVoice persianVoice, bool isMaleVoice, string azureKey, string region, CancellationToken cancellationToken)
    {
        var voiceName = AzureVoiceName(language, persianVoice, isMaleVoice);
        var locale = language == SpokenLanguage.Persian ? "fa-IR" : "en-US";
        var escapedText = text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        var ssml = $"<speak version='1.0' xml:lang='{locale}'><voice name='{voiceName}'><prosody rate='{VoicePreferences.AzureRateText}'>{escapedText}</prosody></voice></speak>";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{region}.tts.speech.microsoft.com/cognitiveservices/v1")
        {
            Content = new StringContent(ssml, Encoding.UTF8, "application/ssml+xml"),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/ssml+xml");
        request.Headers.Add("Ocp-Apim-Subscription-Key", azureKey);
        // Raw PCM WAV: nothing to decode, and it joins the gapless stream directly.
        request.Headers.Add("X-Microsoft-OutputFormat", "riff-24khz-16bit-mono-pcm");
        request.Headers.Add("User-Agent", "BB");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        var audioBytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (!response.IsSuccessStatusCode || audioBytes.Length == 0)
        {
            throw new InvalidOperationException($"Azure TTS HTTP {(int)response.StatusCode}: {Encoding.UTF8.GetString(audioBytes)}");
        }
        return DecodeWav(audioBytes);
    }

    private static async Task<AudioClip> SynthesizeWithElevenLabsAsync(string text, string apiKey, CancellationToken cancellationToken)
    {
        var voiceId = "21m00Tcm4TlvDq8EAoQx";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://api.elevenlabs.io/v1/text-to-speech/{voiceId}?output_format=pcm_24000")
        {
            Content = new StringContent(new JsonObject
            {
                ["text"] = text,
                ["model_id"] = "eleven_flash_v2_5",
                ["voice_settings"] = new JsonObject { ["stability"] = 0.5, ["similarity_boost"] = 0.75 },
            }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("xi-api-key", apiKey);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        var pcmBytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (!response.IsSuccessStatusCode) { throw new InvalidOperationException($"ElevenLabs HTTP {(int)response.StatusCode}"); }
        return new AudioClip(Pcm16ToFloat(pcmBytes, 0, pcmBytes.Length), 24000);
    }

    /// <summary>Windows' built-in voice (English only), the last fallback.</summary>
    private static async Task<AudioClip?> SynthesizeWithWindowsVoiceAsync(string text)
    {
        try
        {
            using var synthesizer = new global::Windows.Media.SpeechSynthesis.SpeechSynthesizer();
            var englishVoice = global::Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices.FirstOrDefault(voice =>
                voice.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase) && voice.Gender == (IsMaleVoice ? global::Windows.Media.SpeechSynthesis.VoiceGender.Male : global::Windows.Media.SpeechSynthesis.VoiceGender.Female));
            if (englishVoice is not null) { synthesizer.Voice = englishVoice; }
            using var stream = await synthesizer.SynthesizeTextToStreamAsync(text);
            using var reader = new global::Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0));
            var size = (uint)stream.Size;
            await reader.LoadAsync(size);
            var wavBytes = new byte[size];
            reader.ReadBytes(wavBytes);
            return DecodeWav(wavBytes);
        }
        catch (Exception exception)
        {
            Log.Error("Windows voice failed", exception);
            return null;
        }
    }

    public static AudioClip DecodeWav(byte[] wavBytes)
    {
        using var reader = new WaveFileReader(new MemoryStream(wavBytes));
        var sampleProvider = reader.ToSampleProvider();
        if (sampleProvider.WaveFormat.Channels > 1) { sampleProvider = new StereoToMonoSampleProvider(sampleProvider); }
        var samples = new List<float>();
        var buffer = new float[8192];
        int samplesRead;
        while ((samplesRead = sampleProvider.Read(buffer, 0, buffer.Length)) > 0) { samples.AddRange(buffer.AsSpan(0, samplesRead).ToArray()); }
        return new AudioClip(samples.ToArray(), sampleProvider.WaveFormat.SampleRate);
    }

    private static float[] Pcm16ToFloat(byte[] bytes, int offset, int count)
    {
        var samples = new float[count / 2];
        for (var index = 0; index < samples.Length; index++)
        {
            samples[index] = BitConverter.ToInt16(bytes, offset + index * 2) / 32768f;
        }
        return samples;
    }

    // ——— Voice preview (Settings) ———

    public static readonly string PersianPreviewSentence = "سلام! من برینز هستم، دستیار شما. هر وقت سؤالی داشتید، کافیه از من بپرسید.";

    /// <summary>Speaks a short sample in Dilara or Farid. Returns an error message, or null when it played.</summary>
    public async Task<string?> PreviewPersianVoiceAsync(PersianVoice voice)
    {
        var azureKey = KeyStore.Shared.Value(ApiKeyKind.AzureSpeech);
        if (azureKey is null) { return "Add your free Azure Speech key below to hear this voice. Until then, Brains speaks Persian with its built-in backup voice."; }
        try
        {
            var region = KeyStore.Shared.Value(ApiKeyKind.AzureSpeechRegion) ?? "eastus";
            var clip = await SynthesizeWithAzureAsync(PersianPreviewSentence, SpokenLanguage.Persian, voice, voice == PersianVoice.Farid, azureKey, region, CancellationToken.None);
            StopPlayback();
            player.Enqueue(clip);
            return null;
        }
        catch (Exception exception)
        {
            return "Azure couldn't speak: " + exception.Message;
        }
    }
}

/// <summary>
/// Plays sentences back to back on one audio stream with no gaps (Mac:
/// GaplessSpeechPlayer). The output device opens on the first sentence and
/// closes again shortly after BB stops talking.
/// </summary>
public sealed class GaplessSpeechPlayer
{
    private readonly object playerLock = new();
    /// <summary>The speakers' own format (shared-mode mix format), so Windows never has to convert.</summary>
    private int outputSampleRate = 48000;
    private int outputChannels = 2;
    private WasapiOutHolder? output;
    private BufferedWaveProvider? buffer;
    private System.Threading.Timer? idleCloseTimer;

    public bool IsPlaying
    {
        get
        {
            lock (playerLock) { return buffer is not null && buffer.BufferedBytes > 0; }
        }
    }

    /// <summary>Queues a clip; returns false if the speakers couldn't be used (BB keeps going silently).</summary>
    public bool Enqueue(AudioClip clip)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                EnqueueOnce(clip);
                lastAudioTime = DateTime.UtcNow;
                return true;
            }
            catch (Exception exception)
            {
                // The output device changed or vanished: reopen once on the current default.
                Log.Error("Audio output failed — reopening the speakers", exception);
                Stop();
            }
        }
        return false;
    }

    private DateTime lastAudioTime = DateTime.UtcNow;

    private void EnqueueOnce(AudioClip clip)
    {
        lock (playerLock)
        {
            EnsureOutput();
            var samples = clip.SampleRate == outputSampleRate ? clip.Samples : Resample(clip.Samples, clip.SampleRate, outputSampleRate);
            // Mono speech → every speaker channel.
            var interleaved = new float[samples.Length * outputChannels];
            for (var index = 0; index < samples.Length; index++)
            {
                for (var channel = 0; channel < outputChannels; channel++) { interleaved[index * outputChannels + channel] = samples[index]; }
            }
            var bytes = new byte[interleaved.Length * 4];
            Buffer.BlockCopy(interleaved, 0, bytes, 0, bytes.Length);
            buffer!.AddSamples(bytes, 0, bytes.Length);
        }
    }

    private void EnsureOutput()
    {
        idleCloseTimer ??= new System.Threading.Timer(_ => CloseIfIdle(), null, 2000, 2000);
        if (output is not null) { return; }
        try
        {
            using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
            var mixFormat = device.AudioClient.MixFormat;
            outputSampleRate = mixFormat.SampleRate;
            outputChannels = Math.Clamp(mixFormat.Channels, 1, 8);
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't read the speaker format", exception);
        }
        buffer = new BufferedWaveProvider(WaveFormat.CreateIeeeFloatWaveFormat(outputSampleRate, outputChannels))
        {
            BufferDuration = TimeSpan.FromMinutes(5),
            DiscardOnBufferOverflow = true,
            ReadFully = true,
        };
        output = new WasapiOutHolder(buffer);
    }

    /// <summary>
    /// Releases the speakers once BB has been quiet for a few seconds — not
    /// between sentences, where reopening the device caused dropouts.
    /// </summary>
    private void CloseIfIdle()
    {
        try
        {
            lock (playerLock)
            {
                if (buffer is not null && buffer.BufferedBytes > 0) { lastAudioTime = DateTime.UtcNow; return; }
                if ((DateTime.UtcNow - lastAudioTime).TotalSeconds < 6) { return; }
                output?.Dispose();
                output = null;
                buffer = null;
                idleCloseTimer?.Dispose();
                idleCloseTimer = null;
            }
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't release the speakers", exception);
        }
    }

    public void Stop()
    {
        lock (playerLock)
        {
            try
            {
                buffer?.ClearBuffer();
                output?.Dispose();
            }
            catch (Exception exception)
            {
                Log.Error("Couldn't stop audio", exception);
            }
            output = null;
            buffer = null;
        }
    }

    private static float[] Resample(float[] samples, int fromRate, int toRate)
    {
        var source = new RawSourceSampleProvider(samples, fromRate);
        var resampler = new WdlResamplingSampleProvider(source, toRate);
        var output = new List<float>(samples.Length * toRate / fromRate + 1024);
        var readBuffer = new float[8192];
        int samplesRead;
        while ((samplesRead = resampler.Read(readBuffer, 0, readBuffer.Length)) > 0) { output.AddRange(readBuffer.AsSpan(0, samplesRead).ToArray()); }
        return output.ToArray();
    }

    private sealed class RawSourceSampleProvider : ISampleProvider
    {
        private readonly float[] samples;
        private int position;
        public RawSourceSampleProvider(float[] samples, int sampleRate)
        {
            this.samples = samples;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1);
        }
        public WaveFormat WaveFormat { get; }
        public int Read(float[] destination, int offset, int count)
        {
            var available = Math.Min(count, samples.Length - position);
            Array.Copy(samples, position, destination, offset, available);
            position += available;
            return available;
        }
    }

    /// <summary>Shared-mode WASAPI output, 50 ms latency.</summary>
    private sealed class WasapiOutHolder : IDisposable
    {
        private readonly WasapiOut wasapiOut;
        public WasapiOutHolder(IWaveProvider source)
        {
            wasapiOut = new WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, 50);
            wasapiOut.Init(source);
            wasapiOut.Play();
        }
        public void Dispose()
        {
            try { wasapiOut.Stop(); } catch { }
            wasapiOut.Dispose();
        }
    }
}
