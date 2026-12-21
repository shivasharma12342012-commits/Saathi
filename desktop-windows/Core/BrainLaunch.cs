using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Saathi.Windows.Core;

public sealed record ProviderInfo(
    string Name,
    string Vendor,
    string? KeyAccount,
    string DefaultModel,
    string KeyHint)
{
    public bool Scripted => Vendor == "fake";
}

public sealed record BrainCommand(string Executable, string[] Arguments, bool Bundled = false, string? WorkingDir = null);

public static partial class BrainLaunch
{
    public const string OwnerTokenEnv = "SAATHI_OWNER_TOKEN";
    public const string OwnerAppRole = "saathi owner app\n";
    public const string OwnerBrainRole = "saathi owner brain\n";

    public static readonly ProviderInfo[] Providers =
    [
        new("OpenRouter", "openrouter", "OPENROUTER_API_KEY", "anthropic/claude-haiku-5.5", "One key for many models: openrouter.ai/keys"),
        new("OpenAI", "openai", "OPENAI_API_KEY", "gpt-6-luna", "platform.openai.com/api-keys"),
        new("Anthropic", "anthropic", "ANTHROPIC_API_KEY", "claude-haiku-5-5", "console.anthropic.com/settings/keys"),
        new("Gemini", "gemini", "GEMINI_API_KEY", "gemini-3.1-flash-lite", "aistudio.google.com/apikey"),
        new("DeepSeek", "deepseek", "DEEPSEEK_API_KEY", "deepseek-flash", "platform.deepseek.com/api_keys"),
        new("Groq", "groq", "GROQ_API_KEY", "meta-llama/llama-4-scout-17b-16e-instruct", "Fast inference & Whisper hearing: console.groq.com/keys"),
        new("Local", "ollama", null, "qwen3-vl:4b-instruct", "Runs on this PC with Ollama, no key needed"),
        new("ChatGPT", "chatgpt", null, "default", "Uses your own Codex CLI (codex login), no API key"),
        new("Demo", "fake", null, "demo", "A scripted model for a first look: no key, no network"),
    ];

    public static readonly string[] KeyAccounts =
        Providers.Where(p => p.KeyAccount != null).Select(p => p.KeyAccount!).Distinct().ToArray();

