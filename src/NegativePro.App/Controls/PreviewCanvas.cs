using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using NegativePro.App.ViewModels;
using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;

namespace NegativePro.App.Controls;

/// <summary>
/// Shows the converted preview with zoom/pan, a full-resolution detail layer when zoomed in, the crop,
/// rectangle selection for the active tool, and a loupe that follows the mouse.
/// All coordinates exchanged with the view model are normalized (0..1) image coordinates.
/// </summary>
public class PreviewCanvas : Control
{
    public static readonly StyledProperty<Bitmap?> SourceProperty =
        AvaloniaProperty.Register<PreviewCanvas, Bitmap?>(nameof(Source));

    /// <summary>Bump to force a redraw when the bitmap's pixels changed in place.</summary>
    public static readonly StyledProperty<int> VersionProperty =
        AvaloniaProperty.Register<PreviewCanvas, int>(nameof(Version));

    public static readonly StyledProperty<Bitmap?> DetailProperty =
        AvaloniaProperty.Register<PreviewCanvas, Bitmap?>(nameof(Detail));

    public static readonly StyledProperty<NormalizedRect> DetailRectProperty =
        AvaloniaProperty.Register<PreviewCanvas, NormalizedRect>(nameof(DetailRect));

    /// <summary>Size of the full-resolution (oriented) image, used for the zoom percentage.</summary>
    public static readonly StyledProperty<PixelSize> FullPixelSizeProperty =
        AvaloniaProperty.Register<PreviewCanvas, PixelSize>(nameof(FullPixelSize));

    public static readonly StyledProperty<NormalizedRect> CropProperty =
        AvaloniaProperty.Register<PreviewCanvas, NormalizedRect>(nameof(Crop), NormalizedRect.Full);

    /// <summary>A marked colour chart: drawn as its 24 sampled cells. Empty = none.</summary>
    public static readonly StyledProperty<NormalizedRect> ChartAreaProperty =
        AvaloniaProperty.Register<PreviewCanvas, NormalizedRect>(nameof(ChartArea), new NormalizedRect(0, 0, 0, 0));

    /// <summary>The chart's grid in its reading orientation (turned to fit the marked area when drawn).</summary>
    public static readonly StyledProperty<int> ChartColumnsProperty =
        AvaloniaProperty.Register<PreviewCanvas, int>(nameof(ChartColumns), 6);

    public static readonly StyledProperty<int> ChartRowsProperty =
        AvaloniaProperty.Register<PreviewCanvas, int>(nameof(ChartRows), 4);

    public static readonly StyledProperty<ToolMode> ToolProperty =
        AvaloniaProperty.Register<PreviewCanvas, ToolMode>(nameof(Tool));

    public static readonly StyledProperty<ICommand?> SelectionCommandProperty =
        AvaloniaProperty.Register<PreviewCanvas, ICommand?>(nameof(SelectionCommand));

    /// <summary>Brush radius as a fraction of the image's long edge (brush tool).</summary>
    public static readonly StyledProperty<double> BrushSizeProperty =
        AvaloniaProperty.Register<PreviewCanvas, double>(nameof(BrushSize), 0.05);

    public static readonly StyledProperty<double> BrushHardnessProperty =
        AvaloniaProperty.Register<PreviewCanvas, double>(nameof(BrushHardness), 0.5);

    public static readonly StyledProperty<bool> BrushEraseProperty =
        AvaloniaProperty.Register<PreviewCanvas, bool>(nameof(BrushErase));

    /// <summary>Gets a <see cref="BrushInput"/> for each step of a brush drag.</summary>
    public static readonly StyledProperty<ICommand?> BrushCommandProperty =
        AvaloniaProperty.Register<PreviewCanvas, ICommand?>(nameof(BrushCommand));

    /// <summary>The gradients of the selected layer, drawn with handles while a gradient tool is in use.</summary>
    public static readonly StyledProperty<IReadOnlyList<GradientView>?> GradientsProperty =
        AvaloniaProperty.Register<PreviewCanvas, IReadOnlyList<GradientView>?>(nameof(Gradients));

