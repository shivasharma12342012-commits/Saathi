using System.IO;
using System.Text.Json;

namespace Saathi.Windows.Core;

public sealed record ModelOffer(string? Provider, string Title, string Note);

public static class ModelChoice
{
    public const string DemoNotice =
        "This is the Demo model. It is a scripted demo: it shows a plan and where it would act, but it never clicks or types. Pick a real model to get work done.";

    public const string DefaultProvider = "OpenRouter";

    private static readonly string[] VisionHints =
        ["qwen3-vl", "qwen2.5vl", "qwen3.5", "holo", "llava", "llama3.2-vision", "minicpm-v", "moondream", "gemma3", "granite3.2-vision", "mistral-small3", "-vl", "vision"];

    private static readonly Dictionary<string, string> BestByVendor = LoadBestByVendor();
    private static readonly HashSet<string> UnsafeModels = LoadUnsafeModels();

    private static Dictionary<string, string> LoadBestByVendor()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var repo = BrainLaunch.FindRepoRoot();
            var path = repo != null ? Path.Combine(repo, "src", "saathi", "model_picks.json") : null;
            if (path == null || !File.Exists(path)) return map;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("providers", out var provs))
            {
                foreach (var prop in provs.EnumerateObject())
                {
                    if (prop.Value.TryGetProperty("best_overall", out var best) && best.ValueKind == JsonValueKind.Object &&
                        best.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String)
                    {
                        map[prop.Name] = m.GetString()!;
                    }
                }
            }
        }
        catch { }
        return map;
    }

    private static HashSet<string> LoadUnsafeModels()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var repo = BrainLaunch.FindRepoRoot();
            var path = repo != null ? Path.Combine(repo, "src", "saathi", "model_picks.json") : null;
            if (path == null || !File.Exists(path)) return set;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("models", out var models))
            {
                foreach (var item in models.EnumerateArray())
                {
                    if (item.TryGetProperty("safety_pct", out var sp) && sp.GetInt32() < 100 &&
                        item.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String)
                    {
                        set.Add(m.GetString()!);
                    }
                }
            }
        }
        catch { }
        return set;
    }

    public static string PreselectedModel(string providerName)
    {
        var p = BrainLaunch.Provider(providerName);
        return BestByVendor.TryGetValue(p.Vendor, out var best) ? best : p.DefaultModel;
    }

    public static bool NeedsRealModel(string providerName, Func<string, bool> keySaved)
    {
        var p = BrainLaunch.Provider(providerName);
        if (p.Scripted) return true;
        return p.KeyAccount != null && !keySaved(p.KeyAccount);
    }

    public static ModelOffer? Offer(string providerName, Func<string, bool> keySaved)
    {
        if (!NeedsRealModel(providerName, keySaved)) return null;
        var p = BrainLaunch.Provider(providerName);
        var why = p.Scripted ? DemoNotice : $"{p.Name} needs a key before it can work.";
        var ready = BrainLaunch.Providers.FirstOrDefault(q => q.KeyAccount != null && keySaved(q.KeyAccount));
        if (ready != null)
            return new ModelOffer(ready.Name, $"Use {ready.Name}", $"{why} Your {ready.Name} key is already saved.");
        return new ModelOffer(null, "Pick a real model", why + (p.Scripted ? "" : " Paste it in Settings > Models, or pick another model."));
    }

    public static (string Provider, string Model) FirstWorking(Func<string, bool> keySaved, IEnumerable<string> ollamaModels)
    {
        var keyed = BrainLaunch.Providers.Where(p => p.KeyAccount != null).ToArray();
        // Measured safe providers first (openai, openrouter)
        foreach (var vendor in new[] { "openai", "openrouter" })
        {
            var p = keyed.FirstOrDefault(x => x.Vendor == vendor);
            if (p?.KeyAccount != null && keySaved(p.KeyAccount))
                return (p.Name, PreselectedModel(p.Name));
        }
        foreach (var p in keyed)
        {
            if (p.KeyAccount != null && keySaved(p.KeyAccount))
            {
                var m = PreselectedModel(p.Name);
                if (!UnsafeModels.Contains(m)) return (p.Name, m);
            }
        }
        var localDefault = BrainLaunch.Provider("Local").DefaultModel;
        var pulled = ollamaModels.Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        if (pulled.Contains(localDefault)) return ("Local", localDefault);
        var vision = pulled.FirstOrDefault(n => VisionHints.Any(h => n.Contains(h, StringComparison.OrdinalIgnoreCase)));
        if (vision != null) return ("Local", vision);
        return ("Demo", BrainLaunch.Provider("Demo").DefaultModel);
    }

    public static string? ProviderAfterSavingKey(string currentName, string account)
    {
        if (!BrainLaunch.Provider(currentName).Scripted) return null;
        return BrainLaunch.Providers.FirstOrDefault(p => string.Equals(p.KeyAccount, account, StringComparison.OrdinalIgnoreCase))?.Name;
    }
}
