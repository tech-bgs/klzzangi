using System.Text.RegularExpressions;

namespace Klzzangi.Core;

/// <summary>
/// The name that wakes it. Port of WakeName / WakeMatch in the Mac app's WakeListener.swift.
/// An empty box means 클짱이; "클로드" / "헤이 클로드" means the old built-in "헤이 클로드".
/// </summary>
public static class WakeName
{
    public const string Key = "wakeName";
    public const string DefaultName = "클짱이";

    /// <summary>The picked name, or null for the built-in "헤이 클로드".</summary>
    public static string? Custom(IStore s)
    {
        var raw = (s.Get(Key) ?? "").Trim();
        return raw.Length == 0 ? DefaultName : Normalize(raw);
    }

    /// <summary>"헤이 클짱이" → "클짱이"; "", "클로드", "헤이 클로드", "Hey Claude" → null.</summary>
    public static string? Normalize(string raw)
    {
        var name = new string(raw.Where(c => !char.IsWhiteSpace(c) && !",.!?~".Contains(c)).ToArray());
        name = Regex.Replace(name, "^(헤이|해이|hey)", "", RegexOptions.IgnoreCase);
        return name.Length == 0 || name.Equals("클로드") || name.Equals("claude", StringComparison.OrdinalIgnoreCase) ? null : name;
    }

    /// <summary>The name used in talk ("클짱이"), "클로드" for the built-in one.</summary>
    public static string CallName(IStore s) => Custom(s) ?? "클로드";

    /// <summary>What to say to wake it, for the settings screen.</summary>
    public static string Spoken(IStore s) => Custom(s) ?? "헤이 클로드";

    /// <summary>
    /// Example sentences that use the name, given to whisper as a hint so it spells the name right
    /// (with no hint whisper hears "클짱아" as "글자가"; tested 2026-12-21).
    /// </summary>
    public static string Hint(IStore s)
    {
        var name = Custom(s);
        if (name == null) return "헤이 클로드, 오늘 날씨 어때? 헤이 클로드, 음악 틀어 줘.";
        var forms = Forms(name);
        var call = forms.FirstOrDefault(f => f.EndsWith('아') || f.EndsWith('야')) ?? name;
        var friendly = forms.FirstOrDefault(f => f.EndsWith("이야")) ?? call;
        return $"{call}, 오늘 날씨 어때? {friendly}, 음악 틀어 줘. 헤이 {name}, 몇 시야?";
    }

    /// <summary>Last syllable has a final consonant (받침): 짱 yes, 이 no.</summary>
    public static bool HasFinal(char c) => c is >= '\uAC00' and <= '\uD7A3' && (c - 0xAC00) % 28 != 0;

    /// <summary>"클짱이" → 클짱이, 클짱이야, 클짱아 / "모모" → 모모, 모모야.</summary>
    public static List<string> Forms(string? name)
    {
        if (string.IsNullOrEmpty(name)) return [];
        var last = name[^1];
        var output = new List<string> { name };
        if (HasFinal(last)) output.AddRange([name + "아", name + "이야", name + "이"]);
        else output.Add(name + "야");
        if (last == '이' && name.Length >= 2 && HasFinal(name[^2])) output.Add(name[..^1] + "아");
        return output.Distinct().OrderByDescending(f => f.Length).ToList();
    }

    private const string WakePattern =
        "(?<![가-힣])(헤이|해이|hey)\\s*,?\\s*(클|크|끌|글)\\s*(로|러|라)\\s*(드|두|더|뜨)(?![가-힣-[아야이가]])|(헤이|해이|hey)\\s*,?\\s*claude";

    /// <summary>Lines speech-to-text invents from silence, beeps or noise (TV-caption style).</summary>
    public const string NoisePattern =
        "^\\W*(MBC|KBS|SBS|YTN|JTBC)|뉴스\\s*\\S*입니다|시청\\s*해\\s*주셔서|구독\\s*(과|와)?\\s*좋아요|다음\\s*영상에서|^\\W*(감사합니다|고맙습니다)\\W*$";

    public static bool IsNoise(string heard) => heard.Length == 0 || heard.StartsWith('[') || Regex.IsMatch(heard, NoisePattern);

    /// <summary>Where the wake name ends in what was heard, or -1. What follows is the command.</summary>
    public static int End(string text, IStore s)
    {
        var name = Custom(s);
        if (name != null) return EndOfName(text, name);
        var m = Regex.Match(text, WakePattern, RegexOptions.IgnoreCase);
        return m.Success ? m.Index + m.Length : WakeMatch.Find(text);
    }