    public static ProviderInfo Provider(string? name) =>
        Providers.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) ?? Providers[0];

    public static InputMode EffectiveMode(InputMode requested, string providerName, bool driveConsent)
    {
        if (Provider(providerName).Scripted)
            return requested == InputMode.Guide ? InputMode.Guide : InputMode.DryRun;
        if (requested == InputMode.Drive && !driveConsent)
            return InputMode.Background;
        return requested;
    }

    public static string Spec(string providerName, string? model)
    {
        var p = Provider(providerName);
        var m = (model ?? "").Trim();
        return $"{p.Vendor}:{(string.IsNullOrEmpty(m) ? p.DefaultModel : m)}";
    }

    public static string[] BrainKeyAccounts(string providerName, string? liveProvider, string? speechModel = null)
    {
        var liveVendor = (liveProvider ?? "").Split(':')[0].ToLowerInvariant();
        string? liveKey = liveVendor switch
        {
            "gemini-live" or "gemini" or "gemini-duplex" => "GEMINI_API_KEY",
            "openai-realtime" or "realtime" or "openai" => "OPENAI_API_KEY",
            _ => null
        };
        var sttKey = SpeechToTextOption.KeyAccountFor(speechModel);
        var outList = new List<string>();
        foreach (var k in new[] { Provider(providerName).KeyAccount, liveKey, sttKey, "OPENAI_API_KEY" })
        {
            if (k != null && !outList.Contains(k, StringComparer.OrdinalIgnoreCase))
                outList.Add(k);
        }
        return [.. outList];
    }

    public static bool IsInheritedApiKeyEnv(string name)
    {
        var upper = name.ToUpperInvariant();
        return upper.EndsWith("_API_KEY", StringComparison.Ordinal) || KeyAccounts.Contains(upper);
    }

    /// <summary>
    /// Child process environment for the brain this app starts: strips inherited *_API_KEY vars
    /// so only the keys saved in Saathi's Credential Manager reach the brain.
    /// </summary>
    public static Dictionary<string, string> ChildEnvironment(
        IDictionary<string, string> baseEnv,
        IDictionary<string, string> keys,
        string? ownerToken)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in baseEnv)
        {
            if (!IsInheritedApiKeyEnv(kv.Key) && !string.Equals(kv.Key, OwnerTokenEnv, StringComparison.OrdinalIgnoreCase))
                env[kv.Key] = kv.Value;
        }
        var given = keys.Where(kv => !string.IsNullOrEmpty(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var kv in given)
            env[kv.Key] = kv.Value;
        if (!string.IsNullOrEmpty(ownerToken))
            env[OwnerTokenEnv] = ownerToken;
        env["SAATHI_APP_KEYS"] = string.Join(",", given.Keys.OrderBy(k => k, StringComparer.Ordinal));
        env["SAATHI_EXIT_WITH_APP"] = "1";
        env["PYTHONUNBUFFERED"] = "1";
        env["PYTHONIOENCODING"] = "utf-8";
        // Ensure loopback traffic (local brain, Ollama, whisper-local) never goes through HTTP_PROXY.
        var existingNoProxy = env.TryGetValue("NO_PROXY", out var np) ? np : (env.TryGetValue("no_proxy", out var np2) ? np2 : "");
        var parts = existingNoProxy.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        foreach (var h in new[] { "127.0.0.1", "localhost", "::1" })
            if (!parts.Contains(h, StringComparer.OrdinalIgnoreCase)) parts.Add(h);
        var joined = string.Join(",", parts);
        env["NO_PROXY"] = joined;
        env["no_proxy"] = joined;
        return env;
    }

    public static string NewOwnerToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    public static string NewNonce() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public static string OwnerProof(string token, string role, string nonce)
    {
        var key = Encoding.UTF8.GetBytes(token);
        var msg = Encoding.UTF8.GetBytes(role + nonce);
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, msg));
    }

    public static bool ProofsMatch(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    public static (string Host, int Port)? LocalEndpoint(string urlString)
    {
        if (!Uri.TryCreate(urlString.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("ws" or "wss")) return null;
        var host = uri.Host.ToLowerInvariant();
        if (host is not ("127.0.0.1" or "localhost" or "::1" or "[::1]")) return null;
        return (host == "localhost" ? "127.0.0.1" : host.Trim('[', ']'), uri.Port > 0 ? uri.Port : 8765);
    }

    public static bool IsValidSessionUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)) return false;
        return uri.Scheme is "ws" or "wss" && !string.IsNullOrWhiteSpace(uri.Host) && string.IsNullOrEmpty(uri.Fragment);
    }

    public static string LocalPullHint(string? model)
    {
        var local = Provider("Local");
        var name = string.IsNullOrWhiteSpace(model) ? local.DefaultModel : model.Trim();
        var size = name == local.DefaultModel ? " (about 3.3 GB)" : "";
        return $"Ollama on this PC. No key, no cloud. Install Ollama, then run: ollama pull {name}{size}. Saathi never downloads it for you.";
    }

    public static readonly (string Code, string Name)[] VoiceLanguages =
    [
        ("", "Detect automatically"), ("en", "English"), ("es", "Spanish"), ("fr", "French"),
        ("de", "German"), ("pt", "Portuguese (Brazil)"), ("ar", "Arabic"), ("hi", "Hindi"),
        ("zh", "Chinese"), ("ja", "Japanese"), ("ko", "Korean"), ("ru", "Russian"),
    ];

    public static string[] VoiceServeArguments(bool voiceLocal, string? language, string? speechModel)
    {
        var list = new List<string>();
        if (voiceLocal)
        {
            list.Add("--stt");
            list.Add("whisper-local");
        }
        else if (LocalSpeechModel.Named(speechModel) is { } lm)
        {
            list.Add("--stt");
            list.Add(lm.Id);
        }
        else if (!string.IsNullOrWhiteSpace(speechModel))
        {
            list.Add("--stt");
            list.Add(speechModel.Trim());
        }
        if (!string.IsNullOrEmpty(language) && VoiceLanguages.Any(l => l.Code == language && l.Code.Length > 0))
        {
            list.Add("--stt-language");
            list.Add(language);
        }
        return [.. list];
    }

    /// <summary>
    /// Locates the repo root relative to the running executable (e.g., desktop-windows\bin\Debug\net10.0-windows\Saathi.exe).
    /// </summary>
    public static string? FindRepoRoot(string? startDir = null)
    {
        var dir = new DirectoryInfo(startDir ?? AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir != null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "pyproject.toml")) &&
                Directory.Exists(Path.Combine(dir.FullName, "src", "saathi")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return null;
    }

    public static BrainCommand? FindCommand(
        string host,
        int port,
        string providerSpec,
        string[]? extraArgs = null,
        string? appBaseDir = null)
    {
        var baseDir = appBaseDir ?? AppContext.BaseDirectory;
        var serve = new List<string> { "-m", "saathi.cli", "serve", "--host", host, "--port", port.ToString(), "--app-provider", providerSpec };
        if (extraArgs != null) serve.AddRange(extraArgs);

        // 1. Bundled embeddable Python next to installed binary (<install>\brain\python\python.exe)
        var parent = Directory.GetParent(baseDir.TrimEnd(Path.DirectorySeparatorChar))?.FullName;
        if (parent != null)
        {
            var bundled = Path.Combine(parent, "brain", "python", "python.exe");
            if (File.Exists(bundled))
            {
                var args = new List<string> { "-I", "-B", "-u" };
                args.AddRange(serve);
                return new BrainCommand(bundled, [.. args], Bundled: true, WorkingDir: parent);
            }
        }

        // 2. Source checkout .venv\Scripts\python.exe
        var repo = FindRepoRoot(baseDir);
        if (repo != null)
        {
            var venvPy = Path.Combine(repo, ".venv", "Scripts", "python.exe");
            if (File.Exists(venvPy))
                return new BrainCommand(venvPy, [.. serve], Bundled: false, WorkingDir: repo);

            // 3. uv run inside repo
            var uv = FindOnPath("uv.exe") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "uv.exe");
            if (File.Exists(uv))
            {
                var args = new List<string> { "run", "--quiet", "--project", repo, "python" };
                args.AddRange(serve);
                return new BrainCommand(uv, [.. args], Bundled: false, WorkingDir: repo);
            }
        }

        // 4. python.exe on PATH if saathi is importable
        var py = FindOnPath("python.exe");
        if (py != null)
            return new BrainCommand(py, [.. serve], Bundled: false, WorkingDir: repo ?? Environment.CurrentDirectory);

        return null;
    }

    public static BrainCommand? FindToolCommand(string[] cliArgs, string? appBaseDir = null)
    {
        var baseDir = appBaseDir ?? AppContext.BaseDirectory;
        var parent = Directory.GetParent(baseDir.TrimEnd(Path.DirectorySeparatorChar))?.FullName;
        if (parent != null)
        {
            var bundled = Path.Combine(parent, "brain", "python", "python.exe");
            if (File.Exists(bundled))
            {
                var args = new List<string> { "-I", "-B", "-u", "-m", "saathi.cli" };
                args.AddRange(cliArgs);
                return new BrainCommand(bundled, [.. args], Bundled: true, WorkingDir: parent);
            }
        }
        var repo = FindRepoRoot(baseDir);
        if (repo != null)
        {
            var venvPy = Path.Combine(repo, ".venv", "Scripts", "python.exe");
            if (File.Exists(venvPy))
            {
                var args = new List<string> { "-m", "saathi.cli" };
                args.AddRange(cliArgs);
                return new BrainCommand(venvPy, [.. args], Bundled: false, WorkingDir: repo);
            }
        }
        return null;
    }

    public static string? FindOnPath(string exeName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var part in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = part.Trim();
            if (!Path.IsPathRooted(trimmed)) continue;
            var candidate = Path.Combine(trimmed, exeName);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static string Explain(string logTail, int port, bool bundled = false)
    {
        if (bundled && (logTail.Contains("No module named") || logTail.Contains("ModuleNotFoundError")))
            return "Saathi's built-in brain is damaged. Reinstall Saathi.";
        if (logTail.Contains("No module named") || logTail.Contains("ModuleNotFoundError"))
            return "The brain's Python setup is incomplete. Run: uv pip install -e .[dev,voice] in the Saathi folder.";
        if (logTail.Contains("already in use") || logTail.Contains("Address already in use") || logTail.Contains("10048"))
            return $"Port {port} is taken by another program. Quit it, or change the brain URL in Settings.";
        if (logTail.Contains("SyntaxError"))
            return "The brain needs Python 3.11 or newer.";
        var last = logTail.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
        if (!string.IsNullOrEmpty(last))
            return $"The brain stopped: {last[..Math.Min(last.Length, 160)]}";
        return "The brain did not start. Check the brain log in Settings > About.";
    }

    private static readonly (Regex Rx, string Replacement)[] RedactPatterns =
    [
        (new(@"\b(Bearer|Basic)\s+[A-Za-z0-9._~+/=\-]{6,}", RegexOptions.IgnoreCase | RegexOptions.Compiled), "$1 [redacted]"),
        (new(@"(authorization""?\s*[:=]\s*""?(?:Token|ApiKey|API-Key|OAuth|Digest|Negotiate|Hawk|Mutual|HOBA|MAC|HMAC)\s+)[^\s""',;&}]{6,}", RegexOptions.IgnoreCase | RegexOptions.Compiled), "$1[redacted]"),
        (new(@"([?&;](?:key|api[_-]?key|apikey|access[_-]?token|token|secret|sig|signature|x-amz-signature|x-amz-security-token|x-goog-signature)=)[^&\s""'<>]+", RegexOptions.IgnoreCase | RegexOptions.Compiled), "$1[redacted]"),
        (new(@"((?:x-goog-api-key|x-api-key|api[_-]?key|access[_-]?token)\""?\s*[:=]\s*""?)[^\s""',;&}]{6,}", RegexOptions.IgnoreCase | RegexOptions.Compiled), "$1[redacted]"),
        (new(@"\bsk-[A-Za-z0-9_\-]{8,}", RegexOptions.Compiled), "[redacted]"),
        (new(@"\bgsk_[A-Za-z0-9]{16,}", RegexOptions.Compiled), "[redacted]"),
        (new(@"\bxai-[A-Za-z0-9]{16,}", RegexOptions.Compiled), "[redacted]"),
        (new(@"\bxox[abposr]-[A-Za-z0-9\-]{8,}", RegexOptions.Compiled), "[redacted]"),
        (new(@"\bvck_[A-Za-z0-9_\-]{16,}", RegexOptions.Compiled), "[redacted]"),
        (new(@"\bAIza[0-9A-Za-z_\-]{30,}", RegexOptions.Compiled), "[redacted]"),
        (new(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]{4,}", RegexOptions.Compiled), "[redacted]"),
    ];

    public static string Redact(string text, IEnumerable<string> secrets)
    {
        var t = text ?? "";
        foreach (var s in secrets.Where(x => x.Length >= 8).Distinct().OrderByDescending(x => x.Length))
            t = t.Replace(s, "[redacted]", StringComparison.Ordinal);
        t = ScrubUrlCredentials(t);
        foreach (var (rx, rep) in RedactPatterns)
            t = rx.Replace(t, rep);
        return t;
    }

    private static string ScrubUrlCredentials(string text)
    {
        if (!text.Contains("://", StringComparison.Ordinal)) return text;
        var sb = new StringBuilder(text.Length);
        var tok = new StringBuilder();
        void Flush()
        {
            var s = tok.ToString();
            tok.Clear();
            int sch = s.IndexOf("://", StringComparison.Ordinal);
            int at = s.LastIndexOf('@');
            if (sch >= 0 && at > sch + 3)
                sb.Append(s[..(sch + 3)]).Append("[redacted]").Append(s[at..]);
            else
                sb.Append(s);
        }
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c)) { Flush(); sb.Append(c); }
            else tok.Append(c);
        }
        Flush();
        return sb.ToString();
    }
}
