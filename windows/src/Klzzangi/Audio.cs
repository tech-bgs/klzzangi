using System.Net.Http.Json;
using System.Text.Json;
using Klzzangi.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Windows.Media.SpeechSynthesis;

namespace Klzzangi;

/// <summary>The PC microphone, 16 kHz mono, fed into the chunker.</summary>
public sealed class Mic : IDisposable
{
    public SpeechChunker Chunker { get; } = new();
    /// <summary>Every mic buffer as it comes (used while the board is held).</summary>
    public event Action<float[]>? Raw;
    private WaveIn? input;
    public bool Running => input != null;
    /// <summary>Loudest sample so far. Stays 0 when Windows' privacy switch gives the app only silence.</summary>
    public float Peak { get; private set; }

    public string? Start()
    {
        if (WaveIn.DeviceCount == 0) return "마이크가 없어요. 노트북 마이크나 이어폰 마이크를 연결해 주세요.";
        try
        {
            input = new WaveIn { DeviceNumber = -1, WaveFormat = new WaveFormat(SpeechChunker.Rate, 16, 1), BufferMilliseconds = 60 };
            input.DataAvailable += (_, e) =>
            {
                var n = e.BytesRecorded / 2;
                var f = new float[n];
                float peak = Peak;
                for (int i = 0; i < n; i++) { f[i] = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f; peak = Math.Max(peak, Math.Abs(f[i])); }
                Peak = peak;
                Chunker.Feed(f);
                Raw?.Invoke(f);
            };
            input.RecordingStopped += (_, e) => { if (e.Exception != null) Log.Write("[mic] stopped: " + e.Exception.Message); };
            input.StartRecording();
            Log.Write($"[mic] on: {WaveIn.GetCapabilities(0).ProductName}");
            return null;
        }
        catch (NAudio.MmException e)
        {
            Log.Write("[mic] " + e.Message);
            input = null;
            return "마이크를 켜지 못했어요. 윈도우 설정 → 개인 정보 → 마이크에서 데스크톱 앱의 마이크 사용을 켜 주세요.";
        }
    }

    public void Dispose() { input?.StopRecording(); input?.Dispose(); input = null; }
}

/// <summary>
/// Speaking: the Google HD voice when the user put in a Google key, else the Windows Korean voice.
/// Port of VoiceOut.swift (Google Chirp3 HD "Achernar", the same voice as the Mac app).
/// </summary>
public sealed class Speaker(ISecrets secrets, IStore store) : IDisposable
{
    public const string DefaultGoogleVoice = "ko-KR-Chirp3-HD-Achernar";
    /// <summary>설정 → 키·목소리: use the Google voice when there is a key (on by default), and which one.</summary>
    public bool GoogleOn { get => store.Get("googleVoiceOn") != "0"; set => store.Set("googleVoiceOn", value ? null : "0"); }
    public string GoogleVoice { get => store.Get("googleVoiceName") is { Length: > 0 } v ? v : DefaultGoogleVoice; set => store.Set("googleVoiceName", value); }
    public List<string> GoogleVoices { get; private set; } = [];

