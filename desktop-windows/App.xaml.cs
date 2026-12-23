using System.IO;
using System.Windows.Media.Imaging;
using Saathi.Windows.Core;
using Saathi.Windows.Platform;
using Saathi.Windows.UI;

namespace Saathi.Windows;

public partial class App : System.Windows.Application
{
    private AppState? _state;
    private TrayIconManager? _tray;
    private OverlayWindow? _overlay;
    private ConfirmWindow? _confirm;
    private PopoverWindow? _popover;
    private SettingsWindow? _settings;
    private HistoryWindow? _history;
    private OnboardingWindow? _onboarding;
    private DisclosureWindow? _disclosure;
    private ControlCenterServer? _controlCenter;
    private Mutex? _singleInstance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppTheme.Refresh();
        AppTheme.ApplyToResources(Resources);

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            LogCrash("Dispatcher", args.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                LogCrash("AppDomain", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            args.SetObserved();
            LogCrash("UnobservedTask", args.Exception);
        };

        var cliArgs = e.Args;
        if (cliArgs.Length >= 1 && cliArgs[0] == "--self-test")
        {
            int code = await RunSelfTestAsync(cliArgs.Length >= 2 ? cliArgs[1] : null);
            Shutdown(code);
            return;
        }
        if (cliArgs.Length >= 2 && cliArgs[0] == "--shot")
        {
            var which = cliArgs[1];
            var outPath = cliArgs.Length >= 3 ? cliArgs[2] : $"{which}.png";
            RenderShot(which, outPath);
            Shutdown(0);
            return;
        }

        _singleInstance = new Mutex(true, "Local\\SaathiWindowsDesktopApp", out bool createdNew);
        if (!createdNew)
        {
            System.Windows.MessageBox.Show("Saathi is already running in the system tray.", "Saathi", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        _state = new AppState();
        _overlay = new OverlayWindow();
        _confirm = new ConfirmWindow(_state);
        _popover = new PopoverWindow(_state);
        _tray = new TrayIconManager(_state);

        _state.OverlayUpdated = u => Dispatcher.BeginInvoke(() => _overlay.ApplyState(u));
        _state.DrawRequested = (spec, elRect, id) => Dispatcher.BeginInvoke(() => _overlay.ShowDraw(spec, elRect, id));
        _state.InkRequested = ink => Dispatcher.BeginInvoke(() => _overlay.ShowLegacyInk(ink));
        _state.ClearDrawRequested = () => Dispatcher.BeginInvoke(() => _overlay.ClearDrawings());
        _state.PointRequested = (x, y, label) => Dispatcher.BeginInvoke(() => _overlay.FlyTo(x, y, label));
        _state.CursorVisualRequested = ev => Dispatcher.BeginInvoke(() => _overlay.ApplyCursorVisual(ev));
        _state.ConfirmRequested = (req, secs) => Dispatcher.BeginInvoke(() => _confirm.Prompt(req, secs));
        _state.ConfirmDismissed = () => Dispatcher.BeginInvoke(() => _confirm.Dismiss());
        _state.TogglePopoverRequested = () => Dispatcher.BeginInvoke(() => _popover.ToggleNearTray());
        _state.OpenSettingsRequested = () => Dispatcher.BeginInvoke(OpenSettings);
        _state.OpenControlCenterRequested = () => Dispatcher.BeginInvoke(OpenControlCenter);
        _state.OpenHistoryRequested = () => Dispatcher.BeginInvoke(OpenHistory);
        _state.ShowDisclosureRequested = () => Dispatcher.BeginInvoke(OpenDisclosure);
        _state.RunOnboardingRequested = () => Dispatcher.BeginInvoke(OpenOnboarding);

        try { _overlay.Show(); }
        catch (Exception ex) { LogCrash("OverlayShow", ex); }
        try { _state.StartInputMonitor(); }
        catch (Exception ex) { LogCrash("InputMonitor", ex); }

        try { await _state.PickFirstModelAsync(); }
        catch (Exception ex) { LogCrash("PickFirstModel", ex); }
        if (!_state.Onboarded)
        {
            OpenOnboarding();
        }
        else if (_state.DisclosureAccepted)
        {
            _ = _state.ConnectAsync();
        }
        else
        {
            OpenDisclosure();
        }
    }

    private void OpenControlCenter()
    {
        if (_state == null) return;
        _controlCenter ??= new ControlCenterServer(_state);
        if (!_controlCenter.OpenInWindow())
            OpenSettings();
    }

    private void OpenSettings()
    {
        if (_state == null) return;
        if (_settings is { IsVisible: true }) { _settings.Activate(); return; }
        _settings = new SettingsWindow(_state);
        _settings.Closed += (_, _) => _settings = null;
        _settings.Show();
    }

    private void OpenHistory()
    {
        if (_state == null) return;
        if (_history is { IsVisible: true }) { _history.Activate(); return; }
        _history = new HistoryWindow(_state);
        _history.Closed += (_, _) => _history = null;
        _history.Show();
    }

    private void OpenDisclosure()
    {
        if (_state == null) return;
        if (_onboarding is { IsVisible: true }) return;
        if (_disclosure is { IsVisible: true }) { _disclosure.Activate(); return; }
        _disclosure = new DisclosureWindow(_state);
        _disclosure.Closed += (_, _) => _disclosure = null;
        _disclosure.Show();
    }

    private void OpenOnboarding()
    {
        if (_state == null) return;
        if (_onboarding is { IsVisible: true }) { _onboarding.Activate(); return; }
        _onboarding = new OnboardingWindow(_state);
        _onboarding.Closed += (_, _) => _onboarding = null;
        _onboarding.Show();
    }

    internal static void LogCrash(string scope, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.LogsDir);
            var msg = BrainLaunch.Redact(ex.ToString(), SecretStore.AllSecrets());
            File.AppendAllText(Path.Combine(SettingsStore.LogsDir, "app-errors.log"),
                $"[{DateTimeOffset.UtcNow:O}] [{scope}] {msg}\n\n");
        }
        catch { }
    }

