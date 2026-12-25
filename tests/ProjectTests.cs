using System.Drawing;
using System.IO;
using System.Text;
using System.Text.Json;
using VisionFlow.Actions;
using VisionFlow.Configuration;
using VisionFlow.Engine;
using Xunit;

namespace VisionFlow.Tests;

public sealed class ProjectTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewImage_HighlightsThenLeftClicksCenter(bool captured)
    {
        Rectangle? area = captured ? new Rectangle(5, 8, 21, 10) : null;
        var image = ImageRule.ForRegistration(null, area);

        Assert.Equal(area, image.Region);
        Assert.Equal(area, image.RegisteredArea);
        Assert.Equal(captured ? new Point(15, 13) : (Point?)null, image.RegisteredCenter);
        Assert.Collection(image.Success!,
            step => Assert.IsType<HighlightStep>(step),
            step => Assert.Equal(new MouseStep(MouseOperation.Click,
                new Position(Anchor.Center), MouseButton.Left), step));
        Assert.False(image.OnMiss);
        Assert.Equal(ScoreOutput.Success, image.Output);
    }

    [Fact]
    public void RetiredCooldown_IsAcceptedButNotWritten()
    {
        var data = SettingsJson.Serialize(Project());
        var old = Encoding.UTF8.GetString(data).Replace("\"intervalMs\":", "\"cooldownMs\": 2000, \"intervalMs\":");
        Assert.Contains("cooldownMs", old);
        var restored = SettingsJson.Deserialize<ProjectSettings>(Encoding.UTF8.GetBytes(old));
        Assert.Equal(1000, restored.Images[0].Rule.IntervalMs);
        Assert.DoesNotContain("cooldownMs", Encoding.UTF8.GetString(SettingsJson.Serialize(restored)));
    }

    [Fact]
    public void UnknownSetting_RejectsProject()
    {
        var json = Encoding.UTF8.GetString(SettingsJson.Serialize(Project()));
        Assert.Throws<JsonException>(() => SettingsJson.Deserialize<ProjectSettings>(
            Encoding.UTF8.GetBytes(json.Insert(1, "\"futureSetting\": 1,"))));
    }

    [Fact]
    public void MissingJumpDestination_RejectsSave()
    {
        var rule = new ImageRule(Guid.NewGuid(), Success: [new ControlStep(Control.Jump, Guid.NewGuid())]);
        Assert.Throws<InvalidDataException>(() => SettingsJson.Serialize(Project(rule)));
    }

    private static ProjectSettings Project(ImageRule? rule = null) =>
        new(1, "작업", [new ProjectImage("버튼", $"images/{Guid.NewGuid():D}.png",
            rule ?? new ImageRule(Guid.NewGuid()))], []);

    [Fact]
    public async Task SaveAndReopen_PreservesClicksAndRestoresRemovedImageFromBackup()
    {
        var folder = Directory.CreateTempSubdirectory("VisionFlow 한글 # ");
        try
        {
            var session = ProjectSession.Create(folder.FullName, "작업");
            var path = session.Assets.ImportImage(Enumerable.Repeat((byte)255, 8 * 8 * 4).ToArray(), 8, 8);
            var image = new ProjectImage("버튼", path, ImageRule.ForRegistration(null, null));
            session.Project = session.Project with { Images = [image] };
            Assert.Empty(await session.SaveAsync());
            var reopened = await ProjectSession.OpenAsync(folder.FullName);
            Assert.Equal(image.Rule.Success, reopened.Project.Images.Single().Rule.Success);
            reopened.Project = reopened.Project with { Images = [] };
            Assert.Empty(await reopened.SaveAsync());
            Assert.False(File.Exists(reopened.Assets.ResolvePath(path)));
            var backup = await ProjectSession.OpenAsync(folder.FullName, fromBackup: true);
            Assert.Empty(backup.MissingFiles);
            Assert.Equal(image.Rule.Id, backup.Project.Images.Single().Rule.Id);
        }
        finally { folder.Delete(recursive: true); }
    }
}
