using OpenCvSharp;

namespace VisionFlow.Vision;

// Single inspection worker. Borrowed templates are valid until replacement/removal.
internal sealed class TemplateCache : IDisposable
{
    private readonly Dictionary<Guid, ImageTemplate> entries = new();
    private bool disposed;

    public ImageTemplate Get(Guid id)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return entries[id];
    }

    public void Replace(Guid id, string path, Configuration.ImageMask? mask = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Store(id, ImageTemplate.Load(path, mask));
    }

    public void Replace(Guid id, Mat pixels)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Store(id, ImageTemplate.Create(pixels));
    }

    private void Store(Guid id, ImageTemplate next)
    {
        entries.TryGetValue(id, out var previous);
        entries[id] = next;
        previous?.Dispose();
    }

    public void Remove(Guid id)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (entries.Remove(id, out var previous)) previous.Dispose();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var template in entries.Values) template.Dispose();
        entries.Clear();
    }
}
