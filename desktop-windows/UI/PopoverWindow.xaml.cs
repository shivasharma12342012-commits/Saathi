using System.Windows.Input;
using Saathi.Windows.Core;
using InputMode = Saathi.Windows.Core.InputMode;

namespace Saathi.Windows.UI;

public partial class PopoverWindow : Window
{
    private readonly AppState _state;
    public bool KeepOpenForShots { get; set; }

    public PopoverWindow(AppState state)
    {
        InitializeComponent();
        _state = state;
        LogoMark.Data = AppTheme.CreateSaathiMarkGeometry(18);
        LogoMark.Fill = AppTheme.Canopy;
        _state.PropertyChanged += OnStateChanged;
        Closed += (_, _) => _state.PropertyChanged -= OnStateChanged;
        Refresh();
    }

    private void OnStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted)
            _ = Dispatcher.BeginInvoke(Refresh);
    }

    public void Refresh()
    {
        StatusDot.Fill = _state.StatusColor;
        StatusLabel.Text = _state.StatusText;
        TalkHint.Text = $"Hold {_state.TalkShortcut.Display} to talk";
        ModelChipBtn.Content = $"{_state.Provider} · {_state.Model} · {_state.SpeedPreset}";

        bool unreachable = _state.Status.Kind == ConnectionKind.Unreachable;
        if (!string.IsNullOrEmpty(_state.BrainNote) && _state.Status.Kind != ConnectionKind.Connected)
        {
            BrainBanner.Visibility = Visibility.Visible;
            BrainBannerText.Text = _state.BrainNote;
        }
        else BrainBanner.Visibility = Visibility.Collapsed;

        var offer = _state.ModelOffer;
        if (offer != null)
        {
            OfferBanner.Visibility = Visibility.Visible;
            OfferText.Text = offer.Note;
            OfferBtn.Content = offer.Title;
        }
        else OfferBanner.Visibility = Visibility.Collapsed;

        if (_state.Status.Kind == ConnectionKind.Connected)
        {
            SendingRow.Visibility = Visibility.Visible;
            SendingText.Text = _state.SendingText;
        }
        else SendingRow.Visibility = Visibility.Collapsed;

        MicBtn.Background = _state.Listening ? AppTheme.Canopy : Brushes.Transparent;

        StyleModeButton(ModeDryRun, InputMode.DryRun);
        StyleModeButton(ModeBg, InputMode.Background);
        StyleModeButton(ModeDrive, InputMode.Drive);
        StyleModeButton(ModeGuide, InputMode.Guide);
        ModeDrive.IsEnabled = _state.DriveConsent || true; // clicking without consent opens Settings note

        LiveBtn.Background = _state.Live ? AppTheme.Canopy : AppTheme.SurfaceSunken;
        LiveBtn.Foreground = _state.Live ? Brushes.White : AppTheme.Ink2;

        if (_state.HasAnswer)
        {
            AnswerCard.Visibility = Visibility.Visible;
            AnswerText.Text = _state.Answer;
            AnswerText.Foreground = _state.AnswerIsProblem ? AppTheme.Cutaway : AppTheme.Ink;
            InsertBtn.Visibility = _state.AnswerIsProblem ? Visibility.Collapsed : Visibility.Visible;
        }
        else AnswerCard.Visibility = Visibility.Collapsed;

        var cur = _state.CurrentTask;
        if (cur != null)
        {
            ActiveTaskPanel.Visibility = Visibility.Visible;
            ActiveTaskTitle.Text = cur.Title;
            ActiveStepsList.ItemsSource = cur.Steps.TakeLast(5).ToList();
        }
        else ActiveTaskPanel.Visibility = Visibility.Collapsed;

        var rec = _state.RecentTasks.ToList();
        RecentList.ItemsSource = rec;
        NoRecentText.Visibility = rec.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (unreachable)
            BrainBanner.Background = AppTheme.Freeze(new(Color.FromArgb(34, 227, 54, 90)));
    }

    private void StyleModeButton(System.Windows.Controls.Button btn, InputMode m)
    {
        bool active = _state.EffectiveMode == m;
        btn.Background = active ? (Brush)System.Windows.Application.Current.Resources["ThemeModeActive"] : Brushes.Transparent;
        btn.Foreground = active ? AppTheme.Ink : AppTheme.Ink2;
        btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void OnAskTextChanged(object sender, TextChangedEventArgs e)
    {
        AskPlaceholder.Visibility = string.IsNullOrEmpty(AskBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ToggleNearTray()
    {
        if (IsVisible)
        {
            Hide();
            return;
        }
        Refresh();
        var work = SystemParameters.WorkArea;
        Left = work.Right - Width - 12;
        Top = work.Bottom - Math.Max(ActualHeight, 400) - 12;
        Show();
        Activate();
        AskBox.Focus();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (!KeepOpenForShots) Hide();
    }

    private void OnAskKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _state.Ask(AskBox.Text);
            AskBox.Text = "";
        }
        else if (e.Key == Key.Escape)
        {
            Hide();
        }
    }

    private void OnSendClick(object sender, RoutedEventArgs e)
    {
        _state.Ask(AskBox.Text);
        AskBox.Text = "";
    }

    private void OnMicToggle(object sender, RoutedEventArgs e)
    {
        if (_state.Listening) _state.StopListening();
        else _state.StartListening();
    }

    private void OnModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string tag })
        {
            var m = InputModeExt.Parse(tag);
            if (m == InputMode.Drive && !_state.DriveConsent)
            {
                _state.Answer = "Allow Drive mode first in Settings > Safety.";
                _state.AnswerIsProblem = false;
                _state.OpenSettingsRequested?.Invoke();
                return;
            }
            _state.Mode = m;
            Refresh();
        }
    }

    private async void OnLiveClick(object sender, RoutedEventArgs e) => await _state.ToggleLiveAsync();
    private void OnRetry(object sender, RoutedEventArgs e) => _ = _state.ConnectAsync();
    private void OnStop(object sender, RoutedEventArgs e) => _state.StopEverything();
    private void OnCopyAnswer(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_state.Answer))
            try { System.Windows.Clipboard.SetText(_state.Answer); } catch { }
    }
    private void OnInsertAnswer(object sender, RoutedEventArgs e) => _state.InsertAnswer();
    private void OnAcceptOffer(object sender, RoutedEventArgs e)
    {
        if (!_state.AcceptModelOffer()) _state.OpenSettingsRequested?.Invoke();
    }
    private void OnControlCenter(object sender, RoutedEventArgs e) { Hide(); _state.OpenControlCenterRequested?.Invoke(); }
    private void OnSettings(object sender, RoutedEventArgs e) { Hide(); _state.OpenSettingsRequested?.Invoke(); }
    private void OnHistory(object sender, RoutedEventArgs e) { Hide(); _state.OpenHistoryRequested?.Invoke(); }
    private void OnQuit(object sender, RoutedEventArgs e) => System.Windows.Application.Current.Shutdown();
}
