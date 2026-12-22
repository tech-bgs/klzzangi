using System.Text.Json;

namespace Klzzangi.Core;

/// <summary>
/// Lines the desk board (Taby-compatible firmware, 115200 baud, newline commands) sends back.
/// Port of BoardLink.swift: the board only answers when asked (GESTURE_SIGNAL, CHOICE_SIGNAL, INFO, PING).
/// </summary>
public static class BoardProtocol
{
    public const string Pong = "TABY:PONG";

    public sealed record Signal(int Number, string What);
    public sealed record Info(string Firmware, string Assets);

    /// <summary>"TABY:GESTURE_SIGNAL {"signal":3,"gesture":"tap"}" → (3, tap).</summary>
    public static Signal? Gesture(string line) => Parse(line, "TABY:GESTURE_SIGNAL ", "gesture");

    /// <summary>"TABY:CHOICE_SIGNAL {"signal":2,"selection":"choice_1"}" → (2, choice_1).</summary>
    public static Signal? Choice(string line) => Parse(line, "TABY:CHOICE_SIGNAL ", "selection");

    public static Info? InfoLine(string line)
    {
        const string prefix = "TABY:INFO ";
        if (!line.StartsWith(prefix)) return null;
        try
        {
            using var doc = JsonDocument.Parse(line[prefix.Length..]);
            string Get(string k) => doc.RootElement.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            return new Info(Get("firmware_version"), Get("assets_version"));
        }
        catch (JsonException) { return null; }
    }

    private static Signal? Parse(string line, string prefix, string field)
    {
        if (!line.StartsWith(prefix)) return null;
        try
        {
            using var doc = JsonDocument.Parse(line[prefix.Length..]);
            var r = doc.RootElement;
            return new Signal(r.GetProperty("signal").GetInt32(), r.TryGetProperty(field, out var w) ? w.GetString() ?? "" : "");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    /// <summary>The board's font has no Korean: English capitals only, no "|", at most 40 letters.</summary>
    public static string Clean(string s) =>
        new string(s.ToUpperInvariant().Where(c => c < 128 && c != '|').Take(40).ToArray());

    /// <summary>A two-button question on the board. YES is the left button.</summary>
    public static string YesNo(string title, string subtitle) => $"UI/choice_2?confirm:{Clean(title)}|YES|NO|{Clean(subtitle)}";

    /// <summary>Focus timer on the board: seconds left, total, label, run|pause.</summary>
    public static string Timer(int left, int total, string label, bool running) =>
        $"UI/timer?focus:FOCUS|{left}|{total}|{Clean(label)}|{(running ? "run" : "pause")}|0";

    // Faces (names from the face pack on the board).
    public const string Idle = "idle_01_loop";
    public const string Listening = "listening_in>listening_loop";
    public const string Working = "working_in>working_loop";
    public const string Talking = "talking_default_loop";
    public const string Sleeping = "sleeping_loop";
    public const string Clear = "CLEAR";
}
