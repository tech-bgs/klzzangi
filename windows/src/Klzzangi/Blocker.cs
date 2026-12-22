using System.Diagnostics;
using System.Windows.Automation;
using Klzzangi.Core;

namespace Klzzangi;

/// <summary>
/// While focusing, closes browser tabs on distracting sites. Port of DistractionBlocker.swift.
/// Windows has no AppleScript, so it reads each browser window's address bar through UI Automation
/// (the same thing screen readers use) and presses the close button of the tab that is showing.
/// A blocked tab in the background is closed as soon as it is brought to the front.
/// Only looks at browsers that are already running, so it never starts one.
/// </summary>
public sealed class Blocker(IStore store)
{
    /// <summary>Sites closed during focus. Subdomains count too (m.youtube.com, www.instagram.com...).</summary>
    public static readonly string[] BlockedSites = ["youtube.com", "netflix.com", "instagram.com", "x.com", "twitter.com",
        "tiktok.com", "twitch.tv", "facebook.com", "reddit.com"];
    /// <summary>Work pages that stay open even though their site is blocked.</summary>
    public static readonly string[] AllowedSites = ["studio.youtube.com"];
    private static readonly string[] Browsers = ["chrome", "msedge", "whale", "brave", "firefox", "opera"];

    public bool Enabled
    {
        get => store.Get("blockDuringFocus") != "0";
        set { store.Set("blockDuringFocus", value ? null : "0"); if (!value) Stop(); }
    }
    public int ClosedCount { get; private set; }
    public string LastProblem { get; private set; } = "";
    /// <summary>After a tab was closed (on the UI thread), to show something on the board.</summary>
    public event Action? Closed;

    private System.Windows.Forms.Timer? timer;
    private int checking;

    public void Start(bool keepCount = false)
    {
        if (!keepCount) ClosedCount = 0;
        if (!Enabled) return;
        timer ??= new System.Windows.Forms.Timer { Interval = 2000 };
        timer.Tick -= OnTick;
        timer.Tick += OnTick;
        timer.Start();
        OnTick(null, EventArgs.Empty);
    }

    public void Stop() => timer?.Stop();

    public static bool IsBlocked(string address)
    {
        var a = address.Trim();
        if (a.Length == 0 || a.Contains(' ')) return false;
        if (!a.Contains("://")) a = "https://" + a;   // Chrome and Edge hide the https:// part
        if (!Uri.TryCreate(a, UriKind.Absolute, out var uri)) return false;
        var host = uri.Host.ToLowerInvariant();
        bool Matches(string site) => host == site || host.EndsWith("." + site);
        if (AllowedSites.Any(Matches)) return false;
        return BlockedSites.Any(Matches);
    }

    private void OnTick(object? s, EventArgs e)
    {
        if (!Enabled) { Stop(); return; }
        if (!Browsers.Any(b => Process.GetProcessesByName(b).Length > 0)) return;
        if (Interlocked.Exchange(ref checking, 1) == 1) return;
        var ui = SynchronizationContext.Current;
        // UI Automation can be slow on a big page: never on the UI thread.
        Task.Run(() =>
        {
            var (closed, problem) = CheckOnce();
            ui?.Post(_ =>
            {
                Interlocked.Exchange(ref checking, 0);
                LastProblem = problem;
                if (closed > 0)
                {
                    ClosedCount += closed;
                    Log.Write($"[blocker] closed {closed} tab(s)");
                    Closed?.Invoke();
                }
            }, null);
        });
    }

