using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Saathi.Windows.Core;

public sealed record ModelOption(string Id, string Label);
public sealed record ModelFetchResult(List<ModelOption> Models, string Source, string? Warning = null);

/// <summary>
/// Curated vision/agentic model lists per provider plus cached live refresh for
/// Groq (/openai/v1/models), Ollama (/api/tags), and OpenRouter (/api/v1/models).
/// Reuses static HttpClient instances to prevent socket exhaustion.
/// </summary>
public static class ModelCatalog
{
    private static readonly HttpClient ProxyHttp = new() { Timeout = TimeSpan.FromSeconds(5) };
    private static readonly HttpClient LoopbackHttp = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
    private static readonly Dictionary<string, (DateTimeOffset At, ModelFetchResult Result)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object CacheGate = new();
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);
    private static readonly Dictionary<string, ModelOption[]> Curated = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Groq"] =
        [
            new("meta-llama/llama-4-scout-17b-16e-instruct", "Llama 4 Scout 17B Vision (recommended, fast)"),
            new("meta-llama/llama-4-maverick-17b-128e-instruct", "Llama 4 Maverick 17B Vision"),
            new("qwen/qwen3.8-27b", "Qwen 3.8 27B Vision (low free-tier TPM)"),
        ],
        ["OpenRouter"] =
        [
            new("anthropic/claude-haiku-5.5", "Claude Haiku 5.5 (fast)"),
            new("google/gemini-3.1-flash-lite", "Gemini 3.1 Flash Lite"),
            new("openai/gpt-6-luna", "GPT-6 Luna"),
            new("meta-llama/llama-4-scout", "Llama 4 Scout Vision"),
            new("qwen/qwen2.5-vl-72b-instruct", "Qwen 2.5 VL 72B"),
            new("anthropic/claude-sonnet-4.5", "Claude Sonnet 4.5"),
        ],
        ["OpenAI"] =
        [
            new("gpt-6-luna", "GPT-6 Luna"),
            new("gpt-5.4-mini", "GPT-5.4 Mini"),
            new("gpt-5.4", "GPT-5.4"),
            new("gpt-4.1-mini", "GPT-4.1 Mini"),
            new("gpt-4o-mini", "GPT-4o Mini"),
            new("gpt-4o", "GPT-4o"),
        ],
        ["Anthropic"] =
        [
            new("claude-haiku-5-5", "Claude Haiku 5.5"),
            new("claude-sonnet-4-5", "Claude Sonnet 4.5"),
            new("claude-3-5-sonnet-latest", "Claude 3.5 Sonnet"),
            new("claude-3-5-haiku-latest", "Claude 3.5 Haiku"),
        ],
        ["Gemini"] =
        [
            new("gemini-3.1-flash-lite", "Gemini 3.1 Flash Lite"),
            new("gemini-2.5-flash", "Gemini 2.5 Flash"),
            new("gemini-2.5-pro", "Gemini 2.5 Pro"),
            new("gemini-2.0-flash", "Gemini 2.0 Flash"),
        ],
        ["DeepSeek"] =
        [
            new("deepseek-flash", "DeepSeek Flash (vision)"),
            new("deepseek-chat", "DeepSeek Chat"),
        ],
        ["Local"] =
        [
            new("qwen3.5:4b", "Qwen 3.5 4B (Ollama)"),
            new("qwen3-vl:4b-instruct", "Qwen 3 VL 4B Instruct (Ollama)"),
            new("qwen2.5vl:7b", "Qwen 2.5 VL 7B (Ollama)"),
            new("llama3.2-vision:11b", "Llama 3.2 Vision 11B (Ollama)"),
            new("llava:7b", "LLaVA 7B (Ollama)"),
        ],
        ["ChatGPT"] =
        [
            new("default", "Codex CLI default"),
            new("o4-mini", "o4-mini"),
            new("gpt-5", "GPT-5"),
        ],
        ["Demo"] =
        [
            new("demo", "Scripted demo (offline, dry-run only)"),
        ],
    };

    private static readonly string[] GroqSkipTokens =
        ["whisper", "tts", "playai", "guard", "embed", "compound-beta", "orpheus"];

    public static List<ModelOption> CuratedFor(string? providerName)
    {
        var p = BrainLaunch.Provider(providerName);
        if (Curated.TryGetValue(p.Name, out var list))
            return [.. list];
        return [new(p.DefaultModel, p.DefaultModel)];
    }

    public static List<ModelOption> LocalOllamaFromDisk()
    {
        var outList = new List<ModelOption>();
        try
        {
            var root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".ollama", "models", "manifests", "registry.ollama.ai", "library");
            if (!Directory.Exists(root)) return outList;
            foreach (var dir in Directory.GetDirectories(root))
            {
                var name = Path.GetFileName(dir);
                foreach (var file in Directory.GetFiles(dir))
                {
                    var tag = Path.GetFileName(file);
                    var id = $"{name}:{tag}";
                    outList.Add(new(id, $"{id} (installed)"));
                }
            }
        }
        catch { }
        return outList.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static void ClearCache()
    {
        lock (CacheGate) Cache.Clear();
    }

    public static async Task<List<string>> FetchInstalledOllamaAsync()
    {
        var live = new List<string>();
        try
        {
            using var resp = await LoopbackHttp.GetAsync("http://127.0.0.1:11434/api/tags");
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        var id = item.TryGetProperty("name", out var n) ? n.GetString()?.Trim() ?? "" : "";
                        if (id.Length > 0) live.Add(id);
                    }
                }
            }
        }
        catch { }
        if (live.Count == 0)
            live = LocalOllamaFromDisk().Select(m => m.Id).ToList();
        return live;
    }

    public static async Task<List<ModelOption>> FetchAsync(string? providerName, Func<string, string?> readKey) =>
        (await FetchDetailedAsync(providerName, readKey, forceRefresh: false)).Models;

    public static async Task<ModelFetchResult> FetchDetailedAsync(string? providerName, Func<string, string?> readKey, bool forceRefresh = false)
    {
        var p = BrainLaunch.Provider(providerName);
        if (!forceRefresh)
        {
            lock (CacheGate)
            {
                if (Cache.TryGetValue(p.Name, out var cached) && DateTimeOffset.UtcNow - cached.At < CacheTtl)
                    return cached.Result;
            }
        }

        var list = CuratedFor(p.Name);
        var seen = new HashSet<string>(list.Select(m => m.Id), StringComparer.OrdinalIgnoreCase);
        ModelFetchResult result;

        if (p.Vendor == "ollama")
        {
            var installed = await FetchInstalledOllamaAsync();
            if (installed.Count > 0)
            {
                var merged = installed.Select(id => new ModelOption(id, $"{id} (installed)")).ToList();
                var liveIds = new HashSet<string>(installed, StringComparer.OrdinalIgnoreCase);
                foreach (var c in list) if (liveIds.Add(c.Id)) merged.Add(c);
                result = new ModelFetchResult(merged, "live");
            }
            else
            {
                result = new ModelFetchResult(list, "curated", "No local Ollama models detected — start Ollama or run `ollama pull <model>`.");
            }
        }
        else if (p.Vendor == "groq")
        {
            var key = readKey("GROQ_API_KEY");
            if (string.IsNullOrWhiteSpace(key))
            {
                result = new ModelFetchResult(list, "curated", "Add GROQ_API_KEY to refresh live Groq models.");
            }
            else
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.groq.com/openai/v1/models");
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                    using var resp = await ProxyHttp.SendAsync(req);
                    if (!resp.IsSuccessStatusCode)
                    {
                        var warn = (int)resp.StatusCode is 401 or 403
                            ? $"GROQ_API_KEY was rejected (HTTP {(int)resp.StatusCode}). Check your key."
                            : (int)resp.StatusCode == 429
                                ? "Groq rate-limited the model list request (HTTP 429). Showing curated list."
                                : $"Groq returned HTTP {(int)resp.StatusCode}. Showing curated list.";
                        result = new ModelFetchResult(list, "curated", warn);
                    }
                    else
                    {
                        var json = await resp.Content.ReadAsStringAsync();
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("data", out var arr) && arr.ValueKind == JsonValueKind.Array)
                        {
                            var live = new List<ModelOption>();
                            foreach (var item in arr.EnumerateArray())
                            {
                                var id = item.TryGetProperty("id", out var n) ? n.GetString()?.Trim() ?? "" : "";
                                if (id.Length == 0) continue;
                                if (GroqSkipTokens.Any(tok => id.Contains(tok, StringComparison.OrdinalIgnoreCase))) continue;
                                if (seen.Add(id)) live.Add(new(id, id));
                            }
                            list.AddRange(live.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase));
                        }
                        result = new ModelFetchResult(list, "live");
                    }
                }
                catch (Exception ex)
                {
                    result = new ModelFetchResult(list, "curated", $"Could not reach Groq ({ex.GetType().Name}). Showing curated list.");
                }
            }
        }
        else if (p.Vendor == "openrouter")
        {
            try
            {
                using var resp = await ProxyHttp.GetAsync("https://openrouter.ai/api/v1/models");
                if (!resp.IsSuccessStatusCode)
                {
                    result = new ModelFetchResult(list, "curated", $"OpenRouter returned HTTP {(int)resp.StatusCode}. Showing curated list.");
                }
                else
                {
                    var json = await resp.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("data", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        int added = 0;
                        foreach (var item in arr.EnumerateArray())
                        {
                            if (added >= 40) break;
                            var id = item.TryGetProperty("id", out var n) ? n.GetString()?.Trim() ?? "" : "";
                            if (id.Length == 0 || !seen.Add(id)) continue;
                            bool isVision = item.TryGetProperty("architecture", out var arch) &&
                                            arch.TryGetProperty("modality", out var mod) &&
                                            (mod.GetString() ?? "").Contains("image", StringComparison.OrdinalIgnoreCase);
                            if (!isVision) continue;
                            var name = item.TryGetProperty("name", out var nm) ? nm.GetString() ?? id : id;
                            list.Add(new(id, name));
                            added++;
                        }
                    }
                    result = new ModelFetchResult(list, "live");
                }
            }
            catch (Exception ex)
            {
                result = new ModelFetchResult(list, "curated", $"Could not reach OpenRouter ({ex.GetType().Name}). Showing curated list.");
            }
        }
        else
        {
            result = new ModelFetchResult(list, "curated");
        }

        if (result.Source == "live")
        {
            lock (CacheGate) Cache[p.Name] = (DateTimeOffset.UtcNow, result);
        }
        return result;
    }
}
