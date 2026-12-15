using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

namespace VisionFlow.Capture;

// The engine owns one D3D device across restarts. Each start creates a fresh WGC session.
internal sealed class WindowCapture : IAsyncDisposable
{
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private IDirect3DDevice? device;
    private WindowCaptureSession? current;
    private bool disposed;

    public async Task<WindowCaptureSession> StartAsync(WindowTarget target, bool foregroundOnly,
        CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (current != null)
            {
                if (!current.Completion.IsCompleted)
                    throw new InvalidOperationException("이전 캡처가 종료되지 않았습니다.");
                await current.Completion.ConfigureAwait(false);
            }
            if (!GraphicsCaptureSession.IsSupported())
                throw new PlatformNotSupportedException("Windows Graphics Capture를 사용할 수 없습니다.");
            device ??= await Task.Run(CaptureInterop.CreateDevice, cancellationToken).ConfigureAwait(false);
            current = await WindowCaptureSession.OpenAsync(device, target, foregroundOnly, cancellationToken)
                .ConfigureAwait(false);
            return current;
        }
        finally { lifecycle.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed) return;
            disposed = true;
            if (current != null) await current.StopAsync().ConfigureAwait(false);
        }
        finally
        {
            device?.Dispose();
            device = null;
            lifecycle.Release();
        }
    }
}

internal sealed class WindowCaptureSession : IAsyncDisposable
{
    private const DirectXPixelFormat Format = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    private static long nextGeneration;
    private readonly WindowTarget target;
    private readonly bool foregroundOnly;
    private readonly Channel<bool> signals = Channel.CreateBounded<bool>(1);
    private readonly object gate = new();
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource<CaptureResult>? pending;
    private TimeSpan requestedAt;
    private CaptureStatus? terminal;
    private long generation = Interlocked.Increment(ref nextGeneration);
    private long sequence;
    private long validSequence;
    public Task Completion { get; }

    private WindowCaptureSession(IDirect3DDevice device, WindowTarget target, bool foregroundOnly, bool borderless)
    {
        this.target = target;
        this.foregroundOnly = foregroundOnly;
        Completion = Task.Run(() => RunAsync(device, borderless));
    }

    internal static async Task<WindowCaptureSession> OpenAsync(IDirect3DDevice device, WindowTarget target,
        bool foregroundOnly, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool borderless = false;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
        {
            try
            {
                var access = await GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless)
                    .AsTask(cancellationToken).ConfigureAwait(false);
                borderless = access == Windows.Security.Authorization.AppCapabilityAccess.AppCapabilityAccessStatus.Allowed;
            }
            catch (UnauthorizedAccessException)
            {
                // Policy may deny borderless access without denying window capture.
                Debug.WriteLine("Borderless capture access denied. Keeping the system border.");
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        var capture = new WindowCaptureSession(device, target, foregroundOnly, borderless);
        try
        {
            await capture.started.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return capture;
        }
        catch
        {
            await capture.StopAsync().ConfigureAwait(false);
            throw;
        }
    }

    private CaptureStatus? Unavailable()
    {
        if (!target.IsValid()) return CaptureStatus.TargetClosed;
        if (target.IsMinimized) return CaptureStatus.Minimized;
        if (foregroundOnly && !target.IsForeground) return CaptureStatus.Inactive;
        return null;
    }

    // Consumers can recheck the frame before acting on an asynchronous result.
    public bool IsCurrent(CaptureFrame frame)
    {
        lock (gate)
        {
            return terminal == null && frame.Generation == generation && frame.Sequence == validSequence &&
                frame.Target == target &&
                !frame.IsDisposed && Unavailable() == null && CaptureCoordinates.Read(target) == frame.Coordinates;
        }
    }

    public async Task<CaptureResult> GetNextFrameAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        cancellationToken.ThrowIfCancellationRequested();
        var request = new TaskCompletionSource<CaptureResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (terminal is { } end) return new(end);
            if (pending != null) throw new InvalidOperationException("이미 프레임을 기다리고 있습니다.");
            validSequence = 0;
            if (Unavailable() is { } status) return new(status);
            requestedAt = Stopwatch.GetElapsedTime(0);
            pending = request;
        }

