using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using VisionFlow.Actions;

namespace VisionFlow.Configuration;

internal static class ActionJsonConverter
{
    // Only the engine's explicit action types are legal in project data.
    public static void Configure(JsonTypeInfo info)
    {
        if (info.Type != typeof(ActionDefinition)) return;
        info.PolymorphismOptions = new JsonPolymorphismOptions
        {
            TypeDiscriminatorPropertyName = "type",
            DerivedTypes =
            {
                new(typeof(MouseStep), "mouse"),
                new(typeof(KeyStep), "key"),
                new(typeof(TextStep), "text"),
                new(typeof(DelayStep), "delay"),
                new(typeof(EnableStep), "enable"),
                new(typeof(ControlStep), "control"),
                new(typeof(WaitStep), "wait"),
                new(typeof(BranchStep), "branch"),
                new(typeof(RepeatStep), "repeat"),
                new(typeof(SoundStep), "sound"),
                new(typeof(ScreenshotStep), "screenshot")
            }
        };
    }
}
