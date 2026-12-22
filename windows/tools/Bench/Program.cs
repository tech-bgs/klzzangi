// Speech-to-text speed on this PC: Bench <model> <wav folder> <threads> <short 0|1>
using System.Diagnostics;
using Klzzangi.Core;

var (model, dir, threads, shortWin) = (args[0], args[1], int.Parse(args[2]), args[3] == "1");
Console.OutputEncoding = System.Text.Encoding.UTF8;
var sw = Stopwatch.StartNew();
using var t = new Transcriber(model) { Threads = threads, ShortWindow = shortWin };
Console.WriteLine($"load {sw.Elapsed.TotalSeconds:F1}s  model={Path.GetFileName(model)} threads={threads} short={shortWin}");
var store = new Mem();
foreach (var f in Directory.GetFiles(dir, "*.wav").OrderBy(x => x.Length).ThenBy(x => x))
{
    var s = Wav.Read(f);
    sw.Restart();
    var text = await t.TranscribeAsync(s, WakeName.Hint(store));
    Console.WriteLine($"{Path.GetFileNameWithoutExtension(f),-7} {s.Length / 16000.0,4:F1}s → {sw.Elapsed.TotalSeconds,5:F1}s  wake={(WakeName.End(text, store) >= 0 ? "Y" : "n")}  {text}");
}

sealed class Mem : IStore
{
    readonly Dictionary<string, string?> d = [];
    public string? Get(string k) => d.GetValueOrDefault(k);
    public void Set(string k, string? v) => d[k] = v;
}