        using var deadline = new CancellationTokenSource(timeout);
        using var cancel = cancellationToken.Register(() => request.TrySetCanceled(cancellationToken));
        using var expire = deadline.Token.Register(() =>
            request.TrySetResult(new(Unavailable() ?? CaptureStatus.TimedOut)));
        try { return await request.Task.ConfigureAwait(false); }
        finally
        {
            lock (gate) pending = null;
        }
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args) =>
        signals.Writer.TryWrite(true);

    private void OnTargetClosed(GraphicsCaptureItem sender, object args) => Finish(CaptureStatus.TargetClosed);

    private void Finish(CaptureStatus status)
    {
        lock (gate)
        {
            terminal ??= status;
            pending?.TrySetResult(new(terminal.Value));
            signals.Writer.TryComplete();
        }
    }

    public Task StopAsync()
    {
        Finish(CaptureStatus.Stopped);
        return Completion;
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private async Task RunAsync(IDirect3DDevice device, bool borderless)
    {
        try
        {
            if (!target.IsValid() || target.IsMinimized)
                throw new InvalidOperationException("캡처 대상이 종료되었거나 최소화되었습니다.");

            var item = CaptureInterop.CreateItem(target.Handle);
            var size = item.Size;
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, Format, 2, size);
            using var session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            if (borderless && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
                session.IsBorderRequired = false;
            item.Closed += OnTargetClosed;
            pool.FrameArrived += OnFrameArrived;
            try
            {
                session.StartCapture();
                started.TrySetResult();
                // Window destruction can stop notifications without raising Closed promptly.
                await using var check = new Timer(_ =>
                {
                    if (!target.IsValid()) Finish(CaptureStatus.TargetClosed);
                }, null, 250, 250);
                await foreach (var signal in signals.Reader.ReadAllAsync())
                {
                    lock (gate)
                        if (terminal != null) break;

                    // Coalesced notifications can represent both buffers. Never hold a surface across Recreate.
                    for (int i = 0; i < 2; i++)
                    {
                        SizeInt32 content;
                        using (var frame = pool.TryGetNextFrame())
                        {
                            if (frame == null) break;
                            content = frame.ContentSize;
                            if (content.Width == size.Width && content.Height == size.Height)
                            {
                                await DeliverAsync(frame, size);
                                continue;
                            }
                        }
                        lock (gate)
                        {
                            generation = Interlocked.Increment(ref nextGeneration);
                            pending?.TrySetResult(new(Unavailable() ?? CaptureStatus.Resizing));
                        }
                        if (content.Width > 0 && content.Height > 0)
                        {
                            size = content;
                            pool.Recreate(device, Format, 2, size);
                        }
                        break;
                    }
                }
            }
            finally
            {
                pool.FrameArrived -= OnFrameArrived;
                item.Closed -= OnTargetClosed;
            }
        }
        catch (Exception error) when (!target.IsValid() && error is COMException or System.ComponentModel.Win32Exception)
        {
            started.TrySetException(error);
            Finish(CaptureStatus.TargetClosed);
        }
        catch (Exception error)
        {
            started.TrySetException(error);
            lock (gate) pending?.TrySetException(error);
            throw;
        }
        finally { Finish(CaptureStatus.Stopped); }
    }

    private async Task DeliverAsync(Direct3D11CaptureFrame frame, SizeInt32 size)
    {
        TaskCompletionSource<CaptureResult> request;
        lock (gate)
        {
            if (pending == null || pending.Task.IsCompleted || frame.SystemRelativeTime <= requestedAt) return;
            request = pending;
        }
        if (Unavailable() is { } status)
        {
            request.TrySetResult(new(status));
            return;
        }

        var coordinates = CaptureCoordinates.Read(target);
        var bounds = coordinates.FrameBounds;
        if (bounds.Width != size.Width || bounds.Height != size.Height ||
            !bounds.Contains(coordinates.ClientBounds) || coordinates.ClientBounds.Width <= 0 ||
            coordinates.ClientBounds.Height <= 0)
        {
            request.TrySetResult(new(CaptureStatus.Resizing));
            return;
        }

        using var surface = frame.Surface;
        using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(surface);
        if (bitmap.PixelWidth != size.Width || bitmap.PixelHeight != size.Height ||
            bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
            throw new InvalidOperationException("캡처 버퍼 크기 또는 픽셀 형식이 올바르지 않습니다.");

        CaptureFrame? copy = new(target, coordinates, frame.SystemRelativeTime, ++sequence, generation);
        try
        {
            if (!MemoryMarshal.TryGetArray(copy.Pixels, out var bytes))
                throw new InvalidOperationException("픽셀 배열에 접근할 수 없습니다.");
            bitmap.CopyToBuffer(bytes.Array!.AsBuffer(bytes.Offset, bytes.Count));
            bool black = copy.HasBlackClient();
            lock (gate)
            {
                if (request.Task.IsCompleted) return;
                if (Unavailable() is { } changed) request.TrySetResult(new(changed));
                else if (CaptureCoordinates.Read(target) != coordinates) request.TrySetResult(new(CaptureStatus.Resizing));
                else if (black) request.TrySetResult(new(CaptureStatus.BlackFrame));
                else if (request.TrySetResult(new(CaptureStatus.Ready, copy)))
                {
                    validSequence = copy.Sequence;
                    copy = null;
                }
            }
        }
        finally { copy?.Dispose(); }
    }
}
