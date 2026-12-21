using Saathi.Windows.Core;
using Saathi.Windows.Platform;

namespace Saathi.Windows.UI;

public partial class OnboardingWindow : Window
{
    private readonly AppState _state;
    private readonly OnboardingFlow _flow = new();
    private bool _initializing = true;

    public OnboardingWindow(AppState state)
    {
        InitializeComponent();
        _state = state;
        LogoMark.Data = AppTheme.CreateSaathiMarkGeometry(22);
        LogoMark.Stroke = AppTheme.Ink;
        LogoMark.StrokeThickness = 2.0;
        LogoMark.Fill = AppTheme.Canopy;

        ProviderCombo.ItemsSource = BrainLaunch.Providers.Select(p => p.Name).ToList();
        ProviderCombo.SelectedItem = _state.Provider;
        PopulateModelList(_state.Provider, _state.Model);
        _ = RefreshModelsAsync(_state.Provider);
        SpeakRepliesCheck.IsChecked = _state.VoiceOn;
        VoiceLocalCheck.IsChecked = _state.VoiceLocal;
        _state.PropertyChanged += OnStatePropertyChanged;
        Closed += (_, _) => _state.PropertyChanged -= OnStatePropertyChanged;
        _initializing = false;
        UpdateProviderUI();
        RenderStep();
    }

