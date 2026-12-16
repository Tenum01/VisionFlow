using System.IO;
using VisionFlow.Capture;
using VisionFlow.Engine;
using VisionFlow.Vision;

namespace VisionFlow.Configuration;

internal sealed class ProjectSession
{
    private byte[]? saved;
    private int saving;
    public ProjectAssets Assets { get; }
    public ProjectSettings Project { get; set; }
    public string[] MissingFiles => Assets.Missing(Project);
    public WindowTarget? Target { get; private set; }

    private ProjectSession(ProjectAssets assets, ProjectSettings project, byte[]? saved)
    {
        Assets = assets;
        Project = project;
        this.saved = saved;
    }

    public static ProjectSession Create(string folder, string name)
    {
        var assets = new ProjectAssets(folder);
        if (SettingsStore.Read(assets.Document()) != null || SettingsStore.Read(assets.Document(true)) != null)
            throw new IOException("이미 프로젝트가 존재합니다.");
        var project = new ProjectSettings(1, name, [], []);
        SettingsValidator.Validate(project);
        return new(assets, project, null);
    }

    public static async Task<ProjectSession?> OpenLastAsync(AppSettings preferences) =>
        preferences.LastProjectPath == null ? null : await OpenAsync(preferences.LastProjectPath);

    public AppSettings Remember(AppSettings preferences) => preferences with { LastProjectPath = Assets.Root };

    // Return a complete candidate. The caller keeps the previous session until this succeeds.
    public static Task<ProjectSession> OpenAsync(string folder, bool fromBackup = false) => Task.Run(() =>
    {
        var assets = new ProjectAssets(folder);
        var current = SettingsStore.Read(assets.Document());
        var bytes = (fromBackup ? SettingsStore.Read(assets.Document(true)) : current)
            ?? throw new FileNotFoundException("프로젝트 설정이 없습니다.", assets.Document(fromBackup));
        var project = SettingsJson.Deserialize<ProjectSettings>(bytes);
        var missing = assets.Missing(project);
        foreach (var image in project.Images.DistinctBy(i => i.Path))
        {
            var file = assets.ResolvePath(image.Path);
            if (!File.Exists(file))
            {
                if (!fromBackup) continue;
                file = assets.ResolvePath(image.Path, true);
            }
            using var check = ImageTemplate.Load(file);
        }
        if (fromBackup)
        {
            foreach (var name in missing)
                if (!File.Exists(assets.ResolvePath(name, true))) throw new FileNotFoundException("백업 파일 누락", name);
            foreach (var name in missing) assets.Copy(name, false);
        }
        return new ProjectSession(assets, project, current) { Target = project.Target?.FindUnique() };
    });

    public Task<string[]> DiscardImportsAsync() => Task.Run(() => SettingsStore.DiscardImports(Assets));

    public async Task<string[]> SaveAsync()
    {
        if (Interlocked.Exchange(ref saving, 1) != 0) throw new InvalidOperationException("저장 중입니다.");
        try
        {
            var snapshot = SettingsJson.Serialize(Project);
            var warnings = await Task.Run(() => SettingsStore.SaveProject(Assets, saved, snapshot));
            saved = snapshot;
            return warnings;
        }
        finally { Volatile.Write(ref saving, 0); }
    }

    // The caller owns plan.Templates until the engine finishes, including stop/cleanup.
    public ExecutionPlan CreateExecutionPlan(WindowTarget? selected = null)
    {
        var project = Project;
        SettingsValidator.Validate(project);
        if (Assets.Missing(project).Length > 0) throw new InvalidDataException("누락된 파일을 확인하세요.");
        var target = selected ?? project.Target?.FindUnique();
        if (target == null || !target.IsValid()) throw new InvalidOperationException("대상 창을 다시 선택하세요.");
        string Screenshot(string path) => Path.GetFullPath(path, Assets.Root);
        string Sound(string path) => Assets.ResolvePath(path);
        var rules = project.Images.Select(item => item.Rule with
        {
            Success = ProjectAssets.Map(item.Rule.Success, Sound, Screenshot),
            Failure = ProjectAssets.Map(item.Rule.Failure, Sound, Screenshot)
        }).ToArray();
        var execution = project.Execution;
        var cache = Assets.LoadTemplates(project);
        try
        {
            return new ExecutionPlan(target, cache, rules, project.Groups.Select(g => g.Rule).ToArray(),
                execution.ForegroundOnly, execution.CycleLimit, execution.InputMode, execution.ScanIntervalMs).Snapshot();
        }
        catch { cache.Dispose(); throw; }
    }
}
