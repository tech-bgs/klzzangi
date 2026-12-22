using System.Text.RegularExpressions;
using Klzzangi.Core;

namespace Klzzangi;

/// <summary>
/// Listen → think → speak. Wake by its name (whisper on this PC, with the name as a hint), by holding the
/// board, or by Ctrl+Alt+K. Port of WakeListener.swift + VoiceAssistant.swift (first version).
/// Everything here runs on the UI thread.
/// </summary>
public sealed class Assistant : IDisposable
{
    public enum Phase { Idle, Waiting, Recording, Thinking, Speaking }

    public Phase Now { get; private set; } = Phase.Idle;
    public string Status { get; private set; } = "";
    public string Heard { get; private set; } = "";
    public string Replied { get; private set; } = "";
    public event Action? Changed;
    /// <summary>Every face command (also sent to the board), for the face on the PC screen.</summary>
    public event Action<string>? Face;
    /// <summary>Seconds left on the focus timer, or -1.</summary>
    public int FocusLeft => focus.Now == FocusTimer.State.Idle ? -1 : focus.Left;
    public FocusTimer Focus => focus;
    public Reminders Reminders => reminders;
    public Speaker Voice => speaker;
    public Blocker Blocker { get; }
    /// <summary>How long the last answer took, for the 대화 page.</summary>
    public string Timing { get; private set; } = "";
    public bool Recording => recordingOn;

    /// <summary>설정 → 기본: answer when called by name (on by default).</summary>
    public bool WakeOn
    {
        get => store.Get("wakeEnabled") != "0";
        set { store.Set("wakeEnabled", value ? null : "0"); Set(Now, Now == Phase.Idle ? IdleText() : Status); }
    }

    private string IdleText() => WakeOn ? $"'{WakeName.Spoken(store)}' 하고 불러 주세요" : "얼굴을 누르고 말해요";

    private void Show(string command)
    {
        board.Send(command);
        Face?.Invoke(command);
    }

    private readonly SynchronizationContext ui;
    private readonly IStore store;
    private readonly ISecrets secrets;
    private readonly BoardLink board;
    private readonly Mic mic = new();
    private readonly Speaker speaker;
    private readonly Brain brain;
    private readonly Reminders reminders;
    private readonly FocusTimer focus = new();
    private readonly WebReader web = new();
    private Transcriber? stt;
    private readonly List<float> recording = [];
    private bool recordingOn;
    private CancellationTokenSource? waitTimer;
    private readonly System.Windows.Forms.Timer clock = new() { Interval = 1000 };
    private int ticks;

    public Assistant(IStore store, ISecrets secrets, BoardLink board)
    {
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        this.store = store;
        this.secrets = secrets;
        this.board = board;
        speaker = new Speaker(secrets, store);
        reminders = new Reminders(store);
        Blocker = new Blocker(store);
        Blocker.Closed += () => Show("turn_off_scroll");
        var tools = new PcTools(store, reminders, focus, web, AskAsync,
            m => { Show(BoardProtocol.Timer(m * 60, m * 60, $"{m} MIN", true)); Blocker.Start(); },
            () => { Blocker.Stop(); Show(BoardProtocol.Clear); Show(BoardProtocol.Idle); });
        brain = new Brain(tools, store, () => secrets.Load("anthropic")) { Log = Log.Write, Screen = new ScreenControl() };
        brain.OnToolUse = name => ui.Post(_ => Set(Phase.Thinking, Describe(name)), null);
        mic.Chunker.Chunk += (samples, voiced) => ui.Post(_ => _ = OnChunkAsync(samples, voiced), null);
        board.Gesture += g => ui.Post(_ => OnGesture(g), null);
        clock.Tick += (_, _) => Tick();
    }