    /// <summary>Gets a <see cref="GradientInput"/> for each step of a gradient drag.</summary>
    public static readonly StyledProperty<ICommand?> GradientCommandProperty =
        AvaloniaProperty.Register<PreviewCanvas, ICommand?>(nameof(GradientCommand));

    public static readonly StyledProperty<ICommand?> ViewportCommandProperty =
        AvaloniaProperty.Register<PreviewCanvas, ICommand?>(nameof(ViewportCommand));

    public static readonly StyledProperty<bool> LoupeEnabledProperty =
        AvaloniaProperty.Register<PreviewCanvas, bool>(nameof(LoupeEnabled));

    public static readonly StyledProperty<double> LoupeSizeProperty =
        AvaloniaProperty.Register<PreviewCanvas, double>(nameof(LoupeSize), 260);

    public static readonly StyledProperty<Bitmap?> LoupeProperty =
        AvaloniaProperty.Register<PreviewCanvas, Bitmap?>(nameof(Loupe));

    public static readonly StyledProperty<int> LoupeVersionProperty =
        AvaloniaProperty.Register<PreviewCanvas, int>(nameof(LoupeVersion));

    public static readonly StyledProperty<ICommand?> LoupeCommandProperty =
        AvaloniaProperty.Register<PreviewCanvas, ICommand?>(nameof(LoupeCommand));

    public static readonly DirectProperty<PreviewCanvas, string> ZoomTextProperty =
        AvaloniaProperty.RegisterDirect<PreviewCanvas, string>(nameof(ZoomText), o => o.ZoomText);

    private const double MaxPercent = 800;

    private double _zoom = 1;                       // 1 = fit
    private Point _center = new(0.5, 0.5);          // normalized image point at the control centre
    private bool _painting;                         // brush drag in progress
    private (int Index, int Handle)? _gradientDrag; // gradient drag in progress; index −1 = a new gradient
    private Point? _dragStart;                      // tool selection
    private Point _dragCurrent;
    private Point? _panLast;
    private Point? _pointer;                        // for the loupe
    private ViewportRequest? _lastViewport;
    private string _zoomText = "Anpassa";

    static PreviewCanvas()
    {
        AffectsRender<PreviewCanvas>(SourceProperty, VersionProperty, DetailProperty, DetailRectProperty, CropProperty,
            ToolProperty, LoupeProperty, LoupeVersionProperty, LoupeEnabledProperty, ChartAreaProperty,
            ChartColumnsProperty, ChartRowsProperty, BrushSizeProperty, BrushHardnessProperty, BrushEraseProperty,
            GradientsProperty);
        ClipToBoundsProperty.OverrideDefaultValue<PreviewCanvas>(true);
        FocusableProperty.OverrideDefaultValue<PreviewCanvas>(true);
    }