    /// <summary>Spaces between syllables are allowed ("클 짱아"); it must not be glued to other words.</summary>
    public static int EndOfName(string text, string name)
    {
        var alts = Forms(name).Select(f => string.Join("\\s*", f.Select(c => Regex.Escape(c.ToString()))));
        var pattern = "(?<![가-힣])((헤이|해이|hey)\\s*,?\\s*)?(" + string.Join("|", alts) + ")(?![가-힣])";
        var m = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
        return m.Success ? m.Index + m.Length : FuzzyEnd(text, name);
    }

    /// <summary>
    /// Small mishearings still count: "클장아", "끌짱아" for 클짱아. Compared by consonants and vowels;
    /// one part may differ (two for long names). Short names (under 7 parts, "모모") must match exactly.
    /// </summary>
    public static int FuzzyEnd(string text, string name)
    {
        var letters = Enumerable.Range(0, text.Length).Where(i => WakeMatch.IsHangul(text[i])).ToList();
        if (letters.Count == 0) return -1;
        (int d, int end)? best = null;
        foreach (var form in Forms(name))
        {
            var want = form.SelectMany(WakeMatch.Jamo).ToList();
            if (want.Count < 7) continue;
            int allowed = want.Count >= 12 ? 2 : 1, n = form.Length;
            for (int start = 0; start < letters.Count; start++)
            {
                int first = letters[start];
                if (first > 0 && WakeMatch.IsHangul(text[first - 1])) continue;
                for (int len = Math.Max(1, n - 1); len <= n + 1 && start + len <= letters.Count; len++)
                {
                    var span = letters.GetRange(start, len);
                    int after = span[^1] + 1;
                    if (after < text.Length && WakeMatch.IsHangul(text[after])) continue;
                    if (span[^1] - span[0] > 2 * (len - 1)) continue;
                    int d = WakeMatch.Distance(span.SelectMany(i => WakeMatch.Jamo(text[i])).ToList(), want);
                    if (d <= allowed && (best == null || d < best.Value.d)) best = (d, after);
                }
            }
        }
        return best?.end ?? -1;
    }
}

/// <summary>Sound-alike matching for "헤이 클로드": compares Korean letters by their consonants and vowels.</summary>
public static class WakeMatch
{
    public static IEnumerable<string> Jamo(char c)
    {
        if (!IsHangul(c)) return [c.ToString().ToLowerInvariant()];
        int i = c - 0xAC00;
        var parts = new List<string> { $"c{i / 588}", $"v{i % 588 / 28}" };
        if (i % 28 != 0) parts.Add($"t{i % 28}");
        return parts;
    }

    public static int Distance(IList<string> a, IList<string> b)
    {
        if (a.Count == 0) return b.Count;
        if (b.Count == 0) return a.Count;
        var prev = Enumerable.Range(0, b.Count + 1).ToArray();
        for (int i = 1; i <= a.Count; i++)
        {
            var cur = new int[b.Count + 1];
            cur[0] = i;
            for (int j = 1; j <= b.Count; j++)
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            prev = cur;
        }
        return prev[b.Count];
    }

    public static bool IsHangul(char c) => c is >= '\uAC00' and <= '\uD7A3';

    /// <summary>The name must end in a 드-like sound (ㄷ/ㄸ/ㅌ + ㅡ/ㅜ/ㅓ), so "헤이 클로바" never counts.</summary>
    private static bool EndsLikeClaude(char c)
    {
        if (!IsHangul(c)) return false;
        int i = c - 0xAC00;
        return new[] { 3, 4, 16 }.Contains(i / 588) && new[] { 18, 13, 4 }.Contains(i % 588 / 28);
    }

    /// <summary>Where "헤이클로드" (two parts may differ) ends in text, or -1.</summary>
    public static int Find(string text)
    {
        const string phrase = "헤이클로드";
        var letters = Enumerable.Range(0, text.Length).Where(i => char.IsLetter(text[i])).ToList();
        if (letters.Count == 0) return -1;
        var want = phrase.SelectMany(Jamo).ToList();
        int n = phrase.Length;
        (double score, int end)? best = null;
        for (int start = 0; start < letters.Count; start++)
        {
            int first = letters[start];
            if (first > 0 && IsHangul(text[first - 1])) continue;
            for (int len = Math.Max(1, n - 2); len <= n + 2 && start + len <= letters.Count; len++)
            {
                var got = letters.GetRange(start, len).SelectMany(i => Jamo(text[i])).ToList();
                int d = Distance(got, want);
                if (d <= 2 && EndsLikeClaude(text[letters[start + len - 1]]))
                {
                    double score = (double)d / want.Count;
                    if (best == null || score < best.Value.score) best = (score, letters[start + len - 1] + 1);
                }
            }
        }
        return best?.end ?? -1;
    }
}
