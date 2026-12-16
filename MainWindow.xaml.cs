using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using InputMode = VisionFlow.Actions.InputMode;
using VisionFlow.Capture;
using VisionFlow.Configuration;
using VisionFlow.Engine;
using VisionFlow.Hotkeys;
using VisionFlow.ViewModels;
using VisionFlow.Views;
using VisionFlow.Vision;

namespace VisionFlow;

public partial class MainWindow : Window
{
    private readonly MainViewModel vm;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly string preferencesPath;
    private AppSettings preferences = new(1);
    private GlobalHotkey? hotkeys;
    private InstanceCoordinator? instances;
    private int revision;
    private bool initialized, closeReady, allowSave;
    private Point dragStart;
    private object? dragItem;
    private ListBox? dragList;
    private SettingsWindow? settingsEditor;
    private ImageHighlight? highlight;
    private System.Drawing.Size highlightSize;
    private ActionEditorWindow? actionEditor;

    public MainWindow() : this(SettingsStore.AppPath) { }

    internal MainWindow(string path)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Themes.WindowAppearance.Apply(this);
        preferencesPath = path;
        DataContext = vm = new MainViewModel(Execute);
        vm.Highlight += (target, rect, ms) =>
        {
            try
            {
                // A resized transparent window can briefly show its previous frame.
                if (highlight == null || highlightSize != rect.Size)
                {
                    highlight?.Close();
                    highlight = new();
                    highlightSize = rect.Size;
                }
                highlight.Display(target, rect, ms);
            }
            catch (Exception ex) { vm.Log($"이미지 표시 실패 · {ex.Message}"); }
        };
        vm.ClearHighlight += () => highlight?.Clear();
        ImageList.ContextMenu = new ContextMenu();
        ActionList.ContextMenu = new ContextMenu();
        timer.Tick += Tick;
        Loaded += Load;
        Closing += Finish;
        Closed += Cleanup;
    }

    private async void Load(object sender, RoutedEventArgs e)
    {
        if (initialized) return;
        initialized = true;
        vm.Busy = true;
        try
        {
            preferences = await SettingsStore.LoadAsync(preferencesPath);
            allowSave = true;
            ApplyTheme(preferences.Theme);
            var size = preferences.Window;
            Width = Math.Clamp(size.Width, MinWidth, Math.Max(MinWidth, SystemParameters.VirtualScreenWidth));
            Height = Math.Clamp(size.Height, MinHeight, Math.Max(MinHeight, SystemParameters.VirtualScreenHeight));
            if (size.Left is double x && size.Top is double y)
            {
                var desktop = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                    SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
                if (desktop.Contains(new Rect(x, y, 120, 38))) { Left = x; Top = y; }
            }
            if (size.LogHeight != null) vm.ToggleLog.Execute(null);
            var handle = new WindowInteropHelper(this).Handle;
            instances = new InstanceCoordinator(handle, preferencesPath, OnHotkey, () =>
            {
                hotkeys = new GlobalHotkey(handle, name => instances!.Send(name));
                Register();
            });
            vm.PropertyChanged += InstanceStateChanged;
            UpdateInstance();
            if (await ProjectSession.OpenLastAsync(preferences) is { } project) await Attach(project);
        }
        catch (Exception ex) { Alert(ex); }
        finally { vm.Busy = false; timer.Start(); }
    }

    private async void OnHotkey(string name)
    {
        if (instances == null) return;
        if (name == "Status")
        {
            vm.Shortcuts(preferences.Hotkeys, instances.Available);
            if (!instances.Leader && instances.Available != 7)
                vm.Log("일부 공통 단축키가 등록되지 않았습니다. 환경설정에서 충돌하는 키를 변경하세요.");
            return;
        }
        if (name == "Settings")
        {
            int current = ++revision;
            try
            {
                var saved = await SettingsStore.LoadAsync(preferencesPath);
                if (instances == null || current != revision) return;
                preferences = preferences with { Hotkeys = saved.Hotkeys };
                settingsEditor?.RefreshKeys(saved.Hotkeys);
                if (instances.Leader) Register();
                vm.Shortcuts(saved.Hotkeys, instances.Available);
            }
            catch (Exception ex) { vm.Log($"공통 단축키 갱신 실패 · {ex.Message}"); }
            return;
        }
        if (name == "Resume" || name == "Pause" && settingsEditor == null && actionEditor == null)
        {
            if (vm.Paused != (name == "Resume")) return;
            name = "Pause";
        }
        if (actionEditor != null)
        {
            actionEditor.CaptureShortcut(name switch
            {
                "Start" => preferences.Hotkeys.Start, "Stop" => preferences.Hotkeys.Stop, _ => preferences.Hotkeys.Pause
            });
            return;
        }
        if (settingsEditor != null) { settingsEditor.CaptureExisting(name); return; }
        if (vm.Allowed(name) && (name == "Stop" || IsEnabled && !vm.Modal)) Execute(name);
    }

    private void Register()
    {
        var errors = new List<string>();
        int mask = hotkeys!.Apply(preferences.Hotkeys, errors.Add);
        instances!.Publish(mask);
        vm.Shortcuts(preferences.Hotkeys, mask);
        foreach (var error in errors) vm.Log(error);
    }

    private void Settings()
    {
        settingsEditor = new SettingsWindow(preferences, vm.Session?.Project.Execution, async next =>
        {
            await SettingsStore.SaveAsync(next, preferencesPath, settingsEditor!.Result.Hotkeys);
            instances?.Send("Settings");
        }) { Owner = this };
        UpdateInstance();
        try
        {
            if (settingsEditor.ShowDialog() != true) return;
            preferences = settingsEditor.Result;
            ApplyTheme(preferences.Theme);
            if (vm.Session != null && vm.Project.Execution.CycleLimit != settingsEditor.Limit)
                vm.SetExecution(vm.Project.Execution with { CycleLimit = settingsEditor.Limit });
            vm.Log("환경설정을 적용했습니다.");
        }
        finally { settingsEditor = null; UpdateInstance(); }
    }

    internal void ApplyTheme(Theme theme)
    {
        bool dark = theme == Theme.Dark || theme == Theme.System &&
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 0;
        var source = dark ? "Themes/Dark.xaml" : "Themes/Light.xaml";
        Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri(source, UriKind.Relative) };
    }

    private void InstanceStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)) UpdateInstance();
    }

    private void UpdateInstance() => instances?.Tick(vm.Allowed("Pause") && !vm.Paused,
        settingsEditor != null || actionEditor != null);

    private void Tick(object? sender, EventArgs e)
    {
        vm.Tick();
        UpdateInstance();
    }

    private void Alert(Exception error)
    {
        vm.Log(error.Message);
        bool previous = vm.Modal;
        vm.Modal = true;
        try { MessageWindow.Show(this, error.Message, "VisionFlow", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { vm.Modal = previous; }
    }

    private async Task<bool> ConfirmChanges()
    {
        if (!vm.Dirty) return true;
        var answer = MessageWindow.Show(this, "변경사항을 저장하시겠습니까?", "VisionFlow",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.Yes) await Save();
        return answer != MessageBoxResult.Cancel;
    }

    private async Task Save()
    {
        await vm.SaveAsync();
        preferences = vm.Session!.Remember(preferences);
        if (allowSave) await SettingsStore.SaveAsync(preferences, preferencesPath);
    }

    private async Task Attach(ProjectSession project, bool dirty = false)
    {
        await vm.AttachAsync(project, dirty);
        if (!dirty) preferences = project.Remember(preferences);
        if (project.Target != null) vm.Log($"대상 창 연결 · {project.Target.Title}");
        if (project.MissingFiles.Length != 0)
            MessageWindow.Show(this, "누락된 이미지 또는 사운드가 있어 실행할 수 없습니다.\n" +
                string.Join("\n", project.MissingFiles.Take(8)), "누락된 파일");
    }

    private async Task Open(bool create, bool backup = false)
    {
        if (!await ConfirmChanges()) return;
        if (create)
        {
            var picker = new OpenFolderDialog { Title = "새 프로젝트로 사용할 폴더를 선택하거나 만드세요." };
            if (picker.ShowDialog(this) != true) return;
            var folder = picker.FolderName;
            await Attach(await Task.Run(() => ProjectSession.Create(folder, new DirectoryInfo(folder).Name)), true);
        }
        else
        {
            var picker = new OpenFolderDialog { Title = backup ? "직전 백업을 복원할 프로젝트 폴더 선택" : "작업 폴더 열기" };
            if (picker.ShowDialog(this) != true) return;
            string folder = picker.FolderName;
            if (File.Exists(Path.Combine(Directory.GetParent(folder)?.FullName ?? folder, "project.json")) &&
                string.Equals(Path.GetFileName(folder), "backup", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("열기 버튼의 백업 복원에서 원래 프로젝트를 선택해 주세요.");
            await OpenFolderAsync(folder, backup);
        }
    }

    private async Task OpenFolderAsync(string folder, bool backup)
    {
        var assets = new ProjectAssets(folder);
        if (!File.Exists(assets.Document(backup)))
            throw new FileNotFoundException(backup ? "이 폴더에 복원할 직전 백업이 없습니다." :
                "선택한 폴더에 project.json이 없습니다. 프로젝트 폴더를 선택해 주세요.");
        ProjectSession project;
        try { project = await ProjectSession.OpenAsync(folder, backup); }
        catch (Exception ex) when (!backup && ex is (System.Text.Json.JsonException or InvalidDataException)
            && File.Exists(assets.Document(true)))
        {
            if (MessageWindow.Show(this, $"프로젝트를 읽을 수 없습니다. 직전 백업을 불러올까요?\n{ex.Message}",
                "작업 열기", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            project = await ProjectSession.OpenAsync(folder, true);
            backup = true;
        }
        await Attach(project, backup);
        if (backup) vm.Log("백업을 불러왔습니다. 복원을 확정하려면 저장하세요.");
    }

    private async void Finish(object? sender, CancelEventArgs e)
    {
        if (closeReady) return;
        e.Cancel = true;
        if (vm.Closing || vm.Busy || vm.Modal) return;
        vm.Closing = true;
        try
        {
            await Task.Yield();
            if (vm.Running) await vm.StopAsync();
            if (!await ConfirmChanges()) return;
            if (allowSave)
            {
                var bounds = RestoreBounds;
                var size = new WindowSettings(bounds.Width, bounds.Height, bounds.Left, bounds.Top,
                    vm.LogExpanded ? LogList.Height : null);
                try { await SettingsStore.SaveAsync(preferences with { Window = size }, preferencesPath); }
                catch (Exception ex)
                {
                    if (MessageWindow.Show(this, $"{ex.Message}\n창 설정을 저장하지 않고 종료할까요?", "환경설정",
                        MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                }
            }
            await vm.DisposeAsync();
            closeReady = true;
            Close();
        }
        catch (Exception ex) { Alert(ex); }
        finally { if (!closeReady) vm.Closing = false; }
    }

    private void Cleanup(object? sender, EventArgs e)
    {
        highlight?.Close();
        timer.Stop();
        timer.Tick -= Tick;
        vm.PropertyChanged -= InstanceStateChanged;
        hotkeys?.Dispose();
        instances?.Dispose();
        instances = null;
        Loaded -= Load;
        Closing -= Finish;
        Closed -= Cleanup;
    }

    private void CommitSpeed(object sender, KeyboardFocusChangedEventArgs e) => ApplySpeed();

    private void SpeedKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        if (e.Key == Key.Enter) ApplySpeed();
        else ScanSpeed.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        ScanSpeed.SelectAll();
    }

    private void ApplySpeed()
    {
        if (!vm.CanEdit) return;
        if (!int.TryParse(ScanSpeed.Text, out int ms) || ms < 0)
            vm.Log("인식 속도는 0 이상의 정수로 입력하세요. 기존 값을 유지합니다.");
        else if (ms != vm.ScanIntervalMs)
            vm.SetExecution(vm.Project.Execution with { ScanIntervalMs = ms });
        ScanSpeed.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
    }

    private async void Execute(string name)
    {
        if (!vm.Allowed(name)) return;
        if (ScanSpeed.IsKeyboardFocusWithin) ApplySpeed();
        bool edit = name is not ("Start" or "Pause" or "Stop" or "Test");
        if (edit) vm.Busy = true;
        try
        {
            switch (name)
            {
                case "Start": await vm.StartAsync(); break;
                case "Stop": await vm.StopAsync(); break;
                case "Pause": await vm.PauseAsync(); break;
                case "New": await Open(true); break;
                case "Open": Menu(OpenButton, ("작업 열기", "Load"), ("직전 백업 복원", "Backup")); break;
                case "Load": await Open(false); break;
                case "Backup": await Open(false, true); break;
                case "Save": await Save(); break;
                case "Settings": Settings(); break;
                case "Target": SelectTarget(); break;
                case "Recognition": Menu(RecognitionButton, ("활성", "Active"), ("비활성", "Inactive")); break;
                case "Input": Menu(InputButton, ("활성", "Foreground"), ("비활성", "Background")); break;
                case "Active": case "Inactive":
                    vm.SetExecution(vm.Project.Execution with { ForegroundOnly = name == "Active" }); break;
                case "Foreground": case "Background":
                    vm.SetExecution(vm.Project.Execution with { InputMode = name == "Foreground" ? InputMode.Foreground : InputMode.Background }); break;
                case "AddImage": Menu(AddImageButton, ("대상 창 캡처", "Capture"), ("이미지 파일 불러오기", "File")); break;
                case "File": case "Capture": case "Region": await ImageAsync(name); break;
                case "EditImage": await EditImageAsync(); break;
                case "Match": await MatchAsync(); break;
                case "AddGroup": Conditions(true, false); break;
                case "GroupSelected": Conditions(true, true); break;
                case "Rename": case "Conditions": Conditions(false, false); break;
                case "Up": case "Down": vm.Shift(vm.Selected!, name == "Up" ? -1 : 1); break;
                case "Delete": case "Dissolve": Delete(name == "Dissolve"); break;
                case "Success": case "Failure":
                    vm.Selected!.Failure = name == "Failure";
                    vm.Selected.Refresh(vm.Name);
                    break;
                case "DeleteBranch":
                    var row = vm.Selected!;
                    if (MessageWindow.Show(this, "조건 분기와 미인식 액션을 삭제할까요?", "조건 분기 삭제",
                        MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                        vm.Update(row, row.Image! with { Rule = row.Image!.Rule with { OnMiss = false, Failure = null } }, null);
                    break;
                case "Test": await TestAsync(); break;
                default: ActionEdit(name); break;
            }
        }
        catch (Exception ex) { Alert(ex); }
        finally { if (edit) vm.Busy = false; }
    }

    private void Menu(Button button, params (string Label, string Key)[] options)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var (label, key) in options)
            menu.Items.Add(new MenuItem { Header = label, Command = vm.Command, CommandParameter = key });
        menu.IsOpen = true;
    }

    private void SelectTarget()
    {
        var window = new TargetWindow { Owner = this };
        if (window.ShowDialog() != true) return;
        var target = window.Result!;
        var identity = TargetSettings.Identify(target) ?? throw new InvalidOperationException("창 정보를 확인할 수 없습니다.");
        vm.SetTarget(target, identity);
    }

    private void PreviewImageClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && vm.Allowed("EditImage")) Execute("EditImage");
    }

    private async Task EditImageAsync()
    {
        var row = vm.Selected!;
        var image = row.Image!;
        var assets = vm.Session!.Assets;
        var original = await RegionWindow.ReadBitmapAsync(assets.ResolvePath(image.Path));
        var rule = image.Rule;
        var target = vm.Target;
        BitmapSource? snapshot = null;
        System.Drawing.Rectangle? screen = null;
        if (target?.IsValid() == true && !target.IsMinimized)
        {
            try
            {
                var bounds = CaptureCoordinates.Read(target).ClientBounds;
                var frame = await RegionWindow.SnapshotAsync(target);
                if (CaptureCoordinates.Read(target).ClientBounds != bounds ||
                    frame.PixelWidth != bounds.Width || frame.PixelHeight != bounds.Height)
                    throw new InvalidOperationException("대상 창의 위치 또는 크기가 변경되었습니다.");
                snapshot = frame;
                screen = bounds;
            }
            catch (Exception ex) { vm.Log($"다시 캡처 불가 · {ex.Message}"); }
        }
        var window = new RegionWindow(snapshot ?? original, image.Name, rule.Region, screen: screen,
            registered: rule.RegisteredArea, editing: image, original: original, target: target) { Owner = this };
        if (!(screen == null ? window.ShowDialog() == true : Themes.WindowAppearance.ShowSelection(window, this))) return;

        string file = image.Path;
        if (window.Replaced)
        {
            var area = window.CapturedArea;
            var search = rule.Region == rule.RegisteredArea && rule.RegisteredArea != null ? area : rule.Region;
            var bitmap = window.PreviewBitmap;
            if (search is { } roi && (roi.Width < bitmap.PixelWidth || roi.Height < bitmap.PixelHeight ||
                area is { } box && !roi.Contains(box)))
                MessageWindow.Show(this, "새 이미지가 기존 인식 범위에 맞지 않습니다. 적용 후 인식 범위를 다시 지정해 주세요.", "인식 범위 확인");
            rule = rule with
            {
                Region = search, RegisteredArea = area, RegisteredCenter = area is { } r
                    ? new System.Drawing.Point(r.X + r.Width / 2, r.Y + r.Height / 2) : null
            };
            file = await Task.Run(() =>
            {
                var pixels = new byte[checked(bitmap.PixelWidth * bitmap.PixelHeight * 4)];
                bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
                return assets.ImportImage(pixels, bitmap.PixelWidth, bitmap.PixelHeight);
            });
        }
        await vm.ReplaceImageAsync(row, image with { Name = window.ImageName, Path = file, Rule = rule, Mask = window.Mask });
    }

    private async Task ImageAsync(string name)
    {
        var selected = vm.Selected;
        bool region = name == "Region";
        var parent = selected?.IsGroup == true ? selected : selected?.Parent;
        string? path = null;
        BitmapSource source;
        if (name == "File")
        {
            var picker = new OpenFileDialog { Filter = "이미지 파일|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff" };
            if (picker.ShowDialog(this) != true) return;
            path = picker.FileName;
            source = await RegionWindow.ReadBitmapAsync(path);
        }
        else
        {
            if (vm.Target == null) throw new InvalidOperationException("먼저 대상 창을 선택해 주세요.");
            source = await RegionWindow.SnapshotAsync(vm.Target);
        }
        var proposed = path == null ? $"이미지{vm.Project.Images.Length + 1:000}" : Path.GetFileNameWithoutExtension(path);
        var ruleBefore = region ? selected!.Image!.Rule : null;
        var screen = path == null ? CaptureCoordinates.Read(vm.Target!).ClientBounds : (System.Drawing.Rectangle?)null;
        if (screen is { } size && (size.Width != source.PixelWidth || size.Height != source.PixelHeight))
            throw new InvalidOperationException("창 크기가 변경되었습니다. 다시 시도하세요.");
        System.Drawing.Size? minimum = null;
        if (region)
        {
            var imagePath = vm.Session!.Assets.ResolvePath(selected!.Image!.Path);
            minimum = await Task.Run(() =>
            {
                using var fileStream = File.OpenRead(imagePath);
                var bitmap = BitmapFrame.Create(fileStream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                return new System.Drawing.Size(bitmap.PixelWidth, bitmap.PixelHeight);
            });
        }
        var window = new RegionWindow(source, region ? null : proposed, ruleBefore?.Region, path != null,
            screen, ruleBefore?.RegisteredArea, minimum) { Owner = this };
        bool accepted = screen == null ? window.ShowDialog() == true : Themes.WindowAppearance.ShowSelection(window, this);
        if (!accepted) return;
        if (region)
        {
            var image = selected!.Image!;
            vm.Update(selected, image with { Rule = image.Rule with { Region = window.Region } }, null);
            return;
        }
        var area = window.Region ?? window.Bounds;
        var assets = vm.Session!.Assets;
        string file = await Task.Run(() =>
        {
            if (path != null) return assets.ImportImage(path);
            var pixels = new byte[checked(area.Width * area.Height * 4)];
            source.CopyPixels(new Int32Rect(area.X, area.Y, area.Width, area.Height), pixels, area.Width * 4, 0);
            return assets.ImportImage(pixels, area.Width, area.Height);
        });
        var rule = new ImageRule(Guid.NewGuid(), parent?.Id,
            Region: path == null ? area : null, RegisteredArea: path == null ? area : null,
            Success: [new Actions.HighlightStep(), new Actions.MouseStep(Actions.MouseOperation.Click)], RegisteredCenter: path == null ?
            new System.Drawing.Point(area.X + area.Width / 2, area.Y + area.Height / 2) : null);
        await vm.AddImageAsync(new(window.ImageName, file, rule) { Mask = window.Mask }, parent);
        ImageList.ScrollIntoView(vm.Selected);
    }

    private async Task MatchAsync()
    {
        var row = vm.Selected!;
        var image = row.Image!;
        var rule = image.Rule with { Threshold = row.Threshold, IntervalMs = row.IntervalMs };
        var result = await RegionWindow.MatchAsync(vm.Target!, rule, vm.Session!.Assets.ResolvePath(image.Path), image.Mask);
        string message = result.Status switch
        {
            MatchStatus.Matched => $"인식 성공 · {result.Score * 100:0.##}% · {result.Method} · {result.ClientCenter}",
            MatchStatus.NotFound when result.Score == null => "미인식 · 유사도 계산 불가",
            MatchStatus.NotFound => $"미인식 · {result.Score * 100:0.##}% · {result.Method}",
            _ => $"검사 오류 · {RecognitionException.Describe(result.Status)}"
        };
        vm.Log($"{row.Name} · {message}");
        MessageWindow.Show(this, $"{row.Name} · {message}", "인식 테스트");
    }

    private ImageItemViewModel[] Selection() => vm.Items.Where(r => ImageList.SelectedItems.Contains(r)).ToArray();

    private void Conditions(bool create, bool fromSelection)
    {
        var row = vm.Selected;
        var group = create ? new ProjectGroup($"그룹{vm.Project.Groups.Length + 1:00}", new(Guid.NewGuid())) : row!.Group;
        var dialog = new GroupWindow(group, create ? null : row!.Image, create ? null : row!.Parent?.Group?.Rule) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        if (create) vm.AddGroup(dialog.Group!, fromSelection ? Selection().Where(item => !item.IsGroup).ToArray() : []);
        else vm.Update(row!, dialog.Image, dialog.Group);
    }

    private void Delete(bool dissolve)
    {
        var rows = Selection();
        string text = dissolve ? "그룹만 해제하고 이미지를 유지할까요?" :
            $"선택한 {rows.Length}개 항목을 삭제할까요? 그룹 안의 이미지도 삭제되며 파일은 저장 후 정리됩니다.";
        if (MessageWindow.Show(this, text, "VisionFlow", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes) vm.Delete(rows, dissolve);
    }

    private void ActionEdit(string name, int? target = null)
    {
        if (vm.Selected is not { Image: not null } row) return;
        var steps = row.Steps.ToList();
        int index = ActionList.SelectedIndex;
        if (name != "AddAction" && index < 0) { vm.Log("세부 액션을 선택해 주세요."); return; }
        if (name is "AddAction" or "Edit")
        {
            var dialog = new ActionEditorWindow(vm, name == "Edit" ? steps[index] : null) { Owner = this };
            actionEditor = dialog;
            UpdateInstance();
            try { if (dialog.ShowDialog() != true) return; }
            finally { actionEditor = null; UpdateInstance(); }
            if (dialog.AddingBranch)
            {
                row.Failure = true;
                vm.Update(row, row.Image with { Rule = row.Image.Rule with { OnMiss = true, Failure = [] } }, null);
                return;
            }
            if (name == "Edit") steps[index] = dialog.Result!;
            else { steps.Add(dialog.Result!); index = steps.Count - 1; }
        }
        else if (name == "RemoveAction") steps.RemoveAt(index);
        else
        {
            int dest = target ?? index + (name == "ActionUp" ? -1 : 1);
            if (dest < 0 || dest >= steps.Count) return;
            var action = steps[index];
            steps.RemoveAt(index);
            steps.Insert(dest, action);
            index = dest;
        }
        vm.SetActions(row, steps.ToArray());
        ActionList.SelectedIndex = Math.Min(index, steps.Count - 1);
        if (ActionList.SelectedItem != null) ActionList.ScrollIntoView(ActionList.SelectedItem);
    }

    private async Task TestAsync()
    {
        if (ActionList.SelectedIndex < 0) { vm.Log("테스트할 액션을 선택해 주세요."); return; }
        var row = vm.Selected!;
        var action = row.Steps[ActionList.SelectedIndex];
        if (!row.Enabled || row.Muted || row.Failure && !row.Image!.Rule.OnMiss)
            throw new InvalidOperationException("사용 중인 이미지와 조건을 선택하세요.");
        vm.Modal = true;
        try
        {
            if (!preferences.TestConfirmed || !preferences.SkipTestConfirmation)
            {
                if (MessageWindow.Show(this, $"{vm.TargetName} 창에서 선택한 액션을 실제로 실행할까요?",
                    "실제 액션 테스트", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                if (!preferences.TestConfirmed && allowSave)
                {
                    var confirmed = preferences with { TestConfirmed = true };
                    await SettingsStore.SaveAsync(confirmed, preferencesPath);
                    preferences = confirmed;
                }
            }
            var target = vm.Target!;
            if (!target.IsValid() || (target.IsMinimized && vm.Project.Execution.InputMode == InputMode.Background))
                throw new InvalidOperationException("대상 창을 복원해 주세요.");
        }
        finally { vm.Modal = false; }
        await vm.StartAsync(action);
    }

    private static ListBoxItem? Container(ListBox list, object source) =>
        ItemsControl.ContainerFromElement(list, source as DependencyObject) as ListBoxItem;

    private void SelectContext(object sender, MouseButtonEventArgs e)
    {
        var list = (ListBox)sender;
        var item = Container(list, e.OriginalSource);
        if (item == null) list.UnselectAll();
        else if (!item.IsSelected) list.SelectedItem = item.DataContext;
    }

    private void ShowContext(object sender, ContextMenuEventArgs e)
    {
        var list = (ListBox)sender;
        if (!vm.CanEdit) { e.Handled = true; return; }
        var menu = list.ContextMenu!;
        menu.Items.Clear();
        void Add(string title, string key) => menu.Items.Add(new MenuItem
            { Header = title, Command = vm.Command, CommandParameter = key });
        if (list == ActionList)
        {
            Add("액션 추가", "AddAction");
            if (list.SelectedIndex < 0) return;
            Add("수정", "Edit");
            Add("위로 이동", "ActionUp");
            Add("아래로 이동", "ActionDown");
            Add("실제 테스트", "Test");
            Add("삭제", "RemoveAction");
            return;
        }
        var rows = Selection();
        if (rows.Length == 0)
        {
            Add("이미지 파일 불러오기", "File");
            Add("대상 창 캡처", "Capture");
            Add("빈 그룹 만들기", "AddGroup");
            return;
        }
        if (rows.All(r => !r.IsGroup))
        {
            Add("선택한 이미지로 그룹 만들기", "GroupSelected");
            var move = new MenuItem { Header = "그룹으로 이동" };
            foreach (var group in vm.Items.Where(r => r.IsGroup))
            {
                var entry = new MenuItem { Header = group.Name };
                entry.Click += (_, _) => { if (vm.CanEdit) vm.Move(rows, group, true); };
                move.Items.Add(entry);
            }
            move.IsEnabled = move.Items.Count != 0;
            menu.Items.Add(move);
            var detach = new MenuItem { Header = "그룹에서 꺼내기", IsEnabled = rows.Any(r => r.Parent != null) };
            detach.Click += (_, _) => { if (vm.CanEdit) vm.Move(rows, null, false); };
            menu.Items.Add(detach);
        }
        if (rows.Length == 1)
        {
            if (rows[0].IsGroup) Add("그룹 해제", "Dissolve");
            else Add("편집", "EditImage");
            Add("이름 및 인식 조건", "Conditions");
            Add("위로 이동", "Up");
            Add("아래로 이동", "Down");
        }
        Add(rows.Any(r => r.IsGroup) ? "그룹과 내부 이미지 삭제" : "삭제", "Delete");
    }

    private sealed class SelectionBox(ListBox list) : Adorner(list)
    {
        public Rect Area { get; set; } = Rect.Empty;
        protected override void OnRender(DrawingContext dc)
        {
            if (Area.IsEmpty) return;
            var brush = (Brush)FindResource("Primary");
            dc.PushClip(new RectangleGeometry(new Rect(AdornedElement.RenderSize)));
            dc.PushOpacity(.15);
            dc.DrawRectangle(brush, null, Area);
            dc.Pop();
            dc.DrawRectangle(null, new Pen(brush, 1), Area);
            dc.Pop();
        }
    }

    private SelectionBox? selectionBox;
    private ScrollViewer? selectionScroll;
    private HashSet<object> previousSelection = [];
    private bool additive;

    private static ScrollViewer? FindScroll(DependencyObject parent)
    {
        if (parent is ScrollViewer scroll) return scroll;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindScroll(VisualTreeHelper.GetChild(parent, i)) is { } child) return child;
        return null;
    }

    private void SelectRange(object? sender, EventArgs e)
    {
        if (selectionBox == null || selectionScroll == null) return;
        if (Mouse.LeftButton != MouseButtonState.Pressed) { FinishSelection(false); return; }
        var point = Mouse.GetPosition(ImageList);
        var scroll = selectionScroll;
        var start = new Point(dragStart.X, dragStart.Y - scroll.VerticalOffset);
        if (selectionBox.Area.IsEmpty && Math.Abs(point.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance &&
            Math.Abs(point.X - start.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        if (sender == timer)
        {
            if (point.Y < 14) scroll.ScrollToVerticalOffset(scroll.VerticalOffset - 32);
            else if (point.Y > ImageList.ActualHeight - 14) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 32);
        }
        var area = new Rect(start, point);
        selectionBox.Area = area;
        selectionBox.InvalidateVisual();
        SelectRows(area);
    }

    private void SelectRows(Rect area)
    {
        // Use a realized row as the reference even when earlier rows are virtualized.
        if (selectionScroll?.Content is not ItemsPresenter presenter ||
            VisualTreeHelper.GetChildrenCount(presenter) == 0 ||
            VisualTreeHelper.GetChild(presenter, 0) is not Panel panel) return;
        foreach (ListBoxItem row in panel.Children)
        {
            int i = ImageList.ItemContainerGenerator.IndexFromContainer(row);
            if (i < 0 || row.ActualHeight <= 0) continue;
            double top = row.TranslatePoint(new Point(), ImageList).Y - i * row.ActualHeight;
            int first = Math.Max(0, (int)Math.Floor((area.Top - top) / row.ActualHeight));
            int last = Math.Min(ImageList.Items.Count - 1, (int)Math.Floor((area.Bottom - top) / row.ActualHeight));
            var selected = additive ? new HashSet<object>(previousSelection) : [];
            for (int index = first; index <= last; index++) selected.Add(ImageList.Items[index]);
            ApplySelection(selected);
            break;
        }
    }

    private void ApplySelection(HashSet<object> selected)
    {
        var current = ImageList.SelectedItems.Cast<object>().ToHashSet();
        foreach (var item in current.Except(selected)) ImageList.SelectedItems.Remove(item);
        foreach (var item in selected.Except(current)) ImageList.SelectedItems.Add(item);
    }

    private void EndSelection(object sender, MouseButtonEventArgs e)
    {
        if (selectionBox == null) return;
        e.Handled = true;
        FinishSelection(false);
    }

    private void CancelSelection(object sender, MouseEventArgs e)
    {
        if (!ImageList.IsMouseCaptured) FinishSelection(true);
    }

    private void FinishSelection(bool cancel)
    {
        if (selectionBox == null) return;
        timer.Tick -= SelectRange;
        AdornerLayer.GetAdornerLayer(ImageList)?.Remove(selectionBox);
        selectionBox = null;
        selectionScroll = null;
        if (cancel) ApplySelection(previousSelection);
        previousSelection.Clear();
        ImageList.ReleaseMouseCapture();
        vm.Modal = false;
    }

    private void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        dragList = (ListBox)sender;
        dragStart = e.GetPosition(dragList);
        dragItem = Container(dragList, e.OriginalSource)?.DataContext;
        if (e.OriginalSource is DependencyObject child)
            for (var node = child; node is Visual && node != dragList; node = VisualTreeHelper.GetParent(node))
                if (node is ButtonBase or ScrollBar) { dragItem = null; return; }
        if (sender != ImageList || !vm.CanEdit || (dragItem != null && dragStart.X > 10)) return;
        if (FindScroll(ImageList) is not { } scroll || !ImageList.CaptureMouse()) return;
        e.Handled = true;
        dragItem = null;
        previousSelection = ImageList.SelectedItems.Cast<object>().ToHashSet();
        additive = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        ImageList.Focus();
        if (!additive) ImageList.UnselectAll();
        selectionScroll = scroll;
        dragStart.Y += scroll.VerticalOffset;
        selectionBox = new SelectionBox(ImageList) { IsHitTestVisible = false };
        AdornerLayer.GetAdornerLayer(ImageList)?.Add(selectionBox);
        vm.Modal = true;
        timer.Tick += SelectRange;
    }

    private void MoveDrag(object sender, MouseEventArgs e)
    {
        if (selectionBox != null) { SelectRange(sender, e); return; }
        if (!vm.CanEdit || dragList != sender || dragItem == null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(dragList) - dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var item = dragItem;
        dragItem = null;
        vm.Modal = true;
        try { DragDrop.DoDragDrop(dragList, new DataObject("VisionFlow.Row", item), DragDropEffects.Move); }
        finally { ClearDrop(); vm.Modal = false; dragList = null; }
    }

    private Adorner? marker;
    private sealed class DropMark(UIElement item, bool inside, bool after) : Adorner(item)
    {
        protected override void OnRender(DrawingContext dc)
        {
            var size = AdornedElement.RenderSize;
            var color = (Brush)FindResource("Primary");
            if (inside)
            {
                dc.PushOpacity(.2);
                dc.DrawRoundedRectangle(color, null, new Rect(size), 6, 6);
                dc.Pop();
                return;
            }
            double y = after ? size.Height - 1 : 1;
            dc.DrawLine(new Pen(color, 2), new Point(4, y), new Point(size.Width, y));
            dc.DrawEllipse(color, null, new Point(4, y), 3, 3);
        }
    }

    private void ClearDrop()
    {
        if (marker != null) AdornerLayer.GetAdornerLayer(marker.AdornedElement)?.Remove(marker);
        marker = null;
    }

    private void LeaveDrop(object sender, DragEventArgs e) => ClearDrop();

    private static bool IntoGroup(ListBoxItem? item, DragEventArgs e, ImageItemViewModel[] rows)
    {
        if (item?.DataContext is not ImageItemViewModel { IsGroup: true } || rows.Any(r => r.IsGroup)) return false;
        double y = e.GetPosition(item).Y;
        return y >= item.ActualHeight * .22 && y <= item.ActualHeight * .78;
    }

    private void ShowDrop(object sender, DragEventArgs e)
    {
        ClearDrop();
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (dragList != ImageList || e.Data.GetData("VisionFlow.Row") is not ImageItemViewModel row) return;
        var item = Container(ImageList, e.OriginalSource);
        var dest = item?.DataContext as ImageItemViewModel;
        var rows = ImageList.SelectedItems.Contains(row) ? Selection() : [row];
        if (dest != null && (rows.Contains(dest) || dest.Parent != null && rows.Any(r => r.IsGroup))) return;
        bool inside = IntoGroup(item, e, rows);
        bool after = item == null || e.GetPosition(item).Y > item.ActualHeight / 2;
        UIElement visual = item ?? (UIElement)ImageList;
        marker = new DropMark(visual, inside, after) { IsHitTestVisible = false };
        AdornerLayer.GetAdornerLayer(visual)?.Add(marker);
        e.Effects = DragDropEffects.Move;
    }

    private void DropRow(object sender, DragEventArgs e)
    {
        if (sender != dragList || !vm.Modal || vm.Running || dragList == null) return;
        var target = Container(dragList, e.OriginalSource);
        if (dragList == ImageList && e.Data.GetData("VisionFlow.Row") is ImageItemViewModel row)
        {
            var dest = target?.DataContext as ImageItemViewModel;
            var rows = ImageList.SelectedItems.Contains(row) ? Selection() : [row];
            vm.Move(rows, dest, IntoGroup(target, e, rows),
                target != null && e.GetPosition(target).Y > target.ActualHeight / 2);
        }
        else if (dragList == ActionList && target != null && e.Data.GetData("VisionFlow.Row") is ActionRow)
            ActionEdit("Move", ActionList.ItemContainerGenerator.IndexFromContainer(target));
        e.Handled = true;
    }

    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        if (Container((ListBox)sender, e.OriginalSource) != null) Execute(sender == ImageList ? "Conditions" : "Edit");
    }

    private void RenameImage(object sender, MouseButtonEventArgs e) => Execute("Rename");

    private void ItemKey(object sender, KeyEventArgs e)
    {
        if (selectionBox != null && e.Key == Key.Escape)
        {
            e.Handled = true;
            FinishSelection(true);
            return;
        }
        if (e.Key is not (Key.Delete or Key.F2)) return;
        e.Handled = true;
        Execute(sender == ImageList ? e.Key == Key.Delete ? "Delete" : "Rename" :
            e.Key == Key.Delete ? "RemoveAction" : "Edit");
    }

    private void FitPanels(object sender, SizeChangedEventArgs e)
    {
        // Keep action rows accessible when the log is expanded on shorter displays.
        SettingsRow.Height = new GridLength(Math.Clamp(e.NewSize.Height - 414, 216, 250));
        LogList.Height = Math.Clamp(e.NewSize.Height - 663, 34, 92);
    }

    private void Minimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void ToggleMaximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
}
