using Whisper.net;

namespace Klzzangi.Core;

/// <summary>
/// Turns the mic stream (16 kHz mono floats) into short "someone spoke" chunks using loudness.
/// Port of SpeechChunker in WakeListener.swift: ~0.7 s of quiet ends a sentence, never longer than 10 s.
/// </summary>
public sealed class SpeechChunker
{
    public const int Rate = 16_000;
    /// <summary>(samples, seconds of actual voice in them)</summary>
    public event Action<float[], double>? Chunk;
    public event Action? SpeechStart;

    private readonly object gate = new();
    private bool paused;
    private float noiseFloor = 0.005f;
    private readonly List<float> speech = [];
    private readonly List<float> preRoll = [];
    private readonly List<float> pending = [];
    private bool inSpeech;
    private int silentFrames, leadIn;
    private const int Frame = 480, EndSilenceFrames = 23, MaxSamples = Rate * 10, MinSamples = Rate * 4 / 10;

    /// <summary>While paused (it is talking or thinking) nothing is collected, so it never hears itself.</summary>
    public bool Paused
    {
        get { lock (gate) return paused; }
        set { lock (gate) { paused = value; if (value) Clear(); } }
    }

    public void Reset() { lock (gate) Clear(); }

    private void Clear()
    {
        speech.Clear(); preRoll.Clear(); pending.Clear();
        inSpeech = false; silentFrames = 0;
    }

    public void Feed(ReadOnlySpan<float> samples)
    {
        (float[] done, double voiced)? ready = null;
        bool started = false;
        lock (gate)
        {
            if (paused) return;
            pending.AddRange(samples.ToArray());
            int i = 0;
            for (; i + Frame <= pending.Count; i += Frame)
            {
                var chunk = pending.GetRange(i, Frame);
                double sum = 0;
                foreach (var x in chunk) sum += x * x;
                var rms = (float)Math.Sqrt(sum / Frame);
                bool loud = rms > Math.Max(noiseFloor * 3.5f, 0.012f);
                if (!inSpeech)
                {
                    noiseFloor = noiseFloor * 0.98f + Math.Min(rms, 0.05f) * 0.02f;   // learn the room's background noise
                    preRoll.AddRange(chunk);
                    if (preRoll.Count > Rate / 3) preRoll.RemoveRange(0, preRoll.Count - Rate / 3);
                    if (loud)
                    {
                        inSpeech = true; silentFrames = 0;
                        speech.Clear(); speech.AddRange(preRoll);
                        leadIn = Math.Max(preRoll.Count - Frame, 0);
                        started = true;
                    }
                }
                else
                {
                    speech.AddRange(chunk);
                    silentFrames = loud ? 0 : silentFrames + 1;
                    if (silentFrames >= EndSilenceFrames || speech.Count >= MaxSamples)
                    {
                        var all = speech.ToArray();
                        double voiced = (double)(all.Length - leadIn - silentFrames * Frame) / Rate;
                        speech.Clear(); preRoll.Clear(); inSpeech = false; silentFrames = 0;
                        if (all.Length >= MinSamples) ready = (all, Math.Max(voiced, 0));
                    }
                }
            }
            pending.RemoveRange(0, i);
        }
        if (started) SpeechStart?.Invoke();
        if (ready is { } r) Chunk?.Invoke(r.done, r.voiced);
    }
}

/// <summary>Korean speech → text with whisper.cpp (through Whisper.net), on this computer only.</summary>
public sealed class Transcriber : IDisposable
{
    private readonly WhisperFactory factory;
    private readonly SemaphoreSlim one = new(1, 1);

    public Transcriber(string modelPath) => factory = WhisperFactory.FromPath(modelPath);

    public int Threads { get; set; } = Math.Max(2, Environment.ProcessorCount - 1);
    public bool ShortWindow { get; set; } = true;

    /// <summary>prompt: words likely to be said (e.g. the wake name), to help whisper spell them.</summary>
    public async Task<string> TranscribeAsync(float[] samples, string? prompt = null, CancellationToken ct = default)
    {
        await one.WaitAsync(ct);
        try
        {
            var b = factory.CreateBuilder().WithLanguage("ko").WithThreads(Threads);
            // whisper always reads a 30-second window; a short sentence only needs a short one (much faster on slow PCs).
            if (ShortWindow) b = b.WithAudioContextSize(Math.Min(1500, samples.Length * 50 / SpeechChunker.Rate + 128));
            if (!string.IsNullOrEmpty(prompt)) b = b.WithPrompt(prompt);
            using var processor = b.Build();
            var parts = new List<string>();
            await foreach (var seg in processor.ProcessAsync(samples, ct)) parts.Add(seg.Text);
            return string.Join("", parts).Trim();
        }
        finally { one.Release(); }
    }

    public void Dispose() => factory.Dispose();
}

/// <summary>16-bit mono WAV ↔ floats.</summary>
public static class Wav
{
    public static float[] Read(string path)
    {
        var b = File.ReadAllBytes(path);
        int pos = 12, rate = 16000, channels = 1;
        while (pos + 8 <= b.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(b, pos, 4);
            int size = BitConverter.ToInt32(b, pos + 4);
            if (id == "fmt ") { channels = BitConverter.ToInt16(b, pos + 10); rate = BitConverter.ToInt32(b, pos + 12); }
            if (id == "data")
            {
                int n = Math.Min(size, b.Length - pos - 8) / 2 / channels;
                var raw = new float[n];
                for (int i = 0; i < n; i++) raw[i] = BitConverter.ToInt16(b, pos + 8 + i * 2 * channels) / 32768f;
                return rate == 16000 ? raw : Resample(raw, rate, 16000);
            }
            pos += 8 + size + (size & 1);
        }
        return [];
    }

    /// <summary>Simple linear resampling (enough for speech recognition).</summary>
    public static float[] Resample(float[] input, int from, int to)
    {
        if (from == to || input.Length == 0) return input;
        int n = (int)((long)input.Length * to / from);
        var output = new float[n];
        for (int i = 0; i < n; i++)
        {
            double src = (double)i * from / to;
            int a = (int)src;
            int c = Math.Min(a + 1, input.Length - 1);
            output[i] = (float)(input[a] + (input[c] - input[a]) * (src - a));
        }
        return output;
    }
}