    private static (int Closed, string Problem) CheckOnce()
    {
        int closed = 0;
        string problem = "";
        try
        {
            var pids = Browsers.SelectMany(Process.GetProcessesByName).Select(p => p.Id).ToHashSet();
            var windows = AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition);
            foreach (AutomationElement w in windows)
            {
                try
                {
                    if (!pids.Contains(w.Current.ProcessId)) continue;
                    if (w.Current.IsOffscreen && w.Current.BoundingRectangle.Width <= 0) continue;
                    var address = AddressOf(w);
                    if (address == null || !IsBlocked(address)) continue;
                    var host = Uri.TryCreate(address.Contains("://") ? address : "https://" + address, UriKind.Absolute, out var u) ? u.Host : address;
                    string browser;
                    try { browser = Process.GetProcessById(w.Current.ProcessId).ProcessName; } catch (ArgumentException) { browser = "?"; }
                    Log.Write($"[blocker] {browser} is showing {host}, closing that tab");
                    if (CloseShowingTab(w)) closed++;
                    else problem = "딴짓 사이트를 찾았는데 탭을 닫지 못했어요.";
                }
                catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException)
                {
                    // the window closed while looking at it
                }
            }
        }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Write("[blocker] " + e.Message);
        }
        return (closed, problem);
    }

    /// <summary>
    /// Walks the browser's own controls (tab strip, toolbar), never into the web page itself,
    /// so it stays quick on a big page.
    /// </summary>
    private static IEnumerable<AutomationElement> Controls(AutomationElement window)
    {
        var walker = TreeWalker.ControlViewWalker;
        var stack = new Stack<(AutomationElement El, int Depth)>();
        stack.Push((window, 0));
        int seen = 0;
        while (stack.Count > 0 && seen < 3000)
        {
            var (el, depth) = stack.Pop();
            var kids = new List<AutomationElement>();
            for (var c = walker.GetFirstChild(el); c != null; c = walker.GetNextSibling(c)) kids.Add(c);
            for (int i = kids.Count - 1; i >= 0; i--)
            {
                seen++;
                if (kids[i].Current.ControlType == ControlType.Document) continue;   // the web page
                if (depth < 25) stack.Push((kids[i], depth + 1));
            }
            if (el != window) yield return el;
        }
    }

    /// <summary>The address in the window's address bar: the first text box whose text looks like a web address.</summary>
    private static string? AddressOf(AutomationElement window)
    {
        foreach (var el in Controls(window))
        {
            if (el.Current.ControlType != ControlType.Edit) continue;
            if (!el.TryGetCurrentPattern(ValuePattern.Pattern, out var p)) continue;
            var v = ((ValuePattern)p).Current.Value ?? "";
            if (v.Length > 3 && !v.Contains(' ') && v.Contains('.')) return v;
        }
        return null;
    }

    /// <summary>A page that plays music or video: YouTube Music, a YouTube video, a short.</summary>
    public static bool IsPlayer(string address)
    {
        var a = address.Trim();
        if (a.Length == 0 || a.Contains(' ')) return false;
        if (!a.Contains("://")) a = "https://" + a;
        if (!Uri.TryCreate(a, UriKind.Absolute, out var uri)) return false;
        var host = uri.Host.ToLowerInvariant();
        if (host == "music.youtube.com" || host == "youtu.be") return true;
        if (host != "youtube.com" && !host.EndsWith(".youtube.com") || host == "studio.youtube.com") return false;
        var path = uri.AbsolutePath.ToLowerInvariant();
        return path.StartsWith("/watch") || path.StartsWith("/shorts") || path.StartsWith("/live");
    }

    /// <summary>
    /// Before a new song opens: closes Chrome tabs that are playing sound, so two songs never play at once.
    /// Chrome adds "- 오디오 재생" ("- Audio playing") to the name of such a tab, so no tab has to be shown.
    /// </summary>
    public static int ClosePlayerTabs()
    {
        int closed = 0;
        try
        {
            var pids = Process.GetProcessesByName("chrome").Select(p => p.Id).ToHashSet();
            if (pids.Count == 0) return 0;
            foreach (AutomationElement w in AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition))
            {
                try
                {
                    if (!pids.Contains(w.Current.ProcessId)) continue;
                    ConfirmLeave(w);   // one left over from before
                    var tabs = w.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
                    var playing = tabs.Cast<AutomationElement>().Where(t => IsPlaying(t.Current.Name)).ToList();
                    Log.Write($"[web] chrome window: {tabs.Count} tab items, {playing.Count} playing sound");
                    foreach (var tab in playing)
                    {
                        // Narrow tabs show their close button only while they are the tab in front.
                        if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sp) && !((SelectionItemPattern)sp).Current.IsSelected)
                        {
                            ((SelectionItemPattern)sp).Select();
                            Thread.Sleep(250);
                        }
                        var button = CloseButton(tab);
                        if (button != null && button.TryGetCurrentPattern(InvokePattern.Pattern, out var ip))
                        {
                            ((InvokePattern)ip).Invoke();
                            closed++;
                            // YouTube Music asks "사이트에서 나가시겠습니까?" while it plays: answer 나가기.
                            Thread.Sleep(400);
                            ConfirmLeave(w);
                        }
                    }
                }
                catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException)
                {
                    // the window or tab went away while looking at it
                }
            }
        }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Write("[web] " + e.Message);
        }
        if (closed > 0) Log.Write($"[web] closed {closed} tab(s) that were playing sound");
        return closed;
    }

    /// <summary>Presses 나가기 (Leave) on a "leave this site?" box, if one is showing.</summary>
    private static void ConfirmLeave(AutomationElement window)
    {
        for (int i = 0; i < 3; i++)
        {
            var leave = window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
                .Cast<AutomationElement>()
                .FirstOrDefault(b => b.Current.Name is "나가기" or "Leave");
            if (leave == null || !leave.TryGetCurrentPattern(InvokePattern.Pattern, out var ip)) return;
            ((InvokePattern)ip).Invoke();
            Log.Write("[web] answered leave-site box");
            Thread.Sleep(300);
        }
    }

    private static bool IsPlaying(string? tabName) =>
        tabName != null && (tabName.Contains("오디오 재생") || tabName.Contains("Audio playing", StringComparison.OrdinalIgnoreCase));

    /// <summary>The tab's close button. A tab playing sound also has a mute button, which comes first.</summary>
    private static AutomationElement? CloseButton(AutomationElement tab)
    {
        var buttons = tab.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))
            .Cast<AutomationElement>().ToList();
        return buttons.FirstOrDefault(b => b.Current.Name is { } n && (n.Contains("닫기") || n.Contains("Close", StringComparison.OrdinalIgnoreCase)))
            ?? (buttons.Count == 1 && !buttons[0].Current.Name.Contains("음소거") && !buttons[0].Current.Name.Contains("ute") ? buttons[0] : null);
    }

    /// <summary>Presses the close button of the selected tab.</summary>
    private static bool CloseShowingTab(AutomationElement window)
    {
        foreach (var tab in Controls(window))
        {
            if (tab.Current.ControlType != ControlType.TabItem) continue;
            if (!tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sp) || !((SelectionItemPattern)sp).Current.IsSelected) continue;
            var button = CloseButton(tab);
            if (button != null && button.TryGetCurrentPattern(InvokePattern.Pattern, out var ip))
            {
                ((InvokePattern)ip).Invoke();
                return true;
            }
        }
        return false;
    }
}
