using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Saathi.Windows.Core;
using Saathi.Windows.Platform;
using Shortcut = Saathi.Windows.Core.Shortcut;

namespace Saathi.Windows.UI;

public sealed class AppState : INotifyPropertyChanged, IDisposable
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify([CallerMemberName] string? prop = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));

    private readonly AppSettingsData _settings;
    private readonly List<TaskRecord> _tasks;
    public readonly BrainProcess Brain = new();
    public readonly InputMonitor Monitor = new();
    public readonly AudioRecorder Mic = new();
    public ObservableCollection<TaskRecord> Tasks { get; } = [];
    public Disclosure.Consent Consent { get; private set; }

    private ClientSession? _session;
    private string? _brainSessionId;
    private readonly List<(string Text, bool Replay)> _pendingText = [];
    private bool _disposed;
    private bool _isConnecting;
    private bool _restartPending;
    private bool _firstLookActive;
    private bool _wantsLive;
    private string? _startedVoiceKey;
    private DateTimeOffset? _firstLookStart;
    private readonly Dictionary<string, DateTimeOffset> _confirmStarted = [];

    public Action<OverlayStateUpdate>? OverlayUpdated { get; set; }
    public Action<DrawSpec, Rect?, string?>? DrawRequested { get; set; }
    public Action<InkDraw>? InkRequested { get; set; }
    public Action? ClearDrawRequested { get; set; }
    public Action<double, double, string>? PointRequested { get; set; }
    public Action<CursorVisualEvent>? CursorVisualRequested { get; set; }
    public Action<ConfirmRequest, double>? ConfirmRequested { get; set; }
    public Action? ConfirmDismissed { get; set; }
    public Action? ShowDisclosureRequested { get; set; }
    public Action? TogglePopoverRequested { get; set; }
    public Action? OpenSettingsRequested { get; set; }
    public Action? OpenControlCenterRequested { get; set; }
    public Action? OpenHistoryRequested { get; set; }
    public Action? RunOnboardingRequested { get; set; }
    public Action? StatusChanged { get; set; }

    private ISpeechEngine? _testVoice;

    public AppState(bool isolated = false)
    {
        Isolated = isolated;
        _settings = isolated ? new AppSettingsData { Provider = "Demo", Model = "demo", Onboarded = true } : SettingsStore.LoadSettings();
        _tasks = isolated ? [] : SettingsStore.LoadHistory();
        foreach (var t in _tasks) Tasks.Add(t);
        Consent = new Disclosure.Consent(_settings.DisclosureRecipients);

        Monitor.TalkShortcut = _settings.TalkShortcut;
        Monitor.OpenShortcut = _settings.OpenShortcut;
        Monitor.StopShortcut = _settings.StopShortcut;
        Monitor.MouseTolerancePx = PointerTolerance.MoveThresholdPx(Mode);
        Monitor.SingleEscape += () => Dispatch(() =>
        {
            ClearDrawRequested?.Invoke();
            _ = _session?.SendDrawEventAsync("cleared");
        });
        Monitor.DoubleEscape += () => Dispatch(StopEverything);
        Monitor.UserTakeover += () => _session?.StopAndNack("user-input");
        Monitor.TalkPressed += () => Dispatch(() =>
        {
            if (!Listening) StartListening();
        });
        Monitor.TalkReleased += () => Dispatch(() =>
        {
            if (Listening) StopListening();
        });
        Monitor.OpenPressed += () => Dispatch(() => TogglePopoverRequested?.Invoke());
        Monitor.StopPressed += () => Dispatch(StopEverything);

        Mic.OnChunk += (pcm, rms) =>
        {
            MicLevel = rms;
            PushOverlay();
            _ = _session?.SendAudioChunkAsync(pcm);
        };
    }

    public bool Isolated { get; }

    public void StartInputMonitor()
    {
        if (!Isolated) Monitor.Start();
    }

    private static void Dispatch(Action action)
    {
        var app = System.Windows.Application.Current;
        if (app?.Dispatcher != null && !app.Dispatcher.CheckAccess())
            app.Dispatcher.BeginInvoke(action);
        else
            action();
    }

    private void Save()
    {
        if (!Isolated) SettingsStore.SaveSettings(_settings);
    }

    private void SaveHistory()
    {
        if (!Isolated) SettingsStore.SaveHistory(_tasks);
    }

    // ---- Settings-backed properties ----

    public InputMode Mode
    {
        get => InputModeExt.Parse(_settings.Mode);
        set
        {
            var eff = value;
            if (eff == InputMode.Drive && !DriveConsent) eff = InputMode.Background;
            if (Mode == eff) return;
            _settings.Mode = eff.ToWire();
            Monitor.MouseTolerancePx = PointerTolerance.MoveThresholdPx(eff);
            Save();
            Notify();
            Notify(nameof(EffectiveMode));
            if (_session != null)
            {
                DisconnectSession();
                if (Live) _ = ConnectAsync();
            }
        }
    }

    public InputMode EffectiveMode => BrainLaunch.EffectiveMode(Mode, Provider, DriveConsent);

    public string BrainUrl
    {
        get => _settings.BrainUrl;
        set { _settings.BrainUrl = value; Save(); Notify(); }
    }

    public string Provider
    {
        get => _settings.Provider;
        set
        {
            var next = string.IsNullOrWhiteSpace(value) ? "Demo" : value.Trim();
            if (string.Equals(_settings.Provider, next, StringComparison.OrdinalIgnoreCase)) return;
            _settings.Provider = next;
            _settings.ProviderPickedForMe = false;
            Save();
            Notify();
            Notify(nameof(EffectiveMaxFrameWidth));
            Notify(nameof(ActiveSttSpec));
            Notify(nameof(ModelOffer));
            Notify(nameof(SendingText));
            Notify(nameof(DisclosureText));
            Notify(nameof(DisclosureAccepted));
        }
    }

    public string Model
    {
        get => _settings.Model;
        set
        {
            var next = (value ?? "").Trim();
            if (string.Equals(_settings.Model, next, StringComparison.Ordinal)) return;
            _settings.Model = next;
            _settings.ProviderPickedForMe = false;
            Save();
            Notify();
            Notify(nameof(SendingText));
            Notify(nameof(DisclosureText));
            Notify(nameof(DisclosureAccepted));
        }
    }

    public bool DriveConsent
    {
        get => _settings.DriveConsent;
        set
        {
            _settings.DriveConsent = value;
            if (!value && Mode == InputMode.Drive) _settings.Mode = InputMode.Background.ToWire();
            Save();
            Notify();
            Notify(nameof(Mode));
        }
    }

    public bool ConfirmRisky
    {
        get => _settings.ConfirmRisky;
        set { _settings.ConfirmRisky = value; Save(); Notify(); ReconnectIfOpen(); }
    }

    public int CountdownSeconds
    {
        get => Math.Clamp(_settings.CountdownSeconds, 1, 10);
        set { _settings.CountdownSeconds = Math.Clamp(value, 1, 10); Save(); Notify(); }
    }

    public bool ShowBuddy
    {
        get => _settings.ShowBuddy;
        set { _settings.ShowBuddy = value; Save(); Notify(); PushOverlay(); }
    }

    public bool FollowCursor
    {
        get => _settings.FollowCursor;
        set { _settings.FollowCursor = value; Save(); Notify(); PushOverlay(); }
    }

    public double Speed
    {
        get => _settings.Speed;
        set { _settings.Speed = value; Save(); Notify(); }
    }

    public bool DrawingOn
    {
        get => _settings.DrawingOn;
        set { _settings.DrawingOn = value; Save(); Notify(); PushOverlay(); }
    }

    public bool DrawingsVisible
    {
        get => _settings.DrawingsVisible;
        set { _settings.DrawingsVisible = value; Save(); Notify(); PushOverlay(); ReconnectIfOpen(); }
    }

    public CursorSpeed CursorSpeed
    {
        get => _settings.CursorSpeed.ToLowerInvariant() switch
        {
            "slow" => CursorSpeed.Slow,
            "fast" => CursorSpeed.Fast,
            _ => CursorSpeed.Normal
        };
        set
        {
            _settings.CursorSpeed = value.ToString().ToLowerInvariant();
            _session?.UpdateCursorOptions(SmoothCursor, value);
            Save();
            Notify();
            PushOverlay();
        }
    }

    public CursorSkinKind CursorSkin
    {
        get => CursorSkinKindExt.Parse(_settings.CursorSkin);
        set
        {
            if (CursorSkin == value) return;
            _settings.CursorSkin = value.ToWire();
            Save();
            Notify();
            PushOverlay();
        }
    }

    public bool SmoothCursor
    {
        get => _settings.SmoothCursor;
        set
        {
            if (_settings.SmoothCursor == value) return;
            _settings.SmoothCursor = value;
            _session?.UpdateCursorOptions(value, CursorSpeed);
            Save();
            Notify();
        }
    }

    public bool Onboarded
    {
        get => _settings.Onboarded;
        set { _settings.Onboarded = value; Save(); Notify(); }
    }

    public CaptureMode CaptureMode
    {
        get => CaptureModeExt.Parse(_settings.CaptureMode);
        set
        {
            if (CaptureMode == value) return;
            _settings.CaptureMode = value.ToWire();
            Save();
            Notify();
            Notify(nameof(SendingText));
            ReconnectIfOpen();
        }
    }

    public string PrivateApp
    {
        get => _settings.PrivateApp;
        set
        {
            _settings.PrivateApp = value ?? "";
            Save();
            Notify();
            Notify(nameof(SendingText));
            if (CaptureMode == CaptureMode.App) ReconnectIfOpen();
        }
    }

    public bool AutoStartBrain
    {
        get => _settings.AutoStartBrain;
        set { _settings.AutoStartBrain = value; Save(); Notify(); }
    }

    public bool VoiceLocal
    {
        get => _settings.VoiceLocal;
        set
        {
            if (_settings.VoiceLocal == value) return;
            _settings.VoiceLocal = value;
            Save();
            Notify();
            Notify(nameof(SendingText));
            Notify(nameof(DisclosureText));
            Notify(nameof(DisclosureAccepted));
            _ = RestartBrainIfRunningAsync();
        }
    }

    public string VoiceLanguage
    {
        get => _settings.VoiceLanguage;
        set
        {
            var next = value ?? "";
            if (_settings.VoiceLanguage == next) return;
            _settings.VoiceLanguage = next;
            Save();
            Notify();
            _ = RestartBrainIfRunningAsync();
        }
    }

    public string SpeechModel
    {
        get => _settings.SpeechModel;
        set
        {
            var next = value ?? "";
            if (_settings.SpeechModel == next) return;
            _settings.SpeechModel = next;
            // Picking a cloud hearing model (e.g. groq:whisper-large-v3) must turn off VoiceLocal
            // so whisper-local does not silently override the user's choice.
            if (SpeechToTextOption.KeyAccountFor(next) != null && _settings.VoiceLocal)
            {
                _settings.VoiceLocal = false;
                Notify(nameof(VoiceLocal));
            }
            Save();
            Notify();
            Notify(nameof(ActiveSttSpec));
            Notify(nameof(SendingText));
            Notify(nameof(DisclosureText));
            Notify(nameof(DisclosureAccepted));
            if (LocalSpeechModel.Named(next) != null && Live) StopLive();
            _ = RestartBrainIfRunningAsync();
        }
    }

    public string ActiveSttSpec
    {
        get
        {
            if (VoiceLocal) return "whisper-local";
            if (!string.IsNullOrWhiteSpace(SpeechModel)) return SpeechModel.Trim();
            if (BrainLaunch.Provider(Provider).Vendor == "groq" && !SecretStore.Has("OPENAI_API_KEY"))
                return "groq:whisper-large-v3-turbo";
            return "openai:gpt-4o-mini-transcribe";
        }
    }

    public int EffectiveMaxFrameWidth =>
        BrainLaunch.Provider(Provider).Vendor == "groq"
            ? Math.Min(_settings.MaxFrameWidth, 960)
            : _settings.MaxFrameWidth;

    public PointerTolerance PointerTolerance
    {
        get => _settings.PointerTolerance.ToLowerInvariant() switch
        {
            "strict" => PointerTolerance.Strict,
            "relaxed" => PointerTolerance.Relaxed,
            _ => PointerTolerance.Standard
        };
        set
        {
            _settings.PointerTolerance = value.ToString().ToLowerInvariant();
            Monitor.MouseTolerancePx = value.MoveThresholdPx(Mode);
            Save();
            Notify();
        }
    }

    public bool VoiceOn
    {
        get => _settings.VoiceOn;
        set
        {
            _settings.VoiceOn = value;
            Save();
            Notify();
            UpdateSessionSpeech();
        }
    }

    public SpeechEngineKind VoiceEngine
    {
        get => _settings.VoiceEngine.Equals("openai", StringComparison.OrdinalIgnoreCase)
            ? SpeechEngineKind.OpenAI : SpeechEngineKind.System;
        set
        {
            _settings.VoiceEngine = value == SpeechEngineKind.OpenAI ? "openai" : "system";
            Save();
            Notify();
            UpdateSessionSpeech();
        }
    }

    public string VoiceName
    {
        get => _settings.VoiceName;
        set { _settings.VoiceName = value ?? ""; Save(); Notify(); UpdateSessionSpeech(); }
    }

    public double VoiceRate
    {
        get => _settings.VoiceRate;
        set { _settings.VoiceRate = Math.Clamp(value, 0, 1); Save(); Notify(); UpdateSessionSpeech(); }
    }

    public string LiveProvider
    {
        get => _settings.LiveProvider;
        set { _settings.LiveProvider = value ?? ""; Save(); Notify(); }
    }

    public Shortcut TalkShortcut
    {
        get => _settings.TalkShortcut;
        set { _settings.TalkShortcut = value; Monitor.TalkShortcut = value; Save(); Notify(); }
    }

    public Shortcut? OpenShortcut
    {
        get => _settings.OpenShortcut;
        set { _settings.OpenShortcut = value; Monitor.OpenShortcut = value; Save(); Notify(); }
    }

    public Shortcut? StopShortcut
    {
        get => _settings.StopShortcut;
        set { _settings.StopShortcut = value; Monitor.StopShortcut = value; Save(); Notify(); }
    }

    public string? MicrophoneId
    {
        get => _settings.MicrophoneId;
        set { _settings.MicrophoneId = value; Save(); Notify(); }
    }

    public bool MemoryEnabled
    {
        get => _settings.MemoryEnabled;
        set
        {
            _settings.MemoryEnabled = value;
            Save();
            Notify();
            Notify(nameof(DisclosureText));
            SendMemory();
        }
    }

    public bool AppNotesEnabled
    {
        get => _settings.AppNotesEnabled;
        set { _settings.AppNotesEnabled = value; Save(); Notify(); ReconnectIfOpen(); }
    }

    public string SpeedPreset
    {
        get => string.IsNullOrWhiteSpace(_settings.SpeedPreset) ? "balanced" : _settings.SpeedPreset;
        set
        {
            var next = value is "turbo" or "balanced" or "precision" ? value : "balanced";
            if (_settings.SpeedPreset == next) return;
            _settings.SpeedPreset = next;
            _settings.MaxFrameWidth = next switch
            {
                "turbo" => 960,
                "precision" => 1920,
                _ => 1280
            };
            Save();
            Notify();
            ReconnectIfOpen();
        }
    }

    public List<RoutineRecord> Routines => _settings.Routines;

    public void SaveRoutine(RoutineRecord routine)
    {
        _settings.Routines.RemoveAll(r => string.Equals(r.Id, routine.Id, StringComparison.OrdinalIgnoreCase));
        _settings.Routines.Add(routine);
        Save();
        Notify(nameof(Routines));
    }

    public void DeleteRoutine(string id)
    {
        _settings.Routines.RemoveAll(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
        Save();
        Notify(nameof(Routines));
    }

    public SpeechSettings CurrentSpeechSettings => new(VoiceOn, VoiceEngine, string.IsNullOrEmpty(VoiceName) ? null : VoiceName, VoiceRate);

    // ---- Runtime state ----

    private ConnectionStatus _status = ConnectionStatus.Off;
    public ConnectionStatus Status
    {
        get => _status;
        set { _status = value; Notify(); Notify(nameof(StatusText)); Notify(nameof(StatusColor)); StatusChanged?.Invoke(); }
    }

    public string StatusText => Status.Kind switch
    {
        ConnectionKind.Off => "Not connected",
        ConnectionKind.Connecting => "Connecting",
        ConnectionKind.Unreachable => "Not reachable",
        ConnectionKind.Connected => DisplayLabel == BuddyState.Idle ? "Ready" : DisplayLabel.Word(),
        _ => "Off"
    };

    public SolidColorBrush StatusColor => Status.Kind switch
    {
        ConnectionKind.Connected => DisplayLabel == BuddyState.Idle ? AppTheme.Landed : AppTheme.Freeze(new(AppTheme.DotColor(DisplayLabel))),
        ConnectionKind.Connecting => AppTheme.Hold,
        ConnectionKind.Unreachable => AppTheme.Cutaway,
        _ => AppTheme.Ink3
    };

    private BuddyState _label = BuddyState.Idle;
    public BuddyState Label
    {
        get => _label;
        set { _label = value; Notify(); Notify(nameof(DisplayLabel)); Notify(nameof(StatusText)); Notify(nameof(StatusColor)); PushOverlay(); StatusChanged?.Invoke(); }
    }

    public BuddyState DisplayLabel =>
        _label is BuddyState.Idle or BuddyState.Listening ? (Listening ? BuddyState.Listening : BuddyState.Idle) : _label;

    private string _draft = "";
    public string Draft { get => _draft; set { _draft = value; Notify(); } }

    private bool _listening;
    public bool Listening
    {
        get => _listening;
        set { _listening = value; Notify(); Notify(nameof(DisplayLabel)); Notify(nameof(StatusText)); Notify(nameof(StatusColor)); PushOverlay(); StatusChanged?.Invoke(); }
    }

    private double _micLevel;
    public double MicLevel { get => _micLevel; set { _micLevel = value; Notify(); } }

    private bool _live;
    public bool Live { get => _live; set { _live = value; Notify(); Notify(nameof(DisclosureText)); } }

    private string? _liveDetail;
    public string? LiveDetail { get => _liveDetail; set { _liveDetail = value; Notify(); } }

    private string? _brainNote;
    public string? BrainNote { get => _brainNote; set { _brainNote = value; Notify(); } }

    private string? _answer;
    public string? Answer { get => _answer; set { _answer = value; Notify(); Notify(nameof(HasAnswer)); } }
    public bool HasAnswer => !string.IsNullOrEmpty(_answer);

    private bool _answerIsProblem;
    public bool AnswerIsProblem { get => _answerIsProblem; set { _answerIsProblem = value; Notify(); } }

    private string? _answerNote;
    public string? AnswerNote { get => _answerNote; set { _answerNote = value; Notify(); } }

    private string? _lastProblem;
    public string? LastProblem => _lastProblem;

    private string _firstLookStatus = "";
    public string FirstLookStatus { get => _firstLookStatus; set { _firstLookStatus = value; Notify(); } }

    public TaskRecord? CurrentTask => TaskBook.ActiveTask(_brainSessionId, _tasks);
    public IEnumerable<TaskRecord> RecentTasks => _tasks.Where(t => t != CurrentTask).Take(4);

    // ---- Disclosure & model helpers ----

    public List<string> CurrentRecipients(bool includeLive = false) =>
        Disclosure.Recipients(
            Provider,
            Model,
            includeLive || Live || _wantsLive ? LiveProvider : null,
            !Isolated && SecretStore.Has("OPENAI_API_KEY"),
            VoiceLocal,
            speechModel: SpeechModel);

    public bool DisclosureAccepted => Consent.Covers(CurrentRecipients());
    public string DisclosureText => Disclosure.FirstRun(CurrentRecipients(), VoiceLocal, MemoryEnabled);
    public string? DisclosureNewLine => Disclosure.NewRecipientsLine(Consent.Unaccepted(CurrentRecipients()));
    public string SendingText => Disclosure.Indicator(
        CaptureMode,
        PrivateApp,
        CurrentRecipients(),
        active: CurrentTask != null || Listening || Live,
        voiceLocal: VoiceLocal);

    public ModelOffer? ModelOffer => Isolated ? null : ModelChoice.Offer(Provider, SecretStore.Has);

    public void AcceptDisclosure()
    {
        Consent.Accept(CurrentRecipients());
        _settings.DisclosureRecipients = Consent.ToStored();
        Save();
        Notify(nameof(DisclosureAccepted));
        Notify(nameof(DisclosureNewLine));
        if (_wantsLive)
        {
            _wantsLive = false;
            _ = ConnectAndStartLiveAsync();
        }
    }

    public bool AcceptModelOffer()
    {
        var offer = ModelOffer;
        if (offer?.Provider == null) return false;
        Provider = offer.Provider;
        Model = ModelChoice.PreselectedModel(offer.Provider);
        _ = RestartBrainIfRunningAsync();
        return true;
    }

    public async Task PickFirstModelAsync()
    {
        if (Isolated || !_settings.ProviderPickedForMe) return;
        var ollama = await QueryOllamaModelsAsync();
        var (prov, mod) = ModelChoice.FirstWorking(SecretStore.Has, ollama);
        _settings.Provider = prov;
        _settings.Model = mod;
        Notify(nameof(Provider));
        Notify(nameof(Model));
        Notify(nameof(ModelOffer));
        Notify(nameof(SendingText));
        Notify(nameof(DisclosureText));
        Notify(nameof(DisclosureAccepted));
    }

    public static Task<List<string>> QueryOllamaModelsAsync() =>
        ModelCatalog.FetchInstalledOllamaAsync();

    public bool SaveApiKey(string account, string value)
    {
        if (!SecretStore.Save(account, value)) return false;
        ModelCatalog.ClearCache();
        var switchTo = ModelChoice.ProviderAfterSavingKey(Provider, account);
        if (switchTo != null)
        {
            _settings.Provider = switchTo;
            _settings.Model = ModelChoice.PreselectedModel(switchTo);
            Notify(nameof(Provider));
            Notify(nameof(Model));
        }
        Notify(nameof(ModelOffer));
        Notify(nameof(DisclosureText));
        Notify(nameof(DisclosureAccepted));
        _ = RestartBrainIfRunningAsync();
        return true;
    }

    // ---- Connection & Brain supervision ----

    private void ReconnectIfOpen()
    {
        if (_session != null)
        {
            DisconnectSession();
            _ = ConnectAsync();
        }
    }

    public async Task RestartBrainIfRunningAsync()
    {
        if (_disposed) return;
        if (_isConnecting)
        {
            _restartPending = true;
            return;
        }
        if (Brain.IsRunning)
        {
            DisconnectSession();
            Brain.Stop();
            await ConnectAsync();
        }
        else if (_session != null)
        {
            DisconnectSession();
            await ConnectAsync();
        }
    }

    public async Task ConnectAsync(bool allowFirstLook = false)
    {
        if (_disposed) return;
        if (_isConnecting)
        {
            _restartPending = true;
            return;
        }
        if (!allowFirstLook && !DisclosureAccepted)
        {
            Status = ConnectionStatus.Off;
            ShowDisclosureRequested?.Invoke();
            return;
        }
        if (CaptureMode == CaptureMode.App && string.IsNullOrWhiteSpace(PrivateApp) && !allowFirstLook)
        {
            _lastProblem = "Private mode: pick an app in Settings > Privacy.";
            BrainNote = _lastProblem;
            Status = ConnectionStatus.Unreachable(_lastProblem);
            return;
        }
        if (!allowFirstLook && !Isolated)
        {
            var reqKey = BrainLaunch.Provider(Provider).KeyAccount;
            if (reqKey != null && !SecretStore.Has(reqKey))
            {
                _lastProblem = $"{Provider} needs {reqKey}. Paste it in Models and keys (or Settings > Models) and try again.";
                BrainNote = _lastProblem;
                Status = ConnectionStatus.Unreachable(_lastProblem);
                return;
            }
        }

        _isConnecting = true;
        try
        {
            Status = ConnectionStatus.Connecting;
            BrainNote = "Starting brain…";
            var url = BrainUrl;
            var ownerToken = Brain.OwnerToken;
            var effProvider = allowFirstLook ? "Demo" : Provider;
            var effModel = allowFirstLook ? "demo" : Model;
            var spec = BrainLaunch.Spec(effProvider, effModel);
            var keys = allowFirstLook || Isolated
                ? new Dictionary<string, string>()
                : SecretStore.ReadMany(BrainLaunch.BrainKeyAccounts(effProvider, LiveProvider, SpeechModel));
            var extraArgs = allowFirstLook
                ? Array.Empty<string>()
                : BrainLaunch.VoiceServeArguments(VoiceLocal, VoiceLanguage, SpeechModel);
            var voiceKey = string.Join("|", extraArgs);
            var keyFp = BrainProcess.ComputeFingerprint(keys);

            var endpoint = BrainLaunch.LocalEndpoint(url);
            if (AutoStartBrain && endpoint != null)
            {
                bool alreadyRunning = Brain.IsRunning
                    && Brain.StartedSpec == spec
                    && Brain.KeyFingerprint == keyFp
                    && _startedVoiceKey == voiceKey;
                if (!alreadyRunning)
                {
                    if (!BrainProcess.IsPortOpen(endpoint.Value.Host, endpoint.Value.Port) || Brain.IsRunning)
                    {
                        var (ok, actualUrl, err) = await Brain.StartAsync(url, spec, keys, extraArgs);
                        if (!ok)
                        {
                            _lastProblem = err ?? "Could not start brain.";
                            BrainNote = _lastProblem;
                            Status = ConnectionStatus.Unreachable(_lastProblem);
                            return;
                        }
                        _startedVoiceKey = voiceKey;
                        url = actualUrl;
                        ownerToken = Brain.OwnerToken;
                    }
                    else
                    {
                        ownerToken = null;
                        BrainNote = $"Using the brain already running at {url}.";
                    }
                }
                else
                {
                    url = Brain.BrainUrl ?? url;
                }
            }

            var mode = allowFirstLook ? InputMode.DryRun : EffectiveMode;
            var cfg = new SessionConfig
            {
                BrainUrl = url,
                Mode = mode,
                DriveConsent = !allowFirstLook && DriveConsent,
                OwnerToken = ownerToken,
                TargetApp = !allowFirstLook && CaptureMode == CaptureMode.App ? PrivateApp : null,
                CaptureMode = allowFirstLook ? CaptureMode.Screen : CaptureMode,
                Confirmations = ConfirmRisky,
                ConfirmCountdown = CountdownSeconds,
                AppNotes = AppNotesEnabled,
                DrawingsVisible = DrawingsVisible,
                MaxFrameWidth = EffectiveMaxFrameWidth,
                BlankFrames = allowFirstLook || Isolated,
                SpeakLive = VoiceOn,
                SmoothCursor = SmoothCursor,
                CursorSpeed = CursorSpeed
            };

            var session = new ClientSession(cfg, () => Monitor.UserInputCount);
            session.SetSpeaker(allowFirstLook || Isolated ? null : SpeechFactory.Create(CurrentSpeechSettings, () => SecretStore.Read("OPENAI_API_KEY")));
            WireSessionEvents(session);
            _session = session;
            await session.ConnectAsync();
        }
        catch (Exception ex)
        {
            App.LogCrash("ConnectAsync", ex);
            _lastProblem = $"Connection failed: {ex.Message}";
            BrainNote = _lastProblem;
            Status = ConnectionStatus.Unreachable(_lastProblem);
        }
        finally
        {
            _isConnecting = false;
            if (_restartPending && !_disposed)
            {
                _restartPending = false;
                _ = RestartBrainIfRunningAsync();
            }
        }
    }

    private void WireSessionEvents(ClientSession s)
    {
        s.OnConnected += created => Dispatch(() =>
        {
            _brainSessionId = created.Session;
            Status = ConnectionStatus.Connected;
            BrainNote = null;
            _lastProblem = null;
            SendMemory();
            Notify(nameof(SendingText));

            if (_firstLookActive)
            {
                _firstLookStart = DateTimeOffset.UtcNow;
                _ = s.SendTextAsync("scroll down");
                return;
            }
            foreach (var (text, replay) in _pendingText.ToList())
                _ = s.SendTextAsync(text, replay);
            _pendingText.Clear();
        });

        s.OnDisconnected += reason => Dispatch(() =>
        {
            if (_session != s) return;
            _session = null;
            Live = false;
            Listening = false;
            Label = BuddyState.Idle;
            _lastProblem = reason;
            BrainNote = reason;
            Status = ConnectionStatus.Unreachable(reason);
        });

        s.OnLabel += lbl => Dispatch(() => Label = BuddyStateExt.FromLabel(lbl.Label));

        s.OnSay += text => Dispatch(() =>
        {
            Answer = text;
            AnswerIsProblem = false;
            AnswerNote = null;
            if (_firstLookActive) FirstLookStatus = text;
        });

        s.OnError += err => Dispatch(() =>
        {
            _lastProblem = err.Message;
            Answer = err.Message;
            AnswerIsProblem = true;
            if (_firstLookActive)
            {
                _firstLookActive = false;
                FirstLookStatus = $"Dry run failed: {err.Message}";
            }
        });

        s.OnTask += t => Dispatch(() =>
        {
            TaskBook.Update(t, _brainSessionId, EffectiveMode.ToWire(), _tasks);
            SyncTasks();
            SaveHistory();
            if (_firstLookActive && t.State is "done" or "stopped")
            {
                var ms = _firstLookStart.HasValue ? (int)(DateTimeOffset.UtcNow - _firstLookStart.Value).TotalMilliseconds : 0;
                _firstLookActive = false;
                FirstLookStatus = t.State == "done" ? $"Dry run finished in {ms} ms. Nothing left this PC." : "Dry run stopped.";
                DisconnectSession();
            }
        });

        s.OnCommandDone += (wc, outcome) => Dispatch(() =>
        {
            var step = new StepRecord
            {
                Id = wc.CmdId,
                Line = wc.Line,
                Text = DescribeStep(wc.Line, outcome),
                Status = outcome.Ok ? StepStatus.Done : StepStatus.Failed,
                Ok = outcome.Ok,
                Via = outcome.Via
            };
            TaskBook.RecordStep(step, _brainSessionId, _tasks);
            SyncTasks();
            SaveHistory();
        });

        s.OnClock += clk => Dispatch(() =>
        {
            var step = TaskBook.FindStep(clk.CmdId, _brainSessionId, _tasks);
            if (step != null)
            {
                step.See = clk.Obs;
                step.Send = clk.Net;
                step.Think = clk.Inf;
                step.Act = clk.Disp;
                step.App = clk.App;
                step.Check = clk.Fb;
                if (_confirmStarted.Remove(clk.CmdId, out var started))
                    step.WaitedMs = (DateTimeOffset.UtcNow - started).TotalMilliseconds;
                SyncTasks();
                SaveHistory();
            }
        });

        s.OnConfirmRequest += req => Dispatch(() =>
        {
            if (req.CmdId != null) _confirmStarted[req.CmdId] = DateTimeOffset.UtcNow;
            double secs = Math.Min(CountdownSeconds, Math.Max(1, req.CountdownS));
            ConfirmRequested?.Invoke(req, secs);
        });

        s.OnDrawCommand += (spec, elRect, cmdId) => Dispatch(() =>
        {
            if (DrawingOn) DrawRequested?.Invoke(spec, elRect, cmdId);
        });

        s.OnInkDraw += ink => Dispatch(() =>
        {
            if (DrawingOn) InkRequested?.Invoke(ink);
        });

        s.OnClearDraw += () => Dispatch(() => ClearDrawRequested?.Invoke());
        s.OnPointAt += (x, y, label) => Dispatch(() => PointRequested?.Invoke(x, y, label));
        s.OnCursorVisual += ev => Dispatch(() => CursorVisualRequested?.Invoke(ev));
        s.OnLiveState += ls => Dispatch(() => { Live = ls.On; LiveDetail = ls.Error ?? ls.Provider; });
        s.OnLiveTranscript += lt => Dispatch(() => { if (lt.Role == "agent" && !string.IsNullOrEmpty(lt.Text)) Answer = lt.Text; });
    }

    private void SyncTasks()
    {
        Tasks.Clear();
        foreach (var t in _tasks) Tasks.Add(t);
        Notify(nameof(CurrentTask));
        Notify(nameof(RecentTasks));
    }

    public void SendMemory()
    {
        if (_session is not { Connected: true }) return;
        var text = MemoryEnabled ? SettingsStore.BuildMemoryContext(_tasks, _settings.Preferences) : "";
        _ = _session.SendMemoryAsync(text);
    }

    public void DisconnectSession()
    {
        var old = _session;
        _session = null;
        old?.Dispose();
        Live = false;
        Listening = false;
        Label = BuddyState.Idle;
        ConfirmDismissed?.Invoke();
    }

    // ---- User actions ----

    public void Ask(string text, bool replay = false)
    {
        var q = (text ?? "").Trim();
        if (q.Length == 0) return;
        Draft = "";
        Answer = null;
        AnswerIsProblem = false;
        if (!DisclosureAccepted)
        {
            _pendingText.Add((q, replay));
            ShowDisclosureRequested?.Invoke();
            return;
        }
        if (_session is { Connected: true })
        {
            _ = _session.SendTextAsync(q, replay);
        }
        else
        {
            _pendingText.Add((q, replay));
            _ = ConnectAsync();
        }
    }

    public void RunFirstLook()
    {
        if (_firstLookActive) return;
        _firstLookActive = true;
        FirstLookStatus = "Starting safe local dry run…";
        DisconnectSession();
        _ = ConnectAsync(allowFirstLook: true);
    }

    public void StopEverything()
    {
        StopListening();
        _testVoice?.Stop();
        ConfirmDismissed?.Invoke();
        ClearDrawRequested?.Invoke();
        _session?.StopAndNack("escape");
        Label = BuddyState.Paused;
    }

    public void ReplyConfirm(string confirmId, bool approved)
    {
        ConfirmDismissed?.Invoke();
        _ = _session?.SendConfirmReplyAsync(confirmId, approved);
    }

    public void InsertAnswer()
    {
        if (!string.IsNullOrEmpty(Answer) && !AnswerIsProblem && _session is { Connected: true })
            _ = _session.SendAnswerInsertAsync(Answer);
    }

    public void StartListening()
    {
        if (Listening) return;
        if (!DisclosureAccepted) { ShowDisclosureRequested?.Invoke(); return; }
        int devIdx = -1;
        if (!string.IsNullOrEmpty(MicrophoneId))
        {
            var dev = AudioRecorder.ListInputs().FirstOrDefault(d => d.Id == MicrophoneId);
            if (dev != null) devIdx = dev.DeviceIndex;
        }
        bool ok = Mic.Start(devIdx, err => Dispatch(() =>
        {
            Answer = err;
            AnswerIsProblem = true;
        }));
        if (!ok) return;
        Listening = true;
        if (_session is not { Connected: true }) _ = ConnectAsync();
    }

    public void StopListening()
    {
        if (!Listening) return;
        Mic.Stop();
        Listening = false;
        MicLevel = 0;
        PushOverlay();
        _ = _session?.SendAudioEndAsync();
    }

    public async Task ToggleLiveAsync()
    {
        if (Live)
        {
            StopLive();
            return;
        }
        if (LocalSpeechModel.Named(SpeechModel) != null)
        {
            Answer = "Live mode is off while an on-device speech model is selected in Settings > Voice.";
            AnswerIsProblem = true;
            return;
        }
        if (VoiceLocal)
        {
            Answer = "Live mode is off while \"Voice stays on this PC\" is enabled in Settings > Voice.";
            AnswerIsProblem = true;
            return;
        }
        _wantsLive = true;
        if (!DisclosureAccepted)
        {
            ShowDisclosureRequested?.Invoke();
            return;
        }
        _wantsLive = false;
        await ConnectAndStartLiveAsync();
    }

    private async Task ConnectAndStartLiveAsync()
    {
        if (_session is not { Connected: true })
            await ConnectAsync();
        if (_session is { Connected: true })
        {
            StartListening();
            await _session.SendLiveStartAsync(LiveProvider, VoiceOn);
        }
    }

    public void StopLive()
    {
        StopListening();
        _ = _session?.SendLiveStopAsync();
        Live = false;
    }

    public void PlayTestReply()
    {
        _testVoice?.Stop();
        var s = CurrentSpeechSettings with { Enabled = true };
        _testVoice = SpeechFactory.Create(s, () => SecretStore.Read("OPENAI_API_KEY"));
        _testVoice?.Speak("Hi, I'm Saathi. Hold the talk shortcut and tell me what to do.");
    }

    public void UpdateSessionSpeech()
    {
        _session?.SetSpeaker(SpeechFactory.Create(CurrentSpeechSettings, () => SecretStore.Read("OPENAI_API_KEY")));
    }

    public string BuildDiagnosticReport()
    {
        var logs = new List<(string, string)>();
        foreach (var name in new[] { "brain.log", "app-errors.log" })
        {
            var logPath = Path.Combine(SettingsStore.LogsDir, name);
            if (!File.Exists(logPath)) continue;
            try
            {
                using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs);
                logs.Add((name, sr.ReadToEnd()));
            }
            catch { }
        }
        var p = BrainLaunch.Provider(Provider);
        var keyStatus = p.KeyAccount == null ? "not-needed" : SecretStore.Has(p.KeyAccount) ? "saved" : "missing";
        var last = _tasks.FirstOrDefault();
        var lastSummary = last == null ? null : $"{last.State}, {last.Mode} mode, {last.Steps.Count} steps, {last.DurationSeconds:F1} s";
        var facts = new DiagnosticReport.Facts(
            "0.3.0",
            Environment.OSVersion.VersionString,
            EffectiveMode.ToWire(),
            CaptureMode.ToWire(),
            Provider,
            Model,
            keyStatus,
            StatusText,
            AudioRecorder.ListInputs().Count > 0,
            lastSummary,
            _lastProblem);
        return DiagnosticReport.Build(facts, logs, SecretStore.AllSecrets());
    }

    private void PushOverlay()
    {
        OverlayUpdated?.Invoke(new OverlayStateUpdate(
            ShowBuddy, FollowCursor, DrawingOn, DrawingsVisible, CursorSpeed, DisplayLabel, MicLevel, CursorSkin));
    }

    private static string DescribeStep(string line, ExecOutcome o)
    {
        if (!o.Ok) return o.Error ?? "Failed";
        if (o.Via == "dry-run") return $"Dry-run: {line}";
        if (o.Via == "overlay") return "Shown on screen";
        return line;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _testVoice?.Stop();
        Mic.Dispose();
        Monitor.Dispose();
        DisconnectSession();
        Brain.Dispose();
    }
}

public sealed record OverlayStateUpdate(
    bool ShowBuddy,
    bool FollowCursor,
    bool DrawingOn,
    bool DrawingsVisible,
    CursorSpeed Speed,
    BuddyState State,
    double MicLevel,
    CursorSkinKind CursorSkin = CursorSkinKind.Bibata);