    private void RenderShot(string which, string outPath)
    {
        var state = new AppState(isolated: true);
        state.Tasks.Add(new TaskRecord
        {
            Title = "Search for Jev in browser",
            State = "done",
            Mode = "dry-run",
            Steps =
            [
                new StepRecord { Id = "c1", Line = "click 412 230", Text = "Dry-run: click 412 230", Ok = true, See = 18, Send = 4, Think = 290, Act = 12, App = 30, Check = 85 },
                new StepRecord { Id = "c2", Line = "type \"Jev\"", Text = "Dry-run: type \"Jev\"", Ok = true, See = 15, Send = 3, Think = 240, Act = 14, App = 20, Check = 60 }
            ]
        });
        state.Answer = "Found Jev — ready to open the result.";
        Window win = which.ToLowerInvariant() switch
        {
            "popover" => new PopoverWindow(state) { KeepOpenForShots = true },
            "onboarding" => new OnboardingWindow(state),
            "settings" => new SettingsWindow(state),
            "history" => new HistoryWindow(state),
            "disclosure" => new DisclosureWindow(state),
            _ => new PopoverWindow(state) { KeepOpenForShots = true }
        };
        win.WindowStartupLocation = WindowStartupLocation.Manual;
        win.Left = -4000;
        win.Top = -4000;
        win.Show();
        win.UpdateLayout();
        Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);

        var w = Math.Max(1, (int)Math.Ceiling(win.ActualWidth));
        var h = Math.Max(1, (int)Math.Ceiling(win.ActualHeight));
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            if (win.Background != null && !win.AllowsTransparency)
                dc.DrawRectangle(win.Background, null, new Rect(0, 0, w, h));
            if (win.Content is FrameworkElement fe)
            {
                fe.Measure(new Size(w, h));
                fe.Arrange(new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(fe) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                    null, new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
            }
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        var dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using (var fs = File.Create(outPath)) enc.Save(fs);
        win.Close();
        state.Dispose();
    }

