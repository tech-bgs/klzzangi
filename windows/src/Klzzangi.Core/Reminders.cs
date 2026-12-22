using System.Globalization;
using System.Text.Json;

namespace Klzzangi.Core;

/// <summary>
/// Spoken reminders: once, daily, or a habit every N minutes. Kept in the settings store so they survive a restart.
/// Port of Reminders.swift. Something outside calls Due() about every 15 seconds and speaks what comes back.
/// </summary>
public sealed class Reminders(IStore store, Func<DateTime>? clock = null)
{
    public enum Kind { Once, Daily, Every }

    public sealed class Item
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public Kind Kind { get; set; }
        public string Text { get; set; } = "";
        public DateTime Next { get; set; }
        public int Hour { get; set; }
        public int Minute { get; set; }
        public int EveryMinutes { get; set; }
        public string? Habit { get; set; }
        /// <summary>Days (yyyyMMdd) → how many times the habit was done.</summary>
        public Dictionary<string, int> Done { get; set; } = [];
    }

    private readonly Func<DateTime> now = clock ?? (() => DateTime.Now);
    private const string Key = "reminders";
    /// <summary>The habit announced last, so "마셨어" knows which one.</summary>
    public string? LastHabit { get; private set; }

    public List<Item> All
    {
        get
        {
            try { return JsonSerializer.Deserialize<List<Item>>(store.Get(Key) ?? "[]") ?? []; }
            catch (JsonException) { return []; }
        }
    }

    private void Save(List<Item> items) => store.Set(Key, JsonSerializer.Serialize(items));

    public Item AddOnce(string text, DateTime at) => Add(new Item { Kind = Kind.Once, Text = text, Next = at });

    /// <summary>"3시에" → today 3:00 if still ahead, else tomorrow. daily repeats every day.</summary>
    public Item AddAt(string text, int hour, int minute, bool daily)
    {
        var t = now().Date.AddHours(hour).AddMinutes(minute);
        if (t <= now()) t = t.AddDays(1);
        return Add(new Item { Kind = daily ? Kind.Daily : Kind.Once, Text = text, Next = t, Hour = hour, Minute = minute });
    }

    /// <summary>Making the same habit again only changes its interval.</summary>
    public Item AddHabit(string name, string text, int everyMinutes)
    {
        var items = All;
        var old = items.FirstOrDefault(i => i.Kind == Kind.Every && i.Habit == name);
        if (old != null)
        {
            old.EveryMinutes = everyMinutes;
            old.Text = text;
            old.Next = now().AddMinutes(everyMinutes);
            Save(items);
            return old;
        }
        return Add(new Item { Kind = Kind.Every, Text = text, Habit = name, EveryMinutes = everyMinutes, Next = now().AddMinutes(everyMinutes) });
    }

    private Item Add(Item item)
    {
        var items = All;
        items.Add(item);
        Save(items);
        return item;
    }

    public bool Remove(string id)
    {
        var items = All;
        int n = items.RemoveAll(i => i.Id == id);
        Save(items);
        return n > 0;
    }

    /// <summary>Records one "done" for the named habit (or the one announced last). Returns its name.</summary>
    public string? LogDone(string? habit)
    {
        var items = All;
        var name = string.IsNullOrWhiteSpace(habit) ? LastHabit : habit.Trim();
        var item = items.FirstOrDefault(i => i.Kind == Kind.Every && i.Habit == name)
                   ?? items.FirstOrDefault(i => i.Kind == Kind.Every && name != null && i.Habit != null && (i.Habit.Contains(name) || name.Contains(i.Habit)));
        if (item == null) return null;
        var day = now().ToString("yyyyMMdd");
        item.Done[day] = item.Done.GetValueOrDefault(day) + 1;
        Save(items);
        return item.Habit;
    }

    /// <summary>What to say now. Once-items are removed; the others move to their next time.</summary>
    public List<string> Due()
    {
        var items = All;
        var said = new List<string>();
        var t = now();
        bool changed = false;
        foreach (var i in items.ToList())
        {
            if (i.Next > t) continue;
            changed = true;
            // A reminder missed by more than an hour (PC was off) is skipped, not shouted late.
            bool stale = t - i.Next > TimeSpan.FromHours(1);
            if (!stale) said.Add(i.Text);
            switch (i.Kind)
            {
                case Kind.Once: items.Remove(i); break;
                case Kind.Daily:
                    while (i.Next <= t) i.Next = i.Next.AddDays(1);
                    break;
                case Kind.Every:
                    while (i.Next <= t) i.Next = i.Next.AddMinutes(i.EveryMinutes);
                    if (!stale) LastHabit = i.Habit;
                    break;
            }
        }
        if (changed) Save(items);
        return said;
    }

    public static string Describe(Item i)
    {
        var ko = CultureInfo.GetCultureInfo("ko-KR");
        return i.Kind switch
        {
            Kind.Once => $"{i.Next.ToString("M월 d일 tt h시 m분", ko)}에 한 번: {i.Text}",
            Kind.Daily => $"매일 {i.Hour}시 {i.Minute}분: {i.Text}",
            _ => $"{(i.EveryMinutes % 60 == 0 ? $"{i.EveryMinutes / 60}시간" : $"{i.EveryMinutes}분")}마다 ({i.Habit ?? "습관"}), 다음 {i.Next.ToString("tt h시 m분", ko)}: {i.Text}",
        };
    }

    /// <summary>For the 습관 page: each habit with how many times it was done today and in the last 7 days.</summary>
    public List<(string Name, int Today, int Week)> Stats()
    {
        var t = now().Date;
        var days = Enumerable.Range(0, 7).Select(d => t.AddDays(-d).ToString("yyyyMMdd")).ToList();
        return All.Where(i => i.Kind == Kind.Every && i.Habit != null)
            .Select(i => (i.Habit!, i.Done.GetValueOrDefault(days[0]), days.Sum(d => i.Done.GetValueOrDefault(d))))
            .ToList();
    }

    /// <summary>For list_reminders: every item with its id and today's habit count.</summary>
    public string ListText()
    {
        var items = All;
        if (items.Count == 0) return "예약된 알림이 없어";
        var day = now().ToString("yyyyMMdd");
        return string.Join("\n", items.Select(i =>
            $"[{i.Id}] {Describe(i)}" + (i.Kind == Kind.Every ? $" (오늘 {i.Done.GetValueOrDefault(day)}번 함)" : "")));
    }
}

