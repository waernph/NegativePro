using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;

namespace NegativePro.App.ViewModels;

/// <summary>A row of the layer list: the background or one adjustment layer.</summary>
public partial class LayerItem : ObservableObject
{
    private readonly Action<LayerItem, bool>? _enabledChanged;
    private bool _loading;

    public LayerItem(string name, bool enabled, bool isBackground, Action<LayerItem, bool>? enabledChanged = null)
    {
        _enabledChanged = enabledChanged;
        Name = name;
        IsBackground = isBackground;
        _loading = true;
        Enabled = enabled;
        _loading = false;
    }

    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial bool Enabled { get; set; }
    [ObservableProperty] public partial bool HasMask { get; set; }
    public bool IsBackground { get; }
    public bool IsLayer => !IsBackground;

    partial void OnEnabledChanged(bool value)
    {
        if (!_loading) _enabledChanged?.Invoke(this, value);
    }

    internal void Load(AdjustmentLayer layer)
    {
        _loading = true;
        Name = layer.Name;
        Enabled = layer.Enabled;
        HasMask = !layer.Mask.IsEmpty;
        _loading = false;
    }
}

/// <summary>Phase of a brush drag in the preview.</summary>
public enum BrushPhase { Begin, Move, End }

/// <summary>A brush input from the preview: normalized coordinates of the oriented image; Erase when Alt is held.</summary>
public sealed record BrushInput(BrushPhase Phase, double X, double Y, bool Erase);

/// <summary>
/// Adjustment layers (Foto workspace): a list of layers on top of the background, each with its own tone and
/// colour adjustments and a mask made with a brush / eraser and gradients in the preview.
/// </summary>
public partial class MainViewModel
{
    /// <summary>The background first, then the layers bottom-up (the list shows the background at the top).</summary>
    public ObservableCollection<LayerItem> LayerItems { get; } = [];

    /// <summary>Selected row of <see cref="LayerItems"/>: 0 = background, n = layer n − 1.</summary>
    [ObservableProperty] public partial int SelectedLayerRow { get; set; }

    [ObservableProperty] public partial string LayerName { get; set; } = "";
    [ObservableProperty] public partial double LayerOpacity { get; set; } = 1;
    [ObservableProperty] public partial double LayerExposure { get; set; }
    [ObservableProperty] public partial double LayerContrast { get; set; } = 1;
    [ObservableProperty] public partial double LayerHighlights { get; set; }
    [ObservableProperty] public partial double LayerShadows { get; set; }
    [ObservableProperty] public partial double LayerTemperature { get; set; }
    [ObservableProperty] public partial double LayerTint { get; set; }
    [ObservableProperty] public partial double LayerSaturation { get; set; } = 1;

    /// <summary>Show the selected layer's mask as a red overlay (preview only).</summary>
    [ObservableProperty] public partial bool ShowLayerMask { get; set; }

    // --- Brush ---
    /// <summary>Brush radius as a fraction of the image's long edge.</summary>
    [ObservableProperty] public partial double BrushSize { get; set; } = 0.05;
    [ObservableProperty] public partial double BrushHardness { get; set; } = 0.5;
    [ObservableProperty] public partial double BrushFlow { get; set; } = 1;
    [ObservableProperty] public partial bool BrushErase { get; set; }

    public const double MinBrushSize = 0.003, MaxBrushSize = 0.3;

    public bool IsBrushTool { get => Tool == ToolMode.Brush; set => Tool = value ? ToolMode.Brush : ToolMode.None; }

    public bool IsEraserMode { get => BrushErase; set => BrushErase = value; }
    public bool IsPaintMode { get => !BrushErase; set => BrushErase = !value; }

    public bool HasSelectedLayer => SelectedLayerIndex >= 0;
    public bool HasLayers => Layers.Count > 0;
    public bool LayersOn { get => IsOn(Adjustment.LayersGroup); set => SetOn(Adjustment.LayersGroup, value); }

    /// <summary>Index into the settings' layer stack, or −1 when the background is selected.</summary>
    private int SelectedLayerIndex => SelectedLayerRow >= 1 && SelectedLayerRow - 1 < Layers.Count ? SelectedLayerRow - 1 : -1;

    private LayerStack Layers => CurrentSettings.Layers ?? LayerStack.Empty;

    private AdjustmentLayer? SelectedLayer => SelectedLayerIndex >= 0 ? Layers[SelectedLayerIndex] : null;

