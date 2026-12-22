using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Klzzangi.Core;

namespace Klzzangi;

/// <summary>클짱이 lives in the notification area (bottom right). Click the icon for the menu.</summary>
public sealed class TrayApp : Form
{
    private readonly NotifyIcon icon;
    private readonly ToolStripMenuItem statusItem = new() { Enabled = false };
    private readonly ToolStripMenuItem boardItem = new() { Enabled = false };
    private readonly IStore store = new JsonStore();
    private readonly ISecrets secrets = new DpapiSecrets();
    private readonly BoardLink board = new();
    private readonly Assistant assistant;
    private readonly FaceWindow face;
    private readonly MenuWindow window;
    private const int HotkeyId = 1;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public TrayApp()
    {
        // An invisible window: it only receives the hotkey and keeps the UI thread.
        ShowInTaskbar = false;
        WindowState = FormWindowState.Minimized;
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        Opacity = 0;
        assistant = new Assistant(store, secrets, board);
        face = new FaceWindow(store);
        face.Clicked += () => assistant.Toggle();
        assistant.Face += cmd => face.SetFace(cmd);
        assistant.Changed += () => face.SetCaption(Caption());

        window = new MenuWindow(store, secrets, board, assistant, face, Close);

        // Right click: a short menu. Left click: the 클짱이 window, like the Mac menu bar icon.
        var menu = new ContextMenuStrip();
        menu.Items.Add(statusItem);
        menu.Items.Add(boardItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("클짱이 열기", null, (_, _) => window.Open(MenuWindow.Page.Home));
        menu.Items.Add("설정", null, (_, _) => window.Open(MenuWindow.Page.Settings));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("끝내기", null, (_, _) => Close());

        icon = new NotifyIcon { Icon = MakeIcon(), Text = "클짱이", Visible = true, ContextMenuStrip = menu };
        icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) window.Toggle(); };
        assistant.Changed += Refresh_;
        board.ConnectedChanged += _ =>
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(Refresh_); }
            catch (InvalidOperationException) { }
        };
        Refresh_();
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // Alt + Ctrl, and holding the keys down does not repeat (0x4000).
        if (!RegisterHotKey(Handle, HotkeyId, 0x0001 | 0x0002 | 0x4000, (uint)Keys.K)) Log.Write("[app] Ctrl+Alt+K is taken by another app");
        board.Start();
        if (store.Get("faceHidden") != "1") face.Show();
        var tick = new System.Windows.Forms.Timer { Interval = 1000 };
        tick.Tick += (_, _) => { if (assistant.FocusLeft >= 0 && assistant.Now == Assistant.Phase.Idle) face.SetCaption(Caption()); };
        tick.Start();
        if (string.IsNullOrWhiteSpace(secrets.Load("anthropic"))) window.Open(MenuWindow.Page.Settings, MenuWindow.Tab.Keys);
        var progress = new Progress<string>(s => { statusItem.Text = s; icon.Text = Trim(s); });
        var problem = await assistant.StartAsync(progress);
        if (problem != null) icon.ShowBalloonTip(8000, "클짱이", problem, ToolTipIcon.Warning);
        else icon.ShowBalloonTip(5000, "클짱이", $"준비됐어요. '{WakeName.Spoken(store)}' 하고 불러 보세요.", ToolTipIcon.Info);
        if (Speaker.KoreanVoice() == null && string.IsNullOrWhiteSpace(secrets.Load("googletts")))
            icon.ShowBalloonTip(10000, "클짱이", "윈도우에 한국어 목소리가 없어요. 설정 → 시간 및 언어 → 언어 → 한국어 → 옵션 → 음성을 설치해 주세요.", ToolTipIcon.Warning);
#if KLZ_TEST   // only in test builds (build with -p:KlzTest=1), never in the public app
        // For checking the screens from afar: open-on-start.txt holds a page (and tab), e.g. "Settings:Keys". Used once.
        var openFile = Path.Combine(AppPaths.Data, "open-on-start.txt");
        if (File.Exists(openFile))
        {
            var text = File.ReadAllText(openFile).Trim();
            if (text.Contains("+timer")) { assistant.StartFocus(1); text = text.Replace("+timer", ""); }
            if (text.IndexOf("+say:", StringComparison.Ordinal) is var at and >= 0) { _ = SayAll(text[(at + 5)..]); text = text[..at]; }
            if (text.Contains("+web")) { Browser.Open("https://music.youtube.com/"); text = text.Replace("+web", ""); }
            var what = text.Split(':');
            File.Delete(openFile);
            if (Enum.TryParse<MenuWindow.Page>(what[0], out var p))
            {
                window.StayOpen = true;
                window.Open(p, what.Length > 1 && Enum.TryParse<MenuWindow.Tab>(what[1], out var t) ? t : null);
            }
        }
#endif
    }

#if KLZ_TEST
    /// <summary>Runs typed commands one after another, split by ";;".</summary>
    private async Task SayAll(string commands)
    {
        foreach (var c in commands.Split(";;", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            await assistant.RunTypedAsync(c);
            Log.Write("[test] answer: " + assistant.Replied);
        }
        Log.Write("[test] all done");
    }
#endif

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Hide();   // only after WinForms has shown it; the window handle (and the hotkey) stays
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && m.WParam == HotkeyId) assistant.Toggle();   // WM_HOTKEY
        base.WndProc(ref m);
    }

    /// <summary>Under the face: only the focus time left, like the Mac (the face itself shows what it is doing).</summary>
    private string Caption() => assistant.FocusLeft >= 0 ? FocusTimer.Format(assistant.FocusLeft) : "";

    private static string Trim(string s) => s.Length > 60 ? s[..60] : s;

    private void Refresh_()
    {
        statusItem.Text = assistant.Status.Length > 0 ? assistant.Status : "준비 중";
        boardItem.Text = board.Connected ? $"보드 연결됨 ({board.PortName})" : "보드 연결 안 됨";
        icon.Text = Trim("클짱이 · " + statusItem.Text);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        UnregisterHotKey(Handle, HotkeyId);
        icon.Visible = false;
        assistant.Dispose();
        board.Dispose();
        Log.Write("[app] quit");
        base.OnFormClosing(e);
    }

    /// <summary>A small orange face for the notification area.</summary>
    private static Icon MakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var body = new SolidBrush(Color.FromArgb(217, 119, 87));
            g.FillEllipse(body, 1, 1, 30, 30);
            g.FillEllipse(Brushes.White, 9, 11, 5, 7);
            g.FillEllipse(Brushes.White, 18, 11, 5, 7);
            using var pen = new Pen(Color.White, 2);
            g.DrawArc(pen, 10, 15, 12, 8, 20, 140);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
