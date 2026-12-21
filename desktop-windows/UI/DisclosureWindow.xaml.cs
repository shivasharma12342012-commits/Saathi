using Saathi.Windows.Core;
using Saathi.Windows.Platform;

namespace Saathi.Windows.UI;

public partial class DisclosureWindow : Window
{
    private readonly AppState _state;

    public DisclosureWindow(AppState state)
    {
        InitializeComponent();
        _state = state;
        LogoMark.Data = AppTheme.CreateSaathiMarkGeometry(24);
        LogoMark.Stroke = AppTheme.Ink;
        LogoMark.StrokeThickness = 2.0;
        LogoMark.Fill = AppTheme.Canopy;
        Refresh();
    }

    private void Refresh()
    {
        BodyText.Text = _state.DisclosureText;
        var newLine = _state.DisclosureNewLine;
        NewLineText.Text = newLine ?? "";
        NewLineText.Visibility = string.IsNullOrEmpty(newLine) ? Visibility.Collapsed : Visibility.Visible;

        bool priv = _state.CaptureMode == CaptureMode.App;
        PrivateRow.Visibility = priv ? Visibility.Visible : Visibility.Collapsed;
        TogglePrivateBtn.Content = priv ? "Share the whole screen" : "Use Private mode instead";
        HintText.Text = priv ? _state.SendingText : Disclosure.PrivateModeHint;
        if (priv)
        {
            var apps = WindowList.RunningAppNames();
            AppPicker.ItemsSource = apps;
            AppPicker.SelectedItem = _state.PrivateApp;
            AcceptBtn.IsEnabled = !string.IsNullOrWhiteSpace(_state.PrivateApp);
        }
        else AcceptBtn.IsEnabled = true;
    }

    private void OnAppSelected(object sender, SelectionChangedEventArgs e)
    {
        if (AppPicker.SelectedItem is string s)
        {
            _state.PrivateApp = s;
            AcceptBtn.IsEnabled = true;
            HintText.Text = _state.SendingText;
        }
    }

    private void OnTogglePrivate(object sender, RoutedEventArgs e)
    {
        _state.CaptureMode = _state.CaptureMode == CaptureMode.Screen ? CaptureMode.App : CaptureMode.Screen;
        Refresh();
    }

    private void OnAccept(object sender, RoutedEventArgs e)
    {
        _state.AcceptDisclosure();
        Close();
        _ = _state.ConnectAsync();
    }
}
