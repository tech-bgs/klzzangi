using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Klzzangi.Core;

namespace Klzzangi;

/// <summary>What the AI may do on this PC. Port of the first-version part of MacTools.swift.</summary>
public sealed class PcTools(IStore store, Reminders reminders, FocusTimer focus, WebReader web,
    Func<string, string, Task<bool>> askUser, Action<int> focusStarted, Action focusStopped) : ITools
{
    public static JsonObject Str(string description) => new() { ["type"] = "string", ["description"] = description };
    private static JsonObject Int(string description) => new() { ["type"] = "integer", ["description"] = description };

    public static JsonObject Tool(string name, string description, JsonObject? props = null)
    {
        props ??= [];
        return new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = props,
                ["required"] = new JsonArray(props.Select(p => (JsonNode)p.Key).ToArray()),
                ["additionalProperties"] = false,
            },
        };
    }

    public JsonArray Definitions
    {
        get
        {
            var list = new JsonArray
            {
                Tool("get_current_time", "지금 날짜와 시간(한국 시간)을 알려준다."),
                Tool("ask_permission", "되돌리기 어려운 일(메시지·메일 보내기, 글 올리기, 결제·구매, 삭제, 설정 바꾸기, 파일 덮어쓰기) 직전에 사용자 허락을 받는다. 질문을 소리로 말하고 보드(없으면 PC 화면)에 YES/NO가 뜬다. 결과가 NO면 그 동작을 하지 않는다.",
                    new() { ["question"] = Str("소리로 물을 짧은 한국어 반말 질문. 예: '엄마한테 이 메시지 보낼까?'"), ["label"] = Str("보드에 보일 아주 짧은 영어 대문자 설명(20자 이내). 예: SEND MESSAGE") }),
                Tool("start_focus_timer", "집중 타이머를 시작한다. 보드에 남은 시간이 보이고, 끝나면 소리로 알려 준다.",
                    new() { ["minutes"] = Int("1~180분") }),
                Tool("stop_focus_timer", "돌고 있는 집중 타이머를 멈춘다."),
                Tool("list_installed_apps", "이 PC의 시작 메뉴에 있는 앱 이름 목록을 준다. 앱 이름이 확실하지 않을 때 먼저 쓴다."),
                Tool("open_app", "앱을 연다. name은 시작 메뉴의 앱 이름(예: Google Chrome, 카카오톡, Excel, 메모장, 계산기).",
                    new() { ["name"] = Str("앱 이름") }),
                Tool("open_url", "크롬으로 웹 주소를 연다(크롬이 없으면 기본 브라우저). http 또는 https 주소만.", new() { ["url"] = Str("웹 주소") }),
                Tool("set_volume", "PC 소리 크기를 0~100으로 맞춘다.", new() { ["percent"] = Int("0~100") }),
                Tool("add_reminder", "알림을 예약한다. 그 시간이 되면 클짱이가 소리로 말하고 보드에 표정이 뜬다. '30분 뒤에 알려줘'는 in_minutes, '3시에 회의 알려줘'는 at_time, '매일 아침 9시에 약 먹으라고 해줘'는 daily. PC가 켜져 있고 클짱이 앱이 돌고 있어야 울린다.",
                    new()
                    {
                        ["text"] = Str("그 시간에 소리로 말할 짧은 한국어 반말 문장. 예: '회의 10분 전이야.', '약 먹을 시간이야.'"),
                        ["mode"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("in_minutes", "at_time", "daily") },
                        ["minutes"] = Int("in_minutes일 때 몇 분 뒤(1~1440). 아니면 0."),
                        ["hour"] = Int("at_time, daily일 때 24시간제 시(0~23). 오전·오후 말이 없으면 지금 이후 가장 가까운 시간으로 정해. in_minutes면 0."),
                        ["minute"] = Int("at_time, daily일 때 분(0~59). in_minutes면 0."),
                    }),
                Tool("add_habit", "정해진 간격마다 반복해서 알려 주는 습관을 만든다. 예: '1시간마다 물 마시라고 해줘', '50분마다 스트레칭하라고 해줘'. 같은 습관을 다시 만들면 간격이 바뀐다.",
                    new()
                    {
                        ["name"] = Str("습관 이름(짧게). 예: '물 마시기', '스트레칭'"),
                        ["text"] = Str("알릴 때 소리로 말할 짧은 반말. 끝에 했으면 말해 달라고 붙여. 예: '물 마실 시간이야. 마시면 말해 줘.'"),
                        ["every_minutes"] = Int("몇 분마다(10~720)"),
                    }),
                Tool("log_habit_done", "사용자가 습관을 했다고 하면 기록한다. 예: 알림 뒤에 '마셨어', '했어', '스트레칭했어'. 습관 이름을 모르겠으면 빈 문자열로 주면 방금 알린 습관으로 기록된다.",
                    new() { ["habit"] = Str("습관 이름 또는 빈 문자열") }),
                Tool("list_reminders", "예약된 알림·반복 습관 목록과, 습관별 오늘 한 횟수를 준다. '알림 뭐 있어?', '오늘 물 몇 번 마셨어?' 같은 질문에 쓴다."),
                Tool("remove_reminder", "알림이나 습관을 지운다. query는 지울 알림의 내용이나 습관 이름 일부. '알림 다 지워'처럼 모두 지우라고 분명히 말했을 때만 빈 문자열.",
                    new() { ["query"] = Str("지울 알림의 내용이나 습관 이름 일부") }),
                Tool("remember_about_user", "사용자가 자기에 대해 말해 준, 나중에도 쓸 사실을 기억한다(집 동네, 자주 가는 곳, 취향, 가족 이름, 쓰는 물건 등). 비밀번호, 카드·계좌·주민등록번호, 번지까지 있는 주소는 기억하지 마.",
                    new() { ["fact"] = Str("짧은 한 문장. 예: '매운 음식을 못 먹는다'"), ["replaces"] = Str("이 사실로 바뀌는 예전 기억을 글자 그대로. 없으면 빈 문자열") }),
                Tool("forget_about_user", "기억해 둔 사실을 지운다.", new() { ["fact"] = Str("지울 기억을 글자 그대로") }),
            };
            foreach (var t in WebReader.Tools) list.Add(t!.DeepClone());
            return list;
        }
    }

    private static string S(JsonObject i, string k) => (i[k] as JsonValue)?.TryGetValue<string>(out var s) == true ? s.Trim() : "";
    private static int N(JsonObject i, string k, int fallback) =>
        i[k] is JsonValue v && (v.TryGetValue<int>(out var n) || (v.TryGetValue<double>(out var d) && (n = (int)d) == n)) ? n : fallback;

    public async Task<ToolResult> RunAsync(string name, JsonObject input, CancellationToken ct)
    {
        if (WebReader.Names.Contains(name)) return await web.RunAsync(name, input);
        switch (name)
        {
            case "get_current_time":
                return ToolResult.Ok(DateTime.Now.ToString("yyyy년 M월 d일 dddd tt h시 m분", CultureInfo.GetCultureInfo("ko-KR")));

            case "ask_permission":
                var yes = await askUser(S(input, "question"), S(input, "label"));
                return ToolResult.Ok(yes ? "YES: 사용자가 허락함" : "NO: 사용자가 허락하지 않음. 하지 마.");

            case "start_focus_timer":
                var minutes = N(input, "minutes", 25);
                if (minutes is < 1 or > 180) return ToolResult.Fail("1~180분만 돼");
                focus.Start(minutes);
                focusStarted(minutes);
                return ToolResult.Ok($"{minutes}분 집중 타이머 시작함");

            case "stop_focus_timer":
                if (focus.Now == FocusTimer.State.Idle) return ToolResult.Ok("돌고 있는 타이머가 없었어");
                focus.Stop();
                focusStopped();
                return ToolResult.Ok("타이머 멈춤");

            case "list_installed_apps":
                return ToolResult.Ok(string.Join(", ", Apps.All().Keys.Concat(Apps.Builtin.Keys).Distinct().OrderBy(x => x).Take(400)));

            case "open_app":
                return Apps.Open(S(input, "name"));

            case "open_url":
                var url = S(input, "url");
                if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https"))
                    return ToolResult.Fail("http나 https 주소만 열 수 있어");
                return Browser.Open(u.AbsoluteUri);

            case "set_volume":
                var percent = N(input, "percent", -1);
                if (percent is < 0 or > 100) return ToolResult.Fail("0~100만 돼");
                Volume.Set(percent);
                return ToolResult.Ok($"소리 {percent}%");

            case "add_reminder":
                var text = S(input, "text");
                if (text.Length == 0) return ToolResult.Fail("알릴 말이 비어 있어");
                int m = N(input, "minutes", 0), h = N(input, "hour", -1), mi = N(input, "minute", 0);
                switch (S(input, "mode"))
                {
                    case "in_minutes":
                        if (m is < 1 or > 1440) return ToolResult.Fail("1~1440분만 돼");
                        return ToolResult.Ok("예약함: " + Reminders.Describe(reminders.AddOnce(text, DateTime.Now.AddMinutes(m))));
                    case "at_time":
                    case "daily":
                        if (h is < 0 or > 23 || mi is < 0 or > 59) return ToolResult.Fail("시간이 이상해");
                        return ToolResult.Ok("예약함: " + Reminders.Describe(reminders.AddAt(text, h, mi, S(input, "mode") == "daily")));
                    default:
                        return ToolResult.Fail("mode가 이상해");
                }

            case "add_habit":
                var hn = S(input, "name");
                var ht = S(input, "text");
                var every = N(input, "every_minutes", 0);
                if (hn.Length == 0 || ht.Length == 0) return ToolResult.Fail("습관 이름이나 말이 비어 있어");
                if (every is < 10 or > 720) return ToolResult.Fail("10~720분 간격만 돼");
                return ToolResult.Ok("습관 만듦: " + Reminders.Describe(reminders.AddHabit(hn, ht, every)));

            case "log_habit_done":
                var done = reminders.LogDone(S(input, "habit"));
                return done == null ? ToolResult.Fail("어떤 습관인지 모르겠어. 습관 이름을 물어봐.") : ToolResult.Ok($"'{done}' 했다고 기록함");

            case "list_reminders":
                return ToolResult.Ok(reminders.ListText());

            case "remove_reminder":
                var q = S(input, "query");
                var gone = reminders.All.Where(r => q.Length == 0 || r.Text.Contains(q) || (r.Habit?.Contains(q) ?? false)).ToList();
                if (gone.Count == 0) return ToolResult.Fail("그런 알림이 없어");
                foreach (var r in gone) reminders.Remove(r.Id);
                return ToolResult.Ok($"{gone.Count}개 지움: " + string.Join(" / ", gone.Select(Reminders.Describe)));

            case "remember_about_user":
                var fact = S(input, "fact");
                if (fact.Length == 0) return ToolResult.Fail("내용이 비어 있어");
                AboutUser.Remember(store, fact, S(input, "replaces"));
                return ToolResult.Ok("기억했어");

            case "forget_about_user":
                var f = AboutUser.Facts(store);
                if (!f.Remove(S(input, "fact"))) return ToolResult.Fail("그런 기억이 없어");
                AboutUser.Save(store, f);
                return ToolResult.Ok("지웠어");
        }
        return ToolResult.Fail("모르는 도구야: " + name);
    }
}