    public Bitmap? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public int Version { get => GetValue(VersionProperty); set => SetValue(VersionProperty, value); }
    public Bitmap? Detail { get => GetValue(DetailProperty); set => SetValue(DetailProperty, value); }
    public NormalizedRect DetailRect { get => GetValue(DetailRectProperty); set => SetValue(DetailRectProperty, value); }
    public PixelSize FullPixelSize { get => GetValue(FullPixelSizeProperty); set => SetValue(FullPixelSizeProperty, value); }
    public NormalizedRect Crop { get => GetValue(CropProperty); set => SetValue(CropProperty, value); }
    public ToolMode Tool { get => GetValue(ToolProperty); set => SetValue(ToolProperty, value); }
    public NormalizedRect ChartArea { get => GetValue(ChartAreaProperty); set => SetValue(ChartAreaProperty, value); }
    public int ChartColumns { get => GetValue(ChartColumnsProperty); set => SetValue(ChartColumnsProperty, value); }
    public int ChartRows { get => GetValue(ChartRowsProperty); set => SetValue(ChartRowsProperty, value); }
    public ICommand? SelectionCommand { get => GetValue(SelectionCommandProperty); set => SetValue(SelectionCommandProperty, value); }
    public double BrushSize { get => GetValue(BrushSizeProperty); set => SetValue(BrushSizeProperty, value); }
    public double BrushHardness { get => GetValue(BrushHardnessProperty); set => SetValue(BrushHardnessProperty, value); }
    public bool BrushErase { get => GetValue(BrushEraseProperty); set => SetValue(BrushEraseProperty, value); }
    public ICommand? BrushCommand { get => GetValue(BrushCommandProperty); set => SetValue(BrushCommandProperty, value); }
    public IReadOnlyList<GradientView>? Gradients { get => GetValue(GradientsProperty); set => SetValue(GradientsProperty, value); }
    public ICommand? GradientCommand { get => GetValue(GradientCommandProperty); set => SetValue(GradientCommandProperty, value); }
    public ICommand? ViewportCommand { get => GetValue(ViewportCommandProperty); set => SetValue(ViewportCommandProperty, value); }
    public bool LoupeEnabled { get => GetValue(LoupeEnabledProperty); set => SetValue(LoupeEnabledProperty, value); }
    public double LoupeSize { get => GetValue(LoupeSizeProperty); set => SetValue(LoupeSizeProperty, value); }
    public Bitmap? Loupe { get => GetValue(LoupeProperty); set => SetValue(LoupeProperty, value); }
    public int LoupeVersion { get => GetValue(LoupeVersionProperty); set => SetValue(LoupeVersionProperty, value); }
    public ICommand? LoupeCommand { get => GetValue(LoupeCommandProperty); set => SetValue(LoupeCommandProperty, value); }

    public string ZoomText { get => _zoomText; private set => SetAndRaise(ZoomTextProperty, ref _zoomText, value); }

    private double Scaling => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;

    #region Zoom API (used by toolbar buttons and shortcuts)

    public void ZoomToFit() => SetZoom(1, new Point(0.5, 0.5));

    /// <summary>One image pixel per screen pixel, centred on <paramref name="at"/> (normalized) or the current centre.</summary>
    public void ZoomToActualPixels(Point? at = null) => SetZoom(Zoom100, at ?? _center);

    public void ZoomBy(double factor) => SetZoom(_zoom * factor, _center);

    #endregion

    #region Geometry

    private double FitScale
    {
        get
        {
            if (Source is null) return 1;
            var size = Source.Size;
            return Math.Min(Bounds.Width / size.Width, Bounds.Height / size.Height);
        }
    }

    /// <summary>Zoom factor (relative to fit) at which one full-resolution pixel covers one device pixel.</summary>
    private double Zoom100
    {
        get
        {
            if (Source is null) return 1;
            double fullWidth = FullPixelSize.Width > 0 ? FullPixelSize.Width : Source.PixelSize.Width;
            double fitDeviceWidth = Source.Size.Width * FitScale * Scaling;
            return fitDeviceWidth <= 0 ? 1 : fullWidth / fitDeviceWidth;
        }
    }

    private double MaxZoom => Math.Max(4, Zoom100 * MaxPercent / 100);

    /// <summary>Where the image is drawn inside the control.</summary>
    private Rect ImageRect
    {
        get
        {
            if (Source is null) return default;
            double scale = FitScale * _zoom;
            double w = Source.Size.Width * scale, h = Source.Size.Height * scale;
            return new Rect(Bounds.Width / 2 - _center.X * w, Bounds.Height / 2 - _center.Y * h, w, h);
        }
    }

    private void SetZoom(double zoom, Point center)
    {
        _zoom = Math.Clamp(zoom, 1, MaxZoom);
        _center = center;
        ClampCenter();
        ViewChanged();
    }

