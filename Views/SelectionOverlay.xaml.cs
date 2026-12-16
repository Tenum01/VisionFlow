using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using VisionFlow.Themes;
using RectI = System.Drawing.Rectangle;
using Pixel = System.Drawing.Point;

namespace VisionFlow.Views;

public partial class SelectionOverlay : Window
{
    private readonly RectI screen;
    private readonly RectI? original;
    private readonly bool points;
    private Pixel? start;
    private RectI? current;
    private RectI? searchArea;
    private Point pressedAt;
    private bool dragging;

    internal void ShowExisting(RectI? area)
    {
        searchArea = area;
        Draw();
    }

    internal void RefreshFrame(BitmapSource source) => Frame.Source = source;

    internal event Action<RectI>? Changed;
    internal event Action<Pixel, Pixel>? Acquired;

    internal SelectionOverlay(BitmapSource source, RectI bounds, RectI? registered, bool points = false, bool search = false)
    {
        InitializeComponent();
        screen = bounds;
        original = registered;
        this.points = points;
        Frame.Source = source;
        if (!search) Selection.BorderBrush = Original.BorderBrush;
        Loaded += (_, _) => WindowAppearance.Place(this, screen);
        SizeChanged += (_, _) => Draw();
        MouseLeftButtonDown += (_, e) =>
        {
            if (!CaptureMouse()) return;
            pressedAt = e.GetPosition(Surface);
            dragging = searchArea == null;
            start = PixelAt(e);
            if (points) Select(Box(start.Value, start.Value));
        };
        LostMouseCapture += (_, _) =>
        {
            if (start == null) return;
            start = null;
            if (points) Mark(null);
        };
        MouseMove += (_, e) =>
        {
            if (start is Pixel a && IsMouseCaptured && Dragged(e)) Select(Box(a, PixelAt(e)));
        };
        MouseLeftButtonUp += (_, e) =>
        {
            if (start is not Pixel a || !IsMouseCaptured) return;
            var end = PixelAt(e);
            start = null;
            ReleaseMouseCapture();
            if (points) Acquired?.Invoke(a, end);
            else if (Dragged(e)) Select(Box(a, end));
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private bool Dragged(MouseEventArgs e)
    {
        if (dragging) return true;
        var delta = e.GetPosition(Surface) - pressedAt;
        dragging = Math.Abs(delta.X) >= SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(delta.Y) >= SystemParameters.MinimumVerticalDragDistance;
        return dragging;
    }

    private Pixel PixelAt(MouseEventArgs e)
    {
        var p = e.GetPosition(Surface);
        return new(Math.Clamp((int)(p.X * screen.Width / Surface.ActualWidth), 0, screen.Width - 1),
            Math.Clamp((int)(p.Y * screen.Height / Surface.ActualHeight), 0, screen.Height - 1));
    }

    private static RectI Box(Pixel a, Pixel b) => RectI.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
        Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);

    private void Select(RectI box)
    {
        Mark(box);
        Changed?.Invoke(box);
    }

    internal void Mark(RectI? box)
    {
        current = box;
        Draw();
    }

    private void Draw()
    {
        void Paint(Border border, RectI? area)
        {
            border.Visibility = area == null ? Visibility.Collapsed : Visibility.Visible;
            if (area is not RectI r) return;
            var sx = Surface.ActualWidth / screen.Width;
            var sy = Surface.ActualHeight / screen.Height;
            Canvas.SetLeft(border, r.X * sx);
            Canvas.SetTop(border, r.Y * sy);
            border.Width = r.Width * sx;
            border.Height = r.Height * sy;
        }
        Paint(Original, original);
        Paint(Selection, current);
        Paint(SearchArea, searchArea);
    }
}
