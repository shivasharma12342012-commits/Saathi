using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using Saathi.Windows.Core;
using Saathi.Windows.Platform;
using Shortcut = Saathi.Windows.Core.Shortcut;
using InputMode = Saathi.Windows.Core.InputMode;
using CaptureMode = Saathi.Windows.Core.CaptureMode;

namespace Saathi.Windows.UI;

public partial class SettingsWindow : Window
{
    private readonly AppState _state;
    private bool _loading = true;

    public SettingsWindow(AppState state, int initialPane = 0)
    {
        InitializeComponent();
        _state = state;
        PopulateControls();
        NavList.SelectedIndex = Math.Clamp(initialPane, 0, 6);
        _loading = false;
    }

    private void PopulateControls()
    {
        ModeCombo.ItemsSource = new[] { "Dry-run", "Background", "Drive", "Guide" };
        ModeCombo.SelectedIndex = (int)_state.Mode;
        CursorSkinCombo.ItemsSource = new[] { "Bibata Modern Classic", "Saathi Mark" };
        CursorSkinCombo.SelectedIndex = _state.CursorSkin == CursorSkinKind.SaathiMark ? 1 : 0;
        CursorSpeedCombo.ItemsSource = new[] { "Slow", "Normal", "Fast" };
        CursorSpeedCombo.SelectedIndex = (int)_state.CursorSpeed;
        SmoothCursorCheck.IsChecked = _state.SmoothCursor;
        ShowBuddyCheck.IsChecked = _state.ShowBuddy;
        FollowCursorCheck.IsChecked = _state.FollowCursor;
        DrawingOnCheck.IsChecked = _state.DrawingOn;
        DrawingsVisibleCheck.IsChecked = _state.DrawingsVisible;
        AutoStartCheck.IsChecked = _state.AutoStartBrain;

        BrainUrlBox.Text = _state.BrainUrl;
        SettingsProviderCombo.ItemsSource = BrainLaunch.Providers.Select(p => p.Name).ToList();
        SettingsProviderCombo.SelectedItem = _state.Provider;
        PopulateModelDropdown(_state.Provider, _state.Model);
        _ = RefreshModelDropdownAsync(_state.Provider);
        KeyAccountCombo.ItemsSource = BrainLaunch.KeyAccounts;
        KeyAccountCombo.SelectedIndex = 0;
        RefreshKeyStatus();

        SettingsVoiceOn.IsChecked = _state.VoiceOn;
        VoiceEngineCombo.ItemsSource = new[] { "Windows (offline)", "OpenAI (cloud)" };
        VoiceEngineCombo.SelectedIndex = _state.VoiceEngine == SpeechEngineKind.OpenAI ? 1 : 0;
        RefreshVoices();
        VoiceRateSlider.Value = _state.VoiceRate;
        var mics = AudioRecorder.ListInputs();
        var micNames = new List<string> { "System default" };
        micNames.AddRange(mics.Select(m => m.Name));
        MicCombo.ItemsSource = micNames;
        MicCombo.SelectedItem = _state.MicrophoneId != null && micNames.Contains(_state.MicrophoneId) ? _state.MicrophoneId : "System default";
        SpeechModelCombo.ItemsSource = SpeechToTextOption.All.Select(o => o.Label).ToList();
        var sttMatch = Array.FindIndex(SpeechToTextOption.All, o => string.Equals(o.Spec, _state.SpeechModel, StringComparison.OrdinalIgnoreCase));
        SpeechModelCombo.SelectedIndex = Math.Max(0, sttMatch);
        SettingsVoiceLocal.IsChecked = _state.VoiceLocal;
        RefreshSttKeyPanel();
        VoiceLangCombo.ItemsSource = BrainLaunch.VoiceLanguages.Select(l => l.Name).ToList();
        var langIdx = Array.FindIndex(BrainLaunch.VoiceLanguages, l => l.Code == _state.VoiceLanguage);
        VoiceLangCombo.SelectedIndex = Math.Max(0, langIdx);

        ConfirmRiskyCheck.IsChecked = _state.ConfirmRisky;
        CountdownSlider.Value = _state.CountdownSeconds;
        CountdownLabel.Text = $"{_state.CountdownSeconds} s";
        DriveConsentCheck.IsChecked = _state.DriveConsent;
        ToleranceCombo.ItemsSource = new[] { "Standard", "Strict", "Relaxed" };
        ToleranceCombo.SelectedIndex = (int)_state.PointerTolerance;

        TalkShortcutBox.Text = _state.TalkShortcut.Display;
        OpenShortcutBox.Text = _state.OpenShortcut?.Display ?? "None";

        CaptureScopeCombo.ItemsSource = new[] { "Whole screen", "Private mode: one app" };
        CaptureScopeCombo.SelectedIndex = _state.CaptureMode == CaptureMode.App ? 1 : 0;
        PrivateAppCombo.ItemsSource = WindowList.RunningAppNames();
        PrivateAppCombo.SelectedItem = _state.PrivateApp;
        MemoryCheck.IsChecked = _state.MemoryEnabled;
        AppNotesCheck.IsChecked = _state.AppNotesEnabled;
        PrivacyIndicator.Text = _state.SendingText;
    }