    /// <summary>Keeps the image covering the view when it is larger than the view, centred otherwise.</summary>
    private void ClampCenter()
    {
        if (Source is null) return;
        double scale = FitScale * _zoom;
        double w = Source.Size.Width * scale, h = Source.Size.Height * scale;
        double cx = w <= Bounds.Width ? 0.5 : Math.Clamp(_center.X, Bounds.Width / 2 / w, 1 - Bounds.Width / 2 / w);
        double cy = h <= Bounds.Height ? 0.5 : Math.Clamp(_center.Y, Bounds.Height / 2 / h, 1 - Bounds.Height / 2 / h);
        _center = new Point(cx, cy);
    }

    private void ViewChanged()
    {
        InvalidateVisual();
        UpdateZoomText();
        RequestViewport();
        RequestLoupe();
    }

    private void UpdateZoomText()
    {
        if (Source is null) { ZoomText = "–"; return; }
        double percent = _zoom / Zoom100 * 100;
        ZoomText = _zoom <= 1.0001 ? $"Anpassa ({percent:0} %)" : $"{percent:0} %";
    }

    /// <summary>Asks for a full-resolution render of the visible area once the preview would be magnified.</summary>
    private void RequestViewport()
    {
        if (Source is null || ViewportCommand is null) return;
        var target = ImageRect;
        double devicePerPreviewPixel = target.Width * Scaling / Source.PixelSize.Width;

        ViewportRequest? request = null;
        if (devicePerPreviewPixel > 1.05)
        {
            var visible = target.Intersect(new Rect(Bounds.Size));
            if (visible.Width > 1 && visible.Height > 1)
            {
                var a = ToImage(visible.TopLeft, target);
                var b = ToImage(visible.BottomRight, target);
                request = new ViewportRequest(NormalizedRect.FromPoints(a.X, a.Y, b.X, b.Y),
                    (int)Math.Ceiling(visible.Width * Scaling), (int)Math.Ceiling(visible.Height * Scaling));
            }
        }

        if (request == _lastViewport) return;
        _lastViewport = request;
        if (ViewportCommand.CanExecute(request)) ViewportCommand.Execute(request);
    }

    private void RequestLoupe()
    {
        if (LoupeCommand is null) return;
        LoupeRequest? request = null;
        if (LoupeEnabled && _pointer is { } p && Source is not null && _dragStart is null && _panLast is null)
        {
            var target = ImageRect;
            if (target.Contains(p))
            {
                var n = ToImage(p, target);
                request = new LoupeRequest(n.X, n.Y, (int)Math.Round(LoupeSize * Scaling));
            }
        }
        if (LoupeCommand.CanExecute(request)) LoupeCommand.Execute(request);
    }

    private static Point ToImage(Point p, Rect target) =>
        new((p.X - target.X) / target.Width, (p.Y - target.Y) / target.Height);

    private static Rect ToControl(NormalizedRect r, Rect target) =>
        new(target.X + r.X * target.Width, target.Y + r.Y * target.Height, r.Width * target.Width, r.Height * target.Height);

