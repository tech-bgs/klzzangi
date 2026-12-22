using System.Drawing.Drawing2D;
using Klzzangi.Core;

namespace Klzzangi;

/// <summary>
/// 클짱이's face on the PC screen, like the Mac app: a small yellow window that floats in a corner.
/// Click: start talking, click again: done. Drag: move it. Right click: hide it.
/// </summary>
public sealed class FaceWindow : Form
{
    public event Action? Clicked;
    private readonly IStore store;
    private readonly PictureBox picture = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent };
    private readonly Label caption = new()
    {
        Dock = DockStyle.Bottom, Height = 20, TextAlign = ContentAlignment.MiddleCenter,
        ForeColor = Color.FromArgb(30, 22, 8), BackColor = Color.Transparent, Font = new Font("Malgun Gothic", 8.5f, FontStyle.Bold),
    };
    private readonly Dictionary<string, Image> faces = [];
    private string face = "";
    private Point grab;
    private bool down, dragged;

    public FaceWindow(IStore store)
    {
        this.store = store;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.FromArgb(242, 190, 48);   // 클짱이 yellow
        Size = new Size(190, 128);
        Controls.Add(picture);
        Controls.Add(caption);
        var tip = new ToolTip();
        tip.SetToolTip(picture, "누르면 듣기 시작, 다 말하면 한 번 더 누르기. 끌면 옮겨져요.");
        var menu = new ContextMenuStrip();
        menu.Items.Add("얼굴 숨기기", null, (_, _) => { store.Set("faceHidden", "1"); Hide(); });
        foreach (Control c in new Control[] { this, picture, caption })
        {
            c.MouseDown += OnDown;
            c.MouseMove += OnMove;
            c.MouseUp += OnUp;
            c.ContextMenuStrip = menu;
            c.Cursor = Cursors.Hand;
        }
        SetFace("idle_01_loop");
        Location = StartPlace();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80; return p; }   // never steals focus, no taskbar/alt-tab
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        using var path = new GraphicsPath();
        int r = 28;
        path.AddArc(0, 0, r, r, 180, 90);
        path.AddArc(Width - r, 0, r, r, 270, 90);
        path.AddArc(Width - r, Height - r, r, r, 0, 90);
        path.AddArc(0, Height - r, r, r, 90, 90);
        path.CloseFigure();
        Region = new Region(path);
    }

    /// <summary>A board command, e.g. "listening_in>listening_loop", shown as the same face.</summary>
    public void SetFace(string command)
    {
        if (InvokeRequired) { BeginInvoke(() => SetFace(command)); return; }
        var last = command.Split('>').Last();
        string? name = last switch
        {
            "CLEAR" or "idle_01_loop" => "idle",
            "listening_loop" => "listen",
            "working_loop" => "think",
            "talking_default_loop" => "talk",
            "sleeping_loop" => "sleep",
            "trophy" => "happy",
            "wow" => "surprised",
            "turn_off_scroll" or "turn_off_tv" => "shock",
            _ when last.StartsWith("UI/timer") => "idle",
            _ => null,
        };
        if (name == null || name == face) return;
        face = name;
        if (!faces.TryGetValue(name, out var img))
        {
            var file = Path.Combine(AppContext.BaseDirectory, "faces", name + ".gif");
            if (!File.Exists(file)) { Log.Write("[face] missing " + file); return; }
            img = Image.FromFile(file);
            faces[name] = img;
        }
        picture.Image = img;   // animated GIFs play by themselves
    }

    public void SetCaption(string text)
    {
        if (InvokeRequired) { BeginInvoke(() => SetCaption(text)); return; }
        caption.Text = text;
    }

    private void OnDown(object? s, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        down = true;
        dragged = false;
        grab = Cursor.Position;
    }

    private void OnMove(object? s, MouseEventArgs e)
    {
        if (!down) return;
        var p = Cursor.Position;
        if (!dragged && Math.Abs(p.X - grab.X) + Math.Abs(p.Y - grab.Y) < 6) return;
        dragged = true;
        Location = new Point(Location.X + p.X - grab.X, Location.Y + p.Y - grab.Y);
        grab = p;
    }

    private void OnUp(object? s, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || !down) return;
        down = false;
        if (dragged) store.Set("facePlace", $"{Location.X},{Location.Y}");
        else Clicked?.Invoke();
    }

    /// <summary>Where it was dragged to, if that is still on a screen; else the lower right corner.</summary>
    private Point StartPlace()
    {
        var saved = (store.Get("facePlace") ?? "").Split(',');
        if (saved.Length == 2 && int.TryParse(saved[0], out var x) && int.TryParse(saved[1], out var y))
        {
            var r = new Rectangle(x, y, Width, Height);
            if (Screen.AllScreens.Any(sc => sc.WorkingArea.Contains(r))) return r.Location;
        }
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        return new Point(area.Right - Width - 20, area.Bottom - Height - 20);
    }
}