    /// <summary>Starts the mic and loads the speech model. Returns a problem to show, or null.</summary>
    public async Task<string?> StartAsync(IProgress<string> progress)
    {
        clock.Start();
        if (!VcRuntime.Installed())
        {
            Log.Write("[stt] Visual C++ runtime (x64) not installed");
            return VcRuntime.Message;
        }
        var model = await Models.EnsureAsync(progress);
        if (model == null) return "받아쓰기 모델을 받지 못했어요. 인터넷을 확인하고 클짱이를 다시 켜 주세요.";
        try { stt = await Task.Run(() => new Transcriber(model)); }
        catch (Exception e) { Log.Write("[stt] " + e); return "받아쓰기를 켜지 못했어요. " + VcRuntime.Message; }
        var problem = mic.Start();
        Set(Phase.Idle, problem ?? IdleText());
        if (problem != null) return problem;
        // Windows' privacy switch does not give an error, only silence.
        await Task.Delay(4000);
        if (mic.Peak == 0)
        {
            Log.Write("[mic] only silence for 4 s");
            return "마이크 소리가 전혀 안 들어와요. 윈도우 설정 → 개인 정보 → 마이크에서 '데스크톱 앱이 마이크에 액세스하도록 허용'을 켜 주세요.";
        }
        return null;
    }

    private void Set(Phase p, string status)
    {
        Now = p;
        Status = status;
        mic.Chunker.Paused = p is Phase.Thinking or Phase.Speaking;
        Changed?.Invoke();
    }

    // ---------- hearing ----------

    private bool reading;

    private async Task OnChunkAsync(float[] samples, double voiced)
    {
        if (stt == null || Now is Phase.Thinking or Phase.Speaking or Phase.Recording) return;
        if (voiced < 0.3) return;
        if (!WakeOn && Now != Phase.Waiting) return;
        // On a slow PC, talk (or a TV) can come faster than it can be read: skip, never pile up.
        if (reading) { Log.Write("[stt] still reading the last one, skipped a chunk"); return; }
        bool asCommand = Now == Phase.Waiting;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string text;
        reading = true;
        try { text = await Task.Run(() => stt.TranscribeAsync(samples, asCommand ? null : WakeName.Hint(store))); }
        catch (Exception e) { Log.Write("[stt] " + e.Message); return; }
        finally { reading = false; }
        Log.Write($"[stt] {samples.Length / 16000.0:F1} s of sound → {sw.Elapsed.TotalSeconds:F1} s to read, {text.Length} letters");
        if (Now is Phase.Thinking or Phase.Speaking or Phase.Recording) return;
        if (asCommand)
        {
            if (WakeName.IsNoise(text)) return;   // keep waiting
            waitTimer?.Cancel();
            await CommandAsync(text);
            return;
        }
        if (WakeName.IsNoise(text)) return;
        int end = WakeName.End(text, store);
        if (end < 0) return;
        var rest = Regex.Replace(text[end..], @"^[\s,.!?~]+", "").Trim();
        Log.Write("[wake] heard the name" + (rest.Length > 1 ? " with a command" : ""));
        if (Regex.Matches(rest, "[가-힣a-zA-Z0-9]").Count >= 2) { await CommandAsync(rest); return; }
        // Only the name: listen for the next sentence for 7 seconds.
        Show(BoardProtocol.Listening);
        Set(Phase.Waiting, "듣고 있어요…");
        waitTimer?.Cancel();
        var cts = waitTimer = new CancellationTokenSource();
        try
        {
            await Task.Delay(7000, cts.Token);
            if (Now == Phase.Waiting) { Show(BoardProtocol.Idle); Set(Phase.Idle, "다시 불러 주세요"); }
        }
        catch (TaskCanceledException) { }
    }

    private void OnGesture(string g)
    {
        Log.Write("[board] gesture " + g);
        if (g == "hold_start") StartRecording("듣고 있어요… 다 말하면 손을 떼요");
        else if (g == "hold_end") _ = StopRecordingAsync();
    }

    /// <summary>The face on screen clicked, or Ctrl+Alt+K: first press starts listening, second press sends it.</summary>
    public void Toggle()
    {
        if (recordingOn) _ = StopRecordingAsync();
        else StartRecording("듣고 있어요… 다 말하면 한 번 더 눌러요");
    }

    private void StartRecording(string status)
    {
        if (Now == Phase.Thinking) return;
        speaker.Stop();
        waitTimer?.Cancel();
        lock (recording) recording.Clear();
        recordingOn = true;
        mic.Raw += Collect;
        Show(BoardProtocol.Listening);
        Set(Phase.Recording, status);
    }

    private void Collect(float[] f) { lock (recording) if (recordingOn) recording.AddRange(f); }