    private async Task<int> RunSelfTestAsync(string? logFile)
    {
        var lines = new List<string>();
        void Log(string s) { lines.Add(s); Console.WriteLine(s); }
        void Assert(bool cond, string msg)
        {
            if (!cond) throw new InvalidOperationException("ASSERT FAILED: " + msg);
            Log($"PASS: {msg}");
        }

        try
        {
            // 1. Binary media frame header (>BdI)
            var payload = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
            var mf = new MediaFrame(MediaKind.Jpeg, 12.5, 42, payload);
            var enc = mf.Encode();
            Assert(enc.Length == 13 + 4 && enc[0] == 1 && enc[12] == 42, "MediaFrame >BdI encode");
            Assert(MediaFrame.TryDecode(enc, out var dec) && dec.Kind == MediaKind.Jpeg && Math.Abs(dec.Ts - 12.5) < 1e-9 && dec.Seq == 42, "MediaFrame >BdI decode");

            // 2. Command & Draw parsers
            var c1 = CommandParser.Parse("click 100 200 right x2", 1920, 1080);
            Assert(c1?.Command is ClickCmd { X: 100, Y: 200, Button: MouseButton.Right, Count: 2 }, "CommandParser click");
            var c2 = CommandParser.Parse("press ctrl+shift+t");
            Assert(c2?.Command is PressCmd { Keys: ["control", "shift", "t"] }, "CommandParser press combo");
            var c3 = CommandParser.Parse("box #3 \"Save button\" color=blue keep");
            Assert(c3?.Command is DrawCmd { Spec: { Shape: DrawShape.Box, Element: 3, Text: "Save button", Color: "blue", Keep: true } }, "DrawParser box");
            var c4 = CommandParser.Parse("type \"hello\"");
            Assert(c4?.Command is { IsGuideSafe: false, IsMutating: true }, "Guide safety blocks type");
            var c5 = CommandParser.Parse("point 50 60 \"Look here\"");
            Assert(c5?.Command is { IsGuideSafe: true, IsShow: true }, "Guide safety allows point");

            // 3. BrainLaunch owner proof & env stripping & redaction
            var tok = BrainLaunch.NewOwnerToken();
            var nonce = BrainLaunch.NewNonce();
            var pApp = BrainLaunch.OwnerProof(tok, BrainLaunch.OwnerAppRole, nonce);
            var pBrain = BrainLaunch.OwnerProof(tok, BrainLaunch.OwnerBrainRole, nonce);
            Assert(pApp.Length == 64 && pBrain.Length == 64 && pApp != pBrain, "HMAC-SHA256 owner proofs distinct");
            Assert(BrainLaunch.ProofsMatch(pApp, pApp) && !BrainLaunch.ProofsMatch(pApp, pBrain), "ProofsMatch constant-time");
            var childEnv = BrainLaunch.ChildEnvironment(
                new Dictionary<string, string> { ["PATH"] = "C:\\Windows", ["OPENAI_API_KEY"] = "sk-leaked123456789" },
                new Dictionary<string, string> { ["GEMINI_API_KEY"] = "AIzaTestKey" },
                tok);
            Assert(!childEnv.ContainsKey("OPENAI_API_KEY") && childEnv["GEMINI_API_KEY"] == "AIzaTestKey" && childEnv["SAATHI_APP_KEYS"] == "GEMINI_API_KEY", "ChildEnvironment strips inherited keys");
            var scrubbed = BrainLaunch.Redact("Authorization: Bearer sk-abc1234567890", []);
            Assert(!scrubbed.Contains("sk-abc1234567890"), "Redaction strips secrets");
            var groqProv = BrainLaunch.Provider("Groq");
            Assert(groqProv.Vendor == "groq" && groqProv.KeyAccount == "GROQ_API_KEY", "Groq provider registered");
            Assert(BrainLaunch.BrainKeyAccounts("OpenRouter", null, "groq:whisper-large-v3-turbo").Contains("GROQ_API_KEY"), "BrainKeyAccounts includes Groq STT key");
            var sttArgs = BrainLaunch.VoiceServeArguments(false, "en", "groq:whisper-large-v3-turbo");
            Assert(sttArgs.SequenceEqual(["--stt", "groq:whisper-large-v3-turbo", "--stt-language", "en"]), "VoiceServeArguments passes Groq STT spec");
            var localArgs = BrainLaunch.VoiceServeArguments(true, "", "groq:whisper-large-v3-turbo");
            Assert(localArgs.SequenceEqual(["--stt", "whisper-local"]), "VoiceLocal overrides cloud STT spec");
            Assert(Disclosure.Recipients("Local", "qwen3-vl:4b-instruct", null, false, false, null, "groq:whisper-large-v3-turbo").Contains("Groq"), "Disclosure names Groq for Groq STT");
            var scrubbedGroq = BrainLaunch.Redact("Authorization: Bearer gsk_1234567890abcdef123456", []);
            Assert(!scrubbedGroq.Contains("gsk_1234567890abcdef123456"), "Redaction strips gsk_ secrets");
            var mark = AppTheme.CreateSaathiMarkGeometry(24);
            Assert(mark != null && !mark.Bounds.IsEmpty, "Saathi concentric mark geometry valid");
            Assert(CursorSkins.HasBibataAssets && CursorSkins.WorkFrameCount >= 4, $"Bibata Modern Classic assets loaded (workFrames={CursorSkins.WorkFrameCount})");
            var hot = CursorSkins.GetHotspot(CursorRole.Pointer);
            Assert(hot.Hx > 0 && hot.Hx < 0.5 && hot.Hy >= 0 && hot.Hy < 0.5, $"Bibata pointer hotspot valid ({hot.Hx:F3}, {hot.Hy:F3})");
            var smooth = InputExecutor.ComputeSmoothPath(0, 0, 400, 300, 12);
            Assert(smooth.Count == 12 && smooth[^1] == (400, 300), "Smooth cursor path eases to exact endpoint");
            var evAscii = InputExecutor.BuildKeyEventsForRune(new System.Text.Rune('A'));
            var evHindi = InputExecutor.BuildKeyEventsForRune(new System.Text.Rune('न'));
            var evEmoji = InputExecutor.BuildKeyEventsForRune(new System.Text.Rune("😀"[0] == '\uD83D' ? 0x1F600 : 'A'));
            var evNewline = InputExecutor.BuildKeyEventsForRune(new System.Text.Rune('\n'));
            Assert(evAscii.Count == 2 && evHindi.Count == 2 && evEmoji.Count == 4 && evNewline.Count == 2, "Unicode + surrogate-pair + newline key events valid");

            // 4. Disclosure & Onboarding gates
            var consent = new Disclosure.Consent();
            var rec = Disclosure.Recipients("OpenAI", "gpt-6-luna", null, true);
            Assert(!consent.Covers(rec), "Consent blocks before acceptance");
            consent.Accept(rec);
            Assert(consent.Covers(rec), "Consent covers accepted recipients");
            var flow = new OnboardingFlow();
            Assert(flow.Skip(new OnboardingFlow.Facts(false)), "Onboarding Skip from Agent moves to Share gate");
            Assert(flow.Step == OnboardingStep.Share, "Onboarding stops on Share");
            Assert(!flow.Next(new OnboardingFlow.Facts(false)), "Onboarding cannot pass Share without consent");

            // 5. Credential Manager round-trip
            const string testAcc = "SAATHI_SELFTEST_KEY";
            Assert(SecretStore.Save(testAcc, "test-secret-value-123"), "SecretStore.Save");
            Assert(SecretStore.Read(testAcc) == "test-secret-value-123", "SecretStore.Read");
            Assert(SecretStore.Delete(testAcc), "SecretStore.Delete");
            Assert(!SecretStore.Has(testAcc), "SecretStore.Has false after delete");
            Assert(!SecretStore.Save("", "nope") && SecretStore.Read("") == null, "SecretStore rejects blank account");

            // 5b. Storage atomicity, corrupt-file backup, port collision avoidance, ModelCatalog & ControlCenterServer auth
            var tmpTestDir = Path.Combine(Path.GetTempPath(), $"saathi-selftest-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tmpTestDir);
            try
            {
                var atomicPath = Path.Combine(tmpTestDir, "settings.json");
                await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() =>
                    SettingsStore.WriteAtomic(atomicPath, $"{{\"n\":{i}}}"))));
                Assert(File.Exists(atomicPath), "SettingsStore.WriteAtomic handles concurrent writes");
                File.WriteAllText(atomicPath, "{not-valid-json");
                var recovered = SettingsStore.LoadSettings(atomicPath);
                Assert(recovered.Provider == "Demo" && File.Exists(atomicPath + ".corrupt"), "SettingsStore backs up corrupt JSON and returns defaults");
            }
            finally
            {
                try { Directory.Delete(tmpTestDir, recursive: true); } catch { }
            }

