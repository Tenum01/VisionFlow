using System.Windows;
using VisionFlow.Capture;
using VisionFlow.Configuration;

namespace VisionFlow.Views;

public partial class TargetWindow : Window
{
    private void Prepare(object? sender, EventArgs e) => Themes.WindowAppearance.Apply(this);
    private record Choice(WindowTarget Window, string Process, bool TaskWindow)
    {
        public string Title => Window.Title;
        public string Detail => $"{Process}    ·    PID {Window.ProcessId}";
    }
    internal WindowTarget? Result { get; private set; }
    private int version;

    public TargetWindow()
    {
        InitializeComponent();
        Loaded += Refresh;
    }

    private async void Refresh(object sender, RoutedEventArgs e)
    {
        int request = ++version;
        try
        {
            var options = await Task.Run(() => WindowTarget.EnumerateWindows()
                .Where(t => t.ProcessId != Environment.ProcessId && !t.IsCloaked)
                .Select(t => new Choice(t, TargetSettings.Identify(t)?.ProcessName ?? "프로세스 정보 없음", t.IsTaskWindow))
                .ToArray());
            if (request == version && IsLoaded)
            {
                choices = options;
                Filter(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
    }

    private Choice[] choices = [];

    private void Filter(object sender, EventArgs e)
    {
        if (Windows == null) return;
        var query = Search.Text.Trim();
        var filtered = choices.Where(c => (ShowAll.IsChecked == true || c.TaskWindow) &&
            (c.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            c.Detail.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        Windows.ItemsSource = filtered;
        Count.Text = $"검색 결과 {filtered.Length}개";
    }

    private void Pick(object sender, RoutedEventArgs e)
    {
        var picker = new WindowPicker { Owner = this, ShowAll = ShowAll.IsChecked == true };
        try
        {
            if (Themes.WindowAppearance.ShowSelection(picker, this)) Select(picker.Result);
        }
        catch (Exception ex) { Feedback.Text = ex.Message; }
    }

    private void Apply(object sender, RoutedEventArgs e) => Select((Windows.SelectedItem as Choice)?.Window);

    private void Select(WindowTarget? window)
    {
        if (window == null || !window.IsValid() || window.ProcessId == Environment.ProcessId)
        {
            Feedback.Text = "유효한 외부 프로그램 창을 선택해 주세요.";
            return;
        }
        Result = window;
        DialogResult = true;
    }
}
