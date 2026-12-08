using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Traytooth;

/// <summary>%LOCALAPPDATA%\Traytooth\settings.json</summary>
internal sealed class Settings
{
    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(FastPairCatalog.DataDir, "settings.json");

    public static Settings Current { get; } = Load();

    public string? FastPairApiKey { get; set; }

    /// <summary>Remembers which Fast Pair model a device name belongs to, so paired devices keep their picture.</summary>
    public Dictionary<string, string> NameToModel { get; } = new(StringComparer.OrdinalIgnoreCase);

    private static Settings Load()
    {
        var s = new Settings();
        try
        {
            if (!File.Exists(FilePath)) { s.Save(); return s; }
            var root = JsonNode.Parse(File.ReadAllText(FilePath));
            s.FastPairApiKey = root?["fastPairApiKey"]?.GetValue<string>();
            if (root?["nameToModel"] is JsonObject map)
                foreach (var kv in map)
                    if (kv.Value?.GetValue<string>() is string v) s.NameToModel[kv.Key] = v;
        }
        catch { }
        return s;
    }

    public void Save()
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(FastPairCatalog.DataDir);
                var map = new JsonObject();
                foreach (var kv in NameToModel) map[kv.Key] = kv.Value;
                var root = new JsonObject
                {
                    ["fastPairApiKey"] = FastPairApiKey ?? "",
                    ["nameToModel"] = map,
                };
                File.WriteAllText(FilePath, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}

internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Traytooth";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(ValueName, false);
    }
}
