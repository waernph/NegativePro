using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegativePro.Core.Imaging;
using NegativePro.Core.Processing;
using PixelRect = NegativePro.Core.Imaging.PixelRect;

namespace NegativePro.App.ViewModels;

/// <summary>One selected colour range, shown as a swatch in the selective colour panel.</summary>
public partial class ColorRangeItem : ObservableObject
{
    public ColorRangeItem(ColorRange range) => Update(range);

    [ObservableProperty] public partial IBrush Swatch { get; set; } = Brushes.Gray;
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial bool IsAdjusted { get; set; }

    internal void Update(ColorRange range)
    {
        var (r, g, b) = ColorGrading.HslToRgb(range.Hue, 0.8, 0.5);
        Swatch = new SolidColorBrush(Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255)));
        Name = $"{MainViewModel.HueName(range.Hue)} ({range.Hue:0}°)";
        IsAdjusted = !range.IsNeutral;
    }
}

/// <summary>
/// Colour grading in the Foto workspace: three colour wheels (shadows, midtones, highlights) and selective
/// colour, i.e. hue ranges picked in the image or from presets, each with its own hue/saturation/lightness.
/// </summary>
public partial class MainViewModel
{
    // --- Colour balance (three wheels) ---
    [ObservableProperty] public partial double ShadowsHue { get; set; }
    [ObservableProperty] public partial double ShadowsAmount { get; set; }
    [ObservableProperty] public partial double ShadowsLightness { get; set; }
    [ObservableProperty] public partial double MidtonesHue { get; set; }
    [ObservableProperty] public partial double MidtonesAmount { get; set; }
    [ObservableProperty] public partial double MidtonesLightness { get; set; }
    [ObservableProperty] public partial double HighlightsHue { get; set; }
    [ObservableProperty] public partial double HighlightsAmount { get; set; }
    [ObservableProperty] public partial double HighlightsLightness { get; set; }

    public bool ColourBalanceOn { get => IsOn(Adjustment.ColourBalanceGroup); set => SetOn(Adjustment.ColourBalanceGroup, value); }
    public bool SelectiveColourOn { get => IsOn(Adjustment.SelectiveColourGroup); set => SetOn(Adjustment.SelectiveColourGroup, value); }

    private void UpdateWheel(int zone, Func<ColorWheel, ColorWheel> change) => UpdateSettings(s =>
    {
        var balance = s.ColourBalance ?? ColorBalance.Neutral;
        return (s with { ColourBalance = balance.With(zone, change(balance[zone])) }).WithEnabled(Adjustment.ColourBalanceGroup, true);
    });

    partial void OnShadowsHueChanged(double value) => UpdateWheel(0, w => w with { Hue = value });
    partial void OnShadowsAmountChanged(double value) => UpdateWheel(0, w => w with { Amount = value });
    partial void OnShadowsLightnessChanged(double value) => UpdateWheel(0, w => w with { Lightness = value });
    partial void OnMidtonesHueChanged(double value) => UpdateWheel(1, w => w with { Hue = value });
    partial void OnMidtonesAmountChanged(double value) => UpdateWheel(1, w => w with { Amount = value });
    partial void OnMidtonesLightnessChanged(double value) => UpdateWheel(1, w => w with { Lightness = value });
    partial void OnHighlightsHueChanged(double value) => UpdateWheel(2, w => w with { Hue = value });
    partial void OnHighlightsAmountChanged(double value) => UpdateWheel(2, w => w with { Amount = value });
    partial void OnHighlightsLightnessChanged(double value) => UpdateWheel(2, w => w with { Lightness = value });

    /// <summary>Resets one wheel: "Shadows", "Midtones" or "Highlights".</summary>
    [RelayCommand]
    private void ResetWheel(string? zone)
    {
        int z = zone switch { "Shadows" => 0, "Midtones" => 1, _ => 2 };
        var balance = CurrentSettings.ColourBalance ?? ColorBalance.Neutral;
        SetSettings(CurrentSettings with { ColourBalance = balance.With(z, ColorWheel.Neutral) });
    }

    [RelayCommand]
    private void ResetColourBalance() => SetSettings(CurrentSettings with { ColourBalance = ColorBalance.Neutral });

    // --- Selective colour ---

    /// <summary>The ranges of the selected image, in order.</summary>
    public ObservableCollection<ColorRangeItem> ColourRanges { get; } = [];

