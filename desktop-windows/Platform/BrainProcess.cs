using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using Saathi.Windows.Core;

namespace Saathi.Windows.Platform;

/// <summary>
/// Manages the local Python brain subprocess:
/// - Finds .venv\Scripts\python.exe (or bundled brain\python\python.exe / uv).
/// - Generates a fresh 32-byte random owner token for mutual HMAC-SHA256 verification.
/// - Passes only Credential Manager keys relevant to the selected provider/Live/OpenAI.
/// - Keeps stdin pipe open so SAATHI_EXIT_WITH_APP=1 terminates the brain if the app crashes.
/// - Moves to the next free loopback port if another program holds the requested port.
/// - Captures output to %LOCALAPPDATA%\Saathi\Logs\brain.log.
/// </summary>
public sealed class BrainProcess : IDisposable
{
    private Process? _proc;
    private StreamWriter? _logWriter;
    private readonly object _gate = new();
    private readonly Queue<string> _tailLines = new();
    private const int MaxTailLines = 120;

    public bool IsRunning => _proc is { HasExited: false };
    public string? OwnerToken { get; private set; }
    public int Port { get; private set; }
    public string? BrainUrl { get; private set; }
    public string? LastLogPath { get; private set; }
    public int KeyFingerprint { get; private set; }
    public string? StartedSpec { get; private set; }

    public string LogTail
    {
        get
        {
            lock (_gate) return string.Join("\n", _tailLines);
        }
    }

    public static bool IsPortOpen(string host, int port, int timeoutMs = 250)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            return client.ConnectAsync(host, port, cts.Token).AsTask().Wait(timeoutMs + 50) && client.Connected;
        }
        catch { return false; }
    }

    public static int FindFreePort(string host, int preferredPort, int maxAttempts = 25)
    {
        var ip = IPAddress.TryParse(host, out var parsed) ? parsed : IPAddress.Loopback;
        for (int i = 0; i < maxAttempts; i++)
        {
            int p = preferredPort + i;
            if (p > 65535) break;
            if (IsPortOpen(host, p, 120)) continue;
            try
            {
                var l = new TcpListener(ip, p);
                l.Start();
                l.Stop();
                return p;
            }
            catch { }
        }
        try
        {
            var ephemeral = new TcpListener(ip, 0);
            ephemeral.Start();
            int assigned = ((IPEndPoint)ephemeral.LocalEndpoint).Port;
            ephemeral.Stop();
            return assigned;
        }
        catch
        {
            return preferredPort;
        }
    }

    public async Task<(bool Ok, string Url, string? Error)> StartAsync(
        string requestedUrl,
        string providerSpec,
        IDictionary<string, string> keys,
        string[]? extraArgs = null,
        CancellationToken ct = default)
    {
        Stop();
        var endpoint = BrainLaunch.LocalEndpoint(requestedUrl);
        if (endpoint == null)
            return (false, requestedUrl, "Auto-start works only for local loopback URLs.");

        var (host, reqPort) = endpoint.Value;
        int port = FindFreePort(host, reqPort);
        var cmd = BrainLaunch.FindCommand(host, port, providerSpec, extraArgs);
        if (cmd == null)
            return (false, requestedUrl, "Saathi could not find its Python brain (.venv\\Scripts\\python.exe).");

        var token = BrainLaunch.NewOwnerToken();
        var baseEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string k && entry.Value is string v)
                baseEnv[k] = v;
        }
        var childEnv = BrainLaunch.ChildEnvironment(baseEnv, keys, token);

        Directory.CreateDirectory(SettingsStore.LogsDir);
        var logPath = Path.Combine(SettingsStore.LogsDir, "brain.log");
        RotateLog(logPath);
        LastLogPath = logPath;

        var psi = new ProcessStartInfo
        {
            FileName = cmd.Executable,
            WorkingDirectory = cmd.WorkingDir ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in cmd.Arguments) psi.ArgumentList.Add(arg);
        psi.Environment.Clear();
        foreach (var kv in childEnv) psi.Environment[kv.Key] = kv.Value;

        lock (_gate)
        {
            _tailLines.Clear();
            _logWriter = new StreamWriter(new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        }

        try
        {
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => RecordLine(e.Data);
            proc.ErrorDataReceived += (_, e) => RecordLine(e.Data);
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            _proc = proc;
            OwnerToken = token;
            Port = port;
            BrainUrl = $"ws://{host}:{port}/v1/session";
            StartedSpec = providerSpec;
            KeyFingerprint = ComputeFingerprint(keys);

            // Wait up to 30 s for the WebSocket port to accept connections.
            var deadline = Environment.TickCount64 + 30_000;
            while (Environment.TickCount64 < deadline && !ct.IsCancellationRequested)
            {
                if (proc.HasExited)
                {
                    var err = BrainLaunch.Explain(LogTail, port, cmd.Bundled);
                    Stop();
                    return (false, BrainUrl, err);
                }
                if (IsPortOpen(host, port, 200))
                    return (true, BrainUrl, null);
                await Task.Delay(150, ct);
            }

            if (proc.HasExited)
            {
                var err = BrainLaunch.Explain(LogTail, port, cmd.Bundled);
                Stop();
                return (false, BrainUrl, err);
            }
            Stop();
            return (false, BrainUrl, $"The brain did not start listening on port {port} within 30 seconds.");
        }
        catch (Exception ex)
        {
            Stop();
            return (false, requestedUrl, $"Could not start brain: {ex.Message}");
        }
    }

    private void RecordLine(string? line)
    {
        if (line == null) return;
        lock (_gate)
        {
            _tailLines.Enqueue(line);
            while (_tailLines.Count > MaxTailLines) _tailLines.Dequeue();
            try { _logWriter?.WriteLine(line); } catch { }
        }
    }

    private static void RotateLog(string logPath)
    {
        try
        {
            var prev = logPath + ".1";
            if (File.Exists(logPath))
            {
                if (File.Exists(prev)) File.Delete(prev);
                File.Move(logPath, prev);
            }
        }
        catch { }
    }

    public static int ComputeFingerprint(IDictionary<string, string> keys)
    {
        var hc = new HashCode();
        foreach (var kv in keys.Where(x => !string.IsNullOrEmpty(x.Value)).OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
        {
            hc.Add(kv.Key.ToUpperInvariant());
            hc.Add(kv.Value);
        }
        return hc.ToHashCode();
    }

    public void Stop()
    {
        Process? p;
        StreamWriter? lw;
        lock (_gate)
        {
            p = _proc;
            _proc = null;
            lw = _logWriter;
            _logWriter = null;
            OwnerToken = null;
            StartedSpec = null;
        }
        if (p != null)
        {
            try { p.StandardInput.Close(); } catch { }
            try
            {
                if (!p.WaitForExit(1500))
                    p.Kill(entireProcessTree: true);
            }
            catch { }
            try { p.Dispose(); } catch { }
        }
        try { lw?.Dispose(); } catch { }
    }

    public void Dispose() => Stop();
}
