using BB.Infra;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace BB.Windows.Services;

/// <summary>
/// Records the default microphone (WASAPI) and hands back 16 kHz mono PCM16
/// for Whisper — the Windows version of the Mac's AVAudioEngine capture.
/// Also reports a 0…1 level for the waveforms.
/// </summary>
public sealed class MicrophoneRecorder
{
    public const int TargetSampleRate = 16000;

    private WasapiCapture? capture;
    private BufferedWaveProvider? capturedAudio;
    private readonly object bufferLock = new();
    private readonly MemoryStream pcm16Output = new();
    private ISampleProvider? resampledSamples;

    /// <summary>0…1, updated about 30 times a second while recording.</summary>
    public event Action<double>? LevelChanged;

    public bool IsRecording => capture is not null;

    public static bool HasMicrophone()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            return enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
        }
        catch
        {
            return false;
        }
    }

    public static string DefaultMicrophoneName()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            return enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications).FriendlyName;
        }
        catch
        {
            return "No microphone found";
        }
    }

    public void Start()
    {
        Stop();
        lock (bufferLock) { pcm16Output.SetLength(0); }
        try
        {
            capture = new WasapiCapture { ShareMode = AudioClientShareMode.Shared };
            // ReadFully = false: reads return only real audio (no padding zeros),
            // so the drain loop below ends when the buffer is empty.
            capturedAudio = new BufferedWaveProvider(capture.WaveFormat) { DiscardOnBufferOverflow = true, BufferDuration = TimeSpan.FromSeconds(4), ReadFully = false };
            var monoSamples = ToMono(capturedAudio.ToSampleProvider());
            resampledSamples = monoSamples.WaveFormat.SampleRate == TargetSampleRate ? monoSamples : new WdlResamplingSampleProvider(monoSamples, TargetSampleRate);
            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += (_, eventArgs) =>
            {
                if (eventArgs.Exception is not null) { Log.Error("Microphone stopped", eventArgs.Exception); }
            };
            capture.StartRecording();
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't start the microphone", exception);
            capture?.Dispose();
            capture = null;
            throw;
        }
    }

    private static ISampleProvider ToMono(ISampleProvider source) => source.WaveFormat.Channels switch
    {
        1 => source,
        2 => new StereoToMonoSampleProvider(source) { LeftVolume = 0.5f, RightVolume = 0.5f },
        _ => new MultiplexingSampleProvider(new[] { source }, 1),
    };

    private void OnDataAvailable(object? sender, WaveInEventArgs eventArgs)
    {
        // Runs on the audio thread: an exception here would close BB.
        try { ProcessAudio(eventArgs); }
        catch (Exception exception) { Log.Error("Microphone audio error", exception); }
    }

    private void ProcessAudio(WaveInEventArgs eventArgs)
    {
        if (capturedAudio is null || resampledSamples is null) { return; }
        capturedAudio.AddSamples(eventArgs.Buffer, 0, eventArgs.BytesRecorded);
        var sampleBuffer = new float[4096];
        double peak = 0;
        int samplesRead;
        while ((samplesRead = resampledSamples.Read(sampleBuffer, 0, sampleBuffer.Length)) > 0)
        {
            var pcmBytes = new byte[samplesRead * 2];
            for (var index = 0; index < samplesRead; index++)
            {
                var sample = Math.Clamp(sampleBuffer[index], -1f, 1f);
                peak = Math.Max(peak, Math.Abs(sample));
                var pcmSample = (short)(sample * short.MaxValue);
                pcmBytes[index * 2] = (byte)(pcmSample & 0xFF);
                pcmBytes[index * 2 + 1] = (byte)((pcmSample >> 8) & 0xFF);
            }
            lock (bufferLock) { pcm16Output.Write(pcmBytes, 0, pcmBytes.Length); }
        }
        LevelChanged?.Invoke(Math.Min(1.0, Math.Sqrt(peak) * 1.2));
    }

    /// <summary>Stops recording and returns everything heard as 16 kHz mono PCM16.</summary>
    public byte[] Stop()
    {
        var activeCapture = capture;
        capture = null;
        if (activeCapture is not null)
        {
            try
            {
                activeCapture.DataAvailable -= OnDataAvailable;
                activeCapture.StopRecording();
            }
            catch (Exception exception)
            {
                Log.Error("Couldn't stop the microphone", exception);
            }
            activeCapture.Dispose();
        }
        LevelChanged?.Invoke(0);
        lock (bufferLock) { return pcm16Output.ToArray(); }
    }

    public static byte[] BuildWav(byte[] pcm16MonoAudio, int sampleRate)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8.ToArray());
            writer.Write(36 + pcm16MonoAudio.Length);
            writer.Write("WAVE"u8.ToArray());
            writer.Write("fmt "u8.ToArray());
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(sampleRate);
            writer.Write(sampleRate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8.ToArray());
            writer.Write(pcm16MonoAudio.Length);
            writer.Write(pcm16MonoAudio);
        }
        return stream.ToArray();
    }
}