    [ObservableProperty] public partial int SelectedRangeIndex { get; set; } = -1;
    [ObservableProperty] public partial double RangeHue { get; set; }
    [ObservableProperty] public partial double RangeWidth { get; set; } = 30;
    [ObservableProperty] public partial double RangeSmoothness { get; set; } = 30;
    [ObservableProperty] public partial double RangeHueShift { get; set; }
    [ObservableProperty] public partial double RangeSaturation { get; set; }
    [ObservableProperty] public partial double RangeLightness { get; set; }

    /// <summary>Preview the selected range: the pixels it affects in colour, all others grey.</summary>
    [ObservableProperty] public partial bool ShowRangeMask { get; set; }

    public bool HasColourRanges => ColourRanges.Count > 0;
    public bool HasSelectedRange => SelectedRangeIndex >= 0 && SelectedRangeIndex < ColourRanges.Count;
    public string SelectedRangeName => HasSelectedRange ? ColourRanges[SelectedRangeIndex].Name : "";

    public bool IsColourPickTool { get => Tool == ToolMode.ColourPick; set => Tool = value ? ToolMode.ColourPick : ToolMode.None; }

    /// <summary>Presets for the swatch buttons: hue in degrees.</summary>
    public IReadOnlyList<HuePreset> HuePresets { get; } =
    [
        new("Röd", 0), new("Orange", 30), new("Gul", 58), new("Grön", 120),
        new("Cyan", 185), new("Blå", 225), new("Lila", 275), new("Magenta", 320),
    ];

    public sealed record HuePreset(string Name, double Hue)
    {
        public IBrush Swatch { get; } = CreateSwatch(Hue);
        public string Parameter => Hue.ToString(CultureInfo.InvariantCulture);

