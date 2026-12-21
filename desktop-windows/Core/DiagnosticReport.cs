using System.Text.RegularExpressions;

namespace Saathi.Windows.Core;

public static partial class DiagnosticReport
{
    public sealed record Facts(
        string AppVersion,
        string WindowsVersion,
        string Mode,
        string CaptureMode,
        string Provider,
        string Model,
        string ModelKeyStatus,
        string BrainStatus,
        bool MicAvailable,
        string? LastTaskSummary,
        string? LastProblem);

    public const string ContentsDescription =
        "Copies the app and Windows versions, mode, model name, whether a key is saved, the last task's state, and redacted error lines from the brain log. No keys, no request text and nothing seen on screen.";

    public static string Build(Facts f, IEnumerable<(string Name, string Text)> logs, IEnumerable<string> secrets)
    {
        var sec = secrets.ToList();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string Clean(string s) => Scrub(s, sec, home);

        var lines = new List<string>
        {
            "Saathi report (no keys, no request text, no screen content)",
            "",
            $"App: {f.AppVersion}",
            $"OS: {f.WindowsVersion}",
            $"Mode: {f.Mode}, capture: {f.CaptureMode}",
            $"Model: {Clean(f.Provider)} / {Clean(f.Model)}, key: {f.ModelKeyStatus}",
            $"Brain: {Clean(f.BrainStatus)}",
            $"Microphone available: {(f.MicAvailable ? "yes" : "no")}",
        };
        if (!string.IsNullOrEmpty(f.LastTaskSummary)) lines.Add($"Last task: {f.LastTaskSummary}");
        if (!string.IsNullOrEmpty(f.LastProblem)) lines.Add($"Last problem: {Clean(f.LastProblem)}");

        foreach (var (name, text) in logs)
        {
            var (kept, left) = FilterLogLines(text, sec, home);
            lines.Add("");
            lines.Add($"--- {name}: {kept.Count} lines kept, {left} left out ---");
            lines.AddRange(kept);
        }
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    public static (List<string> Kept, int Left) FilterLogLines(string text, IReadOnlyList<string> secrets, string home, int limit = 200)
    {
        var kept = new List<string>();
        int left = 0;
        bool inTrace = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            if (line.StartsWith("Traceback (most recent call last)", StringComparison.Ordinal))
            {
                inTrace = true;
                kept.Add(line);
                continue;
            }
            if (inTrace)
            {
                if (line.StartsWith(' ') || line.StartsWith('\t'))
                {
                    kept.Add(Scrub(line, secrets, home));
                    continue;
                }
                inTrace = false;
                kept.Add(Scrub(line, secrets, home));
                continue;
            }
            var allowed = AllowedLine(line);
            if (allowed != null) kept.Add(Scrub(allowed, secrets, home));
            else left++;
        }
        if (kept.Count > limit)
        {
            left += kept.Count - limit;
            kept = kept.Skip(kept.Count - limit).ToList();
        }
        return (kept, left);
    }

    private static string? AllowedLine(string line)
    {
        var tm = TaskLineRx().Match(line);
        if (tm.Success)
        {
            var head = $"task {tm.Groups[1].Value} {tm.Groups[2].Value}";
            if (tm.Groups[2].Value == "done" || !tm.Groups[3].Success) return head;
            var msg = tm.Groups[3].Value;
            var colon = msg.IndexOf(": ", StringComparison.Ordinal);
            var first = (colon >= 0 ? msg[..colon] : msg).Trim();
            return first.Length == 0 ? head : $"{head}: {first}";
        }
        string[] prefixes = ["brain listening", "saathi ", "provider ", "push to talk:", "refused ", "Could not ", "WARNING", "ERROR", "error:", "warning:", "note:"];
        if (prefixes.Any(p => line.StartsWith(p, StringComparison.Ordinal))) return line;
        if (ExcLineRx().IsMatch(line)) return line;
        return null;
    }

    public static string Scrub(string line, IReadOnlyList<string> secrets, string home)
    {
        var t = BrainLaunch.Redact(line, secrets);
        if (!string.IsNullOrEmpty(home))
            t = t.Replace(home, "~", StringComparison.OrdinalIgnoreCase);
        if (!t.TrimStart().StartsWith("File \"", StringComparison.Ordinal))
        {
            t = DoubleQuoteRx().Replace(t, "\"…\"");
            t = SmartQuoteRx().Replace(t, "“…”");
        }
        return t.Length > 300 ? t[..299] + "…" : t;
    }

    [GeneratedRegex(@"^task (\S+) (\w+)(?:: (.*))?$")]
    private static partial Regex TaskLineRx();

    [GeneratedRegex(@"^[A-Za-z_][\w.]*(Error|Exception|Warning|Exit|Interrupt)\b")]
    private static partial Regex ExcLineRx();

    [GeneratedRegex(@"""(?:[^""\\]|\\.?)*(?:""|$)")]
    private static partial Regex DoubleQuoteRx();

    [GeneratedRegex(@"“[^”]*(?:”|$)")]
    private static partial Regex SmartQuoteRx();
}
