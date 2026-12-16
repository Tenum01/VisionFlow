using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using VisionFlow.Actions;
using VisionFlow.Configuration;
using VisionFlow.ViewModels;
using static VisionFlow.ViewModels.ActionEditorViewModel;
using Control = VisionFlow.Actions.Control;
using VisionFlow.Capture;
using VisionFlow.Vision;
using MouseButton = VisionFlow.Actions.MouseButton;

namespace VisionFlow.Views;

public partial class ActionEditorWindow : Window
{
    private void Prepare(object? sender, EventArgs e) => Themes.WindowAppearance.Apply(this);
    private readonly MainViewModel model;
    private readonly ActionDefinition? original;
    private readonly int[] kinds;
    internal bool AddingBranch { get; private set; }
    private Action<int, ModifierKeys>? record;
    private Func<ActionDefinition>? read;
    private bool importing;
    internal ActionDefinition? Result { get; private set; }

    internal ActionEditorWindow(MainViewModel model, ActionDefinition? step)
    {
        InitializeComponent();
        this.model = model;
        original = step;
        var row = model.Selected!;
        kinds = Enumerable.Range(0, Names.Length).Where(i => (i != 4 || !row.Failure) &&
            (i != 9 || step == null && !row.HasFailure && !row.Failure)).ToArray();
        Title = (step == null ? "액션 추가" : "액션 수정") + "   |   " + model.Selected?.Name;
        Kinds.ItemsSource = kinds.Select(i => Names[i]).ToArray();
        Kinds.SelectedIndex = Array.IndexOf(kinds, Kind(step));
        Closing += (_, e) => e.Cancel = importing;
        PreviewKeyDown += (_, e) => { if (importing) e.Handled = true; };
    }

    private void Choose(object sender, SelectionChangedEventArgs e)
    {
        if (Kinds.SelectedIndex < 0) return;
        int kind = kinds[Kinds.SelectedIndex];
        record = null;
        AddingBranch = kind == 9;
        Fields.Children.Clear();
        Error.Text = "";
        Section.Text = Names[kind];
        var item = Kind(original) == kind ? original : null;
        read = kind switch
        {
            0 => MouseFields(item as MouseStep ?? new(MouseOperation.Click)),
            1 => KeyFields(item as KeyStep ?? new(0)),
            2 => TextFields(item as TextStep ?? new("")),
            3 => DelayFields(item as DelayStep ?? new(500)),
            4 => HighlightFields(item as HighlightStep ?? new()),
            5 => EnableFields(item as EnableStep ?? new(Guid.Empty, true)),
            6 => ControlFields(item as ControlStep ?? new(Control.Stop)),
            7 => SoundFields(item as SoundStep ?? new("", false)),
            8 => ScreenshotFields(item as ScreenshotStep ?? new("capture.png")),
            _ => BranchInfo()
        };
        Scroller.ScrollToTop();
    }

    private T Field<T>(string label, T input) where T : FrameworkElement
    {
        var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
        row.Children.Add(new TextBlock { Text = label, Width = 152, VerticalAlignment = VerticalAlignment.Center });
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        row.Children.Add(input);
        Fields.Children.Add(row);
        return input;
    }

    private TextBox Text(string label, object? value) => Field(label, new TextBox { Text = value?.ToString() ?? "" });
    private ComboBox Options(string label, string[] choices, int index) =>
        Field(label, new ComboBox { ItemsSource = choices, SelectedIndex = index });

    private static int Number(TextBox field, int min = 0)
    {
        if (int.TryParse(field.Text, out int n) && n >= min) return n;
        field.Focus();
        throw new ArgumentException($"정수를 입력하세요. 최솟값 {min}");
    }

    private static int? Optional(TextBox field) => string.IsNullOrWhiteSpace(field.Text) ? null : Number(field);

    private static void Show(FrameworkElement field, bool visible) =>
        ((DockPanel)field.Parent).Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private sealed record Choice(Guid Id, string Label)
    {
        public override string ToString() => Label;
    }

