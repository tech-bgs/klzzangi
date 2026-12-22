using System.IO.Ports;
using System.Management;
using System.Text.RegularExpressions;
using Klzzangi.Core;

namespace Klzzangi;

/// <summary>
/// The desk board over USB serial (115200 baud, one command per line). Port of BoardLink.swift:
/// find it by sending PING until "TABY:PONG" comes back, then ask for touches every 0.15 s.
/// DTR/RTS stay low so opening the port does not reset the board.
/// </summary>
public sealed class BoardLink : IDisposable
{
    public event Action<string>? Gesture;          // tap, hold_start, hold_end (on a worker thread)
    public event Action<bool>? ConnectedChanged;
    public bool Connected { get; private set; }
    public string PortName { get; private set; } = "";
    public string Firmware { get; private set; } = "";
    public string Faces { get; private set; } = "";
    private volatile bool retryNow;

    /// <summary>설정 → 보드 다시 찾기: look right now instead of waiting for the next try.</summary>
    public void Retry() => retryNow = true;

    private void Wait3s()
    {
        for (int i = 0; i < 30 && !retryNow && !stop; i++) Thread.Sleep(100);
        retryNow = false;
    }

    private SerialPort? port;
    private readonly object writeGate = new();
    private Thread? worker;
    private volatile bool stop;
    private int? lastGesture, lastChoice;
    private TaskCompletionSource<string?>? choice;
    private DateTime lastReply = DateTime.MinValue;

    public void Start()
    {
        worker = new Thread(Run) { IsBackground = true, Name = "board" };
        worker.Start();
    }

    /// <summary>Sends one command line (a face name, CLEAR, UI/...). Ignored while not connected.</summary>
    public void Send(string line)
    {
        lock (writeGate)
        {
            try { if (port?.IsOpen == true) port.Write(line + "\n"); }
            catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException or UnauthorizedAccessException) { Log.Write("[board] write failed: " + e.Message); }
        }
    }

    /// <summary>A YES/NO question on the board. true = YES, false = NO or no answer in 20 s, null = no board.</summary>
    public async Task<bool?> AskAsync(string title, string subtitle)
    {
        if (!Connected) return null;
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        choice = tcs;
        lastChoice = null;
        Send(BoardProtocol.YesNo(title, subtitle));
        var done = await Task.WhenAny(tcs.Task, Task.Delay(20_000));
        choice = null;
        Send(BoardProtocol.Clear);
        Send(BoardProtocol.Idle);
        return done == tcs.Task && tcs.Task.Result == "choice_1";
    }

    private void Run()
    {
        while (!stop)
        {
            // Nothing may escape this thread: an error here would close the whole app.
            try
            {
                if (!Connected)
                {
                    if (!TryConnect()) { Wait3s(); continue; }
                }
                Send(choice != null ? "CHOICE_SIGNAL" : "GESTURE_SIGNAL");
                Thread.Sleep(150);
                ReadLines();
                if (DateTime.Now - lastReply > TimeSpan.FromSeconds(3)) Drop("no reply for 3 s");
            }
            catch (Exception e)
            {
                if (stop) return;
                Log.Write("[board] " + e.GetType().Name + ": " + e.Message);
                if (Connected) Drop(e.Message); else Wait3s();
            }
        }
    }

    private string buffer = "";

    private void ReadLines()
    {
        if (port == null) return;
        buffer += port.ReadExisting();
        int nl;
        while ((nl = buffer.IndexOf('\n')) >= 0)
        {
            var line = buffer[..nl].Trim();
            buffer = buffer[(nl + 1)..];
            if (line.StartsWith("TABY:")) lastReply = DateTime.Now;
            Handle(line);
        }
        if (buffer.Length > 8000) buffer = "";
    }

    private void Handle(string line)
    {
        if (BoardProtocol.Gesture(line) is { } g)
        {
            // The first answer is only the starting point; a changed number means a new touch.
            if (lastGesture != null && g.Number != lastGesture && !stop) Gesture?.Invoke(g.What);
            lastGesture = g.Number;
        }
        else if (BoardProtocol.Choice(line) is { } c)
        {
            if (lastChoice != null && c.Number != lastChoice) choice?.TrySetResult(c.What);
            lastChoice = c.Number;
        }
        else if (BoardProtocol.InfoLine(line) is { } info)
        {
            Firmware = info.Firmware;
            Faces = info.Assets;
            Log.Write($"[board] firmware {info.Firmware}, faces {info.Assets}");
        }
        else if (line.StartsWith("TABY:OK STATE")) Log.Write("[board] " + line);
    }

    private bool TryConnect()
    {
        foreach (var name in CandidatePorts())
        {
            SerialPort? p = null;
            try
            {
                p = new SerialPort(name, 115200) { DtrEnable = false, RtsEnable = false, ReadTimeout = 200, WriteTimeout = 500, NewLine = "\n" };
                p.Open();
                var heard = "";
                var until = DateTime.Now.AddSeconds(6);
                while (DateTime.Now < until)
                {
                    p.Write("PING\n");
                    Thread.Sleep(500);
                    heard += p.ReadExisting();
                    if (heard.Contains(BoardProtocol.Pong)) break;
                    if (heard.Length > 4000) heard = heard[^2000..];
                }
                if (!heard.Contains(BoardProtocol.Pong)) { p.Dispose(); continue; }
                port = p;
                PortName = name;
                Connected = true;
                lastGesture = null;
                lastReply = DateTime.Now;
                buffer = "";
                Log.Write($"[board] connected on {name}");
                Send(BoardProtocol.Clear);
                Send(BoardProtocol.Idle);
                Send("INFO");
                ConnectedChanged?.Invoke(true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or TimeoutException)
            {
                Log.Write($"[board] {name}: {e.Message}");
                p?.Dispose();
            }
        }
        return false;
    }

    private void Drop(string why)
    {
        Log.Write("[board] disconnected: " + why);
        Connected = false;
        lock (writeGate) { try { port?.Dispose(); } catch (IOException) { } port = null; }
        choice?.TrySetResult(null);
        if (!stop) ConnectedChanged?.Invoke(false);
    }

    /// <summary>Espressif boards (USB vendor 303A) first, then every other COM port.</summary>
    private static List<string> CandidatePorts()
    {
        var all = SerialPort.GetPortNames().Distinct().ToList();
        var esp = new List<string>();
        try
        {
            using var q = new ManagementObjectSearcher("SELECT Name, DeviceID FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'");
            foreach (var o in q.Get())
            {
                var id = o["DeviceID"]?.ToString() ?? "";
                var m = Regex.Match(o["Name"]?.ToString() ?? "", @"\((COM\d+)\)");
                if (m.Success && id.Contains("VID_303A", StringComparison.OrdinalIgnoreCase)) esp.Add(m.Groups[1].Value);
            }
        }
        catch (Exception e) { Log.Write("[board] port list: " + e.Message); }
        return esp.Concat(all.Except(esp)).ToList();
    }

    public void Dispose()
    {
        stop = true;
        lock (writeGate) port?.Dispose();
    }
}