            var groqModels = ModelCatalog.CuratedFor("Groq");
            Assert(groqModels.Count > 0 && groqModels[0].Id == "meta-llama/llama-4-scout-17b-16e-instruct", "ModelCatalog Groq default is Llama 4 Scout");

            using (var blocker = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
            {
                blocker.Start();
                int busyPort = ((System.Net.IPEndPoint)blocker.LocalEndpoint).Port;
                int freePort = BrainProcess.FindFreePort("127.0.0.1", busyPort);
                Assert(freePort != busyPort, $"BrainProcess.FindFreePort avoids busy port {busyPort} -> {freePort}");
            }

            using (var testState = new AppState(isolated: true))
            using (var server = new ControlCenterServer(testState))
            {
                if (server.EnsureStarted(out var ccUrl))
                {
                    var uri = new Uri(ccUrl);
                    var origin = $"{uri.Scheme}://{uri.Authority}";
                    using var http = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler { UseProxy = false });
                    var healthResp = await http.GetAsync($"{origin}/api/health");
                    Assert(healthResp.IsSuccessStatusCode, "ControlCenterServer /api/health returns 200");
                    var unauthResp = await http.GetAsync($"{origin}/api/state");
                    Assert(unauthResp.StatusCode == System.Net.HttpStatusCode.Forbidden, "ControlCenterServer /api/state rejects missing token");
                }
                else
                {
                    Log("SKIP: ControlCenterServer self-test (ui-web/dist not found)");
                }
            }

