using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Klzzangi.Core;

namespace Klzzangi.Tests;

public sealed class MemStore : IStore
{
    private readonly Dictionary<string, string?> d = [];
    public string? Get(string key) => d.GetValueOrDefault(key);
    public void Set(string key, string? value) => d[key] = value;
}

public class WakeTests
{
    [Theory]
    [InlineData("클짱아 날씨 어때", " 날씨 어때")]
    [InlineData("헤이 클짱이 몇 시야", " 몇 시야")]
    [InlineData("클 짱아, 불 꺼", ", 불 꺼")]
    [InlineData("클장아 음악 틀어", " 음악 틀어")]
    public void DefaultNameWakes(string heard, string rest)
    {
        var s = new MemStore();
        int end = WakeName.End(heard, s);
        Assert.True(end >= 0);
        Assert.Equal(rest, heard[end..]);
    }

    [Theory]
    [InlineData("클짱이가 뭐야")]      // glued to another syllable
    [InlineData("오늘 날씨 좋다")]
    [InlineData("하클짱아")]
    public void OtherTalkDoesNotWake(string heard) => Assert.Equal(-1, WakeName.End(heard, new MemStore()));

    [Theory]
    [InlineData("헤이 클로드 날씨 어때", true)]
    [InlineData("해이 크로드 몇 시야", true)]
    [InlineData("헤이 클로바 날씨", false)]
    [InlineData("클로드 코드 좋아", false)]
    public void BuiltInHeyClaude(string heard, bool wakes)
    {
        var s = new MemStore();
        s.Set(WakeName.Key, "헤이 클로드");
        Assert.Null(WakeName.Custom(s));
        Assert.Equal(wakes, WakeName.End(heard, s) >= 0);
    }

    [Fact]
    public void CustomName()
    {
        var s = new MemStore();
        s.Set(WakeName.Key, "모모");
        Assert.Equal("모모", WakeName.CallName(s));
        Assert.True(WakeName.End("모모야 불 켜", s) >= 0);
        Assert.Equal(-1, WakeName.End("모모아 불 켜", s));
    }

    [Theory]
    [InlineData("시청해 주셔서 감사합니다", true)]
    [InlineData("MBC 뉴스 이덕영입니다", true)]
    [InlineData("내일 날씨 알려줘", false)]
    public void Noise(string heard, bool noise) => Assert.Equal(noise, WakeName.IsNoise(heard));
}

public class BoardTests
{
    [Fact]
    public void Lines()
    {
        Assert.Equal(new BoardProtocol.Signal(3, "tap"), BoardProtocol.Gesture("TABY:GESTURE_SIGNAL {\"signal\":3,\"gesture\":\"tap\"}"));
        Assert.Equal(new BoardProtocol.Signal(7, "choice_1"), BoardProtocol.Choice("TABY:CHOICE_SIGNAL {\"signal\":7,\"selection\":\"choice_1\"}"));
        Assert.Equal(new BoardProtocol.Info("1.2", "faces-3"), BoardProtocol.InfoLine("TABY:INFO {\"firmware_version\":\"1.2\",\"assets_version\":\"faces-3\"}"));
        Assert.Null(BoardProtocol.Gesture("TABY:GESTURE_SIGNAL {broken"));
        Assert.Equal("UI/choice_2?confirm:SEND MAIL?|YES|NO|TO MOM", BoardProtocol.YesNo("send mail?", "to mom|엄마"));
    }
}