    private void RefreshVoices()
    {
        if (VoiceEngineCombo.SelectedIndex == 1)
            VoiceNameCombo.ItemsSource = SpeechSettings.CloudVoices;
        else
            VoiceNameCombo.ItemsSource = SystemSpeechEngine.InstalledVoices();
        if (!string.IsNullOrEmpty(_state.VoiceName))
            VoiceNameCombo.SelectedItem = _state.VoiceName;
    }

    private void RefreshKeyStatus()
    {
        var acc = KeyAccountCombo.SelectedItem as string;
        if (acc == null) return;
        KeySavedLabel.Text = SecretStore.Has(acc) ? "Saved in Windows Credential Manager" : "Not saved";
        KeySavedLabel.Foreground = SecretStore.Has(acc) ? AppTheme.Landed : AppTheme.Ink3;
    }

    private void RefreshSttKeyPanel()
    {
        bool local = SettingsVoiceLocal.IsChecked == true;
        SpeechModelCombo.IsEnabled = !local;
        var opt = SpeechModelCombo.SelectedIndex >= 0 && SpeechModelCombo.SelectedIndex < SpeechToTextOption.All.Length
            ? SpeechToTextOption.All[SpeechModelCombo.SelectedIndex]
            : SpeechToTextOption.All[0];
        var acc = local ? null : opt.KeyAccount;
        if (acc == null)
        {
            SttKeyPanel.Visibility = Visibility.Collapsed;
            return;
        }
        SttKeyPanel.Visibility = Visibility.Visible;
        SttKeyLabel.Text = $"{acc} (for {opt.Label})";
        bool saved = SecretStore.Has(acc);
        SttKeySavedLabel.Text = saved ? "Saved in Windows Credential Manager" : "Not saved";
        SttKeySavedLabel.Foreground = saved ? AppTheme.Landed : AppTheme.Ink3;
    }