    /// <summary>The layer whose mask is shown in the preview, if any.</summary>
    private int? MaskLayerForPreview => ShowLayerMask && SelectedLayerIndex >= 0 ? SelectedLayerIndex : null;

    partial void OnSelectedLayerRowChanged(int value)
    {
        OnPropertyChanged(nameof(HasSelectedLayer));
        LoadLayerIntoView();
        OnPropertyChanged(nameof(ToolHint));
        if (ShowLayerMask) RequestRender();
    }

    partial void OnShowLayerMaskChanged(bool value) => RequestRender();

    partial void OnBrushSizeChanged(double value)
    {
        var clamped = Math.Clamp(value, MinBrushSize, MaxBrushSize);
        if (clamped != value) { BrushSize = clamped; return; }
        OnPropertyChanged(nameof(BrushSizeSlider));
    }

    /// <summary>The brush size on a logarithmic 0..1 scale, so small brushes are as easy to set as big ones.</summary>
    public double BrushSizeSlider
    {
        get => Math.Log(BrushSize / MinBrushSize) / Math.Log(MaxBrushSize / MinBrushSize);
        set => BrushSize = MinBrushSize * Math.Pow(MaxBrushSize / MinBrushSize, Math.Clamp(value, 0, 1));
    }

    /// <summary>B: brush on/off (Foto only).</summary>
    [RelayCommand]
    private void ToggleBrush()
    {
        if (!IsPhotoWorkspace || SelectedFrame is null) return;
        Tool = Tool == ToolMode.Brush ? ToolMode.None : ToolMode.Brush;
    }

    partial void OnBrushEraseChanged(bool value)
    {
        OnPropertyChanged(nameof(IsEraserMode));
        OnPropertyChanged(nameof(IsPaintMode));
        OnPropertyChanged(nameof(ToolHint));
    }

    private void UpdateLayer(Func<AdjustmentLayer, AdjustmentLayer> change, bool render = true)
    {
        if (_suppressSettingSync || SelectedLayer is not { } layer) return;
        int index = SelectedLayerIndex;
        var updated = change(layer);
        if (updated == layer) return;
        UpdateSettings(s => (s with { Layers = (s.Layers ?? LayerStack.Empty).With(index, updated) }).WithEnabled(Adjustment.LayersGroup, true));
        LayerItems[index + 1].Load(updated);
        OnPropertyChanged(nameof(CanUndoStroke));
        RefreshGradients();
    }

    partial void OnLayerNameChanged(string value) => UpdateLayer(l => l with { Name = string.IsNullOrWhiteSpace(value) ? l.Name : value.Trim() });
    partial void OnLayerOpacityChanged(double value) => UpdateLayer(l => l with { Opacity = value });
    partial void OnLayerExposureChanged(double value) => UpdateLayer(l => l with { Exposure = value });
    partial void OnLayerContrastChanged(double value) => UpdateLayer(l => l with { Contrast = value });
    partial void OnLayerHighlightsChanged(double value) => UpdateLayer(l => l with { Highlights = value });
    partial void OnLayerShadowsChanged(double value) => UpdateLayer(l => l with { Shadows = value });
    partial void OnLayerTemperatureChanged(double value) => UpdateLayer(l => l with { Temperature = value });
    partial void OnLayerTintChanged(double value) => UpdateLayer(l => l with { Tint = value });
    partial void OnLayerSaturationChanged(double value) => UpdateLayer(l => l with { Saturation = value });

    private void LoadLayerIntoView()
    {
        var layer = SelectedLayer ?? new AdjustmentLayer { Name = "" };
        bool was = _suppressSettingSync;
        _suppressSettingSync = true;
        try
        {
            LayerName = layer.Name;
            LayerOpacity = layer.Opacity;
            LayerExposure = layer.Exposure;
            LayerContrast = layer.Contrast;
            LayerHighlights = layer.Highlights;
            LayerShadows = layer.Shadows;
            LayerTemperature = layer.Temperature;
            LayerTint = layer.Tint;
            LayerSaturation = layer.Saturation;
        }
        finally { _suppressSettingSync = was; }
        OnPropertyChanged(nameof(CanUndoStroke));
        SelectLastGradient();
    }

