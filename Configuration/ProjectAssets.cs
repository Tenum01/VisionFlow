using System.IO;
using OpenCvSharp;
using VisionFlow.Actions;
using VisionFlow.Vision;

namespace VisionFlow.Configuration;

internal sealed class ProjectAssets(string folder)
{
    public string Root { get; } = Path.GetFullPath(folder);
    internal HashSet<string> Imported { get; } = [];

    internal static void CheckName(string path, bool sound)
    {
        string prefix = sound ? "sounds/" : "images/";
        string suffix = sound ? ".wav" : ".png";
        if (!path.StartsWith(prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "D", out var id) ||
            path != $"{prefix}{id:D}{suffix}")
            throw new InvalidDataException($"프로젝트 리소스 경로 오류: {path}");
    }

    internal static void RejectLink(string path)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"연결 경로를 사용할 수 없습니다: {path}");
        }
        catch (FileNotFoundException) { /* New file. */ }
        catch (DirectoryNotFoundException) { /* New project. */ }
    }

    internal string Document(bool backup = false)
    {
        RejectLink(Root);
        var directory = backup ? Path.Combine(Root, "backup") : Root;
        if (backup) RejectLink(directory);
        string file = Path.Combine(directory, "project.json");
        RejectLink(file);
        return file;
    }

    internal string ResolvePath(string name, bool backup = false)
    {
        CheckName(name, name.StartsWith("sounds/", StringComparison.Ordinal));
        string file = Path.Combine(Path.GetDirectoryName(Document(backup))!, name);
        RejectLink(Path.GetDirectoryName(file)!);
        RejectLink(file);
        return file;
    }

    public string ImportImage(string source)
    {
        using var pixels = Cv2.ImDecode(File.ReadAllBytes(source), ImreadModes.Unchanged);
        return ImportImage(pixels);
    }

    public string ImportImage(byte[] bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgra.Length != checked(width * height * 4))
            throw new InvalidDataException("선택 영역의 크기를 확인하세요.");
        using var pixels = Mat.WrapPixelData(height, width, MatType.CV_8UC4, bgra);
        return ImportImage(pixels);
    }

    private string ImportImage(Mat pixels)
    {
        using var check = ImageTemplate.Create(pixels);
        if (!Cv2.ImEncode(".png", pixels, out byte[] png)) throw new InvalidDataException("PNG 변환 실패");
        return Import($"images/{Guid.NewGuid():D}.png", png);
    }

    public string ImportSound(string source)
    {
        byte[] data = File.ReadAllBytes(source);
        if (data.Length < 12 || !data.AsSpan(0, 4).SequenceEqual("RIFF"u8) ||
            !data.AsSpan(8, 4).SequenceEqual("WAVE"u8)) throw new InvalidDataException("WAV 파일이 필요합니다.");
        return Import($"sounds/{Guid.NewGuid():D}.wav", data);
    }

    private string Import(string name, byte[] data)
    {
        var file = ResolvePath(name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
        Imported.Add(name);
        stream.Write(data);
        return name;
    }

    internal void Copy(string name, bool toBackup)
    {
        var source = ResolvePath(name, !toBackup);
        var destination = ResolvePath(name, toBackup);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (File.Exists(destination))
        {
            if (!File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(destination)))
                throw new IOException($"리소스 충돌: {name}");
            return;
        }
        string temp = destination + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(source, temp);
            if (!File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(temp)))
                throw new IOException($"리소스 복사 검증 실패: {name}");
            File.Move(temp, destination);
        }
        finally { File.Delete(temp); }
    }

    // One traversal for both reference collection and resolving paths in a private execution copy.
    internal static ActionDefinition[]? Map(ActionDefinition[]? steps, Func<string, string> sound,
        Func<string, string> screenshot) => steps?.Select(step => step switch
    {
        SoundStep s => s with { Path = sound(s.Path) },
        ScreenshotStep s => s with { Path = screenshot(s.Path) },
        _ => step
    }).ToArray();

    internal static HashSet<string> References(ProjectSettings project)
    {
        var paths = new HashSet<string>();
        string Keep(string name) { paths.Add(name); return name; }
        foreach (var image in project.Images)
        {
            paths.Add(image.Path);
            Map(image.Rule.Success, Keep, p => p);
            Map(image.Rule.Failure, Keep, p => p);
        }
        return paths;
    }

    internal string[] Missing(ProjectSettings project) =>
        References(project).Where(p => !File.Exists(ResolvePath(p))).ToArray();

    internal TemplateCache LoadTemplates(ProjectSettings project)
    {
        var cache = new TemplateCache();
        try
        {
            foreach (var image in project.Images) cache.Replace(image.Rule.Id, ResolvePath(image.Path), image.Mask);
            return cache;
        }
        catch { cache.Dispose(); throw; }
    }
}
