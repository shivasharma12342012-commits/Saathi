using System.Text.Json.Serialization;

namespace Saathi.Windows.Core;

public enum InputMode
{
    DryRun,
    Background,
    Drive,
    Guide
}

public static class InputModeExt
{
    public static string ToWire(this InputMode mode) => mode switch
    {
        InputMode.DryRun => "dry-run",
        InputMode.Background => "background",
        InputMode.Drive => "drive",
        InputMode.Guide => "guide",
        _ => "dry-run"
    };

    public static InputMode Parse(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "dry-run" or "dryrun" => InputMode.DryRun,
        "background" => InputMode.Background,
        "drive" => InputMode.Drive,
        "guide" => InputMode.Guide,
        _ => InputMode.Background
    };

    public static string DisplayName(this InputMode mode) => mode switch
    {
        InputMode.DryRun => "Dry-run",
        InputMode.Background => "Background",
        InputMode.Drive => "Drive",
        InputMode.Guide => "Guide",
        _ => "Dry-run"
    };
}

public enum CaptureMode
{
    Screen,
    App
}

public static class CaptureModeExt
{
    public static string ToWire(this CaptureMode mode) => mode == CaptureMode.App ? "app" : "screen";

    public static CaptureMode Parse(string? value) =>
        string.Equals(value, "app", StringComparison.OrdinalIgnoreCase) ? CaptureMode.App : CaptureMode.Screen;

    public static bool GuardsFrames(this CaptureMode mode, string? targetApp) =>
        mode == CaptureMode.App && !string.IsNullOrWhiteSpace(targetApp);
}

public enum PointerTolerance
{
    Standard,
    Strict,
    Relaxed
}

public static class PointerToleranceExt
{
    public static double MoveThresholdPx(this PointerTolerance tol, InputMode mode)
    {
        if (mode == InputMode.Background) return 18.0;
        return tol switch
        {
            PointerTolerance.Strict => 6.0,
            PointerTolerance.Relaxed => 40.0,
            _ => 18.0
        };
    }

    public static string Title(this PointerTolerance tol) => tol switch
    {
        PointerTolerance.Strict => "Strict",
        PointerTolerance.Relaxed => "Relaxed",
        _ => "Standard"
    };

    public static string Note(this PointerTolerance tol) => tol switch
    {
        PointerTolerance.Strict => "Even small mouse bumps pause Saathi.",
        PointerTolerance.Relaxed => "Ignores accidental bumps while working.",
        _ => "Pauses when you intentionally move the mouse or type."
    };
}

public enum BuddyState
{
    Idle,
    Listening,
    Thinking,
    Working,
    Waiting,
    Paused,
    Error,
    Done
}

public static class BuddyStateExt
{
    public static BuddyState FromLabel(string? label) => (label ?? "").Trim() switch
    {
        "Listening" => BuddyState.Listening,
        "Thinking" => BuddyState.Thinking,
        "Working" => BuddyState.Working,
        "Paused" => BuddyState.Paused,
        "Waiting for you" => BuddyState.Waiting,
        _ => BuddyState.Idle
    };

    public static string Word(this BuddyState s) => s switch
    {
        BuddyState.Listening => "Listening",
        BuddyState.Thinking => "Thinking",
        BuddyState.Working => "Working",
        BuddyState.Waiting => "Waiting for you",
        BuddyState.Paused => "Paused",
        BuddyState.Error => "Error",
        BuddyState.Done => "Done",
        _ => ""
    };

    public static bool UsesCanopy(this BuddyState s) =>
        s is not (BuddyState.Waiting or BuddyState.Paused or BuddyState.Error);
}

public enum CursorSpeed
{
    Slow,
    Normal,
    Fast
}

public static class CursorSpeedExt
{
    public static double Factor(this CursorSpeed s) => s switch
    {
        CursorSpeed.Slow => 0.65,
        CursorSpeed.Fast => 1.6,
        _ => 1.0
    };
}