    /// <summary>The Korean HD voices this Google key can use (for the picker).</summary>
    public async Task LoadGoogleVoicesAsync()
    {
        var key = secrets.Load("googletts");
        if (string.IsNullOrWhiteSpace(key)) { GoogleVoices = []; return; }
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://texttospeech.googleapis.com/v1/voices?languageCode=ko-KR");
            req.Headers.Add("X-Goog-Api-Key", key);
            using var resp = await http.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
            {
                Log.Write($"[voice] Google voices {(int)resp.StatusCode}");
                LastProblem = "구글 목소리 키가 맞지 않거나 Text-to-Speech가 켜져 있지 않아요.";
                return;
            }
            using var doc = JsonDocument.Parse(body);
            GoogleVoices = doc.RootElement.TryGetProperty("voices", out var vs)
                ? vs.EnumerateArray().Select(v => v.GetProperty("name").GetString() ?? "").Where(n => n.Contains("Chirp3-HD")).Order().ToList()
                : [];
            LastProblem = GoogleVoices.Count == 0 ? "구글: 한국어 HD 목소리를 못 찾았어요" : "";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            LastProblem = "구글 연결 오류: " + e.Message;
        }
    }
    private static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private WaveOut? output;
    private TaskCompletionSource? playing;
    public string LastProblem { get; private set; } = "";

    public async Task SpeakAsync(string text, CancellationToken ct = default)
    {
        Stop();
        var key = secrets.Load("googletts");
        byte[]? wav = null;
        if (GoogleOn && !string.IsNullOrWhiteSpace(key)) wav = await GoogleAsync(text, key, ct);
        wav ??= await WindowsAsync(text);
        if (wav == null) return;
        await PlayAsync(Louder(wav), ct);
    }

    /// <summary>
    /// Windows voices come out quiet (laptop speakers even more so): raise the speech to a fixed loudness,
    /// rounding off the loudest peaks instead of letting them crack.
    /// </summary>
    private static byte[] Louder(byte[] wav)
    {
        try
        {
            using var reader = new WaveFileReader(new MemoryStream(wav));
            if (reader.WaveFormat.Encoding != WaveFormatEncoding.Pcm || reader.WaveFormat.BitsPerSample != 16) return wav;
            var pcm = new byte[reader.Length];
            int n = reader.Read(pcm, 0, pcm.Length);
            int count = n / 2;
            if (count == 0) return wav;
            double sum = 0;
            for (int i = 0; i < count; i++) { double s = BitConverter.ToInt16(pcm, i * 2) / 32768.0; sum += s * s; }
            double rms = Math.Sqrt(sum / count);
            if (rms < 1e-4) return wav;
            const double TargetRms = 0.36;   // about -9 dB: as loud as speech gets before it sounds squashed
            double gain = Math.Clamp(TargetRms / rms, 1.0, 10.0);
            for (int i = 0; i < count; i++)
            {
                double x = BitConverter.ToInt16(pcm, i * 2) / 32768.0 * gain;
                double a = Math.Abs(x);
                if (a > 0.5) x = Math.Sign(x) * (0.5 + 0.49 * Math.Tanh((a - 0.5) / 0.49));   // soft limit, never past 0.99
                BitConverter.TryWriteBytes(pcm.AsSpan(i * 2, 2), (short)Math.Round(x * 32767));
            }
            Log.Write($"[voice] loudness {20 * Math.Log10(rms):F1} dB → x{gain:F1}");
            var outStream = new MemoryStream();
            using (var w = new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(outStream), reader.WaveFormat)) w.Write(pcm, 0, n);
            return outStream.ToArray();
        }
        catch (Exception e) when (e is FormatException or InvalidDataException or EndOfStreamException or ArgumentException)
        {
            Log.Write("[voice] could not raise loudness: " + e.Message);
            return wav;
        }
    }

    private async Task<byte[]?> GoogleAsync(string text, string key, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://texttospeech.googleapis.com/v1/text:synthesize");
            req.Headers.Add("X-Goog-Api-Key", key);
            req.Content = JsonContent.Create(new
            {
                input = new { text },
                voice = new { languageCode = "ko-KR", name = GoogleVoice },
                audioConfig = new { audioEncoding = "LINEAR16", sampleRateHertz = 24000 },
            });
            var t0 = DateTime.Now;
            using var resp = await http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            Log.Write($"[voice] Google {(int)resp.StatusCode}, {(DateTime.Now - t0).TotalSeconds:F1} s, {text.Length} chars");
            if (!resp.IsSuccessStatusCode)
            {
                LastProblem = (int)resp.StatusCode switch
                {
                    400 or 403 => "구글 목소리 키가 맞지 않거나 Text-to-Speech가 켜져 있지 않아요. 윈도우 목소리로 말할게요.",
                    429 => "구글 사용량이 잠깐 너무 많아요.",
                    _ => $"구글 목소리 오류({(int)resp.StatusCode})예요.",
                };
                return null;
            }
            using var doc = JsonDocument.Parse(body);
            LastProblem = "";
            return Convert.FromBase64String(doc.RootElement.GetProperty("audioContent").GetString() ?? "");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or FormatException or KeyNotFoundException)
        {
            Log.Write("[voice] Google: " + e.Message);
            LastProblem = "구글 목소리에 연결하지 못했어요.";
            return null;
        }
    }

    /// <summary>The Korean voice Windows has (Heami), if the Korean speech pack is installed.</summary>
    public static VoiceInformation? KoreanVoice() =>
        SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.Language.StartsWith("ko", StringComparison.OrdinalIgnoreCase));

    private static async Task<byte[]?> WindowsAsync(string text)
    {
        var voice = KoreanVoice();
        if (voice == null)
        {
            Log.Write("[voice] no Korean Windows voice; voices: " + string.Join(", ", SpeechSynthesizer.AllVoices.Select(v => v.DisplayName + "/" + v.Language)));
            return null;
        }
        using var synth = new SpeechSynthesizer { Voice = voice };
        using var stream = await synth.SynthesizeTextToStreamAsync(text);
        var bytes = new byte[stream.Size];
        using var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }

    private async Task PlayAsync(byte[] wav, CancellationToken ct)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new WaveFileReader(new MemoryStream(wav));
        var o = new WaveOut();
        o.Init(reader);
        o.PlaybackStopped += (_, _) => { reader.Dispose(); done.TrySetResult(); };
        output = o;
        playing = done;
        o.Play();
        using (ct.Register(Stop)) await done.Task;
        o.Dispose();
        if (output == o) output = null;
    }

    public void Stop()
    {
        try { output?.Stop(); } catch (InvalidOperationException) { }
        playing?.TrySetResult();
    }

    /// <summary>Plays a short WAV file (sounds).</summary>
    public Task PlayFileAsync(string path) => File.Exists(path) ? PlayAsync(File.ReadAllBytes(path), default) : Task.CompletedTask;

    public void Dispose() => Stop();
}

/// <summary>The speaker volume of this PC.</summary>
public static class Volume
{
    public static void Set(int percent)
    {
        using var e = new MMDeviceEnumerator();
        using var d = e.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(percent, 0, 100) / 100f;
        if (percent > 0) d.AudioEndpointVolume.Mute = false;
    }
}