            // 6. Real UI Automation privacy test against a live WPF window with a PasswordBox
            var testWin = new Window { Title = "SaathiUiaFixture", Width = 320, Height = 200, Left = -3000, Top = -3000, ShowInTaskbar = false };
            var stack = new StackPanel { Margin = new Thickness(12) };
            var nameBox = new System.Windows.Controls.TextBox { Text = "initial" };
            System.Windows.Automation.AutomationProperties.SetName(nameBox, "NameField");
            var pwBox = new PasswordBox { Password = "SUPER_SECRET_PASSWORD_999" };
            System.Windows.Automation.AutomationProperties.SetName(pwBox, "PasswordField");
            bool btnClicked = false;
            var btn = new System.Windows.Controls.Button { Content = "SubmitBtn" };
            btn.Click += (_, _) => btnClicked = true;
            stack.Children.Add(nameBox); stack.Children.Add(pwBox); stack.Children.Add(btn);
            testWin.Content = stack;
            testWin.Show();
            testWin.UpdateLayout();
            var uia = new UiAutomationBackend();
            var selfBind = new TargetBinding(Win32.GetCurrentProcessId(), WindowList.GetProcessStartTime(Win32.GetCurrentProcessId()) ?? 0, "Saathi");
            // Directly scan our fixture window handle
            var hwnd = new System.Windows.Interop.WindowInteropHelper(testWin).Handle;
            var rootEl = System.Windows.Automation.AutomationElement.FromHandle(hwnd);
            var pwCond = new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.IsPasswordProperty, true);
            var pwFound = rootEl.FindAll(System.Windows.Automation.TreeScope.Subtree, pwCond);
            Assert(pwFound.Count >= 1, "UIA detects PasswordBox IsPassword=true");
            var invEl = rootEl.FindFirst(System.Windows.Automation.TreeScope.Subtree,
                new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.NameProperty, "SubmitBtn"));
            Assert(invEl != null, "UIA locates SubmitBtn");
            ((System.Windows.Automation.InvokePattern)invEl!.GetCurrentPattern(System.Windows.Automation.InvokePattern.Pattern)).Invoke();
            Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            Assert(btnClicked, "UIA InvokePattern clicks SubmitBtn without moving mouse");
            testWin.Close();

            // 7. Real ScreenCapture display enumeration + JPEG encoding
            var cap = new ScreenCapture();
            var displays = cap.ListDisplays();
            Assert(displays.Count >= 1, $"ScreenCapture found {displays.Count} display(s)");
            var blank = ScreenCapture.MakeBlankFrame(640, 360, 0.1);
            Assert(blank.Jpeg.Length > 100 && blank.Jpeg[0] == 0xFF && blank.Jpeg[1] == 0xD8, "JPEG encoding valid");

            // 8. Real E2E test against the Python brain (fake:demo, owner HMAC proof, instant command + task)
            using var brain = new BrainProcess();
            var (started, url, startErr) = await brain.StartAsync(
                "ws://127.0.0.1:18765/v1/session",
                "fake:demo",
                new Dictionary<string, string>(),
                ["--decider", "local"]);
            Assert(started, $"BrainProcess started at {url} ({startErr})");

            var connectedTcs = new TaskCompletionSource<SessionCreated>();
            var taskDoneTcs = new TaskCompletionSource<string>();
            var cmdCount = 0;
            var sayText = "";
            using var session = new ClientSession(new SessionConfig
            {
                BrainUrl = url,
                Mode = InputMode.DryRun,
                OwnerToken = brain.OwnerToken,
                BlankFrames = true,
                Confirmations = true
            });
            session.OnConnected += c => connectedTcs.TrySetResult(c);
            session.OnDisconnected += r => { connectedTcs.TrySetException(new Exception(r)); taskDoneTcs.TrySetException(new Exception(r)); };
            session.OnCommandDone += (wc, o) => { if (o.Ok) Interlocked.Increment(ref cmdCount); };
            session.OnSay += s => sayText = s;
            session.OnTask += t => { if (t.State == "done") taskDoneTcs.TrySetResult(t.State); };
            session.OnError += e => taskDoneTcs.TrySetException(new Exception($"Brain error {e.Code}: {e.Message}"));

            await session.ConnectAsync();
            var created = await connectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert(!string.IsNullOrEmpty(created.Session), $"E2E session created & owner proof verified: {created.Session} ({created.Brain})");

            // Test instant command ("scroll down")
            await Task.Delay(300);
            await session.SendTextAsync("scroll down");
            var done1 = await taskDoneTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert(done1 == "done" && cmdCount >= 1, $"E2E instant command 'scroll down' completed (cmds={cmdCount})");

            // Test demo planner command ("hi")
            taskDoneTcs = new TaskCompletionSource<string>();
            await session.SendTextAsync("hi");
            var done2 = await taskDoneTcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert(done2 == "done" && !string.IsNullOrEmpty(sayText), $"E2E demo task 'hi' completed (say='{sayText}')");

            Log("ALL SELF-TESTS PASSED");
            if (!string.IsNullOrEmpty(logFile)) File.WriteAllLines(logFile, lines);
            return 0;
        }
        catch (Exception ex)
        {
            Log($"FAIL: {ex}");
            if (!string.IsNullOrEmpty(logFile)) File.WriteAllLines(logFile, lines);
            return 1;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _popover?.Close();
        _confirm?.Close();
        _overlay?.Close();
        _tray?.Dispose();
        _controlCenter?.Dispose();
        _state?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