    private ComboBox Target(string label, Guid id, bool groups = false)
    {
        var candidates = model.Items.Where(r => r.IsGroup == groups).ToArray();
        var duplicates = candidates.GroupBy(r => r.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var rows = candidates.Select(r => new Choice(r.Id,
            (r.Parent == null ? "" : r.Parent.Name + " / ") + r.Name +
            (duplicates.Contains(r.Name) ? $"  ·  {r.Id.ToString("N")[..6]}" : ""))).ToArray();
        var combo = Field(label, new ComboBox { ItemsSource = rows, SelectedValuePath = "Id" });
        combo.SelectedValue = id;
        return combo;
    }

    private static Guid Id(ComboBox box) => box.SelectedValue is Guid id ? id :
        throw new ArgumentException("대상을 선택해 주세요.");

    internal void CaptureShortcut(Hotkey shortcut) => record?.Invoke(shortcut.Key, (ModifierKeys)shortcut.Modifiers);

    private (Func<Position> Read, ComboBox Origin, TextBox XY) PositionFields(string title, Position position)
    {
        var origin = Options(title, model.Selected!.Failure ? ["대상 창 좌표"] : ["이미지 중앙", "대상 창 좌표"],
            !model.Selected.Failure && position.Origin == Anchor.Client ? 1 : 0);
        var xy = Text("X, Y 좌표 / 오프셋", $"{position.X}, {position.Y}");
        var random = Text("무작위 범위 X, Y", $"{position.RandomX}, {position.RandomY}");
        return (() =>
        {
            var p = Integers(xy.Text, 2);
            var r = Integers(random.Text, 2);
            if (r.Any(v => v < 0)) throw new ArgumentException("무작위 범위는 0 이상이어야 합니다.");
            return new(origin.SelectedItem as string == "이미지 중앙" ? Anchor.Center : Anchor.Client, p[0], p[1], r[0], r[1]);
        }, origin, xy);
    }

    private static int[] Integers(string text, int? length = null)
    {
        var values = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (length != null && values.Length != length) throw new ArgumentException($"쉼표로 구분된 정수 {length}개를 입력하세요.");
        return values.Select(int.Parse).ToArray();
    }

    private Func<ActionDefinition> MouseFields(MouseStep step)
    {
        var op = Options("동작", MouseNames, (int)step.Operation);
        var key = Options("버튼", ["왼쪽", "오른쪽", "가운데"], Array.IndexOf(Enum.GetValues<MouseButton>(), step.Button));
        var from = PositionFields("시작 위치", step.Start);
        var index = Fields.Children.Count;
        var to = PositionFields("종료 위치", step.End ?? step.Start);
        var endFields = Fields.Children.Cast<UIElement>().Skip(index).ToArray();
        var pick = Field("오프셋", new Button { Content = "좌표 획득" });
        pick.Click += async (_, _) =>
        {
            if (importing) return;
            try
            {
                importing = true;
                Error.Text = "";
                IsHitTestVisible = false;
                var drag = op.SelectedIndex == (int)MouseOperation.Drag;
                var target = model.Target ?? throw new InvalidOperationException("먼저 대상 창을 선택해 주세요.");
                var bounds = CaptureCoordinates.Read(target).ClientBounds;
                var row = model.Selected!;
                var image = row.Image!;
                bool centered = from.Origin.SelectedIndex == 0 && !row.Failure;
                bool endCentered = drag && to.Origin.SelectedIndex == 0 && !row.Failure;
                var center = image.Rule.RegisteredCenter.GetValueOrDefault();
                if ((centered || endCentered) && image.Rule.RegisteredCenter == null)
                {
                    if (MessageWindow.Show(this, "등록 위치가 없는 이미지입니다. 대상 창 좌표로 전환하여 선택할까요?\n이미지 중앙 기준 오프셋은 직접 입력할 수 있습니다.",
                        "좌표 획득", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    centered = endCentered = false;
                }
                var source = await RegionWindow.SnapshotAsync(target);
                if (CaptureCoordinates.Read(target).ClientBounds != bounds) throw new InvalidOperationException("대상 창이 이동했습니다. 다시 시도하세요.");
                var overlay = new SelectionOverlay(source, bounds, image.Rule.RegisteredArea, true) { Owner = this };
                string Coordinates(System.Drawing.Point p, bool relative) => relative ? $"{p.X - center.X}, {p.Y - center.Y}" : $"{p.X}, {p.Y}";
                overlay.Acquired += (a, b) =>
                {
                    if (image.Rule.RegisteredCenter == null && !row.Failure)
                    {
                        from.Origin.SelectedIndex = 1;
                        if (drag) to.Origin.SelectedIndex = 1;
                    }
                    from.XY.Text = Coordinates(drag ? a : b, centered);
                    if (drag) to.XY.Text = Coordinates(b, endCentered);
                    overlay.DialogResult = true;
                };
                Themes.WindowAppearance.ShowSelection(overlay, this);
            }
            catch (Exception ex) { Error.Text = ex.Message; }
            finally { IsHitTestVisible = true; importing = false; }
        };
        var duration = Text("드래그 시간 (ms)", step.DurationMs);
        var wheel = Text("휠 눈금 (±)", step.WheelTicks);
        var count = Text("횟수", step.Count);
        var hold = Text("누름 시간 (ms)", step.HoldMs);
        var interval = Text("간격 (ms)", step.IntervalMs);
        void Refresh()
        {
            var operation = (MouseOperation)op.SelectedIndex;
            foreach (var field in endFields)
                field.Visibility = operation == MouseOperation.Drag ? Visibility.Visible : Visibility.Collapsed;
            Show(duration, operation == MouseOperation.Drag);
            Show(wheel, operation == MouseOperation.Wheel);
        }
        op.SelectionChanged += (_, _) => Refresh();
        Refresh();
        return () => new MouseStep((MouseOperation)op.SelectedIndex, from.Read(), Enum.GetValues<MouseButton>()[key.SelectedIndex],
            op.SelectedIndex == (int)MouseOperation.Drag ? to.Read() : null, Number(duration), Number(count, 1),
            Number(hold), Number(interval), Number(wheel, int.MinValue));
    }

    private Func<ActionDefinition> KeyFields(KeyStep step)
    {
        var operation = Options("동작", ["누르기 후 떼기", "누르기", "떼기"], (int)step.Operation);
        int code = step.Key;
        int[] modifiers = step.Modifiers ?? [];
        string Caption() => code == 0 ? "키를 입력해주세요" :
            string.Join(" + ", modifiers.Append(code).Select(KeyInterop.KeyFromVirtualKey));
        var key = Field("키 입력", new Button { Content = Caption() });
        key.Click += (_, _) =>
        {
            key.Content = "키를 입력해주세요";
            record = (value, flags) =>
            {
                var keys = new List<int>();
                if (flags.HasFlag(ModifierKeys.Control)) keys.Add(17);
                if (flags.HasFlag(ModifierKeys.Alt)) keys.Add(18);
                if (flags.HasFlag(ModifierKeys.Shift)) keys.Add(16);
                if (flags.HasFlag(ModifierKeys.Windows)) keys.Add(91);
                modifiers = keys.ToArray();
                code = value;
                key.Content = Caption();
                record = null;
            };
        };
        key.LostKeyboardFocus += (_, _) => { record = null; key.Content = Caption(); };
        key.PreviewKeyDown += (_, e) =>
        {
            if (record == null) return;
            e.Handled = true;
            var pressed = e.Key == Key.System ? e.SystemKey : e.Key;
            if (pressed is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
            record(KeyInterop.VirtualKeyFromKey(pressed), Keyboard.Modifiers);
        };
        var count = Text("횟수", step.Count);
        var hold = Text("누름 시간 (ms)", step.HoldMs);
        var interval = Text("간격 (ms)", step.IntervalMs);
        return () => new KeyStep(code, (KeyOperation)operation.SelectedIndex, modifiers,
            Number(count, 1), Number(hold), Number(interval));
    }

    private Func<ActionDefinition> TextFields(TextStep step)
    {
        var value = Text("문자열", step.Value);
        value.AcceptsReturn = true;
        value.TextWrapping = TextWrapping.Wrap;
        value.MinHeight = 90;
        Field("저장 안내", new TextBlock { Text = "입력 내용이 JSON에 평문으로 저장됩니다.", TextWrapping = TextWrapping.Wrap });
        var interval = Text("간격 (ms)", step.IntervalMs);
        return () => new TextStep(value.Text, Number(interval));
    }

    private Func<ActionDefinition> DelayFields(DelayStep step)
    {
        var min = Text("대기 시간 (ms)", step.MinMs);
        var max = Text("무작위 최대 (선택)", step.MaxMs);
        return () => new DelayStep(Number(min), Optional(max));
    }

    private Func<ActionDefinition> EnableFields(EnableStep step)
    {
        var kind = Options("제어 대상", ["이미지", "그룹"], step.Group ? 1 : 0);
        var image = Target("대상 이미지", step.Id);
        var group = Target("대상 그룹", step.Id, true);
        var state = Options("동작", ["활성화", "비활성화"], step.Enabled ? 0 : 1);
        Field("적용 범위", new TextBlock { Text = "이번 실행에만 적용됩니다. 그룹 안의 개별 체크 상태는 유지됩니다.", TextWrapping = TextWrapping.Wrap });
        void Refresh() { Show(image, kind.SelectedIndex == 0); Show(group, kind.SelectedIndex == 1); }
        kind.SelectionChanged += (_, _) => Refresh();
        Refresh();
        return () => new EnableStep(Id(kind.SelectedIndex == 0 ? image : group), state.SelectedIndex == 0, kind.SelectedIndex == 1);
    }

    private Func<ActionDefinition> ControlFields(ControlStep step)
    {
        var command = Options("동작", Commands, (int)step.Command);
        var image = Target("다음 검사 이미지", step.Destination ?? Guid.Empty);
        command.SelectionChanged += (_, _) => Show(image, command.SelectedIndex == 3);
        Show(image, command.SelectedIndex == 3);
        return () => new ControlStep((Control)command.SelectedIndex, command.SelectedIndex == 3 ? Id(image) : null);
    }

    private Func<ActionDefinition> HighlightFields(HighlightStep step)
    {
        var duration = Text("표시 시간 (ms)", step.DurationMs);
        return () => new HighlightStep(Number(duration, 1));
    }

    private Func<ActionDefinition>? BranchInfo()
    {
        Field("인식 실패 시", new TextBlock { Text = "이미지를 찾지 못하면 실행할 액션을 조건 분기 탭에서 설정합니다.", TextWrapping = TextWrapping.Wrap });
        return null;
    }

    private Func<ActionDefinition> SoundFields(SoundStep step)
    {
        var path = Text("WAV 파일", step.Path);
        path.IsReadOnly = true;
        var pick = Field("", new Button { Content = "파일 선택" });
        pick.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "WAV|*.wav" };
            if (dialog.ShowDialog(this) == true) path.Text = dialog.FileName;
        };
        var wait = Field("재생", new CheckBox { Content = "끝날 때까지 대기", IsChecked = step.Wait });
        return () => new SoundStep(path.Text, wait.IsChecked == true);
    }

    private Func<ActionDefinition> ScreenshotFields(ScreenshotStep step)
    {
        var path = Text("PNG 저장 경로", step.Path);
        var pick = Field("", new Button { Content = "저장 위치 선택" });
        pick.Click += (_, _) =>
        {
            var dialog = new SaveFileDialog { Filter = "PNG|*.png", FileName = "capture.png" };
            if (dialog.ShowDialog(this) == true) path.Text = dialog.FileName;
        };
        Field("주의", new TextBlock { Text = "기존 파일은 덮어쓰지 않습니다." });
        var area = Options("저장 영역", ["전체 창", "인식 범위", "직접 지정"], (int)step.Area);
        var box = Text("X, Y, 너비, 높이", step.Custom is { } r ? $"{r.X}, {r.Y}, {r.Width}, {r.Height}" : "");
        area.SelectionChanged += (_, _) => Show(box, area.SelectedIndex == 2);
        Show(box, area.SelectedIndex == 2);
        return () =>
        {
            var rect = area.SelectedIndex == 2 ? Integers(box.Text, 4) : null;
            return new ScreenshotStep(path.Text, (CaptureArea)area.SelectedIndex,
                rect == null ? null : new(rect[0], rect[1], rect[2], rect[3]));
        };
    }

    private async void Apply(object sender, RoutedEventArgs e)
    {
        if (importing) return;
        try
        {
            if (AddingBranch) { DialogResult = true; return; }
            var step = read!();
            if (step is SoundStep sound && Path.IsPathFullyQualified(sound.Path))
            {
                importing = true;
                IsEnabled = false;
                step = sound with { Path = await Task.Run(() => model.Session!.Assets.ImportSound(sound.Path)) };
                importing = false;
            }
            var image = model.Selected!.Image!;
            var sample = image with { Rule = image.Rule with { Success = [step] } };
            var project = model.Project;
            SettingsValidator.Validate(project with
            {
                Images = project.Images.Select(i => i.Rule.Id == image.Rule.Id ? sample : i).ToArray()
            });
            Result = step;
            DialogResult = true;
        }
        catch (Exception ex) { Error.Text = ex.Message; }
        finally { importing = false; IsEnabled = true; }
    }
}
