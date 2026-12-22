using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Klzzangi.Core;

namespace Klzzangi;

/// <summary>
/// Runs Claude's computer toolset (computer_toolset_20260801) on this PC's main screen:
/// screenshots, mouse clicks, scrolling and typing. Port of ComputerControl.swift.
/// Claude's coordinates are pixels of the screenshots we send; screenshots are shrunk to at most
/// 1280 px on the long edge, so a coordinate maps to a screen pixel by dividing by `scale`.
/// </summary>
public sealed class ScreenControl : IScreen
{
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, UIntPtr extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    private const uint LeftDown = 0x02, LeftUp = 0x04, RightDown = 0x08, RightUp = 0x10, Wheel = 0x800, HWheel = 0x1000;
    private const uint KeyUp = 0x02, Extended = 0x01;

    private double scale = 1;
    private Rectangle Bounds => Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);

    /// <summary>Actions that change the screen. Their answer carries a fresh screenshot, so Claude does not
    /// need a separate wait + screenshot round (each round costs about 1.5 s plus whatever it waits).</summary>
    private static readonly HashSet<string> Changing = ["left_click", "right_click", "double_click", "triple_click",
        "left_click_drag", "scroll", "type", "key"];

    public async Task<ToolResult> RunAsync(string action, JsonObject input, CancellationToken ct)
    {
        var r = await DoAsync(action, input, ct);
        if (r.IsError || !Changing.Contains(action)) return r;
        await Task.Delay(800, ct);   // let the page react
        var shot = await DoAsync("screenshot", [], ct);
        return shot.IsError ? r : new ToolResult("OK. 동작 0.8초 뒤 화면:", false, shot.JpegBase64);
    }

    private async Task<ToolResult> DoAsync(string action, JsonObject input, CancellationToken ct)
    {
        var b = Bounds;
        scale = Math.Min(1, 1280.0 / Math.Max(b.Width, b.Height));
        switch (action)
        {
            case "screenshot":
                return Capture(b, (int)Math.Round(b.Width * scale), (int)Math.Round(b.Height * scale));
            case "zoom":
                return Zoom(input);
            case "cursor_position":
                GetCursorPos(out var c);
                return ToolResult.Ok($"[{(int)((c.X - b.X) * scale)}, {(int)((c.Y - b.Y) * scale)}]");
            case "wait":
            {
                // A page usually needs about a second; long waits made simple jobs take 20 s.
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(Num(input["duration"]) ?? 1, 0, 1.5)), ct);
                var after = await DoAsync("screenshot", [], ct);
                return after.IsError ? ToolResult.Ok("OK") : new ToolResult("기다린 뒤 화면:", false, after.JpegBase64);
            }
        }

        var mods = Modifiers(input["text"]?.ToString());
        switch (action)
        {
            case "left_click":
            case "right_click":
            case "double_click":
            case "triple_click":
            {
                var at = Point(input["coordinate"]) ?? Current();
                bool right = action == "right_click";
                int count = action == "double_click" ? 2 : action == "triple_click" ? 3 : 1;
                SetCursorPos(at.X, at.Y);
                await Task.Delay(40, ct);
                Press(mods, true);
                for (int i = 0; i < count; i++)
                {
                    mouse_event(right ? RightDown : LeftDown, 0, 0, 0, UIntPtr.Zero);
                    await Task.Delay(20, ct);
                    mouse_event(right ? RightUp : LeftUp, 0, 0, 0, UIntPtr.Zero);
                    await Task.Delay(40, ct);
                }
                Press(mods, false);
                return ToolResult.Ok("OK");
            }
            case "left_click_drag":
            {
                if (Point(input["start_coordinate"]) is not { } from || Point(input["coordinate"]) is not { } to)
                    return ToolResult.Fail("start_coordinate와 coordinate가 필요해");
                SetCursorPos(from.X, from.Y);
                await Task.Delay(40, ct);
                Press(mods, true);
                mouse_event(LeftDown, 0, 0, 0, UIntPtr.Zero);
                for (int i = 1; i <= 12; i++)
                {
                    SetCursorPos(from.X + (to.X - from.X) * i / 12, from.Y + (to.Y - from.Y) * i / 12);
                    await Task.Delay(20, ct);
                }
                mouse_event(LeftUp, 0, 0, 0, UIntPtr.Zero);
                Press(mods, false);
                return ToolResult.Ok("OK");
            }
            case "mouse_move":
            {
                if (Point(input["coordinate"]) is not { } to) return ToolResult.Fail("coordinate가 필요해");
                SetCursorPos(to.X, to.Y);
                return ToolResult.Ok("OK");
            }
            case "scroll":
            {
                var at = Point(input["coordinate"]) ?? Current();
                SetCursorPos(at.X, at.Y);
                int amount = (int)Math.Clamp(Num(input["scroll_amount"]) ?? 3, 1, 30);
                var dir = input["scroll_direction"]?.ToString() ?? "down";
                Press(mods, true);
                for (int i = 0; i < amount; i++)
                {
                    switch (dir)
                    {
                        case "up": mouse_event(Wheel, 0, 0, 120, UIntPtr.Zero); break;
                        case "left": mouse_event(HWheel, 0, 0, -120, UIntPtr.Zero); break;
                        case "right": mouse_event(HWheel, 0, 0, 120, UIntPtr.Zero); break;
                        default: mouse_event(Wheel, 0, 0, -120, UIntPtr.Zero); break;
                    }
                    await Task.Delay(15, ct);
                }
                Press(mods, false);
                return ToolResult.Ok("OK");
            }
            case "type":
            {
                var text = input["text"]?.ToString() ?? "";
                if (text.Length > 0) await PasteAsync(text, ct);
                return ToolResult.Ok("OK");
            }
            case "key":
            {
                var combo = input["text"]?.ToString() ?? "";
                int times = (int)Math.Clamp(Num(input["repeat"]) ?? 1, 1, 100);
                if (ParseKey(combo) is not { } k) return ToolResult.Fail("모르는 키: " + combo);
                for (int i = 0; i < times; i++)
                {
                    Press(k.Mods, true);
                    Key(k.Vk, true);
                    await Task.Delay(15, ct);
                    Key(k.Vk, false);
                    Press(k.Mods, false);
                    await Task.Delay(30, ct);
                }
                return ToolResult.Ok("OK");
            }
            default:
                return ToolResult.Fail("지원하지 않는 동작: " + action);
        }
    }

    // ---------- screen ----------

    private ToolResult Zoom(JsonObject input)
    {
        if (input["region"] is not JsonArray r || r.Count != 4 || r.Select(Num).ToArray() is not [double x0, double y0, double x1, double y1] || x1 <= x0 || y1 <= y0)
            return ToolResult.Fail("region은 [x0, y0, x1, y1]이어야 해");
        var b = Bounds;
        var rect = new Rectangle(b.X + (int)(x0 / scale), b.Y + (int)(y0 / scale), (int)((x1 - x0) / scale), (int)((y1 - y0) / scale));
        double fit = Math.Min(b.Width * scale / rect.Width, b.Height * scale / rect.Height);
        return Capture(rect, (int)(rect.Width * fit), (int)(rect.Height * fit));
    }

    private static ToolResult Capture(Rectangle area, int width, int height)
    {
        try
        {
            using var full = new Bitmap(area.Width, area.Height);
            using (var g = Graphics.FromImage(full)) g.CopyFromScreen(area.Location, System.Drawing.Point.Empty, area.Size);
            using var small = new Bitmap(Math.Max(1, width), Math.Max(1, height));
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(full, 0, 0, small.Width, small.Height);
            }
            using var ms = new MemoryStream();
            var jpeg = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
            using var ps = new EncoderParameters(1);
            ps.Param[0] = new EncoderParameter(Encoder.Quality, 75L);
            small.Save(ms, jpeg, ps);
            return new ToolResult("", false, Convert.ToBase64String(ms.ToArray()));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or ExternalException or ArgumentException)
        {
            Log.Write("[screen] capture failed: " + e.Message);
            return ToolResult.Fail("화면을 못 찍었어. 화면이 잠겨 있으면 풀어 줘.");
        }
    }

    // ---------- mouse ----------

    private static double? Num(JsonNode? v) =>
        v is JsonValue j && (j.TryGetValue<double>(out var d) || (j.TryGetValue<string>(out var s) && double.TryParse(s, out d))) ? d : null;

    /// <summary>Screenshot pixel [x, y] → screen pixel.</summary>
    private Point? Point(JsonNode? v)
    {
        if (v is not JsonArray a || a.Count != 2 || Num(a[0]) is not { } x || Num(a[1]) is not { } y) return null;
        var b = Bounds;
        return new Point(b.X + (int)Math.Clamp(x / scale, 0, b.Width - 1), b.Y + (int)Math.Clamp(y / scale, 0, b.Height - 1));
    }

    private static Point Current() { GetCursorPos(out var p); return new Point(p.X, p.Y); }

    // ---------- keyboard ----------

    /// <summary>Types by pasting: works for Korean whatever input mode is on. The user's clipboard text is put back.</summary>
    private static async Task PasteAsync(string text, CancellationToken ct)
    {
        string? saved = null;
        await Sta(() => { if (Clipboard.ContainsText()) saved = Clipboard.GetText(); Clipboard.SetText(text); });
        Key(0x11, true); Key(0x56, true); await Task.Delay(15, ct); Key(0x56, false); Key(0x11, false);   // Ctrl+V
        await Task.Delay(400, ct);
        await Sta(() => { if (saved != null) Clipboard.SetText(saved); else Clipboard.Clear(); });
    }

    /// <summary>The clipboard only works on an STA thread.</summary>
    private static Task Sta(Action a)
    {
        var done = new TaskCompletionSource();
        var t = new Thread(() =>
        {
            try { a(); done.SetResult(); }
            catch (Exception e) { Log.Write("[screen] clipboard: " + e.Message); done.SetResult(); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }

    private static readonly HashSet<byte> ExtendedKeys = [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B];

    private static void Key(byte vk, bool down) =>
        keybd_event(vk, 0, (down ? 0 : KeyUp) | (ExtendedKeys.Contains(vk) ? Extended : 0), UIntPtr.Zero);

    private static void Press(List<byte> mods, bool down)
    {
        if (down) foreach (var m in mods) Key(m, true);
        else for (int i = mods.Count - 1; i >= 0; i--) Key(mods[i], false);
    }

    private static List<byte> Modifiers(string? text)
    {
        var list = new List<byte>();
        foreach (var part in (text ?? "").ToLowerInvariant().Split('+', StringSplitOptions.TrimEntries))
        {
            byte? m = part switch
            {
                "shift" => 0x10,
                "ctrl" or "control" => 0x11,
                "alt" or "option" => 0x12,
                "super" or "win" or "windows" or "meta" or "cmd" or "command" => 0x5B,
                _ => null,
            };
            if (m is { } v && !list.Contains(v)) list.Add(v);
        }
        return list;
    }

    /// <summary>"ctrl+shift+t" → key + modifiers. Names follow xdotool (Return, Tab, Page_Down...).</summary>
    private static (byte Vk, List<byte> Mods)? ParseKey(string combo)
    {
        var parts = combo.Split('+', StringSplitOptions.TrimEntries);
        var last = parts[^1];
        if (last.Length == 0) return null;
        var mods = Modifiers(string.Join("+", parts[..^1]));
        if (Keys_.TryGetValue(last.ToLowerInvariant(), out var vk))
        {
            if (last.Length == 1 && char.IsUpper(last[0]) && !mods.Contains(0x10)) mods.Add(0x10);
            return (vk, mods);
        }
        // A lone modifier ("super" opens the Start menu).
        var alone = Modifiers(last);
        return alone.Count == 1 ? (alone[0], mods) : null;
    }

    private static readonly Dictionary<string, byte> Keys_ = Build();

    private static Dictionary<string, byte> Build()
    {
        var m = new Dictionary<string, byte>
        {
            ["return"] = 0x0D, ["enter"] = 0x0D, ["kp_enter"] = 0x0D, ["tab"] = 0x09, ["space"] = 0x20, [" "] = 0x20,
            ["escape"] = 0x1B, ["esc"] = 0x1B, ["backspace"] = 0x08, ["delete"] = 0x2E, ["insert"] = 0x2D,
            ["home"] = 0x24, ["end"] = 0x23, ["page_up"] = 0x21, ["pageup"] = 0x21, ["prior"] = 0x21,
            ["page_down"] = 0x22, ["pagedown"] = 0x22, ["next"] = 0x22,
            ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
            ["minus"] = 0xBD, ["-"] = 0xBD, ["equal"] = 0xBB, ["="] = 0xBB, ["comma"] = 0xBC, [","] = 0xBC,
            ["period"] = 0xBE, ["."] = 0xBE, ["slash"] = 0xBF, ["/"] = 0xBF, ["semicolon"] = 0xBA, [";"] = 0xBA,
            ["apostrophe"] = 0xDE, ["'"] = 0xDE, ["grave"] = 0xC0, ["`"] = 0xC0, ["backslash"] = 0xDC, ["\\"] = 0xDC,
            ["bracketleft"] = 0xDB, ["["] = 0xDB, ["bracketright"] = 0xDD, ["]"] = 0xDD,
            ["xf86audioplay"] = 0xB3, ["xf86audiopause"] = 0xB3, ["xf86audionext"] = 0xB0, ["xf86audioprev"] = 0xB1,
            ["xf86audiomute"] = 0xAD, ["xf86audiolowervolume"] = 0xAE, ["xf86audioraisevolume"] = 0xAF,
        };
        for (int i = 1; i <= 12; i++) m["f" + i] = (byte)(0x6F + i);
        for (char c = 'a'; c <= 'z'; c++) m[c.ToString()] = (byte)char.ToUpperInvariant(c);
        for (char c = '0'; c <= '9'; c++) m[c.ToString()] = (byte)c;
        return m;
    }
}
