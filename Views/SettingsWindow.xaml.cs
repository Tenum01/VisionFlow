using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VisionFlow.Configuration;
using VisionFlow.ViewModels;

namespace VisionFlow.Views;

public partial class SettingsWindow : Window
{
    private void Prepare(object? sender, EventArgs e) => Themes.WindowAppearance.Apply(this);
    private readonly Func<AppSettings, Task> register;
    internal AppSettings Result { get; private set; }
    internal int? Limit { get; private set; }
    private bool saving;

    internal SettingsWindow(AppSettings settings, ExecutionSettings? execution, Func<AppSettings, Task> apply)
    {
        InitializeComponent();
        register = apply;
        Result = settings;
        Skip.IsChecked = settings.SkipTestConfirmation && settings.TestConfirmed;
        Skip.IsEnabled = settings.TestConfirmed;
        if (!settings.TestConfirmed) Skip.Content += " (최초 확인 후 사용)";
        DataContext = new SettingsViewModel(settings.Hotkeys);
        Mode.ItemsSource = new[] { "시스템 설정", "라이트", "다크" };
        Mode.SelectedIndex = (int)settings.Theme;
        if (execution == null) ProjectOptions.Visibility = Visibility.Collapsed;
        Cycles.Text = execution?.CycleLimit?.ToString() ?? "";
        Closing += (_, e) => e.Cancel = saving;
    }

    internal void RefreshKeys(HotkeySettings keys)
    {
        if (saving || Result.Hotkeys == keys) return;
        Result = Result with { Hotkeys = keys };
        DataContext = new SettingsViewModel(keys);
        Error.Text = "다른 창에서 변경한 공통 단축키를 적용했습니다.";
    }

    internal void CaptureExisting(string name)
    {
        if (Keyboard.FocusedElement is TextBox { Tag: string field })
            ((SettingsViewModel)DataContext).Change(field, name switch
            {
                "Start" => Result.Hotkeys.Start, "Stop" => Result.Hotkeys.Stop, _ => Result.Hotkeys.Pause
            });
    }

    private void Record(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Tab or Key.Escape) return;
        e.Handled = true;
        if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        ((SettingsViewModel)DataContext).Change((string)((TextBox)sender).Tag,
            new Hotkey(KeyInterop.VirtualKeyFromKey(key), (int)Keyboard.Modifiers));
    }

    private void Reset(object sender, RoutedEventArgs e) => DataContext = new SettingsViewModel(new AppSettings(1).Hotkeys);

    private async void Apply(object sender, RoutedEventArgs e)
    {
        if (saving) return;
        try
        {
            Limit = string.IsNullOrWhiteSpace(Cycles.Text) ? null : int.Parse(Cycles.Text);
            if (Limit <= 0) throw new ArgumentException("반복 횟수는 1 이상이어야 합니다.");
            var next = Result with { Theme = (Theme)Mode.SelectedIndex, SkipTestConfirmation = Skip.IsChecked == true, Hotkeys = ((SettingsViewModel)DataContext).Shortcuts };
            SettingsValidator.Validate(next);
            saving = true;
            IsEnabled = false;
            await register(next);
            Result = next;
            saving = false;
            DialogResult = true;
        }
        catch (Exception ex) { Error.Text = ex.Message; }
        finally { saving = false; IsEnabled = true; }
    }
}
