using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using BB.Infra;
using BB.Windows.Native;

namespace BB.Windows.Services;

public enum EngineState { ModelMissing, Downloading, Starting, Ready, Unavailable }

/// <summary>
/// On-device Persian + English speech recognition (Mac:
/// WhisperTranscriptionProvider / WhisperEngineManager). A bundled
/// whisper-server.exe runs on 127.0.0.1 with the model loaded, starts on the
/// first shortcut press and sleeps after 3 idle minutes. The process sits in
/// a Job Object so it can never outlive BB.
/// </summary>
public sealed class WhisperEngine
{
    public static WhisperEngine Shared { get; } = new();

    public const string ModelFileName = "ggml-large-v3-turbo-q5_0.bin";
    public const string ModelDownloadUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin";
    public const string ApproximateModelSizeDescription = "574 MB";
    private static readonly TimeSpan idleShutdownDelay = TimeSpan.FromMinutes(3);

    private static readonly HttpClient httpClient = new() { Timeout = TimeSpan.FromSeconds(45) };
    private readonly object processLock = new();
    private Process? serverProcess;
    private int serverPort;
    private Task<int?>? startingTask;
    private CancellationTokenSource? idleShutdownCancellation;
    private IntPtr jobHandle;

    public EngineState State { get; private set; } = EngineState.ModelMissing;
    public double DownloadProgress { get; private set; }
    public string? UnavailableReason { get; private set; }
    public event Action? StateChanged;

    public static string ServerExecutablePath => Path.Combine(AppContext.BaseDirectory, "whisper", "whisper-server.exe");

    /// <summary>The full edition ships the model inside the app folder.</summary>
    public static string ModelFilePath
    {
        get
        {
            var bundledModel = Path.Combine(AppContext.BaseDirectory, "Models", ModelFileName);
            return File.Exists(bundledModel) ? bundledModel : Path.Combine(Paths.ModelsDirectory, ModelFileName);
        }
    }

    public static string LanguageCode => Settings.Shared.GetString("buddyListeningLanguage", "auto") switch
    {
        "en" => "en",
        "fa" => "fa",
        _ => "auto",
    };

    private void SetState(EngineState state, string? reason = null)
    {
        State = state;
        UnavailableReason = reason;
        StateChanged?.Invoke();
    }

    public void RefreshState()
    {
        if (State is EngineState.Downloading or EngineState.Starting) { return; }
        if (!File.Exists(ServerExecutablePath)) { SetState(EngineState.Unavailable, "The speech engine is missing — reinstall Brains."); return; }
        SetState(File.Exists(ModelFilePath) ? EngineState.Ready : EngineState.ModelMissing);
    }

    public async Task DownloadModelAsync()
    {
        if (State == EngineState.Downloading) { return; }
        SetState(EngineState.Downloading);
        try
        {
            await Downloader.DownloadFileAsync(ModelDownloadUrl, Path.Combine(Paths.ModelsDirectory, ModelFileName), progress =>
            {
                DownloadProgress = progress;
                StateChanged?.Invoke();
            });
            SetState(EngineState.Ready);
            EnsureServerRunning();
        }
        catch (Exception exception)
        {
            Log.Error("Speech engine download failed", exception);
            SetState(EngineState.ModelMissing);
        }
    }

    /// <summary>Called when a voice shortcut is pressed: warm the engine up while the user talks.</summary>
    public void EnsureServerRunning()
    {
        ScheduleIdleShutdown();
        lock (processLock)
        {
            if (serverProcess is { HasExited: false } || startingTask is { IsCompleted: false }) { return; }
            if (!File.Exists(ModelFilePath) || !File.Exists(ServerExecutablePath)) { return; }
            startingTask = Task.Run(StartServerAsync);
        }
    }

    private async Task<int?> StartServerAsync()
    {
        var startTime = Stopwatch.StartNew();
        try
        {
            var port = FindFreeLocalPort();
            var threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 6);
            var startInfo = new ProcessStartInfo
            {
                FileName = ServerExecutablePath,
                WorkingDirectory = Path.GetDirectoryName(ServerExecutablePath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in new[] { "-m", ModelFilePath, "--host", "127.0.0.1", "--port", port.ToString(), "-l", "auto", "-nt", "-t", threads.ToString() })
            {
                startInfo.ArgumentList.Add(argument);
            }
            var process = Process.Start(startInfo)!;
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            AssignToJob(process);
            lock (processLock)
            {
                serverProcess = process;
                serverPort = port;
            }

            // Wait until it answers (loading the model takes a few seconds).
            for (var attempt = 0; attempt < 240 && !process.HasExited; attempt++)
            {
                try
                {
                    using var response = await httpClient.GetAsync($"http://127.0.0.1:{port}/");
                    Log.Info($"🎙️ Speech engine ready in {startTime.Elapsed.TotalSeconds:0.0}s");
                    return port;
                }
                catch
                {
                    await Task.Delay(250);
                }
            }
            Log.Error("The speech engine didn't start");
            return null;
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't start the speech engine", exception);
            return null;
        }
    }

    private void AssignToJob(Process process)
    {
        try
        {
            if (jobHandle == IntPtr.Zero)
            {
                jobHandle = Win32.CreateJobObject(IntPtr.Zero, null);
                var limits = new Win32.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                limits.BasicLimitInformation.LimitFlags = Win32.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                Win32.SetInformationJobObject(jobHandle, Win32.JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf<Win32.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>());
            }
            Win32.AssignProcessToJobObject(jobHandle, process.Handle);
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't attach the speech engine to BB", exception);
        }
    }

