using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using VisionFlow.Actions;
using Control = VisionFlow.Actions.Control;

namespace VisionFlow.ViewModels;

internal sealed class ActionEditorViewModel
{
    public static readonly string[] Names = ["마우스", "키보드", "문자열 입력", "대기", "이미지 표시",
        "이미지·그룹 제어", "실행 제어", "사운드 재생", "화면 저장", "조건 분기"];
    public static readonly string[] MouseNames = ["이동", "클릭", "더블클릭", "누르기", "떼기", "드래그", "휠"];
    public static readonly string[] Commands = ["중지", "일시정지", "현재 목록 종료", "이미지로 이동 후 인식"];

    public static int Kind(ActionDefinition? step) => step switch
    {
        MouseStep or null => 0, KeyStep => 1, TextStep => 2, DelayStep => 3, HighlightStep => 4,
        EnableStep => 5, ControlStep => 6, SoundStep => 7, ScreenshotStep => 8,
        _ => throw new ArgumentException("알 수 없는 액션입니다.")
    };

    public static string Operation(string operation) => operation switch
    {
        "MouseStep" => "마우스", "KeyStep" => "키보드", "TextStep" => "문자열",
        "EnableStep" => "사용 상태 변경", "DelayStep" => "대기", "HighlightStep" => "이미지 표시", "ControlStep" => "실행 제어",
        "SoundStep" => "사운드", "ScreenshotStep" => "화면 저장", _ => operation
    };

    public static ActionRow Row(ActionDefinition step, int index, Func<Guid, string> name)
    {
        var (label, detail, icon) = step switch
        {
            MouseStep m => ($"마우스 {MouseNames[(int)m.Operation]}",
                $"{(m.Start.Origin == Anchor.Client ? "대상 창 좌표" : "이미지 중앙")}  ({m.Start.X}, {m.Start.Y})", "Mouse"),
            KeyStep k => ("키보드", string.Join(" + ", (k.Modifiers ?? []).Append(k.Key)
                .Select(KeyInterop.KeyFromVirtualKey)), "Edit"),
            TextStep t => ("문자열 입력", $"{t.Value.Length}자", "Edit"),
            DelayStep d => ("대기", d.MaxMs is int max ? $"{d.MinMs} ~ {max} ms" : $"{d.MinMs} ms", "Clock"),
            HighlightStep h => ("이미지 표시", $"{h.DurationMs} ms", "Mouse"),
            EnableStep e => ((e.Group ? "그룹 " : "이미지 ") + (e.Enabled ? "활성화" : "비활성화"), name(e.Id), "Folder"),
            ControlStep c => (Commands[(int)c.Command], c.Destination is Guid id ? name(id) : "", "Stop"),
            SoundStep s => ("사운드 재생", System.IO.Path.GetFileName(s.Path), "Play"),
            ScreenshotStep s => ("화면 저장", s.Path, "Save"),
            _ => throw new ArgumentException()
        };
        return new($"{index + 1:00}", label, detail, (Geometry)Application.Current.FindResource("Icon" + icon));
    }

    public static bool References(ActionDefinition step, HashSet<Guid> ids) => step switch
    {
        EnableStep e => ids.Contains(e.Id),
        ControlStep c => c.Destination.HasValue && ids.Contains(c.Destination.Value),
        _ => false
    };
}
