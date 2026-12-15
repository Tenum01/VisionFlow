namespace VisionFlow.Actions;

internal static class ActionFlow
{
    public static ActionDefinition[] Snapshot(ActionDefinition[]? actions) =>
        (actions ?? []).Select(step => step is KeyStep key
            ? key with { Modifiers = key.Modifiers?.ToArray() } : step).ToArray();
}
