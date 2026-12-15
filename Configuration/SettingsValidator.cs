using System.Drawing;
using System.IO;
using VisionFlow.Actions;

namespace VisionFlow.Configuration;

internal static class SettingsValidator
{
    private static void Require(bool ok, string field)
    {
        if (!ok) throw new InvalidDataException($"잘못된 설정: {field}");
    }

    private static bool Named(string? name) => !string.IsNullOrWhiteSpace(name);
    private static bool Region(Rectangle? r) => r == null ||
        r is { X: >= 0, Y: >= 0, Width: > 0, Height: > 0 } && r.Value.Right > 0 && r.Value.Bottom > 0;
    private static bool PositionValid(Position p) => Enum.IsDefined(p.Origin) && p.RandomX >= 0 && p.RandomY >= 0;
    private static bool Match(int interval, double threshold) => interval >= 0 && threshold is >= 0 and <= 1;

    public static void Validate(object settings)
    {
        if (settings is AppSettings app)
        {
            Require(app.SchemaVersion == 1 && Enum.IsDefined(app.Theme), "schemaVersion/theme");
            Require(app.Window is { Width: > 0, Height: > 0, LogHeight: null or > 0 }, "window");
            Require(app.LastProjectPath == null || Path.IsPathFullyQualified(app.LastProjectPath), "lastProjectPath");
            var keys = new[] { app.Hotkeys.Start, app.Hotkeys.Pause, app.Hotkeys.Stop };
            Require(keys.All(k => k is { Key: >= 8 and <= 254, Modifiers: >= 0 and <= 15 }) &&
                keys.Distinct().Count() == keys.Length, "hotkeys");
            return;
        }

        var project = (ProjectSettings)settings;
        Require(project.SchemaVersion == 1 && Named(project.Name), "schemaVersion/name");
        Require(project.Execution.CycleLimit is not <= 0 && Enum.IsDefined(project.Execution.InputMode), "execution");
        if (project.Target is { } t) Require(Named(t.ProcessName) && (t.ClassName == null || Named(t.ClassName)), "target");
        var groups = new HashSet<Guid>();
        var images = new HashSet<Guid>();
        var slots = new HashSet<int>();
        foreach (var group in project.Groups)
        {
            var g = group?.Rule ?? throw new InvalidDataException("그룹 설정 누락");
            Require(Named(group.Name) && g.Id != Guid.Empty && groups.Add(g.Id) && Match(g.IntervalMs, g.Threshold)
                && (group.ListIndex == null || group.ListIndex >= 0 && slots.Add(group.ListIndex.Value)), "group");
        }
        foreach (var item in project.Images)
        {
            var i = item?.Rule ?? throw new InvalidDataException("이미지 설정 누락");
            Require(Named(item.Name) && i.Id != Guid.Empty && images.Add(i.Id) && !groups.Contains(i.Id)
                && (i.GroupId == null || groups.Contains(i.GroupId.Value)), "image/groupId");
            ProjectAssets.CheckName(item.Path, false);
            Require(Match(i.IntervalMs, i.Threshold) && i.CooldownMs >= 0 && Region(i.Region), "recognition");
        }
        foreach (var item in project.Images)
        {
            Check(item.Rule.Success ?? [], 0);
            Check(item.Rule.Failure ?? [], 0);
        }

        void Check(ActionDefinition[] actions, int depth)
        {
            Require(depth <= 64, "action depth");
            foreach (var step in actions)
            {
                switch (step)
                {
                    case MouseStep m:
                        Require(Enum.IsDefined(m.Operation) && Enum.IsDefined(m.Button) && PositionValid(m.Start)
                            && (m.End == null || PositionValid(m.End.Value)) && (m.Operation != MouseOperation.Drag || m.End != null)
                            && m.DurationMs >= 0 && m.Count > 0 && m.HoldMs >= 0 && m.IntervalMs >= 0, "mouse");
                        break;
                    case KeyStep k:
                        var keys = (k.Modifiers ?? []).Append(k.Key).ToArray();
                        Require(Enum.IsDefined(k.Operation) && keys.All(v => v is >= 8 and <= 254) &&
                            keys.Distinct().Count() == keys.Length && k.Count > 0 && k.HoldMs >= 0 && k.IntervalMs >= 0, "key");
                        break;
                    case TextStep text: Require(text.IntervalMs >= 0, "text"); break;
                    case DelayStep d: Require(d.MinMs >= 0 && (d.MaxMs ?? d.MinMs) >= d.MinMs, "delay"); break;
                    case EnableStep e: Require((e.Group ? groups : images).Contains(e.Id), "enable"); break;
                    case ControlStep c:
                        Require(Enum.IsDefined(c.Command) && (c.Command != Control.Jump ||
                            c.Destination is Guid id && images.Contains(id)), "control");
                        break;
                    case WaitStep w:
                        Require(images.Contains(w.Image) && w.PollMs > 0 && w.TimeoutMs is not < 0, "wait");
                        if (w.OnTimeout != null) Check([w.OnTimeout], depth);
                        break;
                    case BranchStep b:
                        Require(Enum.IsDefined(b.Test) && (b.Test switch
                        {
                            Condition.RepeatIndex => b.Index > 0,
                            Condition.GroupEnabled or Condition.GroupDisabled => groups.Contains(b.Id),
                            _ => images.Contains(b.Id)
                        }), "branch");
                        Check(b.Yes, depth + 1);
                        Check(b.No, depth + 1);
                        break;
                    case RepeatStep r:
                        Require(r.Count is not < 0 && r.Body.Length > 0, "repeat");
                        Check(r.Body, depth + 1);
                        if (r.While != null) Check([r.While], depth + 1);
                        break;
                    case SoundStep s: ProjectAssets.CheckName(s.Path, true); break;
                    case ScreenshotStep s:
                        Require(Enum.IsDefined(s.Area) && Named(s.Path) && Region(s.Custom)
                            && (s.Area != CaptureArea.Custom || s.Custom != null), "screenshot");
                        break;
                    default: throw new InvalidDataException("지원하지 않는 액션입니다.");
                }
            }
        }
    }
}
