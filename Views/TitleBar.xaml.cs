using System.Windows;
using System.Windows.Controls;

namespace VisionFlow.Views;

public partial class TitleBar : UserControl
{
    public TitleBar() => InitializeComponent();
    private void Dismiss(object sender, RoutedEventArgs e) => Window.GetWindow(this)?.Close();
}
