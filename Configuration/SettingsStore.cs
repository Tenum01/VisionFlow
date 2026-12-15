using System.IO;
using VisionFlow.Vision;

namespace VisionFlow.Configuration;

internal static class SettingsStore
{
    private static readonly Lock Gate = new();
    public static string AppPath => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "VisionFlow", "settings.json");

    internal static byte[]? Read(string file)
    {
        ProjectAssets.RejectLink(file);
        try { return File.ReadAllBytes(file); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static T WithSettingsLock<T>(Func<T> operation)
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        using var mutex = new Mutex(false, @"Local\VisionFlow.Settings." + identity.User!.Value);
        try { mutex.WaitOne(); }
        catch (AbandonedMutexException) { /* Revalidate the file under the acquired lock. */ }
        try { return operation(); }
        finally { mutex.ReleaseMutex(); }
    }

    public static Task<AppSettings> LoadAsync(string? path = null) => Task.Run(() => WithSettingsLock(() =>
        Read(path ?? AppPath) is { } bytes ? SettingsJson.Deserialize<AppSettings>(bytes) : new AppSettings(1)));

    public static Task SaveAsync(AppSettings settings, string? path = null, HotkeySettings? expectedKeys = null) =>
        Task.Run(() => WithSettingsLock(() =>
        {
            string file = path ?? AppPath;
            if (Read(file) is { } previous)
            {
                var current = SettingsJson.Deserialize<AppSettings>(previous);
                if (expectedKeys == null || expectedKeys == settings.Hotkeys)
                    settings = settings with { Hotkeys = current.Hotkeys };
                else if (expectedKeys != current.Hotkeys && settings.Hotkeys != current.Hotkeys)
                    throw new InvalidOperationException("다른 창에서 단축키가 변경되었습니다. 다시 확인해 주세요.");
            }
            Write<AppSettings>(file, SettingsJson.Serialize(settings));
            return true;
        }));

    private static void Write<T>(string file, byte[] bytes) where T : class
    {
        var folder = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                output.Write(bytes);
                output.Flush(true);
            }
            var written = File.ReadAllBytes(temp);
            if (!written.AsSpan().SequenceEqual(bytes)) throw new IOException("설정 기록 검증 실패");
            SettingsJson.Deserialize<T>(written);
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }

    internal static string[] DiscardImports(ProjectAssets assets)
    {
        lock (Gate)
        {
            if (assets.Imported.Count == 0) return [];
            var warnings = new List<string>();
            // Only files created by this session are candidates. Never sweep the project directories.
            var remaining = new HashSet<string>(assets.Imported, StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (bool backup in new[] { false, true })
                    if (Read(assets.Document(backup)) is { } bytes)
                        remaining.ExceptWith(ProjectAssets.References(SettingsJson.Deserialize<ProjectSettings>(bytes)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or System.Text.Json.JsonException)
            {
                return [$"설정 참조를 확인할 수 없어 미저장 파일을 보존했습니다. {ex.Message}"];
            }

            foreach (var name in remaining)
                DeleteAsset(assets, name, false, warnings);
            return warnings.ToArray();
        }
    }

    internal static string[] SaveProject(ProjectAssets assets, byte[]? expected, byte[] next)
    {
        lock (Gate)
        {
            var live = assets.Document();
            var backup = assets.Document(true);
            var current = Read(live);
            if ((current == null) != (expected == null) || !current.AsSpan().SequenceEqual(expected))
                throw new IOException("프로젝트가 외부에서 변경되었습니다. 다시 열어 주세요.");
            var project = SettingsJson.Deserialize<ProjectSettings>(next);
            var keep = ProjectAssets.References(project);
            if (assets.Missing(project).Length != 0) throw new InvalidDataException("누락된 파일을 확인하세요.");
            foreach (var path in project.Images.Select(i => i.Path).Distinct())
            {
                using var check = ImageTemplate.Load(assets.ResolvePath(path));
            }

            var prior = current == null ? null : SettingsJson.Deserialize<ProjectSettings>(current);
            var old = Read(backup);
            var previous = old == null ? null : SettingsJson.Deserialize<ProjectSettings>(old);
            var previousPaths = previous == null ? [] : ProjectAssets.References(previous);
            var priorPaths = prior == null ? [] : ProjectAssets.References(prior);
            // A damaged project with missing files must not displace a usable backup.
            bool rotate = prior != null && assets.Missing(prior).Length == 0;
            var backupPaths = rotate ? priorPaths : previousPaths;
            var removed = priorPaths.Concat(assets.Imported).Except(keep).ToArray();
            var warnings = new List<string>();
            var staged = new List<string>();
            bool backupChanged = false;
            try
            {
                foreach (string name in backupPaths.Except(keep))
                {
                    bool exists = File.Exists(assets.ResolvePath(name, true));
                    if (!rotate && !exists && !File.Exists(assets.ResolvePath(name)))
                    {
                        // An externally deleted shared file is already absent from both versions.
                        warnings.Add($"백업에서도 파일이 누락되었습니다: {name}");
                        continue;
                    }
                    if (!exists || rotate) assets.Copy(name, true);
                    if (!exists) staged.Add(name);
                }
                if (rotate)
                {
                    Write<ProjectSettings>(backup, current!);
                    backupChanged = true;
                }
                Write<ProjectSettings>(live, next);
            }
            catch (Exception saveError)
            {
                try
                {
                    if (backupChanged)
                    {
                        if (old == null) File.Delete(backup);
                        else Write<ProjectSettings>(backup, old);
                    }
                    foreach (string name in staged) File.Delete(assets.ResolvePath(name, true));
                }
                catch (Exception recoveryError) { throw new AggregateException(saveError, recoveryError); }
                throw;
            }

            // Commit has completed. Never report a cleanup failure as a failed save.
            assets.Imported.Clear();
            foreach (string name in removed) DeleteAsset(assets, name, false, warnings);
            foreach (string name in previousPaths.Except(backupPaths.Except(keep))) DeleteAsset(assets, name, true, warnings);
            return warnings.ToArray();
        }
    }

    private static void DeleteAsset(ProjectAssets assets, string name, bool inBackup, List<string> warnings)
    {
        try
        {
            File.Delete(assets.ResolvePath(name, inBackup));
            if (!inBackup) assets.Imported.Remove(name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            warnings.Add($"{name}: {ex.Message}");
            if (!inBackup) assets.Imported.Add(name);
        }
    }
}