    private async Task StopRecordingAsync()
    {
        if (!recordingOn) return;
        recordingOn = false;
        mic.Raw -= Collect;
        float[] all;
        lock (recording) all = recording.ToArray();
        if (stt == null || all.Length < SpeechChunker.Rate / 3) { Show(BoardProtocol.Idle); Set(Phase.Idle, "너무 짧아요"); return; }
        Set(Phase.Thinking, "받아쓰는 중");
        Show(BoardProtocol.Working);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string text;
        try { text = await Task.Run(() => stt.TranscribeAsync(all)); }
        catch (Exception e)
        {
            Log.Write("[stt] " + e.Message);
            Show(BoardProtocol.Idle);
            Set(Phase.Idle, "받아쓰기에 실패했어요");
            return;
        }
        Log.Write($"[stt] held {all.Length / 16000.0:F1} s → {sw.Elapsed.TotalSeconds:F1} s to read");
        if (WakeName.IsNoise(text)) { await SayAsync("잘 못 들었어. 다시 말해 줘."); return; }
        await CommandAsync(text);
    }

    // ---------- thinking and talking ----------

#if KLZ_TEST
    /// <summary>For checking from afar: run a typed command as if it was spoken.</summary>
    public Task RunTypedAsync(string text) => CommandAsync(text);
#endif

    private async Task CommandAsync(string text)
    {
        Heard = text;
        Timing = "";
        Replied = "";
        Log.Write("[voice] command: " + text);
        Set(Phase.Thinking, "생각하는 중");
        Show(BoardProtocol.Working);
        string answer;
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            answer = await brain.ReplyAsync(text);
            Log.Write($"[brain] {sw.Elapsed.TotalSeconds:F1} s, {brain.LastRounds} rounds, model {brain.Model}");
            Timing = $"생각 {sw.Elapsed.TotalSeconds:F1}초";
        }
        catch (BrainException e)
        {
            Log.Write("[brain] " + e.Kind + " " + e.Detail);
            answer = e.Kind switch
            {
                "nokey" => "Claude 키가 아직 없어. 알림 영역의 클짱이 아이콘에서 설정을 눌러 키를 넣어 줘.",
                "badkey" => "Claude 키가 맞지 않아. 설정에서 키를 다시 넣어 줘.",
                "credit" => "Claude 크레딧이 다 떨어졌어. 콘솔에서 충전해야 돼.",
                "refused" => "그건 대답하기 어려워.",
                "empty" => "대답을 못 받았어. 한 번만 다시 말해 줘.",
                _ when e.Detail.StartsWith('4') && !e.Detail.StartsWith("429") => $"Claude가 거절했어. 인터넷 문제는 아니야. 오류 번호는 {e.Detail[..3]}이야.",
                _ => "Claude 서버가 지금 바쁜가 봐. 잠시 뒤에 다시 해 줘.",
            };
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            Log.Write("[brain] network " + e.Message);
            answer = "인터넷 연결이 안 되는 것 같아.";
        }
        Replied = answer;
        await SayAsync(answer);
    }

    public async Task SayAsync(string text)
    {
        Set(Phase.Speaking, "말하는 중");
        Show(BoardProtocol.Talking);
        try { await speaker.SpeakAsync(text); }
        catch (Exception e) { Log.Write("[voice] " + e.Message); }
        if (speaker.LastProblem.Length > 0) Log.Write("[voice] " + speaker.LastProblem);
        Show(BoardProtocol.Idle);
        if (Now == Phase.Speaking) Set(Phase.Idle, IdleText());
    }

    /// <summary>ask_permission: say the question, then YES/NO on the board (or a box on screen without one).</summary>
    private async Task<bool> AskAsync(string question, string label)
    {
        await speaker.SpeakAsync(question);
        var onBoard = await board.AskAsync(label.Length > 0 ? label : "OK?", "");
        if (onBoard != null) return onBoard.Value;
        return MessageBox.Show(question, "클짱이", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2, MessageBoxOptions.DefaultDesktopOnly) == DialogResult.Yes;
    }

    // ---------- focus timer buttons (the 집중 page) ----------

    public void StartFocus(int minutes)
    {
        focus.Start(minutes);
        Show(BoardProtocol.Timer(minutes * 60, minutes * 60, $"{minutes} MIN", true));
        Blocker.Start();
        Changed?.Invoke();
    }

    public void PauseFocus()
    {
        focus.Pause();
        Blocker.Stop();
        Show(BoardProtocol.Timer(focus.Left, focus.Total, "PAUSED", false));
        Changed?.Invoke();
    }

    public void ResumeFocus()
    {
        focus.Resume();
        Show(BoardProtocol.Timer(focus.Left, focus.Total, "FOCUS", true));
        Blocker.Start(keepCount: true);
        Changed?.Invoke();
    }

    public void StopFocus()
    {
        focus.Stop();
        Blocker.Stop();
        Show(BoardProtocol.Clear);
        Show(BoardProtocol.Idle);
        Changed?.Invoke();
    }

    /// <summary>대화 새로 시작: forget the conversation so far.</summary>
    public void ResetConversation()
    {
        brain.Reset();
        Heard = Replied = Timing = "";
        Changed?.Invoke();
    }

    private void Tick()
    {
        if (focus.Tick())
        {
            Blocker.Stop();
            Show(BoardProtocol.Clear);
            _ = SayAsync("집중 시간 끝났어. 잠깐 쉬어.");
        }
        if (++ticks % 15 != 0 || Now is Phase.Thinking or Phase.Speaking or Phase.Recording) return;
        var due = reminders.Due();
        if (due.Count > 0) _ = SayAsync(string.Join(" ", due));
    }

    private static string Describe(string tool) => tool switch
    {
        "naver_lookup" or "web_open" or "web_click" => "네이버에서 찾는 중",
        "web_search" => "검색하는 중",
        "hand_over" => "더 깊이 생각하는 중",
        "open_app" => "앱 여는 중",
        "open_url" => "웹페이지 여는 중",
        "add_reminder" or "add_habit" => "알림 맞추는 중",
        "start_focus_timer" => "타이머 맞추는 중",
        "ask_permission" => "허락 기다리는 중",
        "screenshot" or "zoom" => "화면 보는 중",
        "left_click" or "double_click" or "triple_click" or "right_click" or "left_click_drag" => "누르는 중",
        "type" or "key" => "입력하는 중",
        "scroll" => "넘기는 중",
        _ => "하는 중",
    };

    public void Dispose()
    {
        clock.Dispose();
        waitTimer?.Cancel();
        mic.Dispose();
        speaker.Dispose();
        web.Dispose();
        if (!reading) stt?.Dispose();   // a reading still going keeps it; the app is closing anyway
    }
}