/// <summary>Apps in the Start menu (shortcuts), plus a few built into Windows.</summary>
public static class Apps
{
    public static readonly Dictionary<string, string> Builtin = new(StringComparer.OrdinalIgnoreCase)
    {
        ["계산기"] = "calc.exe", ["메모장"] = "notepad.exe", ["그림판"] = "mspaint.exe", ["파일 탐색기"] = "explorer.exe",
        ["설정"] = "ms-settings:", ["작업 관리자"] = "taskmgr.exe", ["캡처 도구"] = "ms-screenclip:", ["명령 프롬프트"] = "cmd.exe",
    };

    public static Dictionary<string, string> All()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Environment.GetFolderPath(Environment.SpecialFolder.Programs) })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var lnk in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
            {
                var n = Path.GetFileNameWithoutExtension(lnk);
                if (n.Contains("uninstall", StringComparison.OrdinalIgnoreCase) || n.Contains("제거")) continue;
                found.TryAdd(n, lnk);
            }
        }
        return found;
    }

    public static ToolResult Open(string name)
    {
        if (name.Length == 0) return ToolResult.Fail("앱 이름이 비어 있어");
        var all = All();
        string? target = Builtin.GetValueOrDefault(name) ?? all.GetValueOrDefault(name)
            ?? all.FirstOrDefault(kv => kv.Key.Contains(name, StringComparison.OrdinalIgnoreCase)).Value
            ?? Builtin.FirstOrDefault(kv => kv.Key.Contains(name)).Value;
        if (target == null) return ToolResult.Fail($"'{name}' 앱을 못 찾았어. list_installed_apps로 이름을 확인해.");
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return ToolResult.Ok("열었어");
        }
        catch (System.ComponentModel.Win32Exception e) { return ToolResult.Fail("못 열었어: " + e.Message); }
    }
}