    #endregion

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty || change.Property == FullPixelSizeProperty)
        {
            ClampCenter();
            UpdateZoomText();
            RequestViewport();
        }
        else if (change.Property == SourceProperty)
        {
            // A new frame with another shape (e.g. rotated) starts fitted; same shape keeps the zoom for comparing frames.
            var oldSize = (change.OldValue as Bitmap)?.PixelSize;
            var newSize = (change.NewValue as Bitmap)?.PixelSize;
            if (oldSize is null || newSize is null ||
                Math.Abs((double)oldSize.Value.Width / oldSize.Value.Height - (double)newSize.Value.Width / newSize.Value.Height) > 0.01)
            {
                _zoom = 1;
                _center = new Point(0.5, 0.5);
            }
            _lastViewport = null;
            ViewChanged();
        }
        else if (change.Property == LoupeEnabledProperty)
        {
            RequestLoupe();
        }
    }

    #region Rendering

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // hit-testable everywhere
        if (Source is null) return;

        var target = ImageRect;
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
        {
            context.DrawImage(Source, new Rect(Source.Size), target);
            if (Detail is not null && _zoom > 1 && !DetailRect.IsEmpty)
                context.DrawImage(Detail, new Rect(Detail.Size), ToControl(DetailRect, target));
        }

        DrawCrop(context, target);
        DrawChart(context, target);
        DrawSelection(context);
        DrawGradients(context, target);
        DrawBrush(context, target);
        DrawLoupe(context);
    }

    /// <summary>The brush outline at the pointer: outer circle = size, dashed inner circle = where it starts to soften.</summary>
    private void DrawBrush(DrawingContext context, Rect target)
    {
        if (Tool != ToolMode.Brush || _pointer is not { } p || _panLast is not null) return;
        double r = BrushSize * Math.Max(target.Width, target.Height);
        var dark = new Pen(new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)), 3);
        var light = new Pen(new SolidColorBrush(BrushErase ? Color.FromRgb(255, 140, 140) : Colors.White), 1.2);
        context.DrawEllipse(null, dark, p, r, r);
        context.DrawEllipse(null, light, p, r, r);
        double inner = r * Math.Clamp(BrushHardness, 0, 1);
        if (inner > 3 && inner < r - 2)
            context.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), 1, new DashStyle([3, 3], 0)), p, inner, inner);
        context.DrawLine(light, new Point(p.X - 3, p.Y), new Point(p.X + 3, p.Y));
        context.DrawLine(light, new Point(p.X, p.Y - 3), new Point(p.X, p.Y + 3));
    }

    #region Gradients

    /// <summary>The handles of a gradient on screen, numbered as in <see cref="MaskGradient.MoveHandle"/>.</summary>
    private static Point[] Handles(GradientView g, Rect target)
    {
        Point P(int i) => new(target.X + g.Points[2 * i] * target.Width, target.Y + g.Points[2 * i + 1] * target.Height);
        var (a, b) = (P(0), P(1));
        return g.Shape switch
        {
            MaskShape.Linear => [a, b, (a + b) / 2],
            MaskShape.Elliptical => [a, b, P(2), a * 2 - b, a * 2 - P(2)],
            _ => [a, b],
        };
    }

    /// <summary>The handle under the pointer, the selected gradient first; null = none.</summary>
    private (int Index, int Handle)? HitGradient(Point p)
    {
        var target = ImageRect;
        foreach (var g in (Gradients ?? []).OrderByDescending(g => g.Selected).ThenByDescending(g => g.Index))
        {
            var handles = Handles(g, target);
            int nearest = Enumerable.Range(0, handles.Length).MinBy(i => Point.Distance(p, handles[i]));
            if (Point.Distance(p, handles[nearest]) <= 10) return (g.Index, nearest);
            // A circle can be grabbed anywhere on its edge.
            if (g.Shape == MaskShape.Radial &&
                Math.Abs(Point.Distance(p, handles[0]) - Point.Distance(handles[1], handles[0])) <= 6) return (g.Index, 1);
        }
        return null;
    }

    private void DrawGradients(DrawingContext context, Rect target)
    {
        if (!Tool.IsGradient() || Gradients is not { } gradients) return;
        foreach (var g in gradients.OrderBy(g => g.Selected))
        {
            var color = g.Erase ? Color.FromRgb(255, 140, 140) : Colors.White;
            using var _ = context.PushOpacity(g.Selected ? 1 : 0.55);
            var dark = new Pen(new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), 3);
            var light = new Pen(new SolidColorBrush(color), 1.2);
            var dashed = new Pen(new SolidColorBrush(color), 1.2, new DashStyle([4, 4], 0));
            var h = Handles(g, target);
            void Line(Point a, Point b, Pen pen) { context.DrawLine(dark, a, b); context.DrawLine(pen, a, b); }

            if (g.Shape == MaskShape.Linear)
            {
                // Full effect behind the solid line, none beyond the dashed one.
                var along = h[1] - h[0];
                double length = Math.Max(1e-6, Point.Distance(h[0], h[1]));
                var across = new Vector(-along.Y, along.X) / length * (target.Width + target.Height);
                Line(h[0] - across, h[0] + across, light);
                Line(h[1] - across, h[1] + across, dashed);
                Line(h[0], h[1], light);
            }
            else
            {
                Vector a = h[1] - h[0], b = g.Shape == MaskShape.Elliptical ? h[2] - h[0] : new Vector(-a.Y, a.X);
                var edge = Ellipse(h[0], a, b);
                context.DrawGeometry(null, dark, edge);
                context.DrawGeometry(null, light, edge);
                // Full effect inside the dashed line.
                if (g.Hardness is > 0.03 and < 0.98)
                    context.DrawGeometry(null, dashed, Ellipse(h[0], a * g.Hardness, b * g.Hardness));
            }
            var fill = new SolidColorBrush(color);
            var rim = new Pen(new SolidColorBrush(Color.FromArgb(220, 0, 0, 0)), 1.5);
            foreach (var p in h) context.DrawEllipse(fill, rim, p, 5, 5);
        }
    }

    private static StreamGeometry Ellipse(Point centre, Vector a, Vector b)
    {
        const int steps = 96;
        var geometry = new StreamGeometry();
        using var c = geometry.Open();
        c.BeginFigure(centre + a, false);
        for (int i = 1; i < steps; i++)
            c.LineTo(centre + a * Math.Cos(2 * Math.PI * i / steps) + b * Math.Sin(2 * Math.PI * i / steps));
        c.EndFigure(true);
        return geometry;
    }

    private void SendGradient(BrushPhase phase, Point pos, KeyModifiers modifiers)
    {
        var target = ImageRect;
        if (_gradientDrag is not { } drag || target.Width <= 0) return;
        var n = ToImage(pos, target);
        var input = new GradientInput(phase, n.X, n.Y, drag.Index, drag.Handle,
            modifiers.HasFlag(KeyModifiers.Alt), modifiers.HasFlag(KeyModifiers.Shift));
        if (GradientCommand?.CanExecute(input) == true) GradientCommand.Execute(input);
    }

    #endregion

    private void SendBrush(BrushPhase phase, Point pos, KeyModifiers modifiers)
    {
        var target = ImageRect;
        if (target.Width <= 0) return;
        var n = ToImage(pos, target);
        var input = new BrushInput(phase, n.X, n.Y, modifiers.HasFlag(KeyModifiers.Alt));
        if (BrushCommand?.CanExecute(input) == true) BrushCommand.Execute(input);
    }

    private void DrawCrop(DrawingContext context, Rect target)
    {
        if (Crop == NormalizedRect.Full) return;
        var crop = ToControl(Crop, target);
        var dim = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0));
        context.FillRectangle(dim, new Rect(target.Left, target.Top, target.Width, crop.Top - target.Top));
        context.FillRectangle(dim, new Rect(target.Left, crop.Bottom, target.Width, target.Bottom - crop.Bottom));
        context.FillRectangle(dim, new Rect(target.Left, crop.Top, crop.Left - target.Left, crop.Height));
        context.FillRectangle(dim, new Rect(crop.Right, crop.Top, target.Right - crop.Right, crop.Height));
        context.DrawRectangle(new Pen(Brushes.White, 1), crop);
    }

    private void DrawChart(DrawingContext context, Rect target)
    {
        if (ChartArea.IsEmpty) return;
        var area = ToControl(ChartArea, target);
        var dark = new Pen(new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)), 3);
        var bright = new Pen(Brushes.Lime, 1.2);
        context.DrawRectangle(dark, area);
        context.DrawRectangle(bright, area);
        // The part of each cell that is measured.
        double f = NegativePro.Core.Processing.ColorChecker.SampleFraction;
        int cols = Math.Max(1, ChartColumns), rows = Math.Max(1, ChartRows);
        if (cols != rows && (cols > rows) != (area.Width >= area.Height)) (cols, rows) = (rows, cols);
        foreach (var (x, y, w, h) in NegativePro.Core.Processing.ColorChecker.Cells(area.X, area.Y, area.Width, area.Height, cols, rows))
        {
            var cell = new Rect(x - w * f / 2, y - h * f / 2, w * f, h * f);
            context.DrawRectangle(dark, cell);
            context.DrawRectangle(bright, cell);
        }
    }

    private void DrawSelection(DrawingContext context)
    {
        if (_dragStart is not { } start) return;
        var color = Tool switch
        {
            // Cyan is the complement of the orange film mask, so it stays visible on the raw negative.
            ToolMode.FilmBase => Colors.Cyan,
            ToolMode.GreyPoint => Colors.DeepSkyBlue,
            ToolMode.ColorChecker => Colors.Lime,
            ToolMode.ColourPick => Colors.Magenta,
            _ => Colors.White,
        };
        var rect = new Rect(start, _dragCurrent).Normalize();
        context.FillRectangle(new SolidColorBrush(color, 0.2), rect);
        // Dark underlay + bright dashes: readable on both light and dark image content.
        context.DrawRectangle(new Pen(new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)), 3.5), rect);
        context.DrawRectangle(new Pen(new SolidColorBrush(color), 1.5, new DashStyle([4, 3], 0)), rect);
    }

    private void DrawLoupe(DrawingContext context)
    {
        if (!LoupeEnabled || Loupe is null || _pointer is not { } p || _dragStart is not null || _panLast is not null) return;
        if (!ImageRect.Contains(p)) return;

        double size = LoupeSize;
        var rect = new Rect(p.X - size / 2, p.Y - size / 2, size, size);
        var circle = new EllipseGeometry(rect);
        using (context.PushGeometryClip(circle))
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
        {
            context.FillRectangle(Brushes.Black, rect);
            context.DrawImage(Loupe, new Rect(Loupe.Size), rect);
        }
        context.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)), 4), circle);
        context.DrawGeometry(null, new Pen(Brushes.White, 1.5), circle);

        // Small centre mark so you can see exactly which pixel is under the cursor.
        var mark = new Pen(new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)), 1);
        context.DrawLine(mark, new Point(p.X - 6, p.Y), new Point(p.X - 2, p.Y));
        context.DrawLine(mark, new Point(p.X + 2, p.Y), new Point(p.X + 6, p.Y));
        context.DrawLine(mark, new Point(p.X, p.Y - 6), new Point(p.X, p.Y - 2));
        context.DrawLine(mark, new Point(p.X, p.Y + 2), new Point(p.X, p.Y + 6));
    }

    #endregion

    #region Input

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Source is null) return;
        if (Tool == ToolMode.Brush && e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            // Alt + wheel: brush size.
            double delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
            BrushSize *= Math.Pow(1.15, delta);
            e.Handled = true;
            return;
        }
        var pos = e.GetPosition(this);
        var target = ImageRect;
        var anchor = ToImage(pos, target);

        double newZoom = Math.Clamp(_zoom * Math.Pow(1.2, e.Delta.Y), 1, MaxZoom);
        double scale = FitScale * newZoom;
        double w = Source.Size.Width * scale, h = Source.Size.Height * scale;
        // Keep the image point under the cursor where it is.
        var center = new Point(anchor.X - (pos.X - Bounds.Width / 2) / w, anchor.Y - (pos.Y - Bounds.Height / 2) / h);
        SetZoom(newZoom, center);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Source is null) return;
        Focus();
        var point = e.GetCurrentPoint(this);
        var pos = point.Position;

        if (e.ClickCount == 2 && Tool == ToolMode.None && point.Properties.IsLeftButtonPressed)
        {
            if (_zoom > 1.0001) ZoomToFit();
            else ZoomToActualPixels(ToImage(pos, ImageRect));
            e.Handled = true;
            return;
        }

        bool pan = point.Properties.IsMiddleButtonPressed
                   || (point.Properties.IsLeftButtonPressed && Tool == ToolMode.None && _zoom > 1.0001);
        if (pan)
        {
            _panLast = pos;
            Cursor = new Cursor(StandardCursorType.SizeAll);
        }
        else if (Tool == ToolMode.Brush && point.Properties.IsLeftButtonPressed)
        {
            _painting = true;
            SendBrush(BrushPhase.Begin, pos, e.KeyModifiers);
        }
        else if (Tool.IsGradient() && point.Properties.IsLeftButtonPressed)
        {
            _gradientDrag = HitGradient(pos) ?? (-1, 0);
            SendGradient(BrushPhase.Begin, pos, e.KeyModifiers);
        }
        else if (Tool != ToolMode.None && point.Properties.IsLeftButtonPressed)
        {
            _dragStart = _dragCurrent = pos;
        }
        else return;

        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        _pointer = pos;

        if (_panLast is { } last && Source is not null)
        {
            var target = ImageRect;
            _center = new Point(_center.X - (pos.X - last.X) / target.Width, _center.Y - (pos.Y - last.Y) / target.Height);
            _panLast = pos;
            ClampCenter();
            ViewChanged();
            return;
        }

        Cursor = Tool == ToolMode.Brush ? new Cursor(StandardCursorType.None)
            : Tool.IsGradient() && _gradientDrag is null && HitGradient(pos) is not null ? new Cursor(StandardCursorType.SizeAll)
            : Tool != ToolMode.None ? new Cursor(StandardCursorType.Cross)
            : _zoom > 1.0001 ? new Cursor(StandardCursorType.Hand)
            : Cursor.Default;

        if (_dragStart is not null)
        {
            _dragCurrent = pos;
            InvalidateVisual();
            return;
        }

        if (_gradientDrag is not null)
        {
            SendGradient(BrushPhase.Move, pos, e.KeyModifiers);
            return;
        }

        if (Tool == ToolMode.Brush)
        {
            if (_painting) SendBrush(BrushPhase.Move, pos, e.KeyModifiers);
            InvalidateVisual();
            return;
        }

        if (LoupeEnabled)
        {
            RequestLoupe();
            InvalidateVisual();
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_gradientDrag is not null)
        {
            SendGradient(BrushPhase.End, default, KeyModifiers.None);
            _gradientDrag = null;
        }
        if (!_painting) return;
        _painting = false;
        var input = new BrushInput(BrushPhase.End, 0, 0, false);
        if (BrushCommand?.CanExecute(input) == true) BrushCommand.Execute(input);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointer = null;
        RequestLoupe();
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_panLast is not null)
        {
            _panLast = null;
            e.Pointer.Capture(null);
            Cursor = _zoom > 1.0001 ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
            RequestLoupe();
            InvalidateVisual();
            return;
        }

        if (_gradientDrag is not null)
        {
            SendGradient(BrushPhase.End, e.GetPosition(this), e.KeyModifiers);
            _gradientDrag = null;
            e.Pointer.Capture(null);
            return;
        }

        if (_painting)
        {
            _painting = false;
            e.Pointer.Capture(null);
            SendBrush(BrushPhase.End, e.GetPosition(this), e.KeyModifiers);
            return;
        }

        if (_dragStart is not { } start) return;
        _dragStart = null;
        e.Pointer.Capture(null);
        InvalidateVisual();

        var target = ImageRect;
        if (target.Width <= 0) return;
        var a = ToImage(start, target);
        var b = ToImage(_dragCurrent, target);
        var rect = NormalizedRect.FromPoints(a.X, a.Y, b.X, b.Y);

        // A click (no drag) samples a small square around the point.
        if (rect.Width < 0.005 && rect.Height < 0.005 && Tool != ToolMode.Crop)
        {
            double half = 0.01 / _zoom;
            rect = NormalizedRect.FromPoints(a.X - half, a.Y - half, a.X + half, a.Y + half);
        }

        if (!rect.IsEmpty && SelectionCommand?.CanExecute(rect) == true)
            SelectionCommand.Execute(rect);
        RequestLoupe();
    }

    #endregion
}