/// <summary>whisper needs the Microsoft Visual C++ runtime (x64). Many PCs have it; a fresh Windows does not.</summary>
public static class VcRuntime
{
    public const string Url = "https://aka.ms/vs/17/release/vc_redist.x64.exe";
    public const string Message = "윈도우에 'Microsoft Visual C++ 재배포 가능 패키지(x64)'가 필요해요. 마이크로소프트 공식 주소 aka.ms/vs/17/release/vc_redist.x64.exe 에서 받아 설치한 뒤 클짱이를 다시 켜 주세요.";

    public static bool Installed()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64");
        if (key?.GetValue("Installed") is int i && i == 1) return true;
        // Some PCs have the files without the registry entry.
        var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        return new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "vcomp140.dll" }.All(f => File.Exists(Path.Combine(sys, f)));
    }
}

/// <summary>The whisper model file (ggml-small, 488 MB): next to the app, or downloaded once into %LOCALAPPDATA%.</summary>
public static class Models
{
    private const string Name = "ggml-small.bin";
    private const long Size = 487_601_967;
    private const string Url = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.bin";

    public static async Task<string?> EnsureAsync(IProgress<string> progress)
    {
        foreach (var p in new[] { Path.Combine(AppContext.BaseDirectory, "models", Name), Path.Combine(AppPaths.Big, Name) })
            if (File.Exists(p) && new FileInfo(p).Length == Size) return p;
        var target = Path.Combine(AppPaths.Big, Name);
        var part = target + ".part";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            using var resp = await http.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            await using (var src = await resp.Content.ReadAsStreamAsync())
            await using (var dst = File.Create(part))
            {
                var buf = new byte[1 << 16];
                long got = 0;
                int n, lastPct = -1;
                while ((n = await src.ReadAsync(buf)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n));
                    got += n;
                    int pct = (int)(got * 100 / Size);
                    if (pct != lastPct) { progress.Report($"받아쓰기 모델 받는 중 {pct}%"); lastPct = pct; }
                }
            }
            if (new FileInfo(part).Length != Size) { File.Delete(part); return null; }
            File.Move(part, target, true);
            return target;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException)
        {
            Log.Write("[model] download failed: " + e.Message);
            return null;
        }
    }
}