/// <summary>
/// Web pages open in Chrome when it is installed (that is where the user is signed in to YouTube and the rest),
/// like the Mac. Many PCs still have Edge as the default browser, so the default is only the last resort.
/// </summary>
public static class Browser
{
    public static string? ChromePath()
    {
        foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
        {
            using var k = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe");
            if (k?.GetValue(null) is string p && File.Exists(p)) return p;
        }
        foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData })
        {
            var p = Path.Combine(Environment.GetFolderPath(root), "Google", "Chrome", "Application", "chrome.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public static ToolResult Open(string url)
    {
        try
        {
            var chrome = ChromePath();
            if (chrome != null)
            {
                // A new song: the old music tabs go first, or two songs play at once. UI Automation off the UI thread.
                if (Blocker.IsPlayer(url)) Task.Run(Blocker.ClosePlayerTabs).Wait();
                Process.Start(new ProcessStartInfo(chrome) { ArgumentList = { url }, UseShellExecute = false });
                Log.Write("[web] opened in Chrome");
            }
            else
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                Log.Write("[web] Chrome not installed, opened in the default browser");
            }
            return ToolResult.Ok("열었어");
        }
        catch (System.ComponentModel.Win32Exception e) { return ToolResult.Fail("주소를 못 열었어: " + e.Message); }
    }
}
