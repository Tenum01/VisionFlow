using System.Windows.Media;
using VisionFlow.Actions;
using VisionFlow.Configuration;
using VisionFlow.Engine;

namespace VisionFlow.ViewModels;

internal sealed record ActionRow(string Number, string Name, string Detail, Geometry Icon);

internal sealed class ImageItemViewModel : ViewModelBase
{
    public ProjectImage? Image { get; set; }
    public ProjectGroup? Group { get; set; }
    public ImageItemViewModel? Parent { get; set; }
    public List<ImageItemViewModel> Children { get; } = [];
    public Guid Id => Group?.Rule.Id ?? Image!.Rule.Id;
    public string Name => Group?.Name ?? Image!.Name;
    public bool IsGroup => Group != null;
    public bool Collapsed => Group?.Collapsed == true;
    public bool Enabled => runtime ?? Group?.Rule.Enabled ?? Image!.Rule.Enabled;
    public bool Muted => Parent is { Enabled: false };
    public int ChildCount => Children.Count;
    public ImageSource? Picture { get; internal set; }
    public bool Missing => Image != null && Picture == null;
    public int IntervalMs => Group?.Rule.IntervalMs ??
        (Image!.Rule.InheritInterval && Parent != null ? Parent.IntervalMs : Image.Rule.IntervalMs);
    public double Threshold => Group?.Rule.Threshold ??
        (Image!.Rule.InheritThreshold && Parent != null ? Parent.Threshold : Image.Rule.Threshold);
    public string Conditions => $"{IntervalMs} ms  ·  {Threshold * 100:0.##}%";
    public string Region => Image?.Rule.Region is { } r ? $"{r.X}, {r.Y} · {r.Width} × {r.Height}" : "대상 창 전체";
    public bool Failure { get; set; }
    public bool HasFailure => Image?.Rule.OnMiss == true || Image?.Rule.Failure?.Length > 0;
    public ActionDefinition[] Steps => (Failure ? Image?.Rule.Failure : Image?.Rule.Success) ?? [];
    public IEnumerable<ActionDefinition> AllSteps => (Image?.Rule.Success ?? []).Concat(Image?.Rule.Failure ?? []);
    public IReadOnlyList<ActionRow> Actions { get; private set; } = [];
    private bool? runtime;
    private bool active;
    private string score = "";
    public string Score { get => score; set => Set(ref score, value); }
    public bool Active => active;

    public ImageItemViewModel(ProjectImage image, ImageSource? picture) => (Image, Picture) = (image, picture);
    public ImageItemViewModel(ProjectGroup group) => Group = group;

    public void Refresh(Func<Guid, string> name)
    {
        if (!HasFailure) Failure = false;
        Actions = Steps.Select((step, i) => ActionEditorViewModel.Row(step, i, name)).ToArray();
        Notify(string.Empty);
    }

    public void Runtime(ExecutionContextState? state, Guid? performing)
    {
        bool? value = IsGroup ? state?.GroupEnabled(Id) : state?.ImageEnabled(Id);
        if (runtime != value)
        {
            runtime = value;
            Notify(nameof(Enabled));
            foreach (var child in Children) child.Notify(nameof(Muted));
        }
        Set(ref active, performing == Id, nameof(Active));
    }
}