    /// <summary>Called from <see cref="LoadSettingsIntoView"/>: rebuilds the layer list for the shown frame.</summary>
    private void LoadLayersIntoView(ConversionSettings s)
    {
        var layers = s.Layers ?? LayerStack.Empty;
        int keep = SelectedLayerRow;
        if (LayerItems.Count == 0) LayerItems.Add(new LayerItem("Bakgrund", true, isBackground: true));
        while (LayerItems.Count > layers.Count + 1) LayerItems.RemoveAt(LayerItems.Count - 1);
        for (int i = 0; i < layers.Count; i++)
        {
            if (i + 1 < LayerItems.Count) LayerItems[i + 1].Load(layers[i]);
            else
            {
                var item = new LayerItem(layers[i].Name, layers[i].Enabled, isBackground: false, OnLayerItemEnabledChanged);
                item.Load(layers[i]);
                LayerItems.Add(item);
            }
        }
        SelectedLayerRow = Math.Clamp(keep, 0, layers.Count);
        OnPropertyChanged(nameof(HasLayers));
        OnPropertyChanged(nameof(HasSelectedLayer));
        LoadLayerIntoView();
    }

    private void OnLayerItemEnabledChanged(LayerItem item, bool enabled)
    {
        int index = LayerItems.IndexOf(item) - 1;
        if (index < 0 || index >= Layers.Count || SelectedFrame is null) return;
        var layer = Layers[index] with { Enabled = enabled };
        UpdateSettings(s => (s with { Layers = (s.Layers ?? LayerStack.Empty).With(index, layer) }).WithEnabled(Adjustment.LayersGroup, true));
    }

    /// <summary>Adds an empty layer (nothing painted yet) above the others and selects it with the brush
    /// (or keeps the gradient tool if that is in use).</summary>
    [RelayCommand]
    private void AddLayer()
    {
        if (SelectedFrame is null) return;
        var name = NextLayerName();
        var layer = new AdjustmentLayer { Name = name };
        UpdateSettings(s => (s with { Layers = (s.Layers ?? LayerStack.Empty).Add(layer) }).WithEnabled(Adjustment.LayersGroup, true));
        var item = new LayerItem(name, true, isBackground: false, OnLayerItemEnabledChanged);
        item.Load(layer);
        LayerItems.Add(item);
        OnPropertyChanged(nameof(HasLayers));
        SelectedLayerRow = LayerItems.Count - 1;
        BrushErase = false;
        if (!Tool.IsGradient()) Tool = ToolMode.Brush;
    }

    private string NextLayerName()
    {
        for (int n = Layers.Count + 1; ; n++)
        {
            var name = $"Lager {n}";
            if (Layers.Layers.All(l => l.Name != name)) return name;
        }
    }

    [RelayCommand]
    private void RemoveLayer()
    {
        int index = SelectedLayerIndex;
        if (index < 0) return;
        UpdateSettings(s => s with { Layers = (s.Layers ?? LayerStack.Empty).RemoveAt(index) });
        LayerItems.RemoveAt(index + 1);
        OnPropertyChanged(nameof(HasLayers));
        SelectedLayerRow = Math.Min(index + 1, LayerItems.Count - 1);
        LoadLayerIntoView();
    }

    [RelayCommand]
    private void ResetLayerAdjustments() => UpdateLayer(l => new AdjustmentLayer { Name = l.Name, Enabled = l.Enabled, Mask = l.Mask });

    [RelayCommand]
    private void ResetLayerSetting(string? name)
    {
        var d = new AdjustmentLayer();
        switch (name)
        {
            case nameof(LayerOpacity): LayerOpacity = d.Opacity; break;
            case nameof(LayerExposure): LayerExposure = d.Exposure; break;
            case nameof(LayerContrast): LayerContrast = d.Contrast; break;
            case nameof(LayerHighlights): LayerHighlights = d.Highlights; break;
            case nameof(LayerShadows): LayerShadows = d.Shadows; break;
            case nameof(LayerTemperature): LayerTemperature = d.Temperature; break;
            case nameof(LayerTint): LayerTint = d.Tint; break;
            case nameof(LayerSaturation): LayerSaturation = d.Saturation; break;
        }
    }

    /// <summary>Mask covers the whole image (then erase where the adjustment should not act).</summary>
    [RelayCommand]
    private void FillMask() => UpdateLayer(l => l with { Mask = LayerMask.Full });

    [RelayCommand]
    private void ClearMask() => UpdateLayer(l => l with { Mask = LayerMask.Empty });

    [RelayCommand]
    private void InvertMask() => UpdateLayer(l => l with { Mask = new LayerMask { Filled = l.Mask.Filled, Inverted = !l.Mask.Inverted, Strokes = l.Mask.Strokes } });

