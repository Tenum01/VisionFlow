namespace VisionFlow.Actions;

internal static class ActionFlow
{
    // Deep copy nested lists so edits cannot change an active sequence.
    public static ActionDefinition[] Snapshot(ActionDefinition[]? actions, int depth = 0)
    {
        if (depth > 64) throw new ArgumentException("액션 목록이 순환하거나 너무 깊습니다.");
        if (actions == null) return [];
        return actions.Select(step => step switch
        {
            KeyStep key => key with { Modifiers = key.Modifiers?.ToArray() },
            BranchStep branch => branch with
            {
                Yes = Snapshot(branch.Yes, depth + 1), No = Snapshot(branch.No, depth + 1)
            },
            RepeatStep loop => loop with { Body = Snapshot(loop.Body, depth + 1) },
            _ => step
        }).ToArray();
    }

    public static async Task<bool> TestAsync(ActionTarget target, BranchStep branch, int index)
    {
        var state = target.Context;
        return branch.Test switch
        {
            Condition.Found => await ImageWait.TestAsync(target, branch.Id, true),
            Condition.Missing => await ImageWait.TestAsync(target, branch.Id, false),
            Condition.ImageEnabled => state.ImageEnabled(branch.Id),
            Condition.ImageDisabled => !state.ImageEnabled(branch.Id),
            Condition.GroupEnabled => state.GroupEnabled(branch.Id),
            Condition.GroupDisabled => !state.GroupEnabled(branch.Id),
            Condition.RepeatIndex => index == branch.Index,
            _ => throw new ArgumentOutOfRangeException(nameof(branch))
        };
    }
}
