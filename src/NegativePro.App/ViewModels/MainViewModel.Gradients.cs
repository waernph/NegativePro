using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegativePro.Core.Processing;

namespace NegativePro.App.ViewModels;

/// <summary>A gradient of the selected layer as the preview draws it: points in normalized oriented coordinates.
/// Index is its place among the mask's steps.</summary>
public sealed record GradientView(int Index, MaskShape Shape, double[] Points, double Hardness, bool Erase, bool Selected);

/// <summary>A gradient drag in the preview (normalized oriented coordinates): handle <paramref name="Handle"/> of
/// gradient <paramref name="Index"/>, or a new gradient when the index is −1.</summary>
public sealed record GradientInput(BrushPhase Phase, double X, double Y, int Index, int Handle, bool Erase, bool Constrain);

/// <summary>Linear, radial and elliptical gradients in the masks of the adjustment layers.</summary>
public partial class MainViewModel
{
    /// <summary>A drag in progress. Active once something changed; Index is −1 until a new gradient has been added.</summary>
    private sealed record GradientDrag(double X, double Y, BrushStroke? Original, int Index, int Handle, bool Active);

    private GradientDrag? _gradientDrag;
    private int _selectedGradient = -1;   // index among the mask's steps
    private bool _loadingGradient;

    /// <summary>The gradients to draw with handles; empty unless a gradient tool is in use.</summary>
    [ObservableProperty] public partial IReadOnlyList<GradientView> Gradients { get; set; } = [];

    /// <summary>Width of the soft edge of a radial or elliptical gradient (1 = fades all the way from the centre).
    /// Acts on the selected gradient and on new ones, as does the strength.</summary>
    [ObservableProperty] public partial double GradientSoftness { get; set; } = 0.7;
    [ObservableProperty] public partial double GradientStrength { get; set; } = 1;

    public bool IsGradientTool => Tool.IsGradient();
    public bool IsLinearTool { get => Tool == ToolMode.LinearGradient; set => Tool = value ? ToolMode.LinearGradient : ToolMode.None; }
    public bool IsRadialTool { get => Tool == ToolMode.RadialGradient; set => Tool = value ? ToolMode.RadialGradient : ToolMode.None; }
    public bool IsEllipticalTool { get => Tool == ToolMode.EllipticalGradient; set => Tool = value ? ToolMode.EllipticalGradient : ToolMode.None; }

    public bool HasSelectedGradient => SelectedGradient is not null;

    /// <summary>A linear gradient is as soft as it is long, so it has no softness setting.</summary>
    public bool ShowGradientSoftness => (SelectedGradient?.Shape ?? ShapeOfTool) != MaskShape.Linear;

    private MaskShape ShapeOfTool => Tool switch
    {
        ToolMode.RadialGradient => MaskShape.Radial,
        ToolMode.EllipticalGradient => MaskShape.Elliptical,
        _ => MaskShape.Linear,
    };

    private BrushStroke? SelectedGradient =>
        SelectedLayer?.Mask.Strokes is { } strokes && _selectedGradient >= 0 && _selectedGradient < strokes.Count
        && strokes[_selectedGradient].IsGradient ? strokes[_selectedGradient] : null;

    partial void OnGradientSoftnessChanged(double value) => ChangeSelectedGradient();
    partial void OnGradientStrengthChanged(double value) => ChangeSelectedGradient();

    private void ChangeSelectedGradient()
    {
        if (_loadingGradient || !IsGradientTool || SelectedGradient is not { } g) return;
        var changed = new BrushStroke
        {
            Shape = g.Shape, Erase = g.Erase, Points = g.Points, Hardness = 1 - GradientSoftness, Flow = GradientStrength,
        };
        int index = _selectedGradient;
        UpdateLayer(l => l with { Mask = l.Mask.WithStrokeAt(index, changed) });
    }

    private void OnGradientToolChanged()
    {
        OnPropertyChanged(nameof(IsGradientTool));
        OnPropertyChanged(nameof(IsLinearTool));
        OnPropertyChanged(nameof(IsRadialTool));
        OnPropertyChanged(nameof(IsEllipticalTool));
        RefreshGradients();
    }

    private void SelectLastGradient()
    {
        _selectedGradient = SelectedLayer?.Mask.Strokes.ToList().FindLastIndex(s => s.IsGradient) ?? -1;
        LoadGradientIntoView();
        RefreshGradients();
    }

