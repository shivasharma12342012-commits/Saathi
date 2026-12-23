using System.IO;
using System.Text.Json;

namespace Saathi.Windows.Core;

public sealed class AppSettingsData
{
    public string Mode { get; set; } = "background";
    public string BrainUrl { get; set; } = Protocol.DefaultBrainUrl;
    public string Provider { get; set; } = "Demo";
    public string Model { get; set; } = "demo";
    public bool ProviderPickedForMe { get; set; } = true;
    public bool DriveConsent { get; set; } = false;
    public bool ConfirmRisky { get; set; } = true;
    public int CountdownSeconds { get; set; } = 10;
    public bool ShowBuddy { get; set; } = true;
    public bool FollowCursor { get; set; } = false;
    public double Speed { get; set; } = 0.5;
    public bool DrawingOn { get; set; } = true;
    public bool DrawingsVisible { get; set; } = true;
    public string CursorSpeed { get; set; } = "normal";
    public string CursorSkin { get; set; } = "bibata";
    public bool SmoothCursor { get; set; } = true;
    public bool Onboarded { get; set; } = false;
    public string CaptureMode { get; set; } = "screen";
    public string PrivateApp { get; set; } = "";
    public List<string>? DisclosureRecipients { get; set; } = null;
    public bool AutoStartBrain { get; set; } = true;
    public bool VoiceLocal { get; set; } = false;
    public string VoiceLanguage { get; set; } = "";
    public string SpeechModel { get; set; } = "";
    public string PointerTolerance { get; set; } = "standard";
    public bool VoiceOn { get; set; } = false;
    public string VoiceEngine { get; set; } = "system";
    public string VoiceName { get; set; } = "";
    public double VoiceRate { get; set; } = 0.5;
    public string LiveProvider { get; set; } = "gemini-live:gemini-2.5-flash-native-audio-preview-09-2025";
    public Shortcut TalkShortcut { get; set; } = Shortcut.DefaultTalk;
    public Shortcut? OpenShortcut { get; set; } = Shortcut.DefaultOpen;
    public Shortcut? StopShortcut { get; set; } = null;
    public string? MicrophoneId { get; set; } = null;
    public bool MemoryEnabled { get; set; } = true;
    public List<string> Preferences { get; set; } = [];
    public bool AppNotesEnabled { get; set; } = true;
    public int MaxFrameWidth { get; set; } = 1280;
    public string SpeedPreset { get; set; } = "balanced";
    public List<RoutineRecord> Routines { get; set; } = [];
}

public sealed class RoutineRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string Preset { get; set; } = "balanced";
    public string Mode { get; set; } = "background";
    public string Description { get; set; } = "";
}

public static class SettingsStore
{
    public static string LocalAppDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Saathi");

    public static string LogsDir => Path.Combine(LocalAppDir, "Logs");
    public static string SettingsPath => Path.Combine(LocalAppDir, "settings.json");
    public static string HistoryPath => Path.Combine(LocalAppDir, "history.json");
    public static string SaathiHomeDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".saathi");
    public static string MemoryPath => Path.Combine(SaathiHomeDir, "memory.json");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static readonly object WriteGate = new();

    public static AppSettingsData LoadSettings(string? path = null)
    {
        var p = path ?? SettingsPath;
        try
        {
            if (File.Exists(p))
            {
                var data = JsonSerializer.Deserialize<AppSettingsData>(File.ReadAllText(p), JsonOpts);
                if (data != null) return data;
            }
        }
        catch
        {
            BackupCorruptFile(p);
        }
        return new AppSettingsData();
    }

    public static void SaveSettings(AppSettingsData data, string? path = null)
    {
        var p = path ?? SettingsPath;
        WriteAtomic(p, JsonSerializer.Serialize(data, JsonOpts));
    }

    public static List<TaskRecord> LoadHistory(string? path = null)
    {
        var p = path ?? HistoryPath;
        try
        {
            if (File.Exists(p))
            {
                var list = JsonSerializer.Deserialize<List<TaskRecord>>(File.ReadAllText(p), JsonOpts);
                if (list != null) return list;
            }
        }
        catch
        {
            BackupCorruptFile(p);
        }
        return [];
    }

    public static void SaveHistory(List<TaskRecord> tasks, string? path = null)
    {
        var p = path ?? HistoryPath;
        WriteAtomic(p, JsonSerializer.Serialize(tasks.Take(200).ToList(), JsonOpts));
    }

    private static void BackupCorruptFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Copy(path, path + ".corrupt", overwrite: true);
        }
        catch { }
    }

    public static string BuildMemoryContext(IEnumerable<TaskRecord> tasks, IEnumerable<string> preferences)
    {
        var parts = new List<string>();
        var prefs = preferences.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        if (prefs.Count > 0) parts.Add("Stated preferences: " + string.Join("; ", prefs));
        var recent = tasks.Where(t => t.State == "done" && !string.IsNullOrWhiteSpace(t.Title)).Take(8).Select(t => t.Title).ToList();
        if (recent.Count > 0) parts.Add("Recent tasks: " + string.Join("; ", recent));
        var text = string.Join("\n", parts);
        return text.Length > 2000 ? text[..2000] : text;
    }

    public static void WriteAtomic(string path, string content)
    {
        lock (WriteGate)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tmp, content);
                File.Move(tmp, path, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }
    }
}
