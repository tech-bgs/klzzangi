using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Reflection;
using Klzzangi.Core;

namespace Klzzangi;

/// <summary>
/// The 클짱이 window that opens from the tray icon: the same pages as the Mac menu bar window
/// (home tiles, 대화, 집중, 알림, 습관, 설정 with 기본 · 성격 · 키·목소리 · 정보). Port of MenuView in DeskDogApp.swift.
/// </summary>
public sealed class MenuWindow : Form
{
    public enum Page { Home, Talk, Focus, Remind, Habit, Settings }
    public enum Tab { Basic, Persona, Keys, Info }

    private static readonly Color Amber = Color.FromArgb(245, 161, 15);
    private static readonly Color Yellow = Color.FromArgb(255, 214, 77);
    private static readonly Color Ink = Color.FromArgb(38, 41, 48);
    private static readonly Color Gray = Color.FromArgb(120, 120, 128);
    private static readonly Color Soft = Color.FromArgb(244, 244, 246);
    private const int W = 300;   // content width

    private readonly IStore store;
    private readonly ISecrets secrets;
    private readonly BoardLink board;
    private readonly Assistant assistant;
    private readonly FaceWindow face;
    private readonly Action quit;
    private readonly FlowLayoutPanel body = new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(14), BackColor = Color.White,
    };
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 1000 };
    private readonly List<Action> updaters = [];
    private readonly Font font = new("Malgun Gothic", 9.5f);
    private Page page = Page.Home;
    private Tab tab = Tab.Basic;
    private string shownState = "";
    private DateTime hiddenAt;

    public MenuWindow(IStore store, ISecrets secrets, BoardLink board, Assistant assistant, FaceWindow face, Action quit)
    {
        this.store = store;
        this.secrets = secrets;
        this.board = board;
        this.assistant = assistant;
        this.face = face;
        this.quit = quit;
        Text = "클짱이";
        Font = font;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Color.FromArgb(210, 210, 214);   // shows as a thin border around the white body
        Padding = new Padding(1);
        Controls.Add(body);
        refresh.Tick += (_, _) => Tick();
        Deactivate += (_, _) => { if (StayOpen) return; Hide(); hiddenAt = DateTime.Now; };
    }

    /// <summary>Only for checking the screens from afar: do not close when something else comes to the front.</summary>
    public bool StayOpen;

    /// <summary>Tray icon clicked: open (on the home page), or close when it is open.</summary>
    public void Toggle()
    {
        if (Visible || DateTime.Now - hiddenAt < TimeSpan.FromMilliseconds(400)) { Hide(); return; }
        Open(Page.Home);
    }

    public void Open(Page p, Tab? t = null)
    {
        page = p;
        if (t != null) tab = t.Value;
        else if (p == Page.Settings) tab = FirstTab();
        Rebuild();
        Show();
        Activate();
        ActiveControl = null;   // no text box takes the cursor, so their grey examples stay visible
        refresh.Start();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) refresh.Stop();
    }

    /// <summary>Opens settings where something still needs doing, like the Mac.</summary>
    private Tab FirstTab()
    {
        if (string.IsNullOrWhiteSpace(secrets.Load("anthropic"))) return Tab.Keys;
        return Tab.Basic;
    }

    // ---------- refreshing ----------

    /// <summary>Everything that changes what the page looks like (not the seconds of a timer).</summary>
    private string State() => string.Join("|", page, tab, assistant.Now, assistant.Status, assistant.Heard, assistant.Replied,
        assistant.Recording, assistant.Focus.Now, board.Connected, assistant.WakeOn, assistant.Reminders.All.Count,
        assistant.Blocker.ClosedCount, assistant.Blocker.LastProblem, assistant.Blocker.Enabled);

    private void Tick()
    {
        if (!Visible) return;
        // Settings are not rebuilt by themselves: that would wipe what the user is typing.
        if (page != Page.Settings && State() != shownState) Rebuild();
        else foreach (var u in updaters) u();
    }

    private void Rebuild()
    {
        SuspendLayout();
        body.SuspendLayout();
        var old = body.Controls.Cast<Control>().ToList();
        body.Controls.Clear();
        foreach (var c in old) c.Dispose();
        updaters.Clear();
        if (page == Page.Home) BuildHome(); else BuildPage();
        shownState = State();
        body.ResumeLayout();
        ResumeLayout();
        PerformLayout();
        Place();
    }

    /// <summary>Lower right, above the taskbar, where the tray icon is.</summary>
    private void Place()
    {
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        var size = PreferredSize;
        Location = new Point(area.Right - size.Width - 12, Math.Max(area.Top + 8, area.Bottom - size.Height - 12));
    }

    // ---------- small building blocks ----------

    private Label Text_(string text, float size = 9.5f, bool bold = false, Color? color = null) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(W, 0), Margin = new Padding(0, 2, 0, 2),
        Font = new Font("Malgun Gothic", size, bold ? FontStyle.Bold : FontStyle.Regular), ForeColor = color ?? Ink,
    };

    private Label Hint(string text) => Text_(text, 8.5f, false, Gray);
    private Label Bold(string text) => Text_(text, 9f, true);

    private Button Btn(string text, Action onClick, bool enabled = true)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, Enabled = enabled, Cursor = Cursors.Hand,
            BackColor = Color.FromArgb(255, 243, 205), ForeColor = Ink, Margin = new Padding(0, 4, 6, 4), Padding = new Padding(6, 1, 6, 1),
        };
        b.FlatAppearance.BorderColor = Amber;
        b.Click += (_, _) => onClick();
        return b;
    }

    private static FlowLayoutPanel Row(params Control[] items)
    {
        var r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), FlowDirection = FlowDirection.LeftToRight };
        r.Controls.AddRange(items);
        return r;
    }

    private static Panel Divider() => new() { Height = 1, Width = W, BackColor = Color.FromArgb(225, 225, 230), Margin = new Padding(0, 8, 0, 8) };

    private CheckBox Check(string text, bool value, Action<bool> changed)
    {
        var c = new CheckBox { Text = text, Checked = value, AutoSize = true, MaximumSize = new Size(W, 0), Margin = new Padding(0, 4, 0, 4), ForeColor = Ink };
        c.CheckedChanged += (_, _) => changed(c.Checked);
        return c;
    }

    private TextBox Box(string value, string placeholder, int width = W, bool secret = false) => new()
    {
        Text = value, PlaceholderText = placeholder, Width = width, UseSystemPasswordChar = secret, Margin = new Padding(0, 3, 6, 3),
    };

    private LinkLabel Link(string text, string url)
    {
        var l = new LinkLabel { Text = text, AutoSize = true, MaximumSize = new Size(W, 0), LinkColor = Amber, Margin = new Padding(0, 2, 0, 2) };
        l.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return l;
    }

    /// <summary>A grey box around a few lines.</summary>
    private static FlowLayoutPanel Card(params Control[] lines)
    {
        var p = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Soft,
            Padding = new Padding(10, 8, 10, 8), Margin = new Padding(0, 4, 0, 4), MinimumSize = new Size(W, 0),
        };
        foreach (var l in lines) if (l is Label lb) lb.MaximumSize = new Size(W - 24, 0);
        p.Controls.AddRange(lines);
        return p;
    }

    private void Add(params Control[] cs) { foreach (var c in cs) body.Controls.Add(c); }

    private static Image? FaceImage(string name)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "faces", name + ".gif");
        return File.Exists(file) ? images.GetValueOrDefault(file) ?? (images[file] = Image.FromFile(file)) : null;
    }
    private static readonly Dictionary<string, Image> images = [];

    // ---------- home ----------

    private void BuildHome()
    {
        Add(Header());
        if (VoiceLine() is { } line) Add(line);
        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, W / 2));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, W / 2));
        grid.Controls.Add(Tile("💬", "대화", TalkSubtitle(), false, () => Go(Page.Talk)));
        grid.Controls.Add(Tile("⏱", "집중", FocusSubtitle(), assistant.Focus.Now != FocusTimer.State.Idle, () => Go(Page.Focus)));
        grid.Controls.Add(Tile("🔔", "알림", RemindItems().Count == 0 ? "없음" : $"{RemindItems().Count}개 예약", false, () => Go(Page.Remind)));
        grid.Controls.Add(Tile("🔥", "습관", HabitSubtitle(), false, () => Go(Page.Habit)));
        grid.Controls.Add(Tile("⚙", "설정", "기본 · 성격 · 키 · 정보", false, () => Go(Page.Settings)));
        Add(grid);
        var quitLink = new LinkLabel { Text = "클짱이 종료", AutoSize = true, LinkColor = Gray, Margin = new Padding(W - 70, 8, 0, 0) };
        quitLink.LinkClicked += (_, _) => quit();
        Add(quitLink);
        // The focus tile counts down without rebuilding.
        var focusTile = grid.Controls[1];
        updaters.Add(() => { if (focusTile.Controls.Find("sub", true).FirstOrDefault() is Label l) l.Text = FocusSubtitle(); });
    }

    private void Go(Page p)
    {
        page = p;
        if (p == Page.Settings) tab = FirstTab();
        Rebuild();
    }

    private Control Header()
    {
        var h = new Panel { Width = W, Height = 72, Margin = new Padding(0, 0, 0, 6) };
        h.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = Rounded(new Rectangle(0, 0, h.Width - 1, h.Height - 1), 16);
            using var brush = new LinearGradientBrush(h.ClientRectangle, Yellow, Amber, 35f);
            e.Graphics.FillPath(brush, path);
        };
        var pic = new PictureBox { Image = FaceImage("idle"), SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(64, 44), Location = new Point(10, 14), BackColor = Color.Transparent };
        var name = new Label { Text = "클짱이", AutoSize = true, Font = new Font("Malgun Gothic", 13f, FontStyle.Bold), ForeColor = Ink, BackColor = Color.Transparent, Location = new Point(80, 14) };
        var sub = new Label
        {
            Text = assistant.WakeOn ? $"부르는 말: {WakeName.Spoken(store)}" : "눌러서 말 걸기", AutoSize = false, AutoEllipsis = true,
            Font = new Font("Malgun Gothic", 8.5f), ForeColor = Color.FromArgb(90, 80, 60), BackColor = Color.Transparent, Location = new Point(81, 42),
        };
        var pill = new Label
        {
            Text = board.Connected ? "● 보드 연결됨" : "● 보드 없음", AutoSize = true, Font = new Font("Malgun Gothic", 8f, FontStyle.Bold),
            ForeColor = board.Connected ? Color.FromArgb(40, 150, 60) : Gray, BackColor = Color.FromArgb(235, 255, 255, 255),
            Padding = new Padding(5, 2, 5, 2),
        };
        // The pill sits beside the name, so the line under it has the whole width (long names end in …).
        pill.Location = new Point(h.Width - pill.PreferredSize.Width - 10, 16);
        sub.Size = new Size(h.Width - sub.Left - 10, sub.PreferredHeight);
        h.Controls.AddRange([pic, name, sub, pill]);
        return h;
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private Control Tile(string icon, string title, string subtitle, bool active, Action open)
    {
        var t = new Panel { Width = W / 2 - 6, Height = 54, Margin = new Padding(0, 0, 6, 6), Cursor = Cursors.Hand, BackColor = Color.White };
        t.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = Rounded(new Rectangle(0, 0, t.Width - 1, t.Height - 1), 12);
            using var fill = new SolidBrush(Soft);
            e.Graphics.FillPath(fill, path);
            using var pen = new Pen(active ? Amber : Color.FromArgb(225, 225, 230), active ? 1.5f : 1f);
            e.Graphics.DrawPath(pen, path);
            using var circle = new SolidBrush(active ? Amber : Color.FromArgb(255, 236, 179));
            e.Graphics.FillEllipse(circle, 8, 11, 32, 32);
        };
        var i = new Label { Text = icon, Font = new Font("Segoe UI Emoji", 11f), AutoSize = false, Size = new Size(32, 32), Location = new Point(8, 11), TextAlign = ContentAlignment.MiddleCenter, BackColor = Color.Transparent };
        var a = new Label { Text = title, AutoSize = true, Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold), ForeColor = Ink, BackColor = Color.Transparent, Location = new Point(46, 9) };
        var b = new Label { Name = "sub", Text = subtitle, AutoSize = false, Size = new Size(W / 2 - 56, 17), Font = new Font("Malgun Gothic", 8f), ForeColor = Gray, BackColor = Color.Transparent, Location = new Point(46, 29), AutoEllipsis = true };
        t.Controls.AddRange([i, a, b]);
        foreach (Control c in new Control[] { t, i, a, b }) { c.Click += (_, _) => open(); c.Cursor = Cursors.Hand; }
        return t;
    }

    private Label? VoiceLine() => assistant.Now switch
    {
        Assistant.Phase.Recording or Assistant.Phase.Waiting => Text_("🎤 듣는 중…", 8.5f, false, Color.FromArgb(210, 50, 40)),
        Assistant.Phase.Thinking => Text_((assistant.Status.Length > 0 ? assistant.Status : "생각하는 중") + "…", 8.5f),
        Assistant.Phase.Speaking => Text_("🔊 대답하는 중…", 8.5f),
        _ => null,
    };

    private string TalkSubtitle() => assistant.Now switch
    {
        Assistant.Phase.Recording or Assistant.Phase.Waiting => "듣는 중",
        Assistant.Phase.Thinking => "생각하는 중",
        Assistant.Phase.Speaking => "대답하는 중",
        _ => assistant.WakeOn ? $"\"{WakeName.Spoken(store)}\" 하고 부르기" : "누르고 말하기",
    };

    private string FocusSubtitle() => assistant.Focus.Now switch
    {
        FocusTimer.State.Running => $"{FocusTimer.Format(assistant.Focus.Left)} 남음",
        FocusTimer.State.Paused => $"일시정지 {FocusTimer.Format(assistant.Focus.Left)}",
        _ => "꺼짐",
    };

    private List<Reminders.Item> RemindItems() => assistant.Reminders.All.Where(i => i.Habit == null).ToList();
    private List<Reminders.Item> HabitItems() => assistant.Reminders.All.Where(i => i.Habit != null).ToList();

    private string HabitSubtitle()
    {
        var s = assistant.Reminders.Stats().FirstOrDefault(x => x.Today > 0);
        if (s.Name != null) return $"{s.Name} 오늘 {s.Today}번";
        var n = HabitItems().Count;
        return n == 0 ? "없음" : $"{n}개 진행 중";
    }

    // ---------- pages ----------

    private void BuildPage()
    {
        var back = new Label { Text = "‹", AutoSize = true, Font = new Font("Malgun Gothic", 15f, FontStyle.Bold), ForeColor = Amber, Cursor = Cursors.Hand, Margin = new Padding(0, 0, 4, 0) };
        back.Click += (_, _) => { page = Page.Home; Rebuild(); };
        var title = new Label
        {
            Text = page switch { Page.Talk => "대화", Page.Focus => "집중", Page.Remind => "알림", Page.Habit => "습관", _ => "설정" },
            AutoSize = true, Font = new Font("Malgun Gothic", 11.5f, FontStyle.Bold), ForeColor = Ink, Margin = new Padding(0, 4, 0, 0),
        };
        Add(Row(back, title), Divider());
        switch (page)
        {
            case Page.Talk: TalkPage(); break;
            case Page.Focus: FocusPage(); break;
            case Page.Remind: RemindPage(); break;
            case Page.Habit: HabitPage(); break;
            default: SettingsPage(); break;
        }
    }

    private void TalkPage()
    {
        Add(Hint((assistant.WakeOn ? $"\"{WakeName.Spoken(store)}\" 하고 부르거나, " : "")
                 + (board.Connected ? "보드를 꾹 누른 채로 말하고 손을 떼세요. 화면 얼굴이나 아래 버튼도 돼요."
                                    : "화면 얼굴이나 아래 버튼을 누르고 말하세요.")));
        bool busy = assistant.Now is Assistant.Phase.Thinking or Assistant.Phase.Speaking;
        Add(assistant.Recording ? Btn("다 말했어", assistant.Toggle) : Btn("말하기", assistant.Toggle, !busy));
        if (VoiceLine() is { } line) Add(line);
        if (assistant.Heard.Length == 0) { Add(Hint("아직 대화가 없어요.")); return; }
        var lines = new List<Control> { Text_("들은 말", 8f, false, Gray), Text_(assistant.Heard) };
        if (assistant.Replied.Length > 0) lines.AddRange([Text_("대답", 8f, false, Gray), Text_(assistant.Replied)]);
        Add(Card([.. lines]));
        if (assistant.Timing.Length > 0) Add(Text_("걸린 시간: " + assistant.Timing, 8f, false, Gray));
        Add(Btn("대화 새로 시작", assistant.ResetConversation));
    }

    private void FocusPage()
    {
        var f = assistant.Focus;
        if (f.Now == FocusTimer.State.Idle)
        {
            Add(Hint(board.Connected ? "시간을 고르면 보드에 남은 시간이 떠요." : "시간을 고르면 화면 얼굴 아래에 남은 시간이 떠요."));
            Add(Row(Btn("25분", () => assistant.StartFocus(25)), Btn("50분", () => assistant.StartFocus(50))));
        }
        else
        {
            var time = new Label
            {
                Text = FocusTimer.Format(f.Left), AutoSize = false, Size = new Size(W, 60), TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Segoe UI", 30f, FontStyle.Bold), ForeColor = f.Now == FocusTimer.State.Paused ? Gray : Ink,
            };
            updaters.Add(() => time.Text = FocusTimer.Format(f.Left));
            Add(time);
            var pause = f.Now == FocusTimer.State.Paused ? Btn("계속", assistant.ResumeFocus) : Btn("일시정지", assistant.PauseFocus);
            Add(Row(pause, Btn("멈추기", assistant.StopFocus)));
        }
        Add(Divider());
        var bl = assistant.Blocker;
        Add(Check("집중할 때 딴짓 사이트 닫기", bl.Enabled, v =>
        {
            bl.Enabled = v;
            if (v && f.Now == FocusTimer.State.Running) bl.Start(keepCount: true);
            Rebuild();
        }));
        if (bl.Enabled) Add(Hint("유튜브·넷플릭스·인스타·X·틱톡·트위치·페이스북·레딧 (유튜브 스튜디오는 허용). 크롬·엣지·웨일에서 보고 있는 탭을 닫아요."));
        if (f.Now != FocusTimer.State.Idle && bl.ClosedCount > 0) Add(Text_($"이번 집중에서 닫은 탭: {bl.ClosedCount}개", 8.5f));
        if (bl.LastProblem.Length > 0) Add(Text_(bl.LastProblem, 8.5f, false, Color.FromArgb(210, 50, 40)));
    }

    private Control ItemRow(Reminders.Item item)
    {
        var text = Text_(Reminders.Describe(item));
        text.MaximumSize = new Size(W - 50, 0);
        var x = new Label { Text = "✕", AutoSize = true, ForeColor = Gray, Cursor = Cursors.Hand, Margin = new Padding(8, 2, 0, 0) };
        new ToolTip().SetToolTip(x, "지우기");
        x.Click += (_, _) => { assistant.Reminders.Remove(item.Id); Rebuild(); };
        return Card(Row(text, x));
    }

    private void RemindPage()
    {
        var items = RemindItems();
        if (items.Count == 0) Add(Hint("\"30분 뒤에 알려줘\", \"3시에 회의 알려줘\", \"매일 9시에 약 먹으라고 해줘\"처럼 말하면 생겨요."));
        foreach (var i in items) Add(ItemRow(i));
    }

    private void HabitPage()
    {
        var items = HabitItems();
        if (items.Count == 0) Add(Hint("\"1시간마다 물 마시라고 해줘\"처럼 말하면 생겨요. 알림 뒤에 \"마셨어\"라고 하면 기록돼요."));
        foreach (var i in items) Add(ItemRow(i));
        var stats = assistant.Reminders.Stats();
        if (stats.Count == 0) return;
        var lines = new List<Control> { Text_("기록", 8f, false, Gray) };
        foreach (var s in stats) lines.Add(Text_($"{s.Name}   오늘 {s.Today}번 · 7일 {s.Week}번", 9f));
        Add(Card([.. lines]));
    }

    // ---------- settings ----------

    private void SettingsPage()
    {
        var tabs = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 8), BackColor = Soft, Padding = new Padding(2) };
        foreach (var (t, label) in new[] { (Tab.Basic, "기본"), (Tab.Persona, "성격"), (Tab.Keys, "키·목소리"), (Tab.Info, "정보") })
        {
            var b = new Label
            {
                Text = label, AutoSize = false, Size = new Size(t == Tab.Keys ? 84 : 68, 26), TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand,
                BackColor = tab == t ? Color.White : Soft, ForeColor = Ink, Font = new Font("Malgun Gothic", 9f, tab == t ? FontStyle.Bold : FontStyle.Regular), Margin = new Padding(1),
            };
            b.Click += (_, _) => { tab = t; Rebuild(); };
            tabs.Controls.Add(b);
        }
        Add(tabs);
        switch (tab)
        {
            case Tab.Basic: BasicTab(); break;
            case Tab.Persona: PersonaTab(); break;
            case Tab.Keys: KeysTab(); break;
            default: InfoTab(); break;
        }
    }

    private void BasicTab()
    {
        Add(Check($"\"{WakeName.Spoken(store)}\" 하고 부르기", assistant.WakeOn, v => { assistant.WakeOn = v; Rebuild(); }));
        Add(Bold("부를 이름"));
        var name = Box(store.Get(WakeName.Key) ?? "", $"비우면 {WakeName.DefaultName}", 220);
        void SaveName() { store.Set(WakeName.Key, name.Text.Trim()); Log.Write("[settings] wake name changed"); Rebuild(); }
        name.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SaveName(); } };
        Add(Row(name, Btn("저장", SaveName)));
        var custom = WakeName.Custom(store);
        Add(Hint(custom != null
            ? $"이제 \"{string.Join("\", \"", WakeName.Forms(custom).OrderBy(f => f.Length).Take(3))}\" 하고 부르면 대답해요. 앞에 \"헤이\"를 붙여도 돼요."
            : "원하는 이름을 넣으면 그 이름으로 불러요. 세 글자 이상이 잘 알아들어요. 너무 흔한 말은 TV 소리에도 깰 수 있어요."));
        Add(Divider());
        Add(Check("화면에 클짱이 얼굴 보이기", store.Get("faceHidden") != "1", v =>
        {
            store.Set("faceHidden", v ? null : "1");
            if (v) face.Show(); else face.Hide();
        }));
    }

    private void PersonaTab()
    {
        Add(Bold("성격·말투"));
        var style = new TextBox
        {
            Multiline = true, Width = W, Height = 72, ScrollBars = ScrollBars.Vertical, Text = store.Get("personaStyle") ?? "",
            PlaceholderText = "예: 너는 경상도 사람이라 경상도 사투리를 써. 무뚝뚝해도 속은 따뜻해.", Margin = new Padding(0, 3, 0, 6),
        };
        Add(style);
        Add(Bold("나를 부르는 말"));
        var call = Box(store.Get("personaUserName") ?? "", "예: 형님, 대표님 (비우면 안 불러요)", 220);
        var note = Hint("비워 두면 친구처럼 편한 반말로 말해요. 다 쓰고 저장을 누르세요.");
        void Save()
        {
            store.Set("personaStyle", style.Text.Trim());
            store.Set("personaUserName", call.Text.Trim());
            note.Text = "저장했어요. 다음 대답부터 이 성격으로 말해요.";
            Log.Write("[settings] persona saved");
        }
        call.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Save(); } };
        Add(Row(call, Btn("저장", Save)), note);
    }

    /// <summary>A key box: "저장됨" + 키 지우기 once saved, else a hidden text box + 저장. Never shows the key.</summary>
    private void KeyBox(string slot, string title, string placeholder, Action changed)
    {
        if (!string.IsNullOrWhiteSpace(secrets.Load(slot)))
        {
            var saved = Text_($"🔑 {title} 키 저장됨", 8.5f, false, Gray);
            Add(Row(saved, Btn("키 지우기", () => { secrets.Delete(slot); Log.Write($"[settings] {slot} key removed"); changed(); Rebuild(); })));
            return;
        }
        Add(Text_($"{title} API 키를 붙여넣으세요", 8.5f));
        var box = Box("", placeholder, 220, secret: true);
        void Save()
        {
            var key = box.Text.Trim();
            if (key.Length == 0) return;
            secrets.Save(slot, key);
            bool ok = secrets.Load(slot) == key;
            Log.Write($"[settings] {slot} key saved ({(ok ? "ok" : "FAILED")})");
            if (!ok) { MessageBox.Show("키를 저장하지 못했어요. 클짱이를 다시 켜고 해 주세요.", "클짱이"); return; }
            changed();
            Rebuild();
        }
        box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Save(); } };
        Add(Row(box, Btn("저장", Save)));
    }

    private void KeysTab()
    {
        Add(Bold("내 Claude 키 (꼭 필요)"));
        Add(Hint("클짱이는 Claude Haiku가 대답해요. 내 Claude API 키를 넣어야 말을 알아들어요. 사용료는 Anthropic에 직접 내요."));
        KeyBox("anthropic", "Claude", "sk-ant-...", () => { });
        Add(Link("키 만드는 법 보기", "https://github.com/tech-bgs/klzzangi#claude-%ED%82%A4-%EB%A7%8C%EB%93%A4%EA%B8%B0-%EA%BC%AD-%ED%95%84%EC%9A%94"));
        Add(Divider());

        var voice = assistant.Voice;
        Add(Bold("목소리 (선택)"));
        Add(Hint("기본은 윈도우 목소리예요. 구글 클라우드 키를 넣으면 더 자연스러운 HD 목소리로 말해요. 한 달 100만 자까지 무료예요."));
        KeyBox("googletts", "구글 HD 목소리", "구글 클라우드 API 키", () => _ = LoadVoicesAsync());
        bool hasGoogle = !string.IsNullOrWhiteSpace(secrets.Load("googletts"));
        if (!hasGoogle || voice.GoogleVoices.Count == 0)
        {
            Add(Hint("구글 키 만들기 (구글 계정으로 로그인한 채로 차례대로 누르세요)"));
            Add(Link("① 카드 등록 (한 달 100만 자 무료)", "https://console.cloud.google.com/freetrial"));
            Add(Link("② 음성 기능 켜기 → '사용' 누르기", "https://console.cloud.google.com/apis/library/texttospeech.googleapis.com"));
            Add(Link("③ 키 만들기 → '사용자 인증 정보 만들기' → 'API 키'", "https://console.cloud.google.com/apis/credentials"));
            Add(Hint("③에서 'API 제한' 칸이 나오면 Cloud Text-to-Speech API를 고르세요. 만든 키를 복사해서 위 칸에 붙여 넣으면 끝이에요."));
        }
        if (hasGoogle)
        {
            Add(Check("구글 HD 목소리 쓰기", voice.GoogleOn, v => voice.GoogleOn = v));
            if (voice.GoogleVoices.Count > 0)
            {
                var pick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Margin = new Padding(0, 3, 0, 3) };
                foreach (var v in voice.GoogleVoices) pick.Items.Add(v.Replace("ko-KR-Chirp3-HD-", ""));
                pick.SelectedIndex = Math.Max(0, voice.GoogleVoices.IndexOf(voice.GoogleVoice));
                pick.SelectedIndexChanged += (_, _) => voice.GoogleVoice = voice.GoogleVoices[pick.SelectedIndex];
                Add(Row(Text_("구글 목소리", 8.5f), pick));
            }
            else _ = LoadVoicesAsync();
        }
        if (voice.LastProblem.Length > 0) Add(Text_(voice.LastProblem, 8.5f, false, Color.FromArgb(210, 50, 40)));
        Add(Btn("목소리 들어 보기", () => _ = assistant.SayAsync($"안녕, 나 {WakeName.CallName(store)}야. 잘 들려?")));
    }

    private bool loadingVoices;

    private async Task LoadVoicesAsync()
    {
        if (loadingVoices) return;
        loadingVoices = true;
        await assistant.Voice.LoadGoogleVoicesAsync();
        loadingVoices = false;
        if (Visible && page == Page.Settings && tab == Tab.Keys) Rebuild();
    }

    private void InfoTab()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        Add(Text_($"버전 {version?.ToString(3)}", 8.5f, false, Gray));
        if (board.Connected && board.Firmware.Length > 0) Add(Text_($"보드 {board.Firmware} · 얼굴 {board.Faces}", 8f, false, Gray));
        Add(Divider());
        Add(Bold("두뇌"));
        var model = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = W, Margin = new Padding(0, 3, 0, 3) };
        var choices = new (string Label, string Value)[]
        {
            ("빠르고 싼 두뇌 (Haiku)", ""),
            ("자동: 어려울 때만 Opus (그때만 비쌈)", Brain.Auto),
            ("가장 똑똑한 두뇌 (Opus) · 40배 비쌈", Brain.SmartModel),
        };
        foreach (var c in choices) model.Items.Add(c.Label);
        model.SelectedIndex = Math.Max(0, Array.FindIndex(choices, c => c.Value == (store.Get("frontModel") ?? "")));
        // The price is told right where it is chosen, so nobody is surprised by the bill.
        var price = Hint("");
        void ShowPrice()
        {
            var v = choices[model.SelectedIndex].Value;
            price.ForeColor = v == "" ? Gray : Color.FromArgb(176, 74, 0);
            price.Text = v switch
            {
                "" => "한 번 말할 때 보통 몇 원이에요. 대부분 이걸로 충분해요.",
                Brain.Auto => "평소엔 한 번에 몇 원이고, 어려워서 Opus가 나서면 한 번에 100원을 넘을 수 있어요.",
                _ => "Haiku보다 40배 비싸요. 한동안 쉬다가 처음 말을 걸면 그 한 번에 100원이 넘게 들어요.",
            } + " 요금은 내 Claude 크레딧에서 나가요."
              + (v == "" ? "" : " 하루 10달러를 넘게 쓰면 그날은 Haiku로 대답해요.");
        }
        ShowPrice();
        model.SelectedIndexChanged += (_, _) => { store.Set("frontModel", choices[model.SelectedIndex].Value); ShowPrice(); };
        Add(model);
        Add(price);
        if (!board.Connected)
        {
            Add(Divider());
            Add(Btn("보드 다시 찾기", () => { board.Retry(); Log.Write("[settings] board retry"); }));
        }
        Add(Divider());
        Add(Row(Btn("기록 파일 열기", () => Process.Start(new ProcessStartInfo("notepad.exe", $"\"{AppPaths.Log}\""))),
                Btn("기록 폴더 열기", () => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.Data}\"")))));
    }
}