/// <summary>Brain against a fake Claude: tools run, results go back, the answer comes out.</summary>
public class BrainTests
{
    private sealed class FakeClaude(params string[] replies) : HttpMessageHandler
    {
        private int n;
        public List<JsonObject> Sent { get; } = [];
        public List<string> Betas { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Sent.Add((JsonObject)JsonNode.Parse(await r.Content!.ReadAsStringAsync(ct))!);
            Betas.Add(r.Headers.TryGetValues("anthropic-beta", out var v) ? string.Join(",", v) : "");
            var reply = replies[n++];
            var code = reply.StartsWith("{\"type\":\"error\"") ? HttpStatusCode.BadRequest : HttpStatusCode.OK;
            return new HttpResponseMessage(code) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Tools : ITools
    {
        public List<string> Ran { get; } = [];
        public JsonArray Definitions => [new JsonObject { ["name"] = "get_current_time", ["description"] = "x", ["input_schema"] = new JsonObject { ["type"] = "object" } }];
        public Task<ToolResult> RunAsync(string name, JsonObject input, CancellationToken ct) { Ran.Add(name); return Task.FromResult(ToolResult.Ok("오후 3시")); }
    }

    private static string ToolUse(string name) => "{\"content\":[{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"" + name + "\",\"input\":{\"why\":\"막힘\"}}],\"stop_reason\":\"tool_use\",\"usage\":{\"input_tokens\":10,\"output_tokens\":5}}";
    private static string Text(string t) => "{\"content\":[{\"type\":\"text\",\"text\":\"" + t + "\"}],\"stop_reason\":\"end_turn\",\"usage\":{\"input_tokens\":10,\"output_tokens\":5}}";

    private const string Bound = "{\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"message\":\"messages.1.content.0: Invalid `signature` in `thinking` block. The block is bound to a different conversation.\"}}";
    private static string System(JsonObject sent) => sent["system"]![0]!["text"]!.GetValue<string>();

    /// <summary>Remembering something must not change the instructions of a running conversation (http 400, 2026-12-22).</summary>
    [Fact]
    public async Task InstructionsStayTheSameUntilTheConversationEnds()
    {
        var claude = new FakeClaude(Text("하나"), Text("둘"), Text("셋"), Text("넷"));
        var store = new MemStore();
        var b = new Brain(new Tools(), store, () => "k", claude);
        await b.ReplyAsync("안녕");
        AboutUser.Remember(store, "매운 음식을 못 먹는다", "");
        await b.ReplyAsync("저녁 뭐 먹지?");
        Assert.Equal(System(claude.Sent[0]), System(claude.Sent[1]));
        b.Reset();
        await b.ReplyAsync("안녕");
        Assert.Contains("매운 음식을 못 먹는다", System(claude.Sent[2]));
        // A new personality counts at once: a new conversation that carries the words over.
        store.Set("personaStyle", "사극 말투");
        await b.ReplyAsync("안녕");
        Assert.Contains("사극 말투", System(claude.Sent[3]));
        Assert.Equal(3, claude.Sent[3]["messages"]!.AsArray().Count);
    }

    [Fact]
    public async Task RefusedOldThinkingIsDroppedAndSentAgain()
    {
        var claude = new FakeClaude(Text("하나"), Bound, Text("둘"), Text("셋"));
        var b = new Brain(new Tools(), new MemStore(), () => "k", claude);
        await b.ReplyAsync("안녕");
        Assert.Equal("둘", await b.ReplyAsync("또 안녕"));
        Assert.Equal("셋", await b.ReplyAsync("한 번 더"));
        Assert.DoesNotContain("thinking-binding", claude.Betas[1]);
        foreach (var i in new[] { 2, 3 })
        {
            Assert.Contains("thinking-binding-controls-2026-08-01", claude.Betas[i]);
            Assert.Equal("drop_block", claude.Sent[i]["thinking"]!["block_binding"]!["prefix_mismatch_behavior"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task ToolThenAnswer()
    {
        var claude = new FakeClaude(ToolUse("get_current_time"), Text("지금 세 시야."));
        var tools = new Tools();
        var b = new Brain(tools, new MemStore(), () => "k", claude);
        Assert.Equal("지금 세 시야.", await b.ReplyAsync("몇 시야?"));
        Assert.Equal(["get_current_time"], tools.Ran);
        var second = claude.Sent[1]["messages"]!.AsArray();
        Assert.Equal("tool_result", second[^1]!["content"]![0]!["type"]!.GetValue<string>());
        Assert.Equal(Brain.CheapModel, claude.Sent[0]["model"]!.GetValue<string>());
    }

    [Fact]
    public async Task AutoHandsOverWhenStuck()
    {
        var s = new MemStore();
        s.Set("frontModel", Brain.Auto);
        var claude = new FakeClaude(ToolUse("hand_over"), Text("메가박스 상암 6시 20분이야."));
        var b = new Brain(new Tools(), s, () => "k", claude);
        Assert.Equal("메가박스 상암 6시 20분이야.", await b.ReplyAsync("둠스데이 내일 저녁"));
        Assert.Equal(Brain.CheapModel, claude.Sent[0]["model"]!.GetValue<string>());
        Assert.Equal(Brain.SmartModel, claude.Sent[1]["model"]!.GetValue<string>());
        Assert.Equal("default", claude.Sent[1]["fallbacks"]!.GetValue<string>());
        Assert.True(b.SpentToday > 0);
    }

    [Fact]
    public async Task AutoHandsOverWhenItGivesUp()
    {
        var s = new MemStore();
        s.Set("frontModel", Brain.Auto);
        var claude = new FakeClaude(Text("시간표는 못 찾았어. 앱에서 확인해 봐."), Text("6시 20분이야."));
        var b = new Brain(new Tools(), s, () => "k", claude);
        Assert.Equal("6시 20분이야.", await b.ReplyAsync("둠스데이 시간표"));
    }

    [Fact]
    public async Task OverTheDailyLimitUsesTheCheapModel()
    {
        var s = new MemStore();
        s.Set("frontModel", Brain.SmartModel);
        s.Set("dailyLimit", "1");
        s.Set("spent-" + DateTime.Now.ToString("yyyyMMdd"), "2");
        var claude = new FakeClaude(Text("응."));
        await new Brain(new Tools(), s, () => "k", claude).ReplyAsync("안녕");
        Assert.Equal(Brain.CheapModel, claude.Sent[0]["model"]!.GetValue<string>());
    }

    [Fact]
    public async Task NoKey() =>
        Assert.Equal("nokey", (await Assert.ThrowsAsync<BrainException>(() => new Brain(new Tools(), new MemStore(), () => null).ReplyAsync("안녕"))).Kind);
}

public class ReminderTests
{
    [Fact]
    public void OnceDailyHabit()
    {
        var t = new DateTime(2026, 12, 21, 14, 0, 0);
        var s = new MemStore();
        var r = new Reminders(s, () => t);
        r.AddOnce("회의야", t.AddMinutes(30));
        var daily = r.AddAt("약 먹을 시간이야", 9, 0, daily: true);
        Assert.Equal(new DateTime(2026, 12, 22, 9, 0, 0), daily.Next);   // 9시 already passed → tomorrow
        r.AddHabit("물 마시기", "물 마실 시간이야", 60);
        r.AddHabit("물 마시기", "물 마실 시간이야", 50);                   // same habit: interval changes
        Assert.Equal(3, r.All.Count);

        t = t.AddMinutes(31);
        Assert.Equal(["회의야"], r.Due());
        Assert.Equal(2, r.All.Count);
        t = t.AddMinutes(20);
        Assert.Equal(["물 마실 시간이야"], r.Due());
        Assert.Equal("물 마시기", r.LogDone(""));
        Assert.Contains("오늘 1번 함", r.ListText());
        Assert.Empty(r.Due());
    }

    [Fact]
    public void MissedLongAgoIsNotSaid()
    {
        var t = new DateTime(2026, 12, 21, 14, 0, 0);
        var r = new Reminders(new MemStore(), () => t);
        r.AddOnce("회의야", t.AddMinutes(1));
        t = t.AddHours(3);
        Assert.Empty(r.Due());
        Assert.Empty(r.All);
    }

    [Fact]
    public void Timer()
    {
        var t = new DateTime(2026, 12, 21, 14, 0, 0);
        var f = new FocusTimer(() => t);
        f.Start(25);
        t = t.AddMinutes(10);
        f.Pause();
        Assert.Equal(15 * 60, f.Left);
        t = t.AddMinutes(30);
        Assert.Equal(15 * 60, f.Left);
        f.Resume();
        t = t.AddMinutes(15);
        Assert.True(f.Tick());
        Assert.False(f.Tick());
        Assert.Equal("4:05", FocusTimer.Format(245));
    }
}

/// <summary>Real speech: a Korean sentence made by the Mac voice, split by the chunker, read by whisper.</summary>
public class SpeechTests
{
    private static readonly string Dir = Environment.GetEnvironmentVariable("KLZ_SPEECH_DIR") ?? "";
    private const string Model = "/Applications/클짱이.app/Contents/Resources/whisper/ggml-small.bin";

    [Fact]
    public async Task ChunkThenTranscribe()
    {
        if (Dir == "" || !File.Exists(Model)) return;   // only on the developer's Mac
        var samples = Wav.Read(Path.Combine(Dir, "padded.wav"));
        var chunker = new SpeechChunker();
        var chunks = new List<float[]>();
        chunker.Chunk += (s, _) => chunks.Add(s);
        for (int i = 0; i < samples.Length; i += 1600) chunker.Feed(samples.AsSpan(i, Math.Min(1600, samples.Length - i)));
        Assert.Single(chunks);
        using var t = new Transcriber(Model);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var plain = await t.TranscribeAsync(chunks[0]);
        var t1 = sw.Elapsed.TotalSeconds;
        var text = await t.TranscribeAsync(chunks[0], WakeName.Hint(new MemStore()));
        File.WriteAllText(Path.Combine(Dir, "heard.txt"), $"{plain} ({t1:F1}s)\n{text}");
        var end = WakeName.End(text, new MemStore());
        Assert.True(end >= 0, text);
        Assert.Contains("내일", text[end..]);
    }

    [Fact]
    public async Task HintDoesNotInventTheName()
    {
        if (Dir == "" || !File.Exists(Model)) return;
        using var t = new Transcriber(Model);
        var s = new MemStore();
        var lines = new List<string>();
        foreach (var (file, wakes) in new[] { ("n1", false), ("n2", false), ("n3", false), ("n4", true), ("n5", true), ("n6", true), ("n7", true), ("n8", true), ("n9", true), ("n10", true), ("n11", false), ("n12", false), ("n13", false), ("n14", false), ("n15", false), ("n16", false), ("n17", false), ("n18", false), ("n19", false), ("n20", false) })
        {
            var samples = Wav.Read(Path.Combine(Dir, file + ".wav"));
            var text = await t.TranscribeAsync(samples, WakeName.Hint(s));
            lines.Add($"{file} {wakes} {WakeName.End(text, s) >= 0}: {text}");
        }
        File.WriteAllLines(Path.Combine(Dir, "negatives.txt"), lines);
        // Never wakes on other talk or noise; hears the name at least 5 times out of 7.
        Assert.DoesNotContain(lines, l => l.Contains(" False True:"));
        Assert.True(lines.Count(l => l.Contains(" True True:")) >= 5);
    }
}
