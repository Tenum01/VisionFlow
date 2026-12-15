using System.Windows;
using VisionFlow.Configuration;
using VisionFlow.Engine;

namespace VisionFlow.Views;

public partial class GroupWindow : Window
{
    private void Prepare(object? sender, EventArgs e) => Themes.WindowAppearance.Apply(this);
    internal ProjectGroup? Group { get; private set; }
    internal ProjectImage? Image { get; private set; }
    private readonly GroupRule? parent;

    internal GroupWindow(ProjectGroup? group, ProjectImage? image, GroupRule? parent = null)
    {
        InitializeComponent();
        Group = group;
        Image = image;
        this.parent = parent;
        Title = image == null ? "그룹 인식 조건" : "이미지 인식 조건";
        ItemName.Text = image?.Name ?? group!.Name;
        Details.Visibility = image == null ? Visibility.Collapsed : Visibility.Visible;
        Hint.Visibility = image == null || parent != null ? Visibility.Visible : Visibility.Collapsed;
        InheritScore.Visibility = InheritTime.Visibility = parent == null ? Visibility.Collapsed : Visibility.Visible;
        Output.ItemsSource = new[] { "출력 안 함", "성공 시", "실패 시", "항상" };
        Fill(image?.Rule ?? new ImageRule(Guid.Empty, IntervalMs: group!.Rule.IntervalMs, Threshold: group.Rule.Threshold));
        Loaded += (_, _) => { ItemName.Focus(); ItemName.SelectAll(); };
    }

    private void Reset(object sender, RoutedEventArgs e) => Fill(new ImageRule(Guid.Empty));

    private void Fill(ImageRule rule)
    {
        Interval.Text = rule.IntervalMs.ToString();
        Threshold.Text = (rule.Threshold * 100).ToString("0.############");
        InheritTime.IsChecked = parent != null && rule.InheritInterval;
        InheritScore.IsChecked = parent != null && rule.InheritThreshold;
        Brightness.IsChecked = rule.AllowBrightness;
        Edge.IsChecked = rule.Edge;
        Cooldown.Text = rule.CooldownMs.ToString();
        Output.SelectedIndex = (int)rule.Output;
        Inheritance(this, new());
    }

    private void Inheritance(object sender, RoutedEventArgs e)
    {
        Interval.IsEnabled = InheritTime.IsChecked != true;
        Threshold.IsEnabled = InheritScore.IsChecked != true;
        if (parent != null)
            Hint.Text = $"그룹 설정  {parent.IntervalMs} ms · {parent.Threshold * 100:0.##}%   /   상속 시 개별 입력값은 보존됩니다.";
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        var name = ItemName.Text.Trim();
        if (name == "" || !int.TryParse(Interval.Text, out int delay) || delay < 0 ||
            !double.TryParse(Threshold.Text, out double percent) || !(percent is >= 0 and <= 100) ||
            !int.TryParse(Cooldown.Text, out int cooldown) || cooldown < 0)
        {
            MessageWindow.Show(this, "이름, 0 이상의 정수 시간, 0~100% 유사도를 확인해 주세요.");
            return;
        }
        if (Group is { } g)
            Group = g with { Name = name, Rule = g.Rule with { IntervalMs = delay, Threshold = percent / 100 } };
        if (Image is { } i)
            Image = i with { Name = name, Rule = i.Rule with
            {
                IntervalMs = delay, Threshold = percent / 100, AllowBrightness = Brightness.IsChecked == true,
                InheritInterval = parent == null ? i.Rule.InheritInterval : InheritTime.IsChecked == true, InheritThreshold = parent == null ? i.Rule.InheritThreshold : InheritScore.IsChecked == true,
                Edge = Edge.IsChecked == true, CooldownMs = cooldown,
                Output = (ScoreOutput)Output.SelectedIndex
            }};
        DialogResult = true;
    }
}
