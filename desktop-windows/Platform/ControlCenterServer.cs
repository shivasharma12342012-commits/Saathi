using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Saathi.Windows.Core;
using Saathi.Windows.UI;
using InputMode = Saathi.Windows.Core.InputMode;

namespace Saathi.Windows.Platform;

/// <summary>
/// Loopback-only HTTP server (zero external dependencies) that serves the built
/// Astryx React Control Center (ui-web/dist) and bridges actions to AppState
/// using a random per-launch token. Opens cleanly in Edge/Chrome app mode (or default browser).
/// </summary>
public sealed class ControlCenterServer : IDisposable
{
    private readonly AppState _state;
    private readonly string _token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private int _port;
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public ControlCenterServer(AppState state)
    {
        _state = state;
    }

    private static string? FindUiDist()
    {
        var repo = BrainLaunch.FindRepoRoot();
        if (repo != null)
        {
            var dist = Path.Combine(repo, "ui-web", "dist");
            if (File.Exists(Path.Combine(dist, "index.html"))) return dist;
        }
        var nextToExe = Path.Combine(AppContext.BaseDirectory, "ui-web", "dist");
        return File.Exists(Path.Combine(nextToExe, "index.html")) ? nextToExe : null;
    }

    public bool EnsureStarted(out string url)
    {
        if (_listener is { IsListening: true })
        {
            url = $"http://127.0.0.1:{_port}/?t={_token}";
            return true;
        }
        var dist = FindUiDist();
        if (dist == null)
        {
            App.LogCrash("ControlCenter", new DirectoryNotFoundException("ui-web/dist/index.html not found. Run Setup.cmd to build the Control Center."));
            url = "";
            return false;
        }
        Exception? lastErr = null;
        for (int p = 14200; p < 14220; p++)
        {
            try
            {
                var l = new HttpListener();
                l.Prefixes.Add($"http://127.0.0.1:{p}/");
                l.Start();
                _listener = l;
                _port = p;
                _cts = new CancellationTokenSource();
                _ = Task.Run(() => ServeLoopAsync(l, dist, _cts.Token));
                url = $"http://127.0.0.1:{p}/?t={_token}";
                return true;
            }
            catch (Exception ex) { lastErr = ex; }
        }
        if (lastErr != null) App.LogCrash("ControlCenter", lastErr);
        url = "";
        return false;
    }

