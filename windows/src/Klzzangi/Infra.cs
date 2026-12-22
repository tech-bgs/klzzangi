using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Klzzangi.Core;

namespace Klzzangi;

/// <summary>Where things live: %APPDATA%\클짱이 (settings, keys, log).</summary>
public static class AppPaths
{
    public static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "클짱이");
    public static readonly string Big = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "클짱이");
    public static string Log => Path.Combine(Data, "클짱이.log");
    static AppPaths() { Directory.CreateDirectory(Data); Directory.CreateDirectory(Big); }
}

/// <summary>
/// One log file the user can send back for checking. Never writes keys, and writes what was heard only
/// as a length (like the Mac app), except the commands it acted on.
/// </summary>
public static class Log
{
    private static readonly object gate = new();

    public static void Write(string line)
    {
        lock (gate)
        {
            try
            {
                var fi = new FileInfo(AppPaths.Log);
                if (fi.Exists && fi.Length > 4_000_000) File.Move(AppPaths.Log, AppPaths.Log + ".old", true);
                File.AppendAllText(AppPaths.Log, $"{DateTime.Now:MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
            }
            catch (IOException) { }
        }
    }
}

/// <summary>Settings as one JSON file (settings.json).</summary>
public sealed class JsonStore : IStore
{
    private readonly string path = Path.Combine(AppPaths.Data, "settings.json");
    private readonly object gate = new();
    private Dictionary<string, string> values;

    public JsonStore()
    {
        try { values = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? []; }
        catch (Exception e) when (e is IOException or JsonException) { values = []; }
    }

    public string? Get(string key) { lock (gate) return values.GetValueOrDefault(key); }

    public void Set(string key, string? value)
    {
        lock (gate)
        {
            if (value == null) values.Remove(key); else values[key] = value;
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(values, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, path, true);
        }
    }
}

/// <summary>Keys and the install code, encrypted so only this Windows user on this PC can read them (DPAPI).</summary>
public sealed class DpapiSecrets : ISecrets
{
    private static string File_(string name) => Path.Combine(AppPaths.Data, name + ".key");
    private static readonly byte[] Salt = Encoding.UTF8.GetBytes("klzzangi-secrets");

    public string? Load(string name)
    {
        try
        {
            var data = ProtectedData.Unprotect(File.ReadAllBytes(File_(name)), Salt, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException) { return null; }
    }

    public void Save(string name, string value) =>
        File.WriteAllBytes(File_(name), ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), Salt, DataProtectionScope.CurrentUser));

    public void Delete(string name) { try { File.Delete(File_(name)); } catch (IOException) { } }
}
