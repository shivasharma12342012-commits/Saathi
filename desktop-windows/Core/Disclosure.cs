namespace Saathi.Windows.Core;

public static class Disclosure
{
    private static readonly HashSet<string> OfflineSpecs =
        ["local", "heuristic", "none", "fake", "off", "whisper-local", "parakeet", "canary", "whisper"];

    private static readonly Dictionary<string, string> SelfHosted = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ollama"] = "Ollama",
        ["lmstudio"] = "LM Studio",
        ["vllm"] = "vLLM",
        ["nemotron"] = "Nemotron",
        ["openai-compatible"] = "model"
    };

    public static string? Company(string? vendor) => (vendor ?? "").ToLowerInvariant() switch
    {
        "openrouter" => "OpenRouter",
        "openai" or "openai-responses" or "openai-realtime" or "realtime" or "openai-decisions" or "decisions" or "chatgpt" or "codex" => "OpenAI",
        "anthropic" or "claude" => "Anthropic",
        "gemini" or "google" or "gemini-live" or "gemini-duplex" or "gemini-computer-use" or "gemini-decision" => "Google",
        "deepseek" => "DeepSeek",
        "dashscope" or "qwen" or "qwen-omni" => "Alibaba Cloud",
        "vercel" => "Vercel",
        "groq" => "Groq",
        "jev" or "typesafe" => "TypeSafe",
        _ => null
    };

    public static string? ModelCompany(string? model)
    {
        if (string.IsNullOrEmpty(model) || !model.Contains('/')) return null;
        var prefix = model.Split('/')[0].ToLowerInvariant();
        return prefix switch
        {
            "google" => "Google",
            "openai" => "OpenAI",
            "anthropic" => "Anthropic",
            "meta-llama" or "meta" => "Meta",
            "mistralai" or "mistral" => "Mistral",
            "qwen" => "Alibaba Cloud",
            "x-ai" or "xai" => "xAI",
            "deepseek" => "DeepSeek",
            "moonshotai" => "Moonshot AI",
            "z-ai" => "Zhipu AI",
            "amazon" => "Amazon",
            "microsoft" => "Microsoft",
            "cohere" => "Cohere",
            _ => null
        };
    }

    public static string? PlannerName(string providerName, string? model)
    {
        var company = Company(BrainLaunch.Provider(providerName).Vendor);
        if (company == null) return null;
        var routed = ModelCompany(model);
        if (routed != null && routed != company)
            return $"{company} ({routed} model)";
        return company;
    }

    public static bool IsLoopback(string host)
    {
        var h = host.ToLowerInvariant().Trim('[', ']');
        if (h is "localhost" or "::1" or "0:0:0:0:0:0:0:1") return true;
        var parts = h.Split('.');
        return parts.Length == 4 && parts[0] == "127" && parts.All(p => byte.TryParse(p, out _));
    }

    public static string? Recipient(string? spec, Func<string, string?>? baseUrl = null)
    {
        var raw = (spec ?? "").Trim();
        if (raw.Length == 0) return null;
        var parts = raw.Split(':', 2);
        var vendor = parts[0].Trim().ToLowerInvariant();
        var rest = parts.Length > 1 ? parts[1].Trim() : "";
        if (OfflineSpecs.Contains(vendor)) return null;
        if (vendor == "structured") return Recipient(rest, baseUrl);
        if (vendor is "jev" or "typesafe" && rest.StartsWith("openrouter:", StringComparison.OrdinalIgnoreCase))
            return "OpenRouter";
        if (SelfHosted.TryGetValue(vendor, out var label))
        {
            var addr = baseUrl?.Invoke(vendor);
            if (string.IsNullOrWhiteSpace(addr)) return null;
            if (!Uri.TryCreate(addr.Trim(), UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
                return $"the {label} server at {addr}";
            return IsLoopback(uri.Host) ? null : $"the {label} server at {uri.Host}";
        }
        var company = Company(vendor) ?? vendor;
        var routed = ModelCompany(rest);
        if (routed != null && routed != company)
            return $"{company} ({routed} model)";
        return company;
    }

    public static List<string> Recipients(
        string providerName,
        string? model,
        string? liveProvider,
        bool openAiKeySaved,
        bool voiceLocal = false,
        IEnumerable<string>? brainSpecs = null,
        string? speechModel = null)
    {
        var outList = new List<string>();
        void Add(string? name) { if (!string.IsNullOrEmpty(name) && !outList.Contains(name)) outList.Add(name); }
        Add(PlannerName(providerName, model));
        if (!voiceLocal && !string.IsNullOrEmpty(liveProvider))
            Add(Company(liveProvider.Split(':')[0]));
        if (!voiceLocal && !string.IsNullOrWhiteSpace(speechModel))
            Add(Recipient(speechModel));
        if (openAiKeySaved) Add("OpenAI");
        if (brainSpecs != null)
            foreach (var s in brainSpecs) Add(Recipient(s));
        return outList;
    }

    public static string FormatList(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "",
        1 => names[0],
        _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1]
    };

    public static string FirstRun(IReadOnlyList<string> recipients, bool voiceLocal = false, bool memoryOn = true)
    {
        if (recipients.Count == 0)
        {
            var local = "Saathi reads your screen, your voice and the text of the app you are using on this PC only, while it is running.";
            return memoryOn ? local + " Memory is on: your recent tasks and stated preferences stay on this PC in ~/.saathi." : local;
        }
        var b = voiceLocal
            ? $"Saathi sends your screen and the text of the app you are using to {FormatList(recipients)}, while it is running. Your voice stays on this PC."
            : $"Saathi sends your screen, your voice and the text of the app you are using to {FormatList(recipients)}, while it is running.";
        return memoryOn ? b + " Memory is on: your requests also carry a short list of your recent tasks and stated preferences, kept only on this PC in ~/.saathi." : b;
    }

    public static string? NewRecipientsLine(IReadOnlyList<string> unaccepted) =>
        unaccepted.Count == 0 ? null : $"New since you last agreed: {FormatList(unaccepted)}.";

    public const string PrivateModeHint = "Private mode sends only the windows of one app you pick.";

    public static string Indicator(CaptureMode capture, string? targetApp, IReadOnlyList<string> recipients, bool active, bool voiceLocal = false)
    {
        var stays = voiceLocal ? "; your voice stays on this PC" : "";
        if (capture == CaptureMode.App)
        {
            if (string.IsNullOrWhiteSpace(targetApp))
                return "Private mode: pick an app to share in Settings";
            if (recipients.Count == 0)
                return $"Private: only {targetApp}, and it stays on this PC";
            return active
                ? $"Private: sending only {targetApp} to {FormatList(recipients)}{stays}"
                : $"Private: {targetApp} only, shared with {FormatList(recipients)} when you ask{stays}";
        }
        if (recipients.Count == 0)
            return "Your screen, voice and app text stay on this PC";
        return active
            ? $"Sending your screen{(voiceLocal ? "" : ", voice")} and app text to {FormatList(recipients)}{stays}"
            : $"Shared with {FormatList(recipients)} when you ask: your screen{(voiceLocal ? "" : ", voice")} and app text{stays}";
    }

    public sealed class Consent
    {
        public HashSet<string>? Accepted { get; private set; }

        public Consent(IEnumerable<string>? accepted = null)
        {
            if (accepted != null) Accepted = [.. accepted];
        }

        public List<string> Unaccepted(IEnumerable<string> recipients) =>
            recipients.Where(r => Accepted == null || !Accepted.Contains(r)).ToList();

        public bool Covers(IEnumerable<string> recipients) =>
            Accepted != null && Unaccepted(recipients).Count == 0;

        public void Accept(IEnumerable<string> recipients)
        {
            Accepted ??= [];
            foreach (var r in recipients) Accepted.Add(r);
        }

        public List<string>? ToStored() => Accepted?.OrderBy(x => x, StringComparer.Ordinal).ToList();
    }
}
