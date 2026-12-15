using System.Windows;
using VisionFlow.Themes;

namespace VisionFlow.Views;

public partial class MessageWindow : Window
{
    private MessageBoxResult answer;
    private MessageWindow() => InitializeComponent();
    private void Prepare(object? sender, EventArgs e) => WindowAppearance.Apply(this);
    private void Choose(object sender, RoutedEventArgs e)
    {
        if (sender == Decline) answer = MessageBoxResult.No;
        else answer = Decline.IsVisible ? MessageBoxResult.Yes : MessageBoxResult.OK;
        DialogResult = true;
    }

    internal static MessageBoxResult Show(Window owner, string message, string title = "VisionFlow",
        MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.None,
        MessageBoxResult initial = MessageBoxResult.None)
    {
        var dialog = new MessageWindow { Owner = owner, Title = title };
        dialog.Body.Text = message;
        bool ok = buttons == MessageBoxButton.OK;
        bool cancel = buttons == MessageBoxButton.YesNoCancel;
        dialog.answer = cancel ? MessageBoxResult.Cancel : ok ? MessageBoxResult.OK : MessageBoxResult.No;
        dialog.Decline.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        dialog.CancelButton.Visibility = cancel ? Visibility.Visible : Visibility.Collapsed;
        dialog.Decline.Content = cancel ? "저장 안 함" : "아니요";
        dialog.Accept.Content = ok ? "확인" : cancel ? "저장" : icon == MessageBoxImage.Warning ? "실행" : "예";
        var focus = ok ? dialog.Accept : initial == MessageBoxResult.Cancel ? dialog.CancelButton : dialog.Decline;
        focus.IsDefault = true;
        dialog.Loaded += (_, _) => focus.Focus();
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) dialog.Close(); };
        dialog.ShowDialog();
        return dialog.answer;
    }
}