    private void SelectGradient(int index)
    {
        _selectedGradient = index;
        LoadGradientIntoView();
        RefreshGradients();
    }

    private void LoadGradientIntoView()
    {
        if (SelectedGradient is not { } g) return;
        _loadingGradient = true;
        GradientSoftness = 1 - g.Hardness;
        GradientStrength = g.Flow;
        _loadingGradient = false;
    }

    private void RefreshGradients()
    {
        if (SelectedGradient is null) _selectedGradient = -1;
        var s = CurrentSettings;
        Gradients = !IsGradientTool || SelectedLayer is not { } layer ? [] :
        [
            .. layer.Mask.Strokes.Select((g, i) => (g, i)).Where(p => p.g.IsGradient).Select(p =>
                new GradientView(p.i, p.g.Shape, Oriented(p.g.Points, s), p.g.Hardness, p.g.Erase, p.i == _selectedGradient)),
        ];
        OnPropertyChanged(nameof(HasSelectedGradient));
        OnPropertyChanged(nameof(ShowGradientSoftness));
    }

    private static double[] Oriented(double[] points, ConversionSettings s)
    {
        var result = new double[points.Length];
        for (int i = 0; i + 1 < points.Length; i += 2)
            (result[i], result[i + 1]) = LayerMask.SourceToOriented(points[i], points[i + 1], s.Rotation, s.FlipHorizontal);
        return result;
    }

    [RelayCommand]
    private void RemoveGradient()
    {
        if (SelectedGradient is null) return;
        int index = _selectedGradient;
        UpdateLayer(l => l with { Mask = l.Mask.WithStrokeAt(index, null) });
        SelectLastGradient();
    }

    /// <summary>Gradient input from the preview: draws a new gradient or drags a handle of an existing one.</summary>
    [RelayCommand]
    private void DragGradient(GradientInput? input)
    {
        if (input is null || SelectedFrame is null) return;
        var settings = CurrentSettings;
        var (x, y) = LayerMask.OrientedToSource(input.X, input.Y, settings.Rotation, settings.FlipHorizontal);
        // Size of the source image (before rotation); only the proportions matter.
        double w = Math.Max(1, Preview?.PixelSize.Width ?? 1), h = Math.Max(1, Preview?.PixelSize.Height ?? 1);
        if (settings.SourceKey.Item1 is 90 or 270) (w, h) = (h, w);

        switch (input.Phase)
        {
            case BrushPhase.Begin:
                BrushStroke? original = null;
                if (input.Index >= 0)
                {
                    SelectGradient(input.Index);
                    original = SelectedGradient;
                    if (original is null) return;
                }
                _gradientDrag = new GradientDrag(x, y, original, input.Index, input.Handle, false);
                break;

            case BrushPhase.Move when _gradientDrag is { Original: { } from } drag:
                _gradientDrag = drag with { Active = true };
                var moved = MaskGradient.MoveHandle(from, drag.Handle, x, y, w, h, input.Constrain);
                UpdateLayer(l => l with { Mask = l.Mask.WithStrokeAt(drag.Index, moved) });
                break;

            case BrushPhase.Move when _gradientDrag is { } drag:
                double dx = (x - drag.X) * w, dy = (y - drag.Y) * h;
                // A click or a tiny slip of the hand makes no gradient.
                if (!drag.Active && Math.Sqrt(dx * dx + dy * dy) < 0.01 * Math.Max(w, h)) return;
                EnsureLayer();
                if (SelectedLayer is not { } layer) return;
                var gradient = MaskGradient.Create(ShapeOfTool, (drag.X, drag.Y), (x, y), w, h, input.Constrain,
                    1 - GradientSoftness, GradientStrength, BrushErase != input.Erase);
                int index = drag.Active ? drag.Index : layer.Mask.Strokes.Count;
                _gradientDrag = drag with { Active = true, Index = index };
                _selectedGradient = index;
                UpdateLayer(l => l with { Mask = drag.Active ? l.Mask.WithStrokeAt(index, gradient) : l.Mask.WithStroke(gradient) });
                break;

            case BrushPhase.End when _gradientDrag is { } drag:
                _gradientDrag = null;
                // Now the thumbnail and the scopes.
                if (drag.Active) RequestRender();
                break;
        }
    }
}
