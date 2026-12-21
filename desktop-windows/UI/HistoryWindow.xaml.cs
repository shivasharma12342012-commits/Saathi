using Saathi.Windows.Core;

namespace Saathi.Windows.UI;

public partial class HistoryWindow : Window
{
    private readonly AppState _state;
    private TaskRecord? _selected;

    public HistoryWindow(AppState state)
    {
        InitializeComponent();
        _state = state;
        RefreshList();
    }

    private void RefreshList()
    {
        var term = SearchBox.Text.Trim();
        var list = string.IsNullOrEmpty(term)
            ? _state.Tasks.ToList()
            : _state.Tasks.Where(t => t.Title.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        TasksList.ItemsSource = list;
        if (_selected == null && list.Count > 0) TasksList.SelectedIndex = 0;
        else if (list.Count == 0)
        {
            EmptyText.Visibility = Visibility.Visible;
            DetailPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RefreshList();
    }

    private void OnTaskSelected(object sender, SelectionChangedEventArgs e)
    {
        if (TasksList.SelectedItem is not TaskRecord t) return;
        _selected = t;
        EmptyText.Visibility = Visibility.Collapsed;
        DetailPanel.Visibility = Visibility.Visible;
        DetailTitle.Text = t.Title;
        DetailMeta.Text = $"{t.Started.LocalDateTime:g} · {t.Mode} · {t.Steps.Count} actions · {t.DurationSeconds:F1} s";
        StepsContainer.Children.Clear();
        double scale = Math.Max(1.0, t.Steps.Select(s => s.TotalMs).DefaultIfEmpty(1.0).Max());

        for (int i = 0; i < t.Steps.Count; i++)
        {
            var s = t.Steps[i];
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });

            var num = new TextBlock { Text = (i + 1).ToString(), FontFamily = new FontFamily("Consolas"), Foreground = AppTheme.Ink3, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(num, 0);
            var line = new TextBlock { Text = s.Line, FontFamily = new FontFamily("Consolas"), FontSize = 11.5, Foreground = AppTheme.Ink, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(line, 1);

            var bar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Height = 10 };
            (double? Val, string Hex)[] segs = [
                (s.See, "#8C919C"), (s.Send, "#B5BAC4"), (s.Think, "#FF6233"),
                (s.Act, "#FF8F61"), (s.App, "#5E9BFF"), (s.Check, "#A2C4FF")
            ];
            foreach (var (val, hex) in segs)
            {
                if (val is > 0)
                    bar.Children.Add(new Border
                    {
                        Width = Math.Max(2, val.Value / scale * 180),
                        Height = 10,
                        Margin = new Thickness(0, 0, 1, 0),
                        Background = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!
                    });
            }
            Grid.SetColumn(bar, 2);

            var total = new TextBlock { Text = $"{s.TotalMs / 1000.0:F2} s", FontFamily = new FontFamily("Consolas"), FontSize = 11, Foreground = AppTheme.Ink2, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(total, 3);

            row.Children.Add(num); row.Children.Add(line); row.Children.Add(bar); row.Children.Add(total);
            StepsContainer.Children.Add(row);
        }
    }

    private void OnReplay(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        _state.Mode = InputMode.DryRun;
        _state.Ask(_selected.Title, replay: true);
    }

    private void OnCopyLog(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        var text = string.Join(Environment.NewLine, _selected.Steps.Select(s => $"{s.Line}\t{s.TotalMs / 1000.0:F2} s"));
        try { System.Windows.Clipboard.SetText(text); } catch { }
    }
}