    private void OnStatePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppState.FirstLookStatus) && IsLoaded)
            _ = Dispatcher.BeginInvoke(() => { if (IsLoaded) FirstLookResult.Text = _state.FirstLookStatus; });
    }

    private void RenderStep()
    {
        StepAgent.Visibility = _flow.Step == OnboardingStep.Agent ? Visibility.Visible : Visibility.Collapsed;
        StepShare.Visibility = _flow.Step == OnboardingStep.Share ? Visibility.Visible : Visibility.Collapsed;
        StepPermissions.Visibility = _flow.Step == OnboardingStep.Permissions ? Visibility.Visible : Visibility.Collapsed;
        StepVoice.Visibility = _flow.Step == OnboardingStep.Voice ? Visibility.Visible : Visibility.Collapsed;
        StepPractice.Visibility = _flow.Step == OnboardingStep.Practice ? Visibility.Visible : Visibility.Collapsed;

        (PageTitle.Text, PageSubtitle.Text, NextBtn.Content) = _flow.Step switch
        {
            OnboardingStep.Agent => ("Pick your agent", "Choose a cloud model, a local Ollama server, or Demo (no key, dry run only).", "Continue"),
            OnboardingStep.Share => ("What leaves your PC", "Nothing is captured or sent until you agree below.", "I understand"),
            OnboardingStep.Permissions => ("Windows readiness", "Check capture, input and microphone before your first request.", "Continue"),
            OnboardingStep.Voice => ("Voice", "Choose whether Saathi speaks replies aloud or keeps speech local.", "Continue"),
            OnboardingStep.Practice => ("Ready to fly", "Saathi lives in your system tray.", "Done"),
            _ => ("", "", "Continue")
        };

        if (_flow.Step == OnboardingStep.Share)
        {
            ShareText.Text = _state.DisclosureText;
            var apps = WindowList.RunningAppNames();
            ShareAppPicker.ItemsSource = apps;
            ShareAppPicker.SelectedItem = _state.PrivateApp;
        }
        else if (_flow.Step == OnboardingStep.Permissions)
        {
            var mics = AudioRecorder.ListInputs();
            MicReadyTitle.Text = mics.Count > 0 ? $"Microphone — {mics.Count} device(s) ready" : "Microphone — no input detected";
            MicReadyTitle.Foreground = mics.Count > 0 ? AppTheme.Landed : AppTheme.Hold;
            MicReadyDesc.Text = mics.Count > 0
                ? $"Default: {mics[0].Name}. Push to talk listens only while held."
                : "You can still type requests in the Saathi popover.";
        }

        BackBtn.Visibility = _flow.CanGoBack ? Visibility.Visible : Visibility.Collapsed;
        SkipBtn.Visibility = _flow.CanSkip ? Visibility.Visible : Visibility.Collapsed;

        StylePill(PillAgent, PillAgentText, _flow.Step is OnboardingStep.Agent or OnboardingStep.Share);
        StylePill(PillPerms, PillPermsText, _flow.Step == OnboardingStep.Permissions);
        StylePill(PillVoice, PillVoiceText, _flow.Step == OnboardingStep.Voice);
    }

    private static void StylePill(Border b, TextBlock t, bool active)
    {
        b.Background = active ? AppTheme.Canopy : AppTheme.SurfaceSunken;
        t.Foreground = active ? Brushes.White : AppTheme.Ink2;
    }

    private void UpdateProviderUI()
    {
        var p = BrainLaunch.Provider(_state.Provider);
        ProviderHint.Text = p.Vendor == "ollama" ? BrainLaunch.LocalPullHint(_state.Model) : p.KeyHint;
        KeyRow.Visibility = p.KeyAccount != null ? Visibility.Visible : Visibility.Collapsed;
        if (p.KeyAccount != null)
        {
            KeyLabel.Text = $"{p.KeyAccount} (saved in Windows Credential Manager)";
            KeyStatus.Text = SecretStore.Has(p.KeyAccount) ? "Saved in Windows Credential Manager" : "";
        }
    }

    private void PopulateModelList(string providerName, string? current, List<ModelOption>? live = null)
    {
        bool prev = _initializing;
        _initializing = true;
        var items = (live ?? ModelCatalog.CuratedFor(providerName)).Select(m => m.Id).ToList();
        if (!string.IsNullOrWhiteSpace(current) && !items.Contains(current, StringComparer.OrdinalIgnoreCase))
            items.Insert(0, current);
        ModelCombo.ItemsSource = items;
        ModelCombo.Text = current ?? "";
        _initializing = prev;
    }

    private async Task RefreshModelsAsync(string providerName)
    {
        var live = await ModelCatalog.FetchAsync(providerName, SecretStore.Read);
        if (!IsLoaded) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (IsLoaded && string.Equals(_state.Provider, providerName, StringComparison.OrdinalIgnoreCase))
                PopulateModelList(providerName, _state.Model, live);
        });
    }

    private void OnProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || ProviderCombo.SelectedItem is not string name) return;
        _state.Provider = name;
        _state.Model = ModelChoice.PreselectedModel(name);
        PopulateModelList(name, _state.Model);
        _ = RefreshModelsAsync(name);
        UpdateProviderUI();
    }

    private void OnModelSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || ModelCombo.SelectedItem is not string m || string.IsNullOrWhiteSpace(m)) return;
        _state.Model = m.Trim();
    }

    private void OnModelBlur(object sender, RoutedEventArgs e)
    {
        if (!_initializing && !string.IsNullOrWhiteSpace(ModelCombo.Text))
            _state.Model = ModelCombo.Text.Trim();
    }

    private void OnSaveKey(object sender, RoutedEventArgs e)
    {
        var p = BrainLaunch.Provider(_state.Provider);
        if (p.KeyAccount == null || string.IsNullOrWhiteSpace(KeyInput.Password)) return;
        if (_state.SaveApiKey(p.KeyAccount, KeyInput.Password))
        {
            KeyInput.Clear();
            KeyStatus.Text = "Saved securely in Windows Credential Manager";
            KeyStatus.Foreground = AppTheme.Landed;
        }
        else
        {
            KeyStatus.Text = "Could not save key to Credential Manager.";
            KeyStatus.Foreground = AppTheme.Cutaway;
        }
    }

    private void OnFirstLook(object sender, RoutedEventArgs e) => _state.RunFirstLook();

    private void OnCaptureModeChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        bool priv = RadioPrivate.IsChecked == true;
        _state.CaptureMode = priv ? CaptureMode.App : CaptureMode.Screen;
        ShareAppPicker.Visibility = priv ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnShareAppChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ShareAppPicker.SelectedItem is string s) _state.PrivateApp = s;
    }

    private void OnVoiceToggle(object sender, RoutedEventArgs e)
    {
        if (!_initializing) _state.VoiceOn = SpeakRepliesCheck.IsChecked == true;
    }

    private void OnVoiceLocalToggle(object sender, RoutedEventArgs e)
    {
        if (!_initializing) _state.VoiceLocal = VoiceLocalCheck.IsChecked == true;
    }

    private void OnTestVoice(object sender, RoutedEventArgs e) => _state.PlayTestReply();

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (_flow.Back()) RenderStep();
    }

    private void OnSkip(object sender, RoutedEventArgs e)
    {
        var facts = new OnboardingFlow.Facts(_state.DisclosureAccepted, true);
        if (_flow.Skip(facts)) RenderStep();
    }

    private void OnNext(object sender, RoutedEventArgs e)
    {
        if (_flow.Step == OnboardingStep.Share) _state.AcceptDisclosure();
        var facts = new OnboardingFlow.Facts(_state.DisclosureAccepted, false);
        if (_flow.Next(facts))
        {
            if (_flow.Finished)
            {
                _state.Onboarded = true;
                Close();
                _ = _state.ConnectAsync();
            }
            else RenderStep();
        }
    }
}