    public bool OpenInWindow()
    {
        if (!EnsureStarted(out var url))
            return false;

        // Prefer Edge/Chrome app-mode window for a native borderless desktop feel.
        foreach (var candidate in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application", "chrome.exe"),
        })
        {
            if (File.Exists(candidate))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(candidate, $"--app=\"{url}\" --window-size=1180,760") { UseShellExecute = false });
                    return true;
                }
                catch { }
            }
        }
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    private async Task ServeLoopAsync(HttpListener listener, string distRoot, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(ctx, distRoot), ct);
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx, string distRoot)
    {
        try
        {
            var req = ctx.Request;
            var res = ctx.Response;
            res.Headers["X-Content-Type-Options"] = "nosniff";
            res.Headers["Referrer-Policy"] = "no-referrer";
            res.Headers["X-Frame-Options"] = "DENY";

            var path = req.Url?.AbsolutePath ?? "/";
            if (path == "/api/health" && req.HttpMethod == "GET")
            {
                await WriteJsonAsync(res, 200, JsonSerializer.Serialize(new
                {
                    ok = true,
                    connected = _state.Status.Kind == ConnectionKind.Connected,
                    status = _state.StatusText
                }, JsonOpts));
                return;
            }
            if (path == "/api/models" && req.HttpMethod == "GET")
            {
                if (!ValidToken(req)) { await WriteJsonAsync(res, 403, "{\"ok\":false,\"error\":\"Forbidden\"}"); return; }
                var prov = req.QueryString["provider"] ?? _state.Provider;
                bool refresh = req.QueryString["refresh"] == "1";
                var fetched = await ModelCatalog.FetchDetailedAsync(prov, SecretStore.Read, forceRefresh: refresh);
                var json = JsonSerializer.Serialize(new
                {
                    provider = prov,
                    models = fetched.Models,
                    source = fetched.Source,
                    warning = fetched.Warning
                }, JsonOpts);
                await WriteJsonAsync(res, 200, json);
                return;
            }
            if (path == "/api/state" && req.HttpMethod == "GET")
            {
                if (!ValidToken(req)) { await WriteJsonAsync(res, 403, "{\"ok\":false,\"error\":\"Forbidden\"}"); return; }
                await WriteJsonAsync(res, 200, BuildStateJson());
                return;
            }
            if (path == "/api/action" && req.HttpMethod == "POST")
            {
                if (!ValidToken(req)) { await WriteJsonAsync(res, 403, "{\"ok\":false,\"error\":\"Forbidden\"}"); return; }
                using var sr = new StreamReader(req.InputStream, Encoding.UTF8);
                var body = await sr.ReadToEndAsync();
                JsonElement root;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    root = doc.RootElement.Clone();
                }
                catch (JsonException jex)
                {
                    await WriteJsonAsync(res, 400, JsonSerializer.Serialize(new { ok = false, error = $"Invalid JSON: {jex.Message}" }, JsonOpts));
                    return;
                }
                string? actionErr = null;
                var app = System.Windows.Application.Current;
                if (app?.Dispatcher != null)
                    actionErr = app.Dispatcher.Invoke(() => HandleAction(root));
                else
                    actionErr = "Desktop host is shutting down.";
                if (actionErr != null)
                    await WriteJsonAsync(res, 400, JsonSerializer.Serialize(new { ok = false, error = actionErr }, JsonOpts));
                else
                    await WriteJsonAsync(res, 200, "{\"ok\":true}");
                return;
            }

            // Static file serving confined strictly inside distRoot
            var decodedPath = Uri.UnescapeDataString(path);
            var rel = decodedPath == "/" ? "index.html" : decodedPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            var full = Path.GetFullPath(Path.Combine(distRoot, rel));
            var rootFull = Path.GetFullPath(distRoot) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
                full = Path.Combine(distRoot, "index.html");

            res.ContentType = MimeType(full);
            var data = await File.ReadAllBytesAsync(full);
            res.ContentLength64 = data.Length;
            await res.OutputStream.WriteAsync(data);
            res.Close();
        }
        catch (Exception ex)
        {
            App.LogCrash("ControlCenterRequest", ex);
            try { await WriteJsonAsync(ctx.Response, 500, "{\"ok\":false,\"error\":\"Internal host error\"}"); } catch { }
        }
    }

    private static async Task WriteJsonAsync(HttpListenerResponse res, int statusCode, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        res.StatusCode = statusCode;
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
        res.Close();
    }

    private bool ValidToken(HttpListenerRequest req)
    {
        var got = req.Headers["X-Saathi-Token"] ?? req.QueryString["t"] ?? "";
        return BrainLaunch.ProofsMatch(got, _token);
    }

    private string BuildStateJson()
    {
        var saved = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in BrainLaunch.KeyAccounts)
            saved[k] = SecretStore.Has(k);

        var state = new
        {
            connected = _state.Status.Kind == ConnectionKind.Connected,
            statusText = _state.StatusText,
            brainNote = _state.BrainNote,
            lastProblem = _state.LastProblem,
            answer = _state.Answer,
            answerIsProblem = _state.AnswerIsProblem,
            mode = _state.EffectiveMode.ToWire(),
            preset = _state.SpeedPreset,
            provider = _state.Provider,
            model = _state.Model,
            speechModel = _state.SpeechModel,
            activeStt = _state.ActiveSttSpec,
            effectiveMaxFrameWidth = _state.EffectiveMaxFrameWidth,
            voiceLocal = _state.VoiceLocal,
            voiceLanguage = _state.VoiceLanguage,
            voiceOn = _state.VoiceOn,
            driveConsent = _state.DriveConsent,
            confirmRisky = _state.ConfirmRisky,
            captureMode = _state.CaptureMode.ToWire(),
            privateApp = _state.PrivateApp,
            memoryEnabled = _state.MemoryEnabled,
            appNotesEnabled = _state.AppNotesEnabled,
            showBuddy = _state.ShowBuddy,
            followCursor = _state.FollowCursor,
            cursorSkin = _state.CursorSkin.ToWire(),
            cursorSpeed = _state.CursorSpeed.ToString().ToLowerInvariant(),
            smoothCursor = _state.SmoothCursor,
            drawingOn = _state.DrawingOn,
            micAvailable = AudioRecorder.ListInputs().Count > 0,
            savedKeys = saved,
            sendingText = _state.SendingText,
            talkShortcut = _state.TalkShortcut.Display,
            openShortcut = _state.OpenShortcut?.Display ?? "None",
            theme = AppTheme.IsDark ? "dark" : "light",
            routines = _state.Routines,
            tasks = _state.Tasks.Take(50).Select(t => new
            {
                id = t.Id,
                title = t.Title,
                state = t.State,
                mode = t.Mode,
                durationS = t.DurationSeconds,
                startedAt = t.Started.ToString("o"),
                steps = t.Steps.Select(s => new
                {
                    id = s.Id,
                    line = s.Line,
                    text = s.Text,
                    via = s.Via,
                    ok = s.Ok,
                    see = s.See ?? 0,
                    send = s.Send ?? 0,
                    think = s.Think ?? 0,
                    act = s.Act ?? 0,
                    app = s.App ?? 0,
                    check = s.Check ?? 0
                })
            })
        };
        return JsonSerializer.Serialize(state, JsonOpts);
    }

    private string? HandleAction(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var tProp) || tProp.ValueKind != JsonValueKind.String)
            return "Missing action type.";
        try
        {
            switch (tProp.GetString())
            {
                case "ask":
                    if (root.TryGetProperty("text", out var txt) && txt.ValueKind == JsonValueKind.String)
                    {
                        var q = txt.GetString() ?? "";
                        if (string.IsNullOrWhiteSpace(q)) return "Empty request.";
                        _state.Ask(q);
                    }
                    else return "Missing text.";
                    break;
                case "stop":
                    _state.StopEverything();
                    break;
                case "saveKey":
                    if (root.TryGetProperty("account", out var acc) && acc.ValueKind == JsonValueKind.String &&
                        root.TryGetProperty("value", out var val) && val.ValueKind == JsonValueKind.String)
                    {
                        if (!_state.SaveApiKey(acc.GetString() ?? "", val.GetString() ?? ""))
                            return "Could not save API key to Windows Credential Manager.";
                    }
                    else return "Missing key account or value.";
                    break;
                case "deleteKey":
                    if (root.TryGetProperty("account", out var dacc) && dacc.ValueKind == JsonValueKind.String)
                    {
                        SecretStore.Delete(dacc.GetString() ?? "");
                        ModelCatalog.ClearCache();
                    }
                    break;
                case "saveRoutine":
                    if (root.TryGetProperty("routine", out var rEl) && rEl.ValueKind == JsonValueKind.Object)
                    {
                        var item = JsonSerializer.Deserialize<RoutineRecord>(rEl.GetRawText(), JsonOpts);
                        if (item != null && !string.IsNullOrWhiteSpace(item.Name) && !string.IsNullOrWhiteSpace(item.Prompt))
                            _state.SaveRoutine(item);
                        else return "Routine requires a name and instructions.";
                    }
                    break;
                case "deleteRoutine":
                    if (root.TryGetProperty("id", out var rid) && rid.ValueKind == JsonValueKind.String)
                        _state.DeleteRoutine(rid.GetString() ?? "");
                    break;
                case "runRoutine":
                    if (root.TryGetProperty("routine", out var rrEl) && rrEl.ValueKind == JsonValueKind.Object)
                    {
                        var item = JsonSerializer.Deserialize<RoutineRecord>(rrEl.GetRawText(), JsonOpts);
                        if (item != null && !string.IsNullOrWhiteSpace(item.Prompt))
                        {
                            _state.SpeedPreset = item.Preset;
                            _state.Mode = InputModeExt.Parse(item.Mode);
                            _state.Ask(item.Prompt);
                        }
                    }
                    break;
                case "testVoice":
                    _state.PlayTestReply();
                    break;
                case "copyDiagnostics":
                    try { System.Windows.Clipboard.SetText(_state.BuildDiagnosticReport()); }
                    catch (Exception ex) { return $"Could not copy diagnostics: {ex.Message}"; }
                    break;
                case "openOnboarding":
                    _state.RunOnboardingRequested?.Invoke();
                    break;
                case "update":
                    var prevProv = _state.Provider;
                    var prevModel = _state.Model;
                    if (root.TryGetProperty("provider", out var pr) && pr.ValueKind == JsonValueKind.String && pr.GetString() is { Length: > 0 } pn) _state.Provider = pn;
                    if (root.TryGetProperty("model", out var mo) && mo.ValueKind == JsonValueKind.String && mo.GetString() is { } mn) _state.Model = mn;
                    if (root.TryGetProperty("preset", out var ps) && ps.ValueKind == JsonValueKind.String && ps.GetString() is { } psn) _state.SpeedPreset = psn;
                    if (root.TryGetProperty("mode", out var md) && md.ValueKind == JsonValueKind.String && md.GetString() is { } mdn) _state.Mode = InputModeExt.Parse(mdn);
                    if (root.TryGetProperty("speechModel", out var sm) && sm.ValueKind == JsonValueKind.String) _state.SpeechModel = sm.GetString() ?? "";
                    if (root.TryGetProperty("voiceLocal", out var vl) && vl.ValueKind is JsonValueKind.True or JsonValueKind.False) _state.VoiceLocal = vl.GetBoolean();
                    if (root.TryGetProperty("voiceLanguage", out var vg) && vg.ValueKind == JsonValueKind.String) _state.VoiceLanguage = vg.GetString() ?? "";
                    if (root.TryGetProperty("voiceOn", out var vo) && vo.ValueKind is JsonValueKind.True or JsonValueKind.False) _state.VoiceOn = vo.GetBoolean();
                    if (root.TryGetProperty("confirmRisky", out var cr) && cr.ValueKind is JsonValueKind.True or JsonValueKind.False) _state.ConfirmRisky = cr.GetBoolean();
                    if (root.TryGetProperty("driveConsent", out var dc) && dc.ValueKind is JsonValueKind.True or JsonValueKind.False) _state.DriveConsent = dc.GetBoolean();
                    if (root.TryGetProperty("showBuddy", out var sb) && sb.ValueKind is JsonValueKind.True or JsonValueKind.False) _state.ShowBuddy = sb.GetBoolean();
                    if (root.TryGetProperty("followCursor", out var fc) && fc.ValueKind is JsonValueKind.True or JsonValueKind.False) _state.FollowCursor = fc.GetBoolean();
                    if (root.TryGetProperty("cursorSkin", out var cs) && cs.ValueKind == JsonValueKind.String) _state.CursorSkin = CursorSkinKindExt.Parse(cs.GetString());
                    if (root.TryGetProperty("smoothCursor", out var sc) && sc.ValueKind is JsonValueKind.True or JsonValueKind.False) _state.SmoothCursor = sc.GetBoolean();
                    if (root.TryGetProperty("cursorSpeed", out var csp) && csp.ValueKind == JsonValueKind.String)
                    {
                        _state.CursorSpeed = (csp.GetString() ?? "").ToLowerInvariant() switch
                        {
                            "slow" => CursorSpeed.Slow,
                            "fast" => CursorSpeed.Fast,
                            _ => CursorSpeed.Normal
                        };
                    }
                    if (root.TryGetProperty("drawingOn", out var dw) && dw.ValueKind is JsonValueKind.True or JsonValueKind.False) _state.DrawingOn = dw.GetBoolean();
                    if (root.TryGetProperty("memoryEnabled", out var me) && me.ValueKind is JsonValueKind.True or JsonValueKind.False) _state.MemoryEnabled = me.GetBoolean();
                    if (root.TryGetProperty("appNotesEnabled", out var an) && an.ValueKind is JsonValueKind.True or JsonValueKind.False) _state.AppNotesEnabled = an.GetBoolean();
                    if (!string.Equals(prevProv, _state.Provider, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(prevModel, _state.Model, StringComparison.Ordinal))
                    {
                        _ = _state.RestartBrainIfRunningAsync();
                    }
                    break;
            }
            return null;
        }
        catch (Exception ex)
        {
            App.LogCrash("ControlCenterAction", ex);
            return ex.Message;
        }
    }

    private static string MimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "application/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".woff2" => "font/woff2",
        ".json" => "application/json; charset=utf-8",
        ".ico" => "image/x-icon",
        _ => "application/octet-stream"
    };

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); _listener?.Close(); } catch { }
    }
}
