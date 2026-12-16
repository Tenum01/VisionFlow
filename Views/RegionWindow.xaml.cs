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
    private BitmapSource source;
    private readonly WindowTarget? target;
    private readonly RectI? screen, registered;
    private readonly List<byte[]> undo = [], redo = [];
    private byte[] bits = [];
    private System.Drawing.Point? stroke;
    private bool loading;
    internal bool Replaced { get; private set; }
    internal RectI? CapturedArea { get; private set; }
    internal Configuration.ImageMask? Mask { get; private set; }
    internal BitmapSource PreviewBitmap
    {
        get
        {
            var bitmap = (BitmapSource)Frame.Source;
            if (bitmap.Format != PixelFormats.Bgra32)
                bitmap = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            bitmap.Freeze();
            return bitmap;
        }
    }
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
        RectI? screen = null, RectI? registered = null, System.Drawing.Size? template = null,
        Configuration.ProjectImage? editing = null, BitmapSource? original = null, WindowTarget? target = null)
    {
        InitializeComponent();
        this.source = source;
        this.target = target;
        this.screen = screen;
        this.registered = registered;
        Closing += (_, e) => e.Cancel = loading;
        if (name != null)
        {
            EditTools.Visibility = Visibility.Visible;
            if (editing == null) Recapture.Visibility = ChangeFile.Visibility = Visibility.Collapsed;
            Height = 600;
        }
        if (template is { } size) minimum = new RectI(System.Drawing.Point.Empty, size);
        if (name == null) NamePanel.Visibility = Visibility.Collapsed;
        else
        {
            Title = file ? "이미지 등록" : "캡처 이미지 등록";
            ItemName.Text = name;
            ApplyButton.Content = "등록";
        }
        if (file) Fields.Visibility = Guide.Visibility = Again.Visibility = All.Visibility = Visibility.Collapsed;
        if (editing != null)
        {
            Title = "이미지 편집";
            ApplyButton.Content = "적용";
            Again.Visibility = All.Visibility = Visibility.Collapsed;
            Recapture.IsEnabled = registered != null && screen != null;
            Guide.Text = screen == null ? "대상 창을 연결하고 편집을 다시 열면 캡처할 수 있습니다."
                : "새 영역은 대상 화면에서 드래그하세요. 파랑은 기존 캡처, 노랑은 인식 범위입니다.";
            Height = 620;
        }
        if (screen is RectI bounds)
        {
            overlay = new SelectionOverlay(source, bounds, registered, search: name == null);
            if (editing != null) overlay.ShowExisting(region ?? Bounds);
            overlay.Changed += box =>
            {
                if (loading) return;
                if (editing != null && Fields.Visibility != Visibility.Visible)
                {
                    Fields.Visibility = Visibility.Visible;
                    selected = null;
                }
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
            if (e.OriginalSource != Frame || loading || selected is not RectI r) return;
            Frame.Focus();
            if (MaskToggle.IsChecked == true && MaskTools.IsVisible)
            {
                if (!Viewport.CaptureMouse()) return;
                Remember();
                bits = bits.Length > 0 ? (byte[])bits.Clone() : new byte[checked(((r.Width + 7) / 8) * r.Height)];
                stroke = Pixel(e, r);
                DrawMask(stroke.Value, r);
                e.Handled = true;
                return;
            }
            pan = e.GetPosition(Viewport);
            Viewport.CaptureMouse();
        };
        Viewport.MouseMove += (_, e) =>
        {
            if (stroke != null && selected is RectI r && Viewport.IsMouseCaptured)
            {
                DrawMask(Pixel(e, r), r);
                return;
            }
            if (pan is not Point last || !Viewport.IsMouseCaptured) return;
            var now = e.GetPosition(Viewport);
            Viewport.ScrollToHorizontalOffset(Viewport.HorizontalOffset + last.X - now.X);
            Viewport.ScrollToVerticalOffset(Viewport.VerticalOffset + last.Y - now.Y);
            pan = now;
        };
        Viewport.MouseLeftButtonUp += (_, e) =>
        {
            if (stroke != null && selected is RectI r) DrawMask(Pixel(e, r), r);
            Viewport.ReleaseMouseCapture();
        };
        Viewport.LostMouseCapture += (_, _) => { pan = null; stroke = null; };
        if (editing != null) ShowStored(original!, editing.Mask);
        else if (file || name == null || screen == null) Display(region ?? Bounds);
        else Reselect(this, new());
    }

    internal static Task<BitmapSource> ReadBitmapAsync(string path) => Task.Run<BitmapSource>(() =>
    {
        using var stream = System.IO.File.OpenRead(path);
        var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        bitmap.Freeze();
        return bitmap;
    });

    private void ShowStored(BitmapSource bitmap, Configuration.ImageMask? mask)
    {
        Fields.Visibility = Visibility.Collapsed;
        selected = new RectI(0, 0, bitmap.PixelWidth, bitmap.PixelHeight);
        Frame.Source = bitmap;
        Hint.Visibility = Visibility.Collapsed;
        ApplyButton.IsEnabled = true;
        if (mask != null && (!mask.Valid || mask.Width != bitmap.PixelWidth || mask.Height != bitmap.PixelHeight))
            throw new InvalidOperationException("저장된 마스킹과 이미지 크기가 다릅니다.");
        ResetDrawing(mask?.Bits);
        ResizePreview();
    }

    private async void ReplaceFile(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "이미지 파일|*.png;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            loading = true;
            var bitmap = await ReadBitmapAsync(picker.FileName);
            Replaced = true;
            CapturedArea = null;
            overlay?.Mark(null);
            ShowStored(bitmap, null);
        }
        catch (Exception ex) { MessageWindow.Show(this, ex.Message); }
        finally { loading = false; }
    }

    private async void RefreshCapture(object sender, RoutedEventArgs e)
    {
        if (loading || target == null || overlay == null) return;
        try
        {
            loading = true;
            var snapshot = await SnapshotAsync(target);
            if (CaptureCoordinates.Read(target).ClientBounds != screen ||
                snapshot.PixelWidth != source.PixelWidth || snapshot.PixelHeight != source.PixelHeight)
                throw new InvalidOperationException("대상 창이 이동하거나 크기가 변경되었습니다. 편집 창을 다시 열어 주세요.");
            if (registered == null || !Bounds.Contains(registered.Value))
                throw new InvalidOperationException("기존 영역이 대상 창을 벗어났습니다. 다시 선택해 주세요.");
            source = snapshot;
            overlay.RefreshFrame(snapshot);
            Fields.Visibility = Visibility.Visible;
            Reselect(this, new());
            Display(registered.Value);
        }
        catch (Exception ex) { MessageWindow.Show(this, ex.Message); }
        finally { loading = false; }
    }

    private void ToggleMask(object sender, RoutedEventArgs e)
    {
        bool drawing = MaskToggle.IsChecked == true;
        MaskTools.Visibility = drawing ? Visibility.Visible : Visibility.Collapsed;
        Frame.Cursor = drawing ? Cursors.Cross : Cursors.Hand;
    }

    private void ToolChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BrushTools == null) return;
        BrushTools.Visibility = Tool.SelectedIndex >= 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResetDrawing(byte[]? initial)
    {
        undo.Clear();
        redo.Clear();
        stroke = null;
        bits = initial == null ? [] : (byte[])initial.Clone();
        RenderMask();
    }

    private void RenderMask()
    {
        Undo.IsEnabled = undo.Count > 0;
        Redo.IsEnabled = redo.Count > 0;
        if (selected is not RectI r || bits.Length == 0)
        {
            Tint.Source = null;
            return;
        }
        if (Tint.Source is not WriteableBitmap layer || layer.PixelWidth != r.Width || layer.PixelHeight != r.Height)
        {
            layer = new WriteableBitmap(r.Width, r.Height, 96, 96, PixelFormats.Indexed1,
                new BitmapPalette([Colors.Transparent, Color.FromArgb(145, 255, 55, 62)]));
            Tint.Source = layer;
        }
        layer.WritePixels(new Int32Rect(0, 0, r.Width, r.Height), bits, (r.Width + 7) / 8, 0);
    }

    private void Remember()
    {
        undo.Add(bits);
        while (undo.Count > 1 && (undo.Count > 40 || (long)undo.Count * bits.Length > 32 * 1024 * 1024))
            undo.RemoveAt(0);
        redo.Clear();
    }

    private void History(object sender, RoutedEventArgs e)
    {
        var from = sender == Undo ? undo : redo;
        if (from.Count == 0) return;
        (sender == Undo ? redo : undo).Add(bits);
        bits = from[^1];
        from.RemoveAt(from.Count - 1);
        RenderMask();
    }

    private void ClearMask(object sender, RoutedEventArgs e)
    {
        if (bits.Length == 0) return;
        Remember();
        bits = [];
        RenderMask();
    }

    private System.Drawing.Point Pixel(MouseEventArgs e, RectI r)
    {
        var p = e.GetPosition(Frame);
        return new(Math.Clamp((int)(p.X * r.Width / Frame.ActualWidth), 0, r.Width - 1),
            Math.Clamp((int)(p.Y * r.Height / Frame.ActualHeight), 0, r.Height - 1));
    }

    private void DrawMask(System.Drawing.Point end, RectI r)
    {
        if (stroke is not { } start) return;
        int stride = (r.Width + 7) / 8;
        bool erase = Tool.SelectedIndex == 2;
        void Set(int x, int y)
        {
            int bit = 128 >> (x % 8);
            ref byte cell = ref bits[y * stride + x / 8];
            cell = (byte)(erase ? cell & ~bit : cell | bit);
        }
        if (Tool.SelectedIndex == 0)
        {
            if (undo[^1].Length == 0) Array.Clear(bits);
            else undo[^1].CopyTo(bits, 0);
            for (int y = Math.Min(start.Y, end.Y); y <= Math.Max(start.Y, end.Y); y++)
                for (int x = Math.Min(start.X, end.X); x <= Math.Max(start.X, end.X); x++) Set(x, y);
        }
        else
        {
            int size = (int)BrushSize.Value;
            int steps = Math.Max(1, Math.Max(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y)));
            for (int i = 0; i <= steps; i++)
            {
                double t = (double)i / steps;
                int cx = start.X + (int)Math.Round((end.X - start.X) * t);
                int cy = start.Y + (int)Math.Round((end.Y - start.Y) * t);
                int left = cx - size / 2, top = cy - size / 2;
                for (int y = Math.Max(0, top); y < Math.Min(r.Height, top + size); y++)
                    for (int x = Math.Max(0, left); x < Math.Min(r.Width, left + size); x++)
                    {
                        int dx = 2 * (x - left) + 1 - size, dy = 2 * (y - top) + 1 - size;
                        if (dx * dx + dy * dy <= size * size) Set(x, y);
                    }
            }
            stroke = end;
        }
        RenderMask();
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
        ResetDrawing(null);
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
        if (Tool.IsDropDownOpen || loading || stroke != null) return;
        if (e.Key == Key.Escape) { e.Handled = true; Close(); return; }
        if (e.Key == Key.Enter && ApplyButton.IsEnabled) { e.Handled = true; Apply(this, new()); return; }
        if (Tool.IsKeyboardFocusWithin || BrushSize.IsKeyboardFocusWithin ||
            e.OriginalSource is TextBox || !Fields.IsVisible || selected is not RectI box) return;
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
                if (NamePanel.Visibility == Visibility.Visible)
                {
                    CapturedArea = rect;
                    Replaced = true;
                    ResetDrawing(null);
                }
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
        if (loading || stroke != null) return;
        if (NamePanel.IsVisible && ImageName == "")
        {
            ItemName.Focus();
            return;
        }
        if (!ApplyButton.IsEnabled) return;
        if (bits.Any(value => value != 0))
        {
            var bitmap = PreviewBitmap;
            int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
            int stride = (width + 7) / 8;
            var row = new byte[checked(width * 4)];
            bool visible = false;
            for (int y = 0; y < height && !visible; y++)
            {
                bitmap.CopyPixels(new Int32Rect(0, y, width, 1), row, row.Length, 0);
                for (int x = 0; x < width; x++)
                    if (row[x * 4 + 3] != 0 && (bits[y * stride + x / 8] & (128 >> (x % 8))) == 0)
                    {
                        visible = true;
                        break;
                    }
            }
            if (!visible)
            {
                MessageWindow.Show(this, "인식할 부분이 남도록 마스킹을 지워 주세요.");
                return;
            }
            Mask = new(width, height, bits);
        }
        DialogResult = true;
    }

    // Crop the client once and share the same frozen pixels with the preview.
    internal static Task<BitmapSource> SnapshotAsync(WindowTarget target) =>
        WithFrameAsync(target, Snapshot);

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

    internal static Task<MatchResult> MatchAsync(WindowTarget target, ImageRule rule, string path, Configuration.ImageMask? mask) =>
        WithFrameAsync(target, frame => Match(frame, rule, path, mask));

    private static MatchResult Match(CaptureFrame frame, ImageRule rule, string path, Configuration.ImageMask? mask)
    {
        using var template = ImageTemplate.Load(path, mask);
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