    public bool CanUndoStroke => SelectedLayer?.Mask.Strokes.Count > 0;

    /// <summary>Removes the last added brush stroke or gradient of the selected layer (Ctrl+Z).</summary>
    [RelayCommand]
    private void UndoStroke()
    {
        if (SelectedLayer is not { Mask.Strokes.Count: > 0 } layer) return;
        var mask = layer.Mask;
        UpdateLayer(l => l with { Mask = new LayerMask { Filled = mask.Filled, Inverted = mask.Inverted, Strokes = [.. mask.Strokes.Take(mask.Strokes.Count - 1)] } });
        SelectLastGradient();
    }

    [RelayCommand]
    private void BrushBigger() => BrushSize *= 1.25;

    [RelayCommand]
    private void BrushSmaller() => BrushSize /= 1.25;

    [RelayCommand]
    private void ToggleLayerMask()
    {
        if (HasSelectedLayer) ShowLayerMask = !ShowLayerMask;
    }

    // --- Painting ---
    private BrushStroke? _stroke;
    private (double X, double Y) _brushPoint;   // last point, normalized oriented coordinates

    /// <summary>The part of the picture (normalized, oriented) a brush segment from (x0, y0) to (x1, y1) can touch.</summary>
    private NormalizedRect BrushArea(double x0, double y0, double x1, double y1, double size)
    {
        double w = Math.Max(1, Preview?.PixelSize.Width ?? 1), h = Math.Max(1, Preview?.PixelSize.Height ?? 1);
        double longEdge = Math.Max(w, h);
        double rx = size * longEdge / w + 2 / w, ry = size * longEdge / h + 2 / h;
        return NormalizedRect.FromPoints(Math.Min(x0, x1) - rx, Math.Min(y0, y1) - ry, Math.Max(x0, x1) + rx, Math.Max(y0, y1) + ry);
    }

    /// <summary>Painting on the background goes to the top layer, or starts a new one.</summary>
    private void EnsureLayer()
    {
        if (SelectedLayerIndex >= 0) return;
        if (Layers.Count > 0) SelectedLayerRow = LayerItems.Count - 1;
        else AddLayer();
    }

    /// <summary>Brush input from the preview: starts, extends or ends a stroke on the selected layer.</summary>
    [RelayCommand]
    private void Paint(BrushInput? input)
    {
        if (input is null || SelectedFrame is null) return;
        var settings = CurrentSettings;
        var (sx, sy) = LayerMask.OrientedToSource(input.X, input.Y, settings.Rotation, settings.FlipHorizontal);

        switch (input.Phase)
        {
            case BrushPhase.Begin:
                EnsureLayer();
                _stroke = new BrushStroke
                {
                    Erase = BrushErase != input.Erase,
                    Size = BrushSize,
                    Hardness = BrushHardness,
                    Flow = BrushFlow,
                    Points = [sx, sy],
                };
                _brushPoint = (input.X, input.Y);
                _paintDirty = BrushArea(input.X, input.Y, input.X, input.Y, _stroke.Size);
                UpdateLayer(l => l with { Mask = l.Mask.WithStroke(_stroke) });
                _paintDirty = null;
                break;

            case BrushPhase.Move when _stroke is not null:
                // Skip points closer than a fifth of the brush radius: the path is drawn as straight segments
                // between them (exact capsules), so this only costs smoothness on tight curves.
                var p = _stroke.Points;
                double dx = sx - p[^2], dy = sy - p[^1];
                if (Math.Sqrt(dx * dx + dy * dy) < _stroke.Size * 0.2) return;
                _stroke = new BrushStroke
                {
                    Erase = _stroke.Erase, Size = _stroke.Size, Hardness = _stroke.Hardness, Flow = _stroke.Flow,
                    Points = [.. p, sx, sy],
                };
                // Only the new segment changes the picture.
                _paintDirty = BrushArea(_brushPoint.X, _brushPoint.Y, input.X, input.Y, _stroke.Size);
                _brushPoint = (input.X, input.Y);
                UpdateLayer(l => l with { Mask = l.Mask.WithLastStroke(_stroke) });
                _paintDirty = null;
                break;

            case BrushPhase.End:
                if (_stroke is null) return;
                _stroke = null;
                // Now the thumbnail and the scopes.
                RequestRender();
                break;
        }
    }
}