    private async Task<int?> WaitForRunningServerPortAsync()
    {
        Task<int?>? pendingStart;
        lock (processLock)
        {
            if (serverProcess is { HasExited: false } && (startingTask is null || startingTask.IsCompleted)) { return serverPort; }
            pendingStart = startingTask;
        }
        if (pendingStart is null)
        {
            EnsureServerRunning();
            lock (processLock) { pendingStart = startingTask; }
        }
        return pendingStart is null ? null : await pendingStart;
    }

    /// <summary>Transcribes 16 kHz mono PCM16 — same request settings as the Mac.</summary>
    public async Task<string> TranscribeAsync(byte[] pcm16Audio, CancellationToken cancellationToken)
    {
        // Less than ~0.3 s of audio is an accidental tap.
        if (pcm16Audio.Length <= MicrophoneRecorder.TargetSampleRate * 2 * 3 / 10) { return ""; }

        var port = await WaitForRunningServerPortAsync() ?? throw new InvalidOperationException("The on-device speech engine couldn't start.");
        var clipDurationSeconds = pcm16Audio.Length / (double)(MicrophoneRecorder.TargetSampleRate * 2);
        // Below ~768 the turbo model intermittently garbles output; 768 covers clips up to ~15 s.
        var audioContextSize = Math.Min(1500, Math.Max(768, (int)(clipDurationSeconds * 50) + 300));

        using var form = new MultipartFormDataContent("BBBoundary" + Guid.NewGuid().ToString("N"));
        form.Add(new StringContent("json"), "response_format");
        form.Add(new StringContent(LanguageCode), "language");
        form.Add(new StringContent(audioContextSize.ToString()), "audio_ctx");
        form.Add(new StringContent("1"), "beam_size");
        form.Add(new StringContent("1"), "best_of");
        var audioContent = new ByteArrayContent(MicrophoneRecorder.BuildWav(pcm16Audio, MicrophoneRecorder.TargetSampleRate));
        audioContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
        form.Add(audioContent, "file", "speech.wav");

        var stopwatch = Stopwatch.StartNew();
        using var response = await httpClient.PostAsync($"http://127.0.0.1:{port}/inference", form, cancellationToken);
        var responseText = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode) { throw new InvalidOperationException($"Whisper server error: {responseText}"); }
        using var document = JsonDocument.Parse(responseText);
        var transcript = document.RootElement.TryGetProperty("text", out var text) ? (text.GetString() ?? "").Trim() : "";
        Log.Info($"🎙️ Whisper transcribed {clipDurationSeconds:0.0}s audio in {stopwatch.Elapsed.TotalSeconds:0.00}s");
        ScheduleIdleShutdown();
        return IsHallucinatedSilence(transcript) ? "" : transcript;
    }

    /// <summary>Whisper invents filler like "Thank you." or "[BLANK_AUDIO]" on silence.</summary>
    public static bool IsHallucinatedSilence(string transcript)
    {
        var normalizedTranscript = transcript.ToLowerInvariant().Trim().Trim('.', ',', '!', '?', ';', ':', '-', '"', '\'').Trim();
        var knownSilencePhrases = new HashSet<string> { "", "thank you", "thanks for watching", "you", "[blank_audio]", "blank_audio", "(silence)", "[silence]" };
        return knownSilencePhrases.Contains(normalizedTranscript) || (normalizedTranscript.StartsWith('[') && normalizedTranscript.EndsWith(']'));
    }

    private void ScheduleIdleShutdown()
    {
        idleShutdownCancellation?.Cancel();
        var cancellation = idleShutdownCancellation = new CancellationTokenSource();
        _ = Task.Delay(idleShutdownDelay, cancellation.Token).ContinueWith(task =>
        {
            if (!task.IsCanceled) { Stop(); Log.Info("💤 Speech engine asleep after 3 idle minutes"); }
        }, TaskScheduler.Default);
    }

    public void Stop()
    {
        lock (processLock)
        {
            try { if (serverProcess is { HasExited: false }) { serverProcess.Kill(); } } catch { }
            serverProcess?.Dispose();
            serverProcess = null;
            startingTask = null;
        }
    }

    private static int FindFreeLocalPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

/// <summary>Downloads big model files with progress, resuming nothing but never leaving half files behind.</summary>
public static class Downloader
{
    private static readonly HttpClient httpClient = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static async Task DownloadFileAsync(string url, string destinationPath, Action<double> onProgress, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        var partialPath = destinationPath + ".partial";
        using (var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            var totalBytes = response.Content.Headers.ContentLength ?? -1;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var destination = File.Create(partialPath);
            var buffer = new byte[1 << 16];
            long receivedBytes = 0;
            var lastReport = Stopwatch.StartNew();
            int bytesRead;
            while ((bytesRead = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                receivedBytes += bytesRead;
                if (totalBytes > 0 && lastReport.ElapsedMilliseconds > 150)
                {
                    onProgress(receivedBytes / (double)totalBytes);
                    lastReport.Restart();
                }
            }
        }
        File.Move(partialPath, destinationPath, overwrite: true);
        onProgress(1);
    }

    /// <summary>Unpacks a .tar.bz2 with Windows' built-in tar.exe.</summary>
    public static async Task ExtractTarBz2Async(string archivePath, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);
        var tarPath = Path.Combine(Environment.SystemDirectory, "tar.exe");
        var startInfo = new ProcessStartInfo { FileName = tarPath, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-xjf", archivePath, "-C", destinationDirectory }) { startInfo.ArgumentList.Add(argument); }
        using var process = Process.Start(startInfo)!;
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) { throw new InvalidOperationException($"Couldn't unpack {Path.GetFileName(archivePath)}"); }
    }
}