/// <summary>Focus timer: start, pause, resume, stop; Tick() once a second reports what to show.</summary>
public sealed class FocusTimer(Func<DateTime>? clock = null)
{
    public enum State { Idle, Running, Paused }
    private readonly Func<DateTime> now = clock ?? (() => DateTime.Now);
    private DateTime end;
    private int leftWhenPaused;
    public State Now { get; private set; } = State.Idle;
    public int Total { get; private set; }
    public int Left => Now switch
    {
        State.Running => Math.Max(0, (int)Math.Ceiling((end - now()).TotalSeconds)),
        State.Paused => leftWhenPaused,
        _ => 0,
    };

    public void Start(int minutes)
    {
        Total = minutes * 60;
        end = now().AddSeconds(Total);
        Now = State.Running;
    }

    public void Pause()
    {
        if (Now != State.Running) return;
        leftWhenPaused = Left;
        Now = State.Paused;
    }

    public void Resume()
    {
        if (Now != State.Paused) return;
        end = now().AddSeconds(leftWhenPaused);
        Now = State.Running;
    }

    public void Stop() => Now = State.Idle;

    /// <summary>true once, when the time runs out.</summary>
    public bool Tick()
    {
        if (Now != State.Running || Left > 0) return false;
        Now = State.Idle;
        return true;
    }

    public static string Format(int seconds) => $"{seconds / 60}:{seconds % 60:00}";
}
