using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VisionFlow.Themes;
using System.Windows.Media.Imaging;
using VisionFlow.Capture;
using VisionFlow.Engine;
using VisionFlow.Vision;
using RectI = System.Drawing.Rectangle;

namespace VisionFlow.Views;

public partial class RegionWindow : Window
{
    private void Prepare(object? sender, EventArgs e) => Themes.WindowAppearance.Apply(this);
    private readonly BitmapSource source;
    private readonly SelectionOverlay? overlay;
    private readonly RectI? minimum;
    private static readonly int[] Levels = [25, 50, 75, 100, 150, 200, 300, 400, 800, 1600];
    private int zoom = -1;
    private Point? pan;
    private RectI? selected;
    private bool completed;
    private bool changing;
    internal string ImageName => ItemName.Text.Trim();
    internal RectI? Region { get; private set; }
    internal RectI Bounds => new(0, 0, source.PixelWidth, source.PixelHeight);

    internal RegionWindow(BitmapSource source, string? name, RectI? region = null, bool file = false,
        RectI? screen = null, RectI? registered = null, System.Drawing.Size? template = null)
    {
        InitializeComponent();
        this.source = source;
        if (template is { } size) minimum = new RectI(System.Drawing.Point.Empty, size);
        if (name == null) NamePanel.Visibility = Visibility.Collapsed;
        else
        {
            Title = file ? "이미지 등록" : "캡처 이미지 등록";
            ItemName.Text = name;
            ApplyButton.Content = "등록";
        }
        if (file) Fields.Visibility = Guide.Visibility = Again.Visibility = All.Visibility = Visibility.Collapsed;
        if (screen is RectI bounds)
        {
            overlay = new SelectionOverlay(source, bounds, registered, search: name == null);
            overlay.Changed += box =>
            {
                Display(box);
                if (overlay.IsMouseCaptured) AvoidPointer();
            };
            overlay.PreviewKeyDown += Adjust;
            overlay.Closed += (_, _) => { if (!completed && IsVisible) Close(); };
            Closed += (_, _) => { completed = true; if (overlay.IsVisible) overlay.Close(); };
            Loaded += (_, _) =>
            {
                overlay.ShowActivated = false;
                overlay.Show();
                Topmost = true;
                PositionPreview(bounds);
                Activate();
            };
        }
        PreviewKeyDown += Adjust;
        Viewport.SizeChanged += (_, _) => ResizePreview();
        Viewport.PreviewMouseWheel += (_, e) => { ChangeZoom(Math.Sign(e.Delta)); e.Handled = true; };
        Viewport.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource != Frame) return;
            pan = e.GetPosition(Viewport);
            Viewport.CaptureMouse();
        };
        Viewport.MouseMove += (_, e) =>
        {
            if (pan is not Point last || !Viewport.IsMouseCaptured) return;
            var now = e.GetPosition(Viewport);
            Viewport.ScrollToHorizontalOffset(Viewport.HorizontalOffset + last.X - now.X);
            Viewport.ScrollToVerticalOffset(Viewport.VerticalOffset + last.Y - now.Y);
            pan = now;
        };
        Viewport.MouseLeftButtonUp += (_, _) => { pan = null; Viewport.ReleaseMouseCapture(); };
        if (file || name == null || screen == null) Display(region ?? Bounds);
        else Reselect(this, new());
    }

    private void PositionPreview(RectI bounds)
    {
        using var scope = new WindowTarget.PhysicalPixels();
        var dpi = VisualTreeHelper.GetDpi(this);
        var w = (int)(ActualWidth * dpi.DpiScaleX);
        var h = (int)(ActualHeight * dpi.DpiScaleY);
        int left = WindowPicker.Desktop.Left, right = WindowPicker.Desktop.Right;
        int x = bounds.Right + w + 10 <= right ? bounds.Right + 10 :
            bounds.Left - w - 10 >= left ? bounds.Left - w - 10 : right - w - 10;
        int y = Math.Clamp(bounds.Top, WindowPicker.Desktop.Top, Math.Max(WindowPicker.Desktop.Top, WindowPicker.Desktop.Bottom - h));
        WindowAppearance.Place(this, new(x, y, w, h));
    }

    private void AvoidPointer()
    {
        using var pixels = new WindowTarget.PhysicalPixels();
        if (!Actions.InputInterop.GetCursorPos(out var point)) return;
        var pos = PointToScreen(new Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)(ActualWidth * dpi.DpiScaleX), h = (int)(ActualHeight * dpi.DpiScaleY);
        var preview = new RectI((int)pos.X, (int)pos.Y, w, h);
        preview.Inflate(16, 16);
        if (!preview.Contains(point)) return;
        var desktop = WindowPicker.Desktop;
        int x = point.X < desktop.Left + desktop.Width / 2 ? desktop.Right - w - 10 : desktop.Left + 10;
        if (Math.Abs(x - point.X) > 16) WindowAppearance.Place(this, new(x, (int)pos.Y, w, h));
    }

    private void Reselect(object sender, RoutedEventArgs e)
    {
        changing = true;
        Value0.Text = Value1.Text = Value2.Text = Value3.Text = "";
        changing = false;
        selected = Region = null;
        Frame.Source = null;
        Hint.Visibility = Visibility.Visible;
        ApplyButton.IsEnabled = false;
        overlay?.Mark(null);
        Scale.Text = "맞춤";
    }

    private void Zoom(object sender, RoutedEventArgs e)
    {
        var tag = (string)((Button)sender).Tag;
        if (tag == "fit") zoom = -1;
        else if (tag == "0") zoom = Array.IndexOf(Levels, 100);
        else { ChangeZoom(int.Parse(tag)); return; }
        ResizePreview();
    }

    private void ChangeZoom(int direction)
    {
        if (selected is not RectI box) return;
        double percent = zoom < 0 ? Frame.Width * VisualTreeHelper.GetDpi(this).DpiScaleX * 100 / box.Width : Levels[zoom];
        int index = direction > 0 ? Array.FindIndex(Levels, n => n > percent + .01)
            : Array.FindLastIndex(Levels, n => n < percent - .01);
        zoom = index < 0 ? direction > 0 ? Levels.Length - 1 : 0 : index;
        ResizePreview();
    }

    private void ResizePreview()
    {
        if (selected is not RectI r) return;
        double scale = zoom < 0 ? Math.Min(Viewport.ActualWidth / r.Width, Viewport.ActualHeight / r.Height)
            : Levels[zoom] / (100 * VisualTreeHelper.GetDpi(this).DpiScaleX);
        Frame.Width = Math.Max(0, r.Width * scale);
        Frame.Height = Math.Max(0, r.Height * scale);
        Scale.Text = zoom < 0 ? "맞춤" : $"{Levels[zoom]}%";
    }

    private void Adjust(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); return; }
        if (e.Key == Key.Enter && ApplyButton.IsEnabled) { e.Handled = true; Apply(this, new()); return; }
        if (e.OriginalSource is TextBox || !Fields.IsVisible || selected is not RectI box) return;
        int x = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0;
        int y = e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
        if (x == 0 && y == 0) return;
        e.Handled = true;
        Nudge(box, x, y, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    private void Nudge(RectI box, int x, int y, bool resize)
    {
        if (resize)
        {
            box.Width += x;
            box.Height += y;
            if (minimum is RectI min && (x < 0 && box.Width < min.Width || y < 0 && box.Height < min.Height)) return;
        }
        else box.Offset(x, y);
        if (Bounds.Contains(box) && box.Width > 0 && box.Height > 0) Display(box);
    }

    private void Reset(object sender, RoutedEventArgs e) => Display(Bounds);

    private void Display(RectI box)
    {
        changing = true;
        Value0.Text = box.X.ToString();
        Value1.Text = box.Y.ToString();
        Value2.Text = box.Width.ToString();
        Value3.Text = box.Height.ToString();
        changing = false;
        Edited(this, null!);
    }

    private void Edited(object sender, TextChangedEventArgs e)
    {
        if (changing || source == null) return;
        if (int.TryParse(Value0.Text, out int x) && int.TryParse(Value1.Text, out int y) &&
            int.TryParse(Value2.Text, out int w) && int.TryParse(Value3.Text, out int h) &&
            x >= 0 && y >= 0 && w > 0 && h > 0 && x <= Bounds.Width - w && y <= Bounds.Height - h)
        {
            var rect = new RectI(x, y, w, h);
            if (rect != selected)
            {
                selected = rect;
                overlay?.Mark(rect);
                Frame.Source = new CroppedBitmap(source, new Int32Rect(x, y, w, h));
                Hint.Visibility = Visibility.Collapsed;
                ResizePreview();
            }
            Region = rect == Bounds ? null : rect;
            ApplyButton.IsEnabled = minimum == null || w >= minimum.Value.Width && h >= minimum.Value.Height;
            Guide.Text = ApplyButton.IsEnabled ? "방향키 이동  ·  Shift + 방향키 크기 조정  ·  1 px"
                : $"최소 크기  {minimum!.Value.Width} × {minimum.Value.Height} px";
        }
        else ApplyButton.IsEnabled = false;
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        if (NamePanel.IsVisible && ImageName == "")
        {
            ItemName.Focus();
            return;
        }
        if (ApplyButton.IsEnabled) DialogResult = true;
    }

    // Crop the client once and share the same frozen pixels with the preview.
    internal static Task<BitmapSource> SnapshotAsync(WindowTarget target) =>
        WithFrameAsync(target, Snapshot);

    internal static Task<(BitmapSource, System.Drawing.Point)> CoordinateSnapshotAsync(WindowTarget target, ImageRule? rule, string path) =>
        WithFrameAsync(target, frame =>
        {
            var center = System.Drawing.Point.Empty;
            if (rule != null)
            {
                var match = Match(frame, rule, path);
                if (match.Status != MatchStatus.Matched || match.ClientCenter == null)
                    throw new InvalidOperationException("현재 화면에서 이미지를 찾을 수 없습니다.");
                center = match.ClientCenter.Value;
            }
            return (Snapshot(frame), center);
        });

    private static BitmapSource Snapshot(CaptureFrame frame)
    {
        var top = frame.Coordinates.ClientToFrame(System.Drawing.Point.Empty);
        var size = frame.Coordinates.ClientBounds.Size;
        var pixels = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32,
            null, frame.Pixels.ToArray(), frame.Stride);
        var crop = new CroppedBitmap(pixels, new Int32Rect(top.X, top.Y, size.Width, size.Height));
        crop.Freeze();
        return crop;
    }

    internal static Task<MatchResult> MatchAsync(WindowTarget target, ImageRule rule, string path) =>
        WithFrameAsync(target, frame => Match(frame, rule, path));

    private static MatchResult Match(CaptureFrame frame, ImageRule rule, string path)
    {
        using var template = ImageTemplate.Load(path);
        using var match = new ImageMatcher();
        using var image = VisionFrame.Create(frame);
        return match.Match(image, template, rule.Region, rule.Threshold, rule.AllowBrightness, rule.Edge, default);
    }

    private static Task<T> WithFrameAsync<T>(WindowTarget target, Func<CaptureFrame, T> read) => Task.Run(async () =>
    {
        if (!target.IsValid() || target.IsMinimized) throw new InvalidOperationException("대상 창을 복원하고 다시 시도해 주세요.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var capture = new WindowCapture();
        var session = await capture.StartAsync(target, false, timeout.Token);
        try
        {
            var result = await session.GetNextFrameAsync(TimeSpan.FromSeconds(3), timeout.Token);
            using var frame = result.Frame;
            if (result.Status != CaptureStatus.Ready || frame == null || !session.IsCurrent(frame))
                throw new InvalidOperationException($"대상 창 캡처 실패 · {result.Status}");
            return read(frame);
        }
        finally { await session.StopAsync(); }
    });
}
