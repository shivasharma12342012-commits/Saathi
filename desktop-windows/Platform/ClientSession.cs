using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Saathi.Windows.Core;

namespace Saathi.Windows.Platform;

public sealed class SessionConfig
{
    public string BrainUrl { get; set; } = Protocol.DefaultBrainUrl;
    public InputMode Mode { get; set; } = InputMode.Background;
    public bool DriveConsent { get; set; } = false;
    public string? OwnerToken { get; set; }
    public string? TargetApp { get; set; }
    public CaptureMode CaptureMode { get; set; } = CaptureMode.Screen;
    public bool Confirmations { get; set; } = true;
    public double ConfirmCountdown { get; set; } = 10.0;
    public bool AppNotes { get; set; } = true;
    public bool DrawingsVisible { get; set; } = true;
    public int MaxFrameWidth { get; set; } = 1920;
    public bool BlankFrames { get; set; } = false;
    public bool SpeakLive { get; set; } = false;
    public bool SmoothCursor { get; set; } = true;
    public CursorSpeed CursorSpeed { get; set; } = CursorSpeed.Normal;
    public bool IsPrivate => CaptureMode.GuardsFrames(TargetApp);
}

public sealed class ClientSession : IDisposable
{
    public SessionConfig Config { get; }
    public string? SessionId { get; private set; }
    public SessionCreated? Created { get; private set; }
    public bool Connected { get; private set; }
    public bool Stopped { get; private set; }
    public TargetBinding? BoundTarget { get; private set; }

    private ClientWebSocket? _ws;
    private CancellationTokenSource? _cts;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ScreenCapture _capture = new();
    private readonly UiAutomationBackend _ax = new();
    private readonly InputExecutor _executor;
    private readonly VoicePlayer _voiceOut = new();
    private readonly SeenCommands _seenCmds = new();
    private readonly Dictionary<uint, (DisplayInfo Display, double[] Region, int W, int H)> _frameMap = [];
    private (DisplayInfo Display, double[] Region, int W, int H)? _latestFrame;
    private string? _expectedBrainProof;
    private bool _brainVerified;
    private uint _frameSeq;
    private uint _audioSeq;
    private long _lastAxTick;
    private static readonly uint SelfPid = Win32.GetCurrentProcessId();
    private string? _lastCmdId;
    private string? _lastFrontmost;
    private List<string> _lastHeld = [];
    private long _userInputBaseline;
    private bool _busy;
    private ISpeechEngine? _speaker;
    private readonly Func<long> _userInputCount;

    public event Action<SessionCreated>? OnConnected;
    public event Action<string>? OnDisconnected;
    public event Action<LabelUpdated>? OnLabel;
    public event Action<TaskUpdated>? OnTask;
    public event Action<ClockReport>? OnClock;
    public event Action<string>? OnSay;
    public event Action<ErrorEvent>? OnError;
    public event Action<WireCommand, ExecOutcome>? OnCommandDone;
    public event Action<SafetyEvent, bool>? OnSafety;
    public event Action<ConfirmRequest>? OnConfirmRequest;
    public event Action<InkDraw>? OnInkDraw;
    public event Action<LiveState>? OnLiveState;
    public event Action<LiveTranscript>? OnLiveTranscript;
    public event Action<LiveActivity>? OnLiveActivity;
    public event Action<DrawSpec, Rect?, string?>? OnDrawCommand;
    public event Action? OnClearDraw;
    public event Action<double, double, string>? OnPointAt;
    public event Action<CursorVisualEvent>? OnCursorVisual;
    public event Action<string>? OnLog;

    private double NowTs => _clock.Elapsed.TotalSeconds;
    private bool MayTalk => _brainVerified || string.IsNullOrEmpty(Config.OwnerToken);

    public ClientSession(SessionConfig config, Func<long>? userInputCount = null)
    {
        Config = config;
        _executor = new InputExecutor(_ax)
        {
            SmoothCursor = config.SmoothCursor,
            CursorSpeed = config.CursorSpeed
        };
        _executor.OnCursorVisual += ev => OnCursorVisual?.Invoke(ev);
        _userInputCount = userInputCount ?? (() => 0);
    }