public enum SpeechEngineKind
{
    System,
    OpenAI
}

public sealed record SpeechSettings(
    bool Enabled = false,
    SpeechEngineKind Engine = SpeechEngineKind.System,
    string? Voice = null,
    double Rate = 0.5)
{
    public static readonly string[] CloudVoices =
        ["alloy", "ash", "coral", "echo", "fable", "nova", "onyx", "sage", "shimmer"];
}

public enum StepStatus { Done, Active, Waiting, Todo, Failed }

public sealed class StepRecord
{
    public string Id { get; set; } = "";
    public string Line { get; set; } = "";
    public string Text { get; set; } = "";
    public StepStatus Status { get; set; } = StepStatus.Done;
    public bool Ok { get; set; } = true;
    public string Via { get; set; } = "";
    public double? See { get; set; }
    public double? Send { get; set; }
    public double? Think { get; set; }
    public double? Act { get; set; }
    public double? App { get; set; }
    public double? Check { get; set; }
    public double? WaitedMs { get; set; }

    [JsonIgnore]
    public double TotalMs => (See ?? 0) + (Send ?? 0) + (Think ?? 0) + (Act ?? 0) + (App ?? 0) + (Check ?? 0);
}

public sealed class TaskRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string? Run { get; set; }
    public string Title { get; set; } = "";
    public string State { get; set; } = "active";
    public DateTimeOffset Started { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? Ended { get; set; }
    public string Mode { get; set; } = "dry-run";
    public List<string> Notes { get; set; } = [];
    public List<StepRecord> Steps { get; set; } = [];

    [JsonIgnore]
    public double DurationSeconds => ((Ended ?? DateTimeOffset.UtcNow) - Started).TotalSeconds;

    [JsonIgnore]
    public bool Landed => State == "done";
}

public static class TaskBook
{
    public static string RunKey(string? session, string taskId) => $"{session ?? ""}/{taskId}";

    public static void Update(TaskUpdated t, string? session, string mode, List<TaskRecord> tasks)
    {
        var key = RunKey(session, t.TaskIdString);
        var now = DateTimeOffset.UtcNow;
        var existing = tasks.FirstOrDefault(x => x.Run == key);
        if (existing != null)
        {
            existing.State = t.State;
            existing.Title = t.Title;
            if (t.NotesList.Count > 0) existing.Notes = t.NotesList;
            if (t.State is "done" or "stopped") existing.Ended ??= now;
        }
        else
        {
            tasks.Insert(0, new TaskRecord
            {
                Id = Guid.NewGuid().ToString(),
                Run = key,
                Title = t.Title,
                State = t.State,
                Started = now,
                Ended = t.State is "done" or "stopped" ? now : null,
                Mode = mode,
                Notes = t.NotesList
            });
        }
        Retain(tasks, session);
    }

    public static void Retain(List<TaskRecord> tasks, string? session)
    {
        var prefix = RunKey(session, "");
        int kept = 0;
        for (int i = 0; i < tasks.Count;)
        {
            var t = tasks[i];
            if (t.State is "active" or "queued" && t.Run != null && t.Run.StartsWith(prefix, StringComparison.Ordinal))
            {
                i++;
                continue;
            }
            kept++;
            if (kept > 200)
                tasks.RemoveAt(i);
            else
                i++;
        }
    }

    public static TaskRecord? ActiveTask(string? session, List<TaskRecord> tasks)
    {
        var prefix = RunKey(session, "");
        return tasks.FirstOrDefault(x => x.State == "active" && x.Run != null && x.Run.StartsWith(prefix, StringComparison.Ordinal));
    }

    public static void RecordStep(StepRecord step, string? session, List<TaskRecord> tasks)
    {
        var active = ActiveTask(session, tasks);
        if (active == null) return;
        var idx = active.Steps.FindIndex(s => s.Id == step.Id);
        if (idx >= 0) active.Steps[idx] = step;
        else active.Steps.Add(step);
    }

