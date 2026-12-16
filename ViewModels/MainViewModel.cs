using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Threading.Channels;
using VisionFlow.Actions;
using VisionFlow.Capture;
using VisionFlow.Configuration;
using VisionFlow.Engine;
using VisionFlow.Vision;

namespace VisionFlow.ViewModels;

internal sealed class MainViewModel : ViewModelBase
{
    private readonly MacroEngine engine = new();
    private readonly Channel<string> pending = Channel.CreateBounded<string>(
        new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly ObservableCollection<string> log = [];
    private readonly Dictionary<Guid, ImageItemViewModel> byId = [];
    private readonly List<ImageItemViewModel> roots = [];
    private readonly Dictionary<Guid, double?> scores = [];
    private readonly Dictionary<Guid, ScoreOutput> outputs = [];
    internal event Action<WindowTarget, System.Drawing.Rectangle, int>? Highlight;
    internal event Action? ClearHighlight;
    private sealed record Mark(System.Drawing.Rectangle Area, int Duration);
    private Task? running;
    private bool stopRequested, preparing, dirty, busy, modal, closing, logExpanded;
    private ImageItemViewModel? selected;
    private string status = "대기 중";
    private string last = "작업을 열거나 새 작업을 만들어 주세요.";
    private string time = "";
    private HotkeySettings keys = new AppSettings(1).Hotkeys;
    private int registered;

    public ProjectSession? Session { get; private set; }
    public WindowTarget? Target { get; private set; }
    public ProjectSettings Project => Session!.Project;
    public bool Dirty => dirty;
    public bool Running => running != null || preparing;
    public bool Editable => !Running && !busy && !closing && !modal;
    public bool CanEdit => Editable && Session != null;
    public bool HasSelection => Selected != null;
    public bool HasImage => Selected?.Image != null;
    public bool CanEditImage => CanEdit && HasImage;
    public bool CanConfigure => CanEdit && HasSelection;
    public string AppTitle { get; } = $"VisionFlow v{typeof(MainViewModel).Assembly.GetName().Version!.ToString(3)}";
    public string Heading => Selected?.Group != null ? "그룹 설정" : "이미지 설정";
    private string FolderName => Session == null ? "새 작업" : new DirectoryInfo(Session.Assets.Root).Name;
    public string ProjectName => FolderName + (dirty ? "  •" : "");
    public string TargetName => Target?.Title ?? (Session?.Project.Target == null ? "창 선택" : "창 다시 선택");
    public int ScanIntervalMs => Session?.Project.Execution.ScanIntervalMs ?? 100;
    public string Status => status;
    public System.Windows.Media.Brush Indicator => (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource(
        engine.State == EngineState.Faulted ? "Danger" : Paused || engine.WaitingForWindow || stopRequested ? "Warning" : "Success");
    public string LogMessage => last;
    public string LogTime => time;
    public IEnumerable<string> LogLines => log;
    public string RecognitionMode => Session?.Project.Execution.ForegroundOnly == true ? "활성" : "비활성";
    public string InputMode => Session?.Project.Execution.InputMode == Actions.InputMode.Foreground ? "활성" : "비활성";
    public ObservableCollection<ImageItemViewModel> Items { get; } = [];
    public ICollectionView Rows { get; }
    public RelayCommand Command { get; }
    public RelayCommand ToggleGroup { get; }
    public RelayCommand ToggleLog { get; }
    public RelayCommand ToggleEnabled { get; }
    public bool LogExpanded { get => logExpanded; private set => Set(ref logExpanded, value); }
    public bool Closing { get => closing; set { closing = value; Changed(); } }
    public bool Busy { get => busy; set { busy = value; Changed(); } }
    public bool Modal { get => modal; set { modal = value; Changed(); } }
    public bool Paused => engine.State == EngineState.Paused;
    public string StartText => Caption("시작", keys.Start);
    public string PauseText => Caption(Paused ? "재개" : "일시정지", keys.Pause);
    public string StopText => Caption("중지", keys.Stop);
    private string Caption(string name, Hotkey key)
    {
        int bit = key == keys.Start ? 1 : key == keys.Pause ? 2 : 4;
        if ((registered & bit) == 0) return name;
        var shortcut = SettingsViewModel.Label(key);
        return shortcut.Length <= 5 ? $"{name}  {shortcut}" : $"{name}\n{shortcut}";
    }
    public void Shortcuts(HotkeySettings value, int active)
    {
        keys = value;
        registered = active;
        Changed();
    }

    public ImageItemViewModel? Selected
    {
        get => selected;
        set { if (Set(ref selected, value)) Changed(); }
    }

    public MainViewModel(Action<string> handle)
    {
        Rows = CollectionViewSource.GetDefaultView(Items);
        Rows.Filter = item => item is ImageItemViewModel row && row.Parent?.Collapsed != true;
        Command = new(key => handle((string)key!), key => key is string name && Allowed(name));
        ToggleLog = new(_ => LogExpanded = !LogExpanded);
        ToggleGroup = new(item =>
        {
            if (item is not ImageItemViewModel { Group: { } group } row || !CanEdit) return;
            row.Group = group with { Collapsed = !group.Collapsed };
            var next = Selected?.Parent == row ? row : Selected;
            Rows.Refresh();
            Selected = next;
            Commit();
        }, _ => CanEdit);
        ToggleEnabled = new(item =>
        {
            if (item is not ImageItemViewModel row || !CanEdit) return;
            if (row.Group is { } g) row.Group = g with { Rule = g.Rule with { Enabled = !row.Enabled } };
            if (row.Image is { } i) row.Image = i with { Rule = i.Rule with { Enabled = !row.Enabled } };
            Commit();
        }, _ => CanEdit);
    }

    internal bool Allowed(string name) => name switch
    {
        "Stop" => Running && !stopRequested,
        "Pause" => Running && !stopRequested && engine.State is EngineState.Running or EngineState.Paused,
        "New" or "Open" or "Load" or "Backup" or "Settings" => Editable,
        "Start" => CanEdit && Target?.IsValid() == true && Project.Images.Length > 0,
        "EditImage" => CanEditImage && Selected?.Missing == false,
        "Region" or "Match" or "Test" => CanEditImage && Target?.IsValid() == true,
        "Edit" or "AddAction" or "RemoveAction" or "ActionUp" or "ActionDown" or "Success" or "Failure" or "DeleteBranch" => CanEditImage,
        "Conditions" or "Delete" or "Up" or "Down" or "Rename" => CanConfigure,
        _ => CanEdit
    };

    private void Changed()
    {
        Notify(string.Empty);
        Command.Refresh();
        ToggleGroup.Refresh();
        ToggleEnabled.Refresh();
    }

    public void Log(string message)
    {
        time = DateTime.Now.ToString("HH:mm:ss");
        last = message;
        if (log.Count >= 1000) log.RemoveAt(log.Count - 1);
        log.Insert(0, $"{time}   {message}");
        Notify(nameof(LogMessage));
        Notify(nameof(LogTime));
    }

    public async Task AttachAsync(ProjectSession session, bool unsaved)
    {
        var data = await Task.Run(() =>
        {
            var map = new Dictionary<string, BitmapImage>();
            foreach (var name in session.Project.Images.Select(i => i.Path).Distinct())
            {
                var file = session.Assets.ResolvePath(name);
                if (File.Exists(file)) map[name] = Picture(file);
            }
            return (map, session.MissingFiles);
        });
        var previous = Session;
        Session = session;
        Target = session.Target;
        dirty = unsaved;
        roots.Clear();
        var groups = Project.Groups.ToDictionary(g => g.Rule.Id, g => new ImageItemViewModel(g));
        foreach (var image in Project.Images)
        {
            var row = new ImageItemViewModel(image, data.map.GetValueOrDefault(image.Path));
            if (image.Rule.GroupId is Guid id)
            {
                var parent = groups[id];
                if (parent.Children.Count == 0) roots.Add(parent);
                parent.Children.Add(row);
                row.Parent = parent;
            }
            else roots.Add(row);
        }
        roots.RemoveAll(r => r.Group?.ListIndex != null);
        foreach (var group in groups.Values.OrderBy(g => g.Group!.ListIndex ?? int.MaxValue))
            if (!roots.Contains(group)) roots.Insert(Math.Min(group.Group!.ListIndex ?? roots.Count, roots.Count), group);
        Rebuild(null);
        Log(data.MissingFiles.Length == 0 ? $"{FolderName} 작업을 열었습니다." :
            $"누락된 파일 {data.MissingFiles.Length}개 · 실행할 수 없습니다. {string.Join(", ", data.MissingFiles)}");
        if (previous != null && previous != session) await DiscardImportsAsync(previous);
    }

    private async Task DiscardImportsAsync(ProjectSession session)
    {
        foreach (string warning in await session.DiscardImportsAsync())
            Log($"미저장 파일 정리 경고 · {warning}");
    }

    private static BitmapImage Picture(string file)
    {
        using var input = File.OpenRead(file);
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.StreamSource = input;
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.DecodePixelWidth = 480;
        picture.EndInit();
        picture.Freeze();
        return picture;
    }

    public async Task SaveAsync()
    {
        var warnings = await Task.Run(Session!.SaveAsync);
        dirty = false;
        Changed();
        Log(warnings.Length == 0 ? "작업을 저장했습니다." : "저장 완료 · " + string.Join(" / ", warnings));
    }

    public void SetTarget(WindowTarget target, TargetSettings identity)
    {
        Target = target;
        Session!.Project = Project with { Target = identity };
        dirty = true;
        Changed();
        Log($"대상 창 연결 · {target.Title} ({target.ProcessId})");
    }

    public void SetExecution(ExecutionSettings settings)
    {
        Session!.Project = Project with { Execution = settings };
        dirty = true;
        Changed();
    }

    private void Rebuild(ImageItemViewModel? focus)
    {
        byId.Clear();
        Items.Clear();
        foreach (var root in roots)
        {
            Items.Add(root);
            foreach (var child in root.Children) Items.Add(child);
        }
        foreach (var row in Items) byId.Add(row.Id, row);
        foreach (var row in Items) row.Refresh(Name);
        Selected = focus?.Parent?.Collapsed == true ? focus.Parent : focus ?? Rows.Cast<ImageItemViewModel>().FirstOrDefault();
        Changed();
    }

    public string Name(Guid id) => byId.TryGetValue(id, out var item) ? item.Name : "대상 없음";

    private void Commit(bool rebuild = false, ImageItemViewModel? focus = null)
    {
        var images = new List<ProjectImage>();
        var groups = new List<ProjectGroup>();
        for (int index = 0; index < roots.Count; index++)
        {
            var root = roots[index];
            if (root.Group is { } group)
            {
                groups.Add(group with { ListIndex = index });
                images.AddRange(root.Children.Select(row => row.Image!));
            }
            else images.Add(root.Image!);
        }
        Session!.Project = Project with { Images = images.ToArray(), Groups = groups.ToArray() };
        dirty = true;
        if (rebuild) Rebuild(focus);
        else
        {
            foreach (var item in Items) item.Refresh(Name);
            Changed();
        }
    }

    public void Update(ImageItemViewModel row, ProjectImage? image, ProjectGroup? group)
    {
        if (image != null) row.Image = image;
        if (group != null) row.Group = group;
        Commit();
        Rows.Refresh();
        Selected = row;
    }

    public async Task ReplaceImageAsync(ImageItemViewModel row, ProjectImage image)
    {
        if (image.Path != row.Image!.Path)
        {
            string file = Session!.Assets.ResolvePath(image.Path);
            row.Picture = await Task.Run(() => Picture(file));
        }
        row.Score = "";
        Update(row, image, null);
    }

    public async Task AddImageAsync(ProjectImage image, ImageItemViewModel? parent)
    {
        string file = Session!.Assets.ResolvePath(image.Path);
        var picture = await Task.Run(() => Picture(file));
        var row = new ImageItemViewModel(image, picture) { Parent = parent };
        (parent?.Children ?? roots).Add(row);
        if (parent?.Group is { } group) parent.Group = group with { Collapsed = false };
        Commit(true, row);
    }

    public void AddGroup(ProjectGroup group, ImageItemViewModel[] selection)
    {
        var row = new ImageItemViewModel(group);
        roots.Add(row);
        if (selection.Length > 0) Move(selection, row, true);
        else Commit(true, row);
    }

    private List<ImageItemViewModel> Siblings(ImageItemViewModel row) => row.Parent?.Children ?? roots;

    public void Shift(ImageItemViewModel row, int delta)
    {
        var siblings = Siblings(row);
        var index = siblings.IndexOf(row);
        if (index < 0 || index + delta < 0 || index + delta >= siblings.Count) return;
        siblings.RemoveAt(index);
        siblings.Insert(index + delta, row);
        Commit(true, row);
    }

    public void Move(ImageItemViewModel[] selection, ImageItemViewModel? destination, bool inside, bool after = false)
    {
        if (selection.Length == 0 || destination != null && selection.Contains(destination)) return;
        var parent = inside ? destination : destination?.Parent;
        if (parent != null && (parent.Group == null || selection.Any(row => row.IsGroup))) return;
        var list = parent?.Children ?? roots;
        foreach (var row in selection) Siblings(row).Remove(row);
        int index = destination == null || inside ? list.Count : list.IndexOf(destination) + (after ? 1 : 0);
        if (parent?.Group is { } group) parent.Group = group with { Collapsed = false };
        foreach (var row in selection)
        {
            if (row.Image is { } image && row.Parent != parent)
            {
                var rule = image.Rule;
                row.Image = image with { Rule = rule with { GroupId = parent?.Id,
                    IntervalMs = parent == null ? row.IntervalMs : rule.IntervalMs,
                    Threshold = parent == null ? row.Threshold : rule.Threshold } };
                row.Parent = parent;
            }
            list.Insert(index++, row);
        }
        Commit(true, selection[0]);
    }

    public void Delete(ImageItemViewModel[] selection, bool dissolve)
    {
        var ids = selection.Select(row => row.Id).ToHashSet();
        if (!dissolve)
            foreach (var row in selection) ids.UnionWith(row.Children.Select(child => child.Id));
        foreach (var row in Items.Where(r => r.Image != null && !ids.Contains(r.Id)))
            foreach (var step in row.AllSteps)
                if (ActionEditorViewModel.References(step, ids))
                    throw new InvalidOperationException($"{row.Name}에서 사용 중입니다. 연결된 액션을 먼저 변경해 주세요.");
        var index = selection.Length == 0 ? 0 : Items.IndexOf(selection[0]);
        foreach (var row in selection)
        {
            if (dissolve && row.IsGroup) Move(row.Children.ToArray(), row, false);
            Siblings(row).Remove(row);
        }
        Commit(true);
        if (Items.Count > 0)
        {
            var next = Items[Math.Clamp(index, 0, Items.Count - 1)];
            Selected = next.Parent?.Collapsed == true ? next.Parent : next;
        }
    }

    public void SetActions(ImageItemViewModel row, ActionDefinition[] steps)
    {
        var image = row.Image!;
        var rule = row.Failure ? image.Rule with { Failure = steps } : image.Rule with { Success = steps };
        var next = image with { Rule = rule };
        SettingsValidator.Validate(Project with { Images = Project.Images.Select(i => i.Rule.Id == row.Id ? next : i).ToArray() });
        Update(row, next, null);
    }

    public Task StartAsync(ActionDefinition? test = null)
    {
        if (!Allowed("Start")) return Task.CompletedTask;
        var foreground = Project.Execution.InputMode == Actions.InputMode.Foreground
            ? Hotkeys.InstanceCoordinator.TryForeground() : null;
        if (Project.Execution.InputMode == Actions.InputMode.Foreground && foreground == null)
        {
            Log("다른 VisionFlow 창에서 활성 입력을 사용 중입니다. 해당 작업을 중지한 후 다시 시작하세요.");
            return Task.CompletedTask;
        }
        var row = Selected;
        preparing = true;
        stopRequested = false;
        status = "시작 준비 중";
        Changed();
        Log(test == null ? "실행을 준비합니다." : "실제 테스트를 시작합니다.");
        running = RunAsync(row, test, foreground);
        return running;
    }

    private async Task RunAsync(ImageItemViewModel? row, ActionDefinition? test, EventWaitHandle? foreground)
    {
        using var lease = foreground;
        await Task.Yield();
        ExecutionPlan? plan = null;
        var dispatcher = Dispatcher.CurrentDispatcher;
        Mark? pendingMark = null;
        void ShowLatestMark()
        {
            if (Interlocked.Exchange(ref pendingMark, null) is Mark(var area, var duration) &&
                !stopRequested && Target is { } target) Highlight?.Invoke(target, area, duration);
        }
        try
        {
            plan = await Task.Run(() => Session!.CreateExecutionPlan(Target));
            if (stopRequested) return;
            if (test != null)
            {
                // Resolve media paths in the execution copy. Keep other rules for waits and conditions.
                var chosen = row!;
                var rule = plan.Images.First(i => i.Id == chosen.Id);
                var original = chosen.Steps;
                int index = Array.FindIndex(original, s => ReferenceEquals(s, test));
                var step = (chosen.Failure ? rule.Failure : rule.Success)![index];
                plan = plan with
                {
                    CycleLimit = 1,
                    TestImage = chosen.Id,
                    ForegroundOnly = plan.Input == Actions.InputMode.Foreground,
                    Images = plan.Images.Select(i => i.Id == chosen.Id ? i with
                    {
                        Success = chosen.Failure ? [] : [step],
                        Failure = chosen.Failure ? [step] : [],
                        OnMiss = chosen.Failure
                    } : i).ToArray()
                };
            }
            outputs.Clear();
            foreach (var rule in plan.Images) outputs[rule.Id] = rule.Output;
            foreach (var item in Items) item.Score = "";
            engine.Inspected += Inspect;
            bool attempted = false;
            bool cancelled = false;
            void OnResult(ActionResult result)
            {
                attempted = true;
                cancelled |= result.Status == Delivery.Cancelled;
                // Only the first pending request queues UI work. Later requests replace its bounds.
                if (result.Highlight is { } rect && result.Value is int ms &&
                    Interlocked.Exchange(ref pendingMark, new Mark(rect, ms)) == null)
                    dispatcher.InvokeAsync(ShowLatestMark, DispatcherPriority.Input);
                Report(result);
            }
            var completion = engine.StartActionsAsync(plan, false, OnResult);
            preparing = false;
            Changed();
            var result = await completion;
            if (test != null) ShowLatestMark();
            Tick();
            while (pending.Reader.TryRead(out var message)) Log(message);
            if (result.Error is RecognitionException error)
                throw new InvalidOperationException($"인식 오류 · {Name(error.ImageId)} · {error.Message}", error);
            if (result.Error != null) throw new InvalidOperationException("실행 오류 · " + result.Error.Message, result.Error);
            Log(result.Reason switch
            {
                EndReason.TargetClosed => "대상 창이 닫혀 중지했습니다.",
                EndReason.NoEnabledImages => "활성 이미지가 없어 중지했습니다.",
                EndReason.Completed when test != null && cancelled => "조건 또는 포커스 변경으로 테스트를 취소했습니다.",
                EndReason.Completed when test != null && !attempted => "조건이 일치하지 않아 테스트 액션을 실행하지 않았습니다.",
                EndReason.Completed when test != null => "실제 테스트를 마쳤습니다.",
                EndReason.Completed => "실행을 마쳤습니다.",
                _ => "실행을 중지했습니다."
            });
        }
        finally
        {
            engine.Inspected -= Inspect;
            plan?.Templates.Dispose();
            Interlocked.Exchange(ref pendingMark, null);
            if (stopRequested || test == null) ClearHighlight?.Invoke();
            running = null;
            preparing = false;
            stopRequested = false;
            status = engine.State == EngineState.Faulted ? "오류 종료" : "대기 중";
            foreach (var item in Items) item.Runtime(null, null);
            Changed();
        }
    }

    private void Inspect(Guid id, MatchResult match)
    {
        bool success = match.Status == MatchStatus.Matched;
        var output = outputs[id];
        if (output == ScoreOutput.None || output == ScoreOutput.Success && !success ||
            output == ScoreOutput.Failure && success) return;
        lock (scores) scores[id] = match.Score;
        if (match.Score is not double score)
        {
            pending.Writer.TryWrite($"{Name(id)} · 미인식 · 유사도 계산 불가");
            return;
        }
        pending.Writer.TryWrite($"{Name(id)} · {(success ? "인식" : "미인식")} {score * 100:0.##}%");
    }

    private void Report(ActionResult result)
    {
        if (result.Status is Delivery.Planned or Delivery.Submitted) return;
        string description;
        if (result.Status is Delivery.Failed or Delivery.Cancelled)
        {
            string action = result.Step > 0 ? $"{result.Step}번 액션" : "액션";
            string reason = result.Operation == "Sequence" ? "" : $" ({result.Operation})";
            description = $"{action} {(result.Status == Delivery.Failed ? "실패" : "취소")}{reason}";
        }
        else if (result.Mouse is { } mouse && result.Location is { } start)
        {
            string button = mouse.Operation is MouseOperation.Move or MouseOperation.Wheel ? "" :
                mouse.Button switch { MouseButton.Left => "왼쪽 ", MouseButton.Right => "오른쪽 ", _ => "가운데 " };
            string end = result.End is { } p ? $" → ({p.X}, {p.Y})" : "";
            description = $"{button}{ActionEditorViewModel.MouseNames[(int)mouse.Operation]} ({start.X}, {start.Y}){end}";
        }
        else if (result.Change is { } change)
            description = $"{(change.Group ? "그룹" : "이미지")} {(change.Enabled ? "활성화" : "비활성화")} · {Name(change.Id)}";
        else if (result.Command is { } control)
            description = control.Destination is Guid id ? $"이미지 이동 · {Name(id)}" :
                ActionEditorViewModel.Commands[(int)control.Command];
        else
            description = result.Operation switch
            {
                nameof(DelayStep) => $"대기 {result.Value / 1000.0:0.###}초",
                nameof(KeyStep) => "키보드 입력",
                nameof(TextStep) => "문자열 입력",
                nameof(SoundStep) => "사운드 재생",
                _ => ActionEditorViewModel.Operation(result.Operation)
            };
        pending.Writer.TryWrite($"{Name(result.Image)} · {description}");
    }

    public void Tick()
    {
        // The engine thread never accesses a WPF control or an observable collection.
        for (int n = 0; n < 50 && pending.Reader.TryRead(out var message); n++) Log(message);
        if (!Running)
        {
            if (Target?.IsValid() == false)
            {
                Target = null;
                Log("대상 창이 닫혔습니다. 창을 다시 선택하세요.");
                Changed();
            }
            return;
        }
        lock (scores)
        {
            foreach (var (id, score) in scores) byId[id].Score = score.HasValue ? $"{score * 100:0.#}%" : "—";
            scores.Clear();
        }
        var context = engine.Context;
        var active = engine.ActiveImage;
        foreach (var item in Items) item.Runtime(context, active);
        var label = stopRequested ? "중지 중" : preparing ? "시작 준비 중" : Paused ? "일시정지" :
            engine.WaitingForWindow ? (Target?.IsMinimized == true ? "복원 대기" : "활성화 대기") :
            engine.State switch
            {
                EngineState.Starting => "시작 중", EngineState.Running => "실행 중",
                EngineState.Stopping => "중지 중", _ => "정리 중"
            };
        if (status == label) return;
        status = label;
        Changed();
        Log(label);
    }

    public async Task PauseAsync()
    {
        if (Paused) await engine.ResumeAsync();
        else await engine.PauseAsync();
        Tick();
    }

    public async Task StopAsync()
    {
        stopRequested = true;
        ClearHighlight?.Invoke();
        Task? completion = running;
        var stop = engine.StopAsync();
        Tick();
        Changed();
        await stop;
        if (completion != null) await completion;
    }

    public async ValueTask DisposeAsync()
    {
        await engine.DisposeAsync();
        if (Session != null) await DiscardImportsAsync(Session);
    }
}