    private void OnPaneChanged(object sender, SelectionChangedEventArgs e)
    {
        int i = NavList.SelectedIndex;
        PaneHeading.Text = (NavList.SelectedItem as ListBoxItem)?.Content?.ToString() ?? "Settings";
        PaneGeneral.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
        PaneModels.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
        PaneVoice.Visibility = i == 2 ? Visibility.Visible : Visibility.Collapsed;
        PaneSafety.Visibility = i == 3 ? Visibility.Visible : Visibility.Collapsed;
        PaneShortcuts.Visibility = i == 4 ? Visibility.Visible : Visibility.Collapsed;
        PanePrivacy.Visibility = i == 5 ? Visibility.Visible : Visibility.Collapsed;
        PaneAbout.Visibility = i == 6 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ModeCombo.SelectedIndex < 0) return;
        _state.Mode = (InputMode)ModeCombo.SelectedIndex;
    }

    private void OnCursorSkinChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CursorSkinCombo.SelectedIndex < 0) return;
        _state.CursorSkin = CursorSkinCombo.SelectedIndex == 1 ? CursorSkinKind.SaathiMark : CursorSkinKind.Bibata;
    }

    private void OnCursorSpeedChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CursorSpeedCombo.SelectedIndex < 0) return;
        _state.CursorSpeed = (CursorSpeed)CursorSpeedCombo.SelectedIndex;
    }

    private void OnGeneralChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _state.SmoothCursor = SmoothCursorCheck.IsChecked == true;
        _state.ShowBuddy = ShowBuddyCheck.IsChecked == true;
        _state.FollowCursor = FollowCursorCheck.IsChecked == true;
        _state.DrawingOn = DrawingOnCheck.IsChecked == true;
        _state.DrawingsVisible = DrawingsVisibleCheck.IsChecked == true;
        _state.AutoStartBrain = AutoStartCheck.IsChecked == true;
    }

    private void OnRerunOnboarding(object sender, RoutedEventArgs e)
    {
        Close();
        _state.RunOnboardingRequested?.Invoke();
    }

    private void OnBrainUrlBlur(object sender, RoutedEventArgs e)
    {
        if (BrainLaunch.IsValidSessionUrl(BrainUrlBox.Text)) _state.BrainUrl = BrainUrlBox.Text.Trim();
        else BrainUrlBox.Text = _state.BrainUrl;
    }

    private void PopulateModelDropdown(string providerName, string? currentModel, List<ModelOption>? live = null)
    {
        bool prev = _loading;
        _loading = true;
        var items = (live ?? ModelCatalog.CuratedFor(providerName)).Select(m => m.Id).ToList();
        if (!string.IsNullOrWhiteSpace(currentModel) && !items.Contains(currentModel, StringComparer.OrdinalIgnoreCase))
            items.Insert(0, currentModel);
        SettingsModelCombo.ItemsSource = items;
        SettingsModelCombo.Text = currentModel ?? "";
        _loading = prev;
    }

    private async Task RefreshModelDropdownAsync(string providerName, bool forceRefresh = false)
    {
        var fetched = await ModelCatalog.FetchDetailedAsync(providerName, SecretStore.Read, forceRefresh);
        if (!IsLoaded) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded || !string.Equals(_state.Provider, providerName, StringComparison.OrdinalIgnoreCase)) return;
            PopulateModelDropdown(providerName, _state.Model, fetched.Models);
            if (!string.IsNullOrEmpty(fetched.Warning))
            {
                ModelStatusLabel.Text = fetched.Warning;
                ModelStatusLabel.Visibility = Visibility.Visible;
            }
            else
            {
                ModelStatusLabel.Visibility = Visibility.Collapsed;
            }
        });
    }

    private void OnSettingsProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SettingsProviderCombo.SelectedItem is not string name) return;
        _state.Provider = name;
        _state.Model = ModelChoice.PreselectedModel(name);
        PopulateModelDropdown(name, _state.Model);
        _ = RefreshModelDropdownAsync(name);
        _ = _state.RestartBrainIfRunningAsync();
    }

    private void OnSettingsModelSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SettingsModelCombo.SelectedItem is not string m || string.IsNullOrWhiteSpace(m)) return;
        _state.Model = m.Trim();
        _ = _state.RestartBrainIfRunningAsync();
    }

    private void OnSettingsModelBlur(object sender, RoutedEventArgs e)
    {
        if (!_loading && !string.IsNullOrWhiteSpace(SettingsModelCombo.Text))
        {
            _state.Model = SettingsModelCombo.Text.Trim();
            _ = _state.RestartBrainIfRunningAsync();
        }
    }

    private void OnRefreshModels(object sender, RoutedEventArgs e) => _ = RefreshModelDropdownAsync(_state.Provider, forceRefresh: true);

    private void OnKeyAccountChanged(object sender, SelectionChangedEventArgs e) => RefreshKeyStatus();

    private void OnSaveSettingsKey(object sender, RoutedEventArgs e)
    {
        if (KeyAccountCombo.SelectedItem is not string acc || string.IsNullOrWhiteSpace(SettingsKeyBox.Password)) return;
        _state.SaveApiKey(acc, SettingsKeyBox.Password);
        SettingsKeyBox.Clear();
        SettingsProviderCombo.SelectedItem = _state.Provider;
        PopulateModelDropdown(_state.Provider, _state.Model);
        RefreshKeyStatus();
        RefreshSttKeyPanel();
    }

    private void OnSaveSttKey(object sender, RoutedEventArgs e)
    {
        var opt = SpeechModelCombo.SelectedIndex >= 0 && SpeechModelCombo.SelectedIndex < SpeechToTextOption.All.Length
            ? SpeechToTextOption.All[SpeechModelCombo.SelectedIndex]
            : SpeechToTextOption.All[0];
        if (opt.KeyAccount == null || string.IsNullOrWhiteSpace(SttKeyBox.Password)) return;
        _state.SaveApiKey(opt.KeyAccount, SttKeyBox.Password);
        SttKeyBox.Clear();
        SettingsProviderCombo.SelectedItem = _state.Provider;
        PopulateModelDropdown(_state.Provider, _state.Model);
        RefreshKeyStatus();
        RefreshSttKeyPanel();
    }

    private void OnDeleteSettingsKey(object sender, RoutedEventArgs e)
    {
        if (KeyAccountCombo.SelectedItem is not string acc) return;
        SecretStore.Delete(acc);
        ModelCatalog.ClearCache();
        RefreshKeyStatus();
        RefreshSttKeyPanel();
    }

    private void OnVoiceSettingsChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _state.VoiceOn = SettingsVoiceOn.IsChecked == true;
        var nextEngine = VoiceEngineCombo.SelectedIndex == 1 ? SpeechEngineKind.OpenAI : SpeechEngineKind.System;
        if (nextEngine != _state.VoiceEngine)
        {
            _state.VoiceEngine = nextEngine;
            RefreshVoices();
        }
        if (VoiceNameCombo.SelectedItem is string vn) _state.VoiceName = vn;
        _state.MicrophoneId = MicCombo.SelectedIndex > 0 ? MicCombo.SelectedItem as string : null;
        var pickedStt = SpeechModelCombo.SelectedIndex >= 0 && SpeechModelCombo.SelectedIndex < SpeechToTextOption.All.Length
            ? SpeechToTextOption.All[SpeechModelCombo.SelectedIndex].Spec
            : _state.SpeechModel;
        if (SpeechToTextOption.KeyAccountFor(pickedStt) != null && !string.Equals(pickedStt, _state.SpeechModel, StringComparison.OrdinalIgnoreCase))
        {
            // User explicitly selected a cloud hearing model: turn off local-only override automatically.
            SettingsVoiceLocal.IsChecked = false;
        }
        _state.VoiceLocal = SettingsVoiceLocal.IsChecked == true;
        _state.SpeechModel = pickedStt;
        if (VoiceLangCombo.SelectedIndex >= 0 && VoiceLangCombo.SelectedIndex < BrainLaunch.VoiceLanguages.Length)
            _state.VoiceLanguage = BrainLaunch.VoiceLanguages[VoiceLangCombo.SelectedIndex].Code;
        RefreshSttKeyPanel();
    }

    private void OnVoiceRateChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loading) _state.VoiceRate = e.NewValue;
    }

    private void OnPlayTestReply(object sender, RoutedEventArgs e) => _state.PlayTestReply();

    private void OnSafetyChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _state.ConfirmRisky = ConfirmRiskyCheck.IsChecked == true;
        _state.DriveConsent = DriveConsentCheck.IsChecked == true;
        if (ToleranceCombo.SelectedIndex >= 0)
            _state.PointerTolerance = (PointerTolerance)ToleranceCombo.SelectedIndex;
    }

    private void OnCountdownChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        int sec = (int)Math.Round(e.NewValue);
        _state.CountdownSeconds = sec;
        CountdownLabel.Text = $"{sec} s";
    }

    private Shortcut? CaptureShortcut(System.Windows.Input.KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return null;
        int vk = KeyInterop.VirtualKeyFromKey(key);
        var mods = ShortcutMods.None;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mods |= ShortcutMods.Ctrl;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mods |= ShortcutMods.Alt;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mods |= ShortcutMods.Shift;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) mods |= ShortcutMods.Win;
        return new Shortcut((uint)vk, mods);
    }

    private void OnRecordTalkShortcut(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        var sc = CaptureShortcut(e);
        if (sc == null) return;
        var conflict = Shortcut.CheckConflict(sc, _state.OpenShortcut != null ? [_state.OpenShortcut] : []);
        if (conflict != null) { ShortcutStatusText.Text = conflict.Value.Message; return; }
        ShortcutStatusText.Text = "";
        _state.TalkShortcut = sc;
        TalkShortcutBox.Text = sc.Display;
    }

    private void OnResetTalkShortcut(object sender, RoutedEventArgs e)
    {
        _state.TalkShortcut = Shortcut.DefaultTalk;
        TalkShortcutBox.Text = _state.TalkShortcut.Display;
        ShortcutStatusText.Text = "";
    }

    private void OnRecordOpenShortcut(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        var sc = CaptureShortcut(e);
        if (sc == null) return;
        var conflict = Shortcut.CheckConflict(sc, [_state.TalkShortcut]);
        if (conflict != null) { ShortcutStatusText.Text = conflict.Value.Message; return; }
        ShortcutStatusText.Text = "";
        _state.OpenShortcut = sc;
        OpenShortcutBox.Text = sc.Display;
    }

    private void OnResetOpenShortcut(object sender, RoutedEventArgs e)
    {
        _state.OpenShortcut = Shortcut.DefaultOpen;
        OpenShortcutBox.Text = _state.OpenShortcut.Display;
        ShortcutStatusText.Text = "";
    }

    private void OnPrivacyChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _state.CaptureMode = CaptureScopeCombo.SelectedIndex == 1 ? CaptureMode.App : CaptureMode.Screen;
        if (PrivateAppCombo.SelectedItem is string app) _state.PrivateApp = app;
        _state.MemoryEnabled = MemoryCheck.IsChecked == true;
        _state.AppNotesEnabled = AppNotesCheck.IsChecked == true;
        PrivacyIndicator.Text = _state.SendingText;
    }

    private void OnOpenAppNotesFolder(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(SettingsStore.SaathiHomeDir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SettingsStore.SaathiHomeDir}\"") { UseShellExecute = true });
    }

    private void OnCopyReport(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(_state.BuildDiagnosticReport());
            ReportStatus.Text = "Diagnostic report copied to clipboard.";
        }
        catch (Exception ex)
        {
            ReportStatus.Text = $"Could not copy: {ex.Message}";
        }
    }

    private void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(SettingsStore.LogsDir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SettingsStore.LogsDir}\"") { UseShellExecute = true });
    }
}