    public static StepRecord? FindStep(string cmdId, string? session, List<TaskRecord> tasks)
    {
        var prefix = RunKey(session, "");
        foreach (var t in tasks)
        {
            if (t.Run == null || !t.Run.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var s = t.Steps.FirstOrDefault(x => x.Id == cmdId);
            if (s != null) return s;
        }
        return null;
    }
}

public sealed record ConnectionStatus(ConnectionKind Kind, string? Message = null)
{
    public static readonly ConnectionStatus Off = new(ConnectionKind.Off);
    public static readonly ConnectionStatus Connecting = new(ConnectionKind.Connecting);
    public static readonly ConnectionStatus Connected = new(ConnectionKind.Connected);
    public static ConnectionStatus Unreachable(string message) => new(ConnectionKind.Unreachable, message);
}

public enum ConnectionKind { Off, Connecting, Connected, Unreachable }

public sealed record TargetBinding(uint Pid, ulong StartTime, string Name);

public sealed record GuideMark(string Kind, System.Windows.Point? Point = null, Rect? Rect = null, string? Label = null);

public sealed record AudioInputDevice(int DeviceIndex, string Id, string Name);

public sealed class LocalSpeechModel
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string SizeLabel { get; init; } = "";
    public string Languages { get; init; } = "";

    public static readonly LocalSpeechModel[] All =
    [
        new() { Id = "parakeet:v3", Name = "Parakeet TDT v3", SizeLabel = "~640 MB", Languages = "25 European languages" },
        new() { Id = "canary:1b-v2", Name = "Canary 1B v2", SizeLabel = "~1.1 GB", Languages = "EN, FR, DE, ES" },
        new() { Id = "whisper:large-v3-turbo", Name = "Whisper Large v3 Turbo", SizeLabel = "~1.1 GB", Languages = "Multilingual (99+ languages)" }
    ];

    public static LocalSpeechModel? Named(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : All.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
}

public sealed record SpeechToTextOption(string Spec, string Label, string? KeyAccount)
{
    public static readonly SpeechToTextOption[] All =
    [
        new("", "Automatic (OpenAI, or Groq if using Groq model)", null),
        new("groq:whisper-large-v3-turbo", "Groq — Whisper Large v3 Turbo (fast)", "GROQ_API_KEY"),
        new("groq:whisper-large-v3", "Groq — Whisper Large v3 (accurate)", "GROQ_API_KEY"),
        new("openai:gpt-4o-mini-transcribe", "OpenAI — GPT-4o Mini Transcribe", "OPENAI_API_KEY"),
        new("gemini:gemini-3.5-flash-lite", "Gemini — 3.5 Flash Lite", "GEMINI_API_KEY"),
    ];

    public static SpeechToTextOption Named(string? spec) =>
        string.IsNullOrWhiteSpace(spec)
            ? All[0]
            : All.FirstOrDefault(o => string.Equals(o.Spec, spec, StringComparison.OrdinalIgnoreCase))
              ?? new(spec.Trim(), spec.Trim(), KeyAccountFor(spec));

    public static string? KeyAccountFor(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        var vendor = spec.Split(':', 2)[0].Trim().ToLowerInvariant();
        return vendor switch
        {
            "groq" => "GROQ_API_KEY",
            "openai" => "OPENAI_API_KEY",
            "gemini" or "google" => "GEMINI_API_KEY",
            "deepseek" => "DEEPSEEK_API_KEY",
            _ => null
        };
    }
}

public sealed class SeenCommands
{
    private readonly HashSet<string> _seen = [];
    private readonly Queue<string> _order = [];
    private const int MaxEntries = 4096;

    public bool TryAdd(string cmdId)
    {
        if (string.IsNullOrEmpty(cmdId)) return false;
        if (!_seen.Add(cmdId)) return false;
        _order.Enqueue(cmdId);
        while (_order.Count > MaxEntries)
            _seen.Remove(_order.Dequeue());
        return true;
    }

    public void Clear()
    {
        _seen.Clear();
        _order.Clear();
    }
}