    public void UpdateCursorOptions(bool smoothCursor, CursorSpeed speed)
    {
        Config.SmoothCursor = smoothCursor;
        Config.CursorSpeed = speed;
        _executor.SmoothCursor = smoothCursor;
        _executor.CursorSpeed = speed;
    }

    public void SetSpeaker(ISpeechEngine? speaker)
    {
        _speaker?.Stop();
        _speaker = speaker;
    }

    public async Task ConnectAsync(CancellationToken outerCt = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        var ct = _cts.Token;
        Stopped = false;
        _seenCmds.Clear();

        if (Config.IsPrivate && !Config.BlankFrames)
        {
            BoundTarget = WindowList.FindTarget(Config.TargetApp!);
            if (BoundTarget == null)
            {
                OnDisconnected?.Invoke($"Private mode: no visible window found for \"{Config.TargetApp}\".");
                return;
            }
        }

        _ws = new ClientWebSocket();
        if (BrainLaunch.LocalEndpoint(Config.BrainUrl) != null)
            _ws.Options.Proxy = null; // never send loopback brain traffic through a system proxy
        try
        {
            await _ws.ConnectAsync(new Uri(Config.BrainUrl), ct);
        }
        catch (Exception ex)
        {
            var detail = ex.InnerException != null ? $"{ex.Message} ({ex.InnerException.Message})" : ex.Message;
            OnDisconnected?.Invoke($"Cannot reach brain at {Config.BrainUrl}: {detail}");
            return;
        }

        var displays = Config.BlankFrames
            ? [new DisplayInfo { Id = 1, WidthPt = 1280, HeightPt = 720, Scale = 1, Origin = [0, 0], Left = 0, Top = 0, WidthPx = 1280, HeightPx = 720, IsPrimary = true }]
            : _capture.ListDisplays();

        string? nonce = null;
        string? proof = null;
        if (!string.IsNullOrEmpty(Config.OwnerToken))
        {
            nonce = BrainLaunch.NewNonce();
            proof = BrainLaunch.OwnerProof(Config.OwnerToken, BrainLaunch.OwnerAppRole, nonce);
            _expectedBrainProof = BrainLaunch.OwnerProof(Config.OwnerToken, BrainLaunch.OwnerBrainRole, nonce);
        }

        var create = new SessionCreate
        {
            Client = Protocol.ClientName,
            Displays = displays,
            Modes = ["dry-run", "background", "drive", "guide"],
            Mode = Config.Mode.ToWire(),
            InputBackend = Config.Mode == InputMode.DryRun ? "dry-run" : "win32",
            TargetApp = Config.TargetApp,
            Capabilities = Config.DrawingsVisible
                ? [.. Protocol.DefaultCapabilities]
                : Protocol.DefaultCapabilities.Where(c => c != "draw.visible").ToList(),
            DriveConsent = Config.DriveConsent,
            Capture = Config.CaptureMode.ToWire(),
            Confirmations = Config.Confirmations,
            Platform = Protocol.Platform,
            AppNotes = Config.AppNotes,
            OwnerNonce = nonce,
            OwnerProof = proof
        };

        await SendEventAsync("session.create", create, ct);

        _ = Task.Run(() => ReceiveLoopAsync(ct), ct);
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buf = new byte[64 * 1024];
        using var ms = new System.IO.MemoryStream();
        try
        {
            while (_ws is { State: WebSocketState.Open } && !ct.IsCancellationRequested)
            {
                ms.SetLength(0);
                WebSocketReceiveResult res;
                do
                {
                    res = await _ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
                    if (res.MessageType == WebSocketMessageType.Close)
                    {
                        Disconnect("Brain closed the connection.");
                        return;
                    }
                    ms.Write(buf, 0, res.Count);
                } while (!res.EndOfMessage);

                if (res.MessageType == WebSocketMessageType.Binary)
                {
                    if (!MayTalk) continue;
                    if (MediaFrame.TryDecode(ms.ToArray(), out var mf) && mf.Kind == MediaKind.Voice && Config.SpeakLive)
                        _voiceOut.Play(mf.Payload);
                }
                else if (res.MessageType == WebSocketMessageType.Text)
                {
                    var text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                    await HandleTextMessageAsync(text, ct);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Disconnect($"Connection lost: {ex.Message}");
        }
    }

    private async Task HandleTextMessageAsync(string json, CancellationToken ct)
    {
        (string Type, string? Id, string? Session, double Ts, JsonElement Data)? env;
        try { env = Protocol.DecodeEnvelope(json); }
        catch (Exception ex) { OnLog?.Invoke($"bad JSON from brain: {ex.Message}"); return; }
        if (env == null) return;
        var (type, _, session, _, data) = env.Value;

        if (type == "session.created")
        {
            var created = data.Deserialize<SessionCreated>(Protocol.JsonOptions);
            if (created == null) return;
            if (!string.IsNullOrEmpty(Config.OwnerToken))
            {
                if (!BrainLaunch.ProofsMatch(created.OwnerProof, _expectedBrainProof))
                {
                    Disconnect("Brain verification failed (owner proof mismatch).");
                    return;
                }
                _brainVerified = true;
            }
            SessionId = created.Session ?? session;
            Created = created;
            Connected = true;
            OnConnected?.Invoke(created);
            _ = Task.Run(() => CaptureLoopAsync(ct), ct);
            _ = Task.Run(() => StateLoopAsync(ct), ct);
            return;
        }

        if (type == "error")
        {
            var err = data.Deserialize<ErrorEvent>(Protocol.JsonOptions);
            if (err != null) OnError?.Invoke(err);
            return;
        }

        // Ignore everything else until mutual owner verification completes.
        if (!MayTalk) return;

        try
        {
            switch (type)
            {
                case "computer.label.updated":
                    var lbl = data.Deserialize<LabelUpdated>(Protocol.JsonOptions);
                    if (lbl != null)
                    {
                        if (lbl.Label is "Listening" or "Paused") ReleaseAllHeld();
                        OnLabel?.Invoke(lbl);
                    }
                    break;

                case "task.updated":
                    var task = data.Deserialize<TaskUpdated>(Protocol.JsonOptions);
                    if (task != null) OnTask?.Invoke(task);
                    break;

                case "clock.report":
                    var clk = data.Deserialize<ClockReport>(Protocol.JsonOptions);
                    if (clk != null) OnClock?.Invoke(clk);
                    break;

                case "say":
                    var say = data.Deserialize<SayEvent>(Protocol.JsonOptions);
                    if (say != null)
                    {
                        _speaker?.Speak(say.Text);
                        OnSay?.Invoke(say.Text);
                    }
                    break;

                case "confirm.request":
                    var req = data.Deserialize<ConfirmRequest>(Protocol.JsonOptions);
                    if (req != null) OnConfirmRequest?.Invoke(req);
                    break;

                case "ink.draw":
                    var ink = data.Deserialize<InkDraw>(Protocol.JsonOptions);
                    if (ink != null) OnInkDraw?.Invoke(ink);
                    break;

                case "computer.safety.started":
                    var ss = data.Deserialize<SafetyEvent>(Protocol.JsonOptions);
                    if (ss != null) OnSafety?.Invoke(ss, false);
                    break;

                case "computer.safety.finished":
                    var sf = data.Deserialize<SafetyEvent>(Protocol.JsonOptions);
                    if (sf != null) OnSafety?.Invoke(sf, true);
                    break;

                case "live.state":
                    var ls = data.Deserialize<LiveState>(Protocol.JsonOptions);
                    if (ls != null) OnLiveState?.Invoke(ls);
                    break;

                case "live.transcript":
                    var lt = data.Deserialize<LiveTranscript>(Protocol.JsonOptions);
                    if (lt != null) OnLiveTranscript?.Invoke(lt);
                    break;

                case "live.activity":
                    var la = data.Deserialize<LiveActivity>(Protocol.JsonOptions);
                    if (la != null)
                    {
                        if (la.Interrupted == true) _voiceOut.Flush();
                        OnLiveActivity?.Invoke(la);
                    }
                    break;

                case "ax.query":
                    var aq = data.Deserialize<AxQuery>(Protocol.JsonOptions);
                    if (aq != null) await HandleAxQueryAsync(aq, ct);
                    break;

                case "computer.commands":
                    var ce = data.Deserialize<CommandsEvent>(Protocol.JsonOptions);
                    if (ce != null) _ = Task.Run(() => RunCommandsAsync(ce, ct), ct);
                    break;
            }
        }
        catch (Exception ex)
        {
            OnLog?.Invoke($"message '{type}' ignored: {ex.Message}");
        }
    }

    private async Task CaptureLoopAsync(CancellationToken ct)
    {
        bool first = true;
        while (Connected && !ct.IsCancellationRequested)
        {
            try
            {
                if (Config.BlankFrames)
                {
                    if (first)
                    {
                        var blank = ScreenCapture.MakeBlankFrame(1280, 720, NowTs);
                        await SendFrameAsync(blank, null, ct);
                        first = false;
                    }
                    await Task.Delay(500, ct);
                    continue;
                }

                var displays = _capture.ListDisplays();
                if (displays.Count == 0) { await Task.Delay(500, ct); continue; }
                var display = _capture.PickDisplay(displays, BoundTarget);
                var pwRects = _ax.GetPasswordRects(BoundTarget);
                double capturedTs = NowTs;
                var frame = _capture.Grab(display, BoundTarget, Config.MaxFrameWidth, capturedTs, pwRects, forceSend: first);
                if (frame != null)
                {
                    await SendFrameAsync(frame, display, ct);
                    // Publish AX element table bound to this frame (both Private mode and active foreground app in Screen mode).
                    var nowTick = Environment.TickCount64;
                    if (Config.IsPrivate || nowTick - _lastAxTick >= 1200)
                    {
                        _lastAxTick = nowTick;
                        await SendAxElementsAsync(frame, _frameSeq, ct);
                    }
                    first = false;
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { OnLog?.Invoke($"capture error: {ex.Message}"); }

            await Task.Delay(350, ct);
        }
    }

    private async Task SendFrameAsync(CapturedFrame frame, DisplayInfo? display, CancellationToken ct)
    {
        uint seq = Interlocked.Increment(ref _frameSeq);
        var displayInfo = display
            ?? new DisplayInfo { Id = frame.DisplayId, Left = (int)frame.Region[0], Top = (int)frame.Region[1], WidthPx = (int)frame.Region[2], HeightPx = (int)frame.Region[3], WidthPt = frame.Width, HeightPt = frame.Height };

        lock (_frameMap)
        {
            _frameMap[seq] = (displayInfo, frame.Region, frame.Width, frame.Height);
            _latestFrame = _frameMap[seq];
            while (_frameMap.Count > 24)
            {
                var oldest = _frameMap.Keys.Min();
                _frameMap.Remove(oldest);
            }
        }

        var meta = new FrameMeta
        {
            Seq = seq,
            Width = frame.Width,
            Height = frame.Height,
            Display = frame.DisplayId,
            Scale = 1.0,
            ChangedRect = frame.ChangedRect,
            Region = frame.Region,
            Windows = frame.WindowCount,
            Captured = frame.CapturedTs
        };
        await SendEventAsync("media.frame.meta", meta, ct);
        var mf = new MediaFrame(MediaKind.Jpeg, NowTs, seq, frame.Jpeg);
        await SendBinaryAsync(mf.Encode(), ct);
    }

    private async Task SendAxElementsAsync(CapturedFrame frame, uint frameSeq, CancellationToken ct)
    {
        try
        {
            var axTarget = BoundTarget ?? WindowList.ForegroundNonSelfTarget(SelfPid);
            if (axTarget == null) return;
            var snap = _ax.ReadTree(axTarget, frame.Region, frame.Width, frame.Height, storeTable: true);
            var payload = new AxElements
            {
                Table = snap.TableId,
                FrameSeq = frameSeq,
                Frame = snap.Frame,
                Elements = snap.Elements,
                Truncated = snap.Truncated
            };
            await SendEventAsync("ax.elements", payload, ct);
        }
        catch (Exception ex) { OnLog?.Invoke($"ax.elements error: {ex.Message}"); }
    }

    private async Task HandleAxQueryAsync(AxQuery query, CancellationToken ct)
    {
        try
        {
            var frame = _latestFrame;
            double[] region = frame?.Region ?? [0, 0, 1920, 1080];
            int fw = frame?.W ?? 1920, fh = frame?.H ?? 1080;
            var axTarget = BoundTarget ?? WindowList.ForegroundNonSelfTarget(SelfPid);
            if (axTarget == null) return;
            var snap = _ax.ReadTree(axTarget, region, fw, fh, storeTable: true);
            var result = new AxResult
            {
                QueryId = query.QueryId,
                App = snap.AppName,
                Elements = snap.Elements,
                Windows = snap.Windows,
                Frame = snap.Frame
            };
            await SendEventAsync("ax.result", result, ct);
        }
        catch (Exception ex) { OnLog?.Invoke($"ax.query error: {ex.Message}"); }
    }

    private async Task StateLoopAsync(CancellationToken ct)
    {
        while (Connected && !ct.IsCancellationRequested)
        {
            try
            {
                var (px, py) = Config.BlankFrames ? (0.0, 0.0) : ScreenCapture.CursorPosition();
                var front = Config.BlankFrames ? null : WindowList.ForegroundAppName(BoundTarget);
                var held = _executor.HeldNames;
                if (front != _lastFrontmost || !held.SequenceEqual(_lastHeld))
                {
                    _lastFrontmost = front;
                    _lastHeld = held;
                    var focus = Config.BlankFrames ? null : _ax.ReadFocus(BoundTarget, _lastCmdId);
                    await SendEventAsync("client.state", new ClientState
                    {
                        Held = held,
                        FrontmostApp = front,
                        Pointer = new PointerState { X = px, Y = py },
                        DriveConsent = Config.DriveConsent,
                        AxFocus = focus
                    }, ct);
                }
            }
            catch (OperationCanceledException) { break; }
            catch { }
            await Task.Delay(500, ct);
        }
    }

    private async Task RunCommandsAsync(CommandsEvent ev, CancellationToken ct)
    {
        if (Stopped) return;
        _busy = true;
        _userInputBaseline = _userInputCount();
        var results = new List<CommandResult>();
        try
        {
            foreach (var wc in ev.Cmds)
            {
                if (Stopped || ct.IsCancellationRequested) break;
                if (!_seenCmds.TryAdd(wc.CmdId)) continue;

                var frameInfo = LookupFrame(wc.FrameSeq ?? ev.FrameSeq);
                double[] region = frameInfo?.Region ?? [0, 0, 1280, 720];
                int fw = frameInfo?.W ?? 1280, fh = frameInfo?.H ?? 720;

                var parsed = CommandParser.Parse(wc.Line, fw, fh);
                if (parsed?.Command == null)
                {
                    var badOutcome = new ExecOutcome(false, "noop", parsed?.Error ?? "bad_command");
                    results.Add(ToWireResult(wc.CmdId, badOutcome));
                    OnCommandDone?.Invoke(wc, badOutcome);
                    continue;
                }

                var cmd = parsed.Command;
                var mode = InputModeExt.Parse(wc.Mode ?? Config.Mode.ToWire());
                if (mode == InputMode.Drive && !Config.DriveConsent)
                {
                    var denied = new ExecOutcome(false, "noop", "Drive mode requires consent in Settings > Safety.");
                    results.Add(ToWireResult(wc.CmdId, denied));
                    OnCommandDone?.Invoke(wc, denied);
                    continue;
                }

                // Visual overlays (draw / point / clear)
                if (cmd is ClearInkCmd)
                {
                    OnClearDraw?.Invoke();
                }
                else if (cmd is DrawCmd dc)
                {
                    Rect? elRect = dc.Spec.Element.HasValue ? ScreenRectForElement(dc.Spec.Element.Value, region, fw, fh) : null;
                    OnDrawCommand?.Invoke(dc.Spec, elRect, wc.CmdId);
                }
                else if (cmd is PointAtCmd pt)
                {
                    var sx = region[0] + (double)pt.X / Math.Max(1, fw) * region[2];
                    var sy = region[1] + (double)pt.Y / Math.Max(1, fh) * region[3];
                    OnPointAt?.Invoke(sx, sy, pt.Label);
                }
                else if (cmd is PointElementCmd pe)
                {
                    var er = ScreenRectForElement(pe.N, region, fw, fh);
                    if (er is { } r) OnPointAt?.Invoke(r.Left + r.Width / 2, r.Top + r.Height / 2, pe.Label);
                }
                else if (cmd.Point is { } cp)
                {
                    var sx = region[0] + (double)cp.X / Math.Max(1, fw) * region[2];
                    var sy = region[1] + (double)cp.Y / Math.Max(1, fh) * region[3];
                    OnPointAt?.Invoke(sx, sy, "");
                }

                bool AbortCheck() => Stopped || (mode == InputMode.Drive && _userInputCount() != _userInputBaseline);
                var outcome = _executor.Execute(
                    cmd, mode, BoundTarget, region, fw, fh, wc.Image,
                    Config.DriveConsent, AbortCheck, _userInputCount, ct);
                _lastCmdId = wc.CmdId;
                results.Add(ToWireResult(wc.CmdId, outcome));
                OnCommandDone?.Invoke(wc, outcome);
            }
        }
        finally
        {
            _busy = false;
        }

        if (results.Count > 0 && Connected)
            await SendEventAsync("computer.command.results", new { results }, ct);
    }

    private Rect? ScreenRectForElement(int n, double[] region, int fw, int fh)
    {
        var el = _ax.LookupElement(n);
        if (el == null) return null;
        return new Rect(
            region[0] + (double)el.X / Math.Max(1, fw) * region[2],
            region[1] + (double)el.Y / Math.Max(1, fh) * region[3],
            (double)el.W / Math.Max(1, fw) * region[2],
            (double)el.H / Math.Max(1, fh) * region[3]);
    }

    private (DisplayInfo Display, double[] Region, int W, int H)? LookupFrame(uint? seq)
    {
        lock (_frameMap)
        {
            if (seq.HasValue && _frameMap.TryGetValue(seq.Value, out var f)) return f;
            return _latestFrame;
        }
    }

    private CommandResult ToWireResult(string cmdId, ExecOutcome o)
    {
        var obs = new Dictionary<string, object?> { ["via"] = o.Via };
        if (o.Planned != null) obs["planned"] = o.Planned;
        return new CommandResult { CmdId = cmdId, Ok = o.Ok, At = NowTs, Error = o.Error, Observed = obs };
    }

    public async Task SendTextAsync(string text, bool replay = false, bool spoken = false)
    {
        if (!Connected || !MayTalk) return;
        Stopped = false;
        await SendEventAsync("input.text.append", new InputTextAppend
        {
            Text = text,
            Replay = replay ? true : null,
            Spoken = spoken ? true : null
        }, _cts?.Token ?? CancellationToken.None);
    }

    public async Task SendAudioChunkAsync(byte[] pcm16)
    {
        if (!Connected || !MayTalk || pcm16.Length == 0) return;
        uint seq = Interlocked.Increment(ref _audioSeq);
        var mf = new MediaFrame(MediaKind.Pcm16, NowTs, seq, pcm16);
        await SendBinaryAsync(mf.Encode(), _cts?.Token ?? CancellationToken.None);
    }

    public async Task SendAudioEndAsync()
    {
        if (!Connected || !MayTalk) return;
        await SendEventAsync("input.audio.end", new { }, _cts?.Token ?? CancellationToken.None);
    }

    public async Task SendConfirmReplyAsync(string confirmId, bool approved)
    {
        if (!Connected || !MayTalk) return;
        await SendEventAsync("confirm.reply", new ConfirmReply { ConfirmId = confirmId, Approved = approved }, _cts?.Token ?? CancellationToken.None);
    }

    public async Task SendMemoryAsync(string text)
    {
        if (!Connected || !MayTalk) return;
        await SendEventAsync("memory.set", new MemorySet { Text = text }, _cts?.Token ?? CancellationToken.None);
    }

    public async Task SendAnswerInsertAsync(string text)
    {
        if (!Connected || !MayTalk) return;
        await SendEventAsync("answer.insert", new AnswerInsert { Text = text }, _cts?.Token ?? CancellationToken.None);
    }

    public async Task SendLiveStartAsync(string? provider, bool speak)
    {
        if (!Connected || !MayTalk) return;
        await SendEventAsync("live.start", new LiveStart { Provider = provider, Speak = speak }, _cts?.Token ?? CancellationToken.None);
    }

    public async Task SendLiveStopAsync()
    {
        if (!Connected || !MayTalk) return;
        _voiceOut.Flush();
        await SendEventAsync("live.stop", new { }, _cts?.Token ?? CancellationToken.None);
    }

    public async Task SendDrawEventAsync(string kind, List<string>? ids = null, string by = "user")
    {
        if (!Connected || !MayTalk) return;
        await SendEventAsync("draw.event", new DrawEvent { Kind = kind, Ids = ids, By = by }, _cts?.Token ?? CancellationToken.None);
    }

    public void StopAndNack(string scope = "escape")
    {
        if (scope == "user-input" && (Config.Mode is InputMode.Background or InputMode.Guide || (!_busy && !_executor.HasHeld)))
            return;
        Stopped = true;
        _speaker?.Stop();
        _voiceOut.Flush();
        var released = _executor.ReleaseAll();
        _ = SendEventAsync("computer.input.nack", new InputNack
        {
            Scope = scope,
            CmdIds = _lastCmdId != null ? [_lastCmdId] : [],
            Released = released
        }, CancellationToken.None);
    }

    public List<string> ReleaseAllHeld() => _executor.ReleaseAll();

    private async Task SendEventAsync(string type, object data, CancellationToken ct)
    {
        var ws = _ws;
        if (ws is not { State: WebSocketState.Open } || Stopped) return;
        var json = Protocol.EncodeEnvelope(type, SessionId, NowTs, data);
        var bytes = Encoding.UTF8.GetBytes(json);
        bool locked = false;
        try
        {
            await _sendLock.WaitAsync(ct);
            locked = true;
            if (ws.State == WebSocketState.Open)
                await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { OnLog?.Invoke($"send '{type}' failed: {ex.Message}"); }
        finally { if (locked) try { _sendLock.Release(); } catch (ObjectDisposedException) { } }
    }

    private async Task SendBinaryAsync(byte[] payload, CancellationToken ct)
    {
        var ws = _ws;
        if (ws is not { State: WebSocketState.Open } || Stopped) return;
        bool locked = false;
        try
        {
            await _sendLock.WaitAsync(ct);
            locked = true;
            if (ws.State == WebSocketState.Open)
                await ws.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Binary, true, ct);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { OnLog?.Invoke($"send binary failed: {ex.Message}"); }
        finally { if (locked) try { _sendLock.Release(); } catch (ObjectDisposedException) { } }
    }

    private void Disconnect(string reason)
    {
        if (!Connected && _ws == null) return;
        Connected = false;
        _executor.ReleaseAll();
        _speaker?.Stop();
        _voiceOut.Flush();
        OnDisconnected?.Invoke(reason);
    }

    public void Dispose()
    {
        Stopped = true;
        Connected = false;
        _executor.ReleaseAll();
        try { _cts?.Cancel(); } catch { }
        try { _ws?.Dispose(); } catch { }
        _ws = null;
        _voiceOut.Dispose();
        _speaker?.Stop();
        _sendLock.Dispose();
        _cts?.Dispose();
    }
}