        private static IBrush CreateSwatch(double hue)
        {
            var (r, g, b) = ColorGrading.HslToRgb(hue, 0.8, 0.5);
            return new SolidColorBrush(Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255)));
        }
    }

    internal static string HueName(double hue)
    {
        hue = ((hue % 360) + 360) % 360;
        return hue switch
        {
            < 15 or >= 345 => "Röd",
            < 45 => "Orange",
            < 75 => "Gul",
            < 160 => "Grön",
            < 200 => "Cyan",
            < 255 => "Blå",
            < 295 => "Lila",
            _ => "Magenta",
        };
    }

    private IReadOnlyList<ColorRange> Ranges => (CurrentSettings.SelectiveColour ?? ColorRangeSet.Empty).Ranges;

    private ColorRange? SelectedRange => HasSelectedRange && SelectedRangeIndex < Ranges.Count ? Ranges[SelectedRangeIndex] : null;

    partial void OnSelectedRangeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(HasSelectedRange));
        OnPropertyChanged(nameof(SelectedRangeName));
        LoadRangeIntoView();
        if (ShowRangeMask) RequestRender();
    }

    partial void OnShowRangeMaskChanged(bool value) => RequestRender();

    private void UpdateRange(Func<ColorRange, ColorRange> change)
    {
        if (_suppressSettingSync || SelectedRange is not { } range) return;
        int index = SelectedRangeIndex;
        var updated = change(range);
        var list = Ranges.ToList();
        list[index] = updated;
        UpdateSettings(s => (s with { SelectiveColour = new ColorRangeSet(list) }).WithEnabled(Adjustment.SelectiveColourGroup, true));
        ColourRanges[index].Update(updated);
        OnPropertyChanged(nameof(SelectedRangeName));
    }

    partial void OnRangeHueChanged(double value) => UpdateRange(r => r with { Hue = value });
    partial void OnRangeWidthChanged(double value) => UpdateRange(r => r with { Width = value });
    partial void OnRangeSmoothnessChanged(double value) => UpdateRange(r => r with { Smoothness = value });
    partial void OnRangeHueShiftChanged(double value) => UpdateRange(r => r with { HueShift = value });
    partial void OnRangeSaturationChanged(double value) => UpdateRange(r => r with { Saturation = value });
    partial void OnRangeLightnessChanged(double value) => UpdateRange(r => r with { Lightness = value });

    private void LoadRangeIntoView()
    {
        var range = SelectedRange ?? new ColorRange();
        bool was = _suppressSettingSync;
        _suppressSettingSync = true;
        try
        {
            RangeHue = range.Hue;
            RangeWidth = range.Width;
            RangeSmoothness = range.Smoothness;
            RangeHueShift = range.HueShift;
            RangeSaturation = range.Saturation;
            RangeLightness = range.Lightness;
        }
        finally { _suppressSettingSync = was; }
    }

    /// <summary>Called from <see cref="LoadSettingsIntoView"/> (setting sync is already suppressed).</summary>
    private void LoadGradingIntoView(ConversionSettings s)
    {
        var balance = s.ColourBalance ?? ColorBalance.Neutral;
        ShadowsHue = balance.Shadows.Hue; ShadowsAmount = balance.Shadows.Amount; ShadowsLightness = balance.Shadows.Lightness;
        MidtonesHue = balance.Midtones.Hue; MidtonesAmount = balance.Midtones.Amount; MidtonesLightness = balance.Midtones.Lightness;
        HighlightsHue = balance.Highlights.Hue; HighlightsAmount = balance.Highlights.Amount; HighlightsLightness = balance.Highlights.Lightness;

        var ranges = (s.SelectiveColour ?? ColorRangeSet.Empty).Ranges;
        int keep = SelectedRangeIndex;
        if (ranges.Count == ColourRanges.Count)
        {
            for (int i = 0; i < ranges.Count; i++) ColourRanges[i].Update(ranges[i]);
        }
        else
        {
            ColourRanges.Clear();
            foreach (var r in ranges) ColourRanges.Add(new ColorRangeItem(r));
        }
        SelectedRangeIndex = ranges.Count == 0 ? -1 : Math.Clamp(keep, 0, ranges.Count - 1);
        OnPropertyChanged(nameof(HasColourRanges));
        OnPropertyChanged(nameof(HasSelectedRange));
        OnPropertyChanged(nameof(SelectedRangeName));
        LoadRangeIntoView();
        if (ranges.Count == 0) ShowRangeMask = false;
    }

    private void AddRange(ColorRange range, string status)
    {
        if (SelectedFrame is null) return;
        var list = Ranges.ToList();
        list.Add(range);
        SetSettings((CurrentSettings with { SelectiveColour = new ColorRangeSet(list) }).WithEnabled(Adjustment.SelectiveColourGroup, true));
        SelectedRangeIndex = list.Count - 1;
        Status = status;
    }

    /// <summary>Adds a range around a preset hue (the parameter, in degrees).</summary>
    [RelayCommand]
    private void AddPresetRange(string? hue)
    {
        if (!double.TryParse(hue, NumberStyles.Float, CultureInfo.InvariantCulture, out var h)) return;
        AddRange(new ColorRange { Hue = h }, $"Färgområde {HueName(h)} tillagt – justera nyans, mättnad och ljushet.");
    }

    [RelayCommand]
    private void RemoveRange()
    {
        if (SelectedRange is null) return;
        int index = SelectedRangeIndex;
        var list = Ranges.ToList();
        list.RemoveAt(index);
        SelectedRangeIndex = Math.Min(index, list.Count - 1);
        SetSettings(CurrentSettings with { SelectiveColour = new ColorRangeSet(list) });
    }

    [RelayCommand]
    private void ResetRange() => UpdateRange(r => r with { HueShift = 0, Saturation = 0, Lightness = 0 });

    /// <summary>Colour picker: average colour of the area, as rendered without selective colour.</summary>
    private void PickColourRange(NormalizedRect rect)
    {
        if (_oriented is not { } image || _levels is not { } levels) return;
        var settings = CurrentSettings with { SelectiveColour = [], MaskRange = null, GrainAmount = 0 };
        var px = rect.ToPixels(image.Width, image.Height);
        if (px.Width <= 0 || px.Height <= 0) return;
        var buffer = new byte[px.Width * px.Height * 4];
        new NegativeRenderer(image.Transfer, levels, settings).RenderBgra(image, px, buffer, px.Width * 4);
        double r = 0, g = 0, b = 0;
        int n = px.Width * px.Height;
        for (int i = 0; i < buffer.Length; i += 4) { b += buffer[i]; g += buffer[i + 1]; r += buffer[i + 2]; }
        var (hue, sat, _) = ColorGrading.RgbToHsl(r / n / 255, g / n / 255, b / n / 255);
        if (sat < 0.08)
        {
            Status = "Området är nästan grått – välj en tydligare färg för att skapa ett färgområde.";
            return;
        }
        hue = Math.Round(hue);
        AddRange(new ColorRange { Hue = hue }, $"Färgområde {HueName(hue)} ({hue:0}°) valt i bilden.");
    }
}
