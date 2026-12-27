using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NegativePro.Core.Imaging;
using PixelRect = NegativePro.Core.Imaging.PixelRect;
using NegativePro.Core.Processing;

namespace NegativePro.App.ViewModels;

/// <summary>Zoom detail layer and loupe: both render from the full-resolution image of the current frame.</summary>
public partial class MainViewModel
{
    /// <summary>What zoom and loupe render from; replaced as a unit after every preview render.</summary>
    /// <summary>Settings and Levels are null for the "original" view.</summary>
    private sealed record DetailSource(NegativeRenderer Renderer, RgbImage16 Preview, RgbImage16? Full,
                                       ConversionSettings? Settings, FilmLevels? Levels);

    // Zoom detail while painting: keep the cut-out, its background and its pixels, and redo only around the brush.
    private readonly LayeredRender _detailLayers = new();
    private NormalizedRect? _detailDirty;
    private bool _detailFullNeeded = true;
    private (RgbImage16 Full, ViewportRequest Request, RgbImage16 Region, NormalizedRect Rect)? _detailRegion;
    private byte[] _detailBuffer = [];
    private bool _detailBufferHoldsComposite;

    private DetailSource? _detailSource;
    private ViewportRequest? _viewport;
    private LoupeRequest? _loupeRequest;
    private bool _detailRunning, _detailPending;
    private byte[] _loupeBuffer = [];

    public IReadOnlyList<string> LoupeZooms { get; } = ["100 %", "200 %", "400 %"];

    [ObservableProperty] public partial Bitmap? Detail { get; set; }
    [ObservableProperty] public partial NormalizedRect DetailRect { get; set; }
    [ObservableProperty] public partial PixelSize FullPixelSize { get; set; }
    [ObservableProperty] public partial WriteableBitmap? Loupe { get; set; }
    [ObservableProperty] public partial int LoupeVersion { get; set; }
    [ObservableProperty] public partial bool LoupeEnabled { get; set; }
    [ObservableProperty] public partial int LoupeZoomIndex { get; set; } = 1;

    private double LoupeMagnification => LoupeZoomIndex switch { 0 => 1, 2 => 4, _ => 2 };

    partial void OnLoupeEnabledChanged(bool value) => UpdateLoupe();
    partial void OnLoupeZoomIndexChanged(int value) => UpdateLoupe();

    [RelayCommand]
    private void ToggleLoupe() => LoupeEnabled = !LoupeEnabled;

    private void ResetDetail()
    {
        _detailSource = null;
        Detail = null;
        Loupe = null;
        FullPixelSize = default;
    }

    private void PublishDetailSource(DetailSource source, NormalizedRect? dirty = null)
    {
        if (dirty is { } d && !_detailFullNeeded) _detailDirty = LayeredRender.Union(_detailDirty, d);
        else _detailFullNeeded = true;
        _detailSource = source;
        var img = source.Full ?? source.Preview;
        FullPixelSize = new PixelSize(img.Width, img.Height);
        RenderDetail();
        UpdateLoupe();
    }

    #region Zoom detail

    [RelayCommand]
    private void RequestViewport(ViewportRequest? request)
    {
        _viewport = request;
        if (request is null)
        {
            Detail = null;
            return;
        }
        RenderDetail();
    }

    /// <summary>Renders the visible part of the full-resolution image. Coalesces requests while panning.</summary>
    private async void RenderDetail()
    {
        if (_detailRunning)
        {
            _detailPending = true;
            return;
        }

        _detailRunning = true;
        try
        {
            do
            {
                _detailPending = false;
                var source = _detailSource;
                var request = _viewport;
                if (source?.Full is not { } full || request is null) break;
                NormalizedRect? dirty = _detailFullNeeded ? null : _detailDirty;
                _detailFullNeeded = false;
                _detailDirty = null;

                var (bitmap, rect) = await Task.Run(() => RenderRegion(source, full, request, dirty));
                if (source != _detailSource || request != _viewport) continue;
                Detail = bitmap;
                DetailRect = rect;
            } while (_detailPending);
        }
        catch (Exception ex)
        {
            Status = $"Fel vid zoomrendering: {ex.Message}";
        }
        finally
        {
            _detailRunning = false;
        }
    }

    /// <summary>Runs on a worker thread; only one detail render runs at a time.</summary>
    private (WriteableBitmap, NormalizedRect) RenderRegion(DetailSource source, RgbImage16 full, ViewportRequest request, NormalizedRect? dirty)
    {
        RgbImage16 region;
        NormalizedRect rect;
        if (_detailRegion is { } cached && ReferenceEquals(cached.Full, full) && cached.Request == request)
        {
            (region, rect) = (cached.Region, cached.Rect);
        }
        else
        {
            // Pad a little so small pans don't reveal the blurrier preview at the edges.
            var visible = request.Visible;
            double padX = visible.Width * 0.1, padY = visible.Height * 0.1;
            var padded = NormalizedRect.FromPoints(visible.X - padX, visible.Y - padY,
                visible.X + visible.Width + padX, visible.Y + visible.Height + padY);
            var px = padded.ToPixels(full.Width, full.Height);

            region = full.Crop(px);
            // No point rendering far more pixels than the screen shows.
            int maxEdge = (int)(Math.Max(request.DeviceWidth, request.DeviceHeight) * 1.2 * 1.25);
            region = region.Downscale(Math.Max(maxEdge, 64));
            rect = new NormalizedRect((double)px.X / full.Width, (double)px.Y / full.Height,
                (double)px.Width / full.Width, (double)px.Height / full.Height);
            _detailRegion = (full, request, region, rect);
            _detailBufferHoldsComposite = false;
        }

        int size = region.Width * region.Height * 4;
        if (_detailBuffer.Length != size) { _detailBuffer = new byte[size]; _detailBufferHoldsComposite = false; }
        var area = new PixelRect(0, 0, region.Width, region.Height);
        if (source.Settings is { } settings && source.Levels is { } levels)
        {
            _detailLayers.Render(region, area, levels, settings, _detailBuffer, region.Width * 4, _detailBufferHoldsComposite ? dirty : null);
            _detailBufferHoldsComposite = true;
        }
        else
        {
            source.Renderer.RenderBgra(region, area, _detailBuffer, region.Width * 4);
            _detailBufferHoldsComposite = false;
        }
        return (CreateBitmap(region.Width, region.Height, _detailBuffer), rect);
    }

    #endregion

    #region Loupe

    [RelayCommand]
    private void RequestLoupe(LoupeRequest? request)
    {
        _loupeRequest = request;
        UpdateLoupe();
    }

    /// <summary>Renders the small loupe region synchronously: it is only a few tens of thousands of pixels.</summary>
    private void UpdateLoupe()
    {
        if (!LoupeEnabled || _loupeRequest is not { } request || _detailSource is not { } source) return;

        // Full resolution if loaded; until then the preview (magnified) so the loupe still works.
        var image = source.Full ?? source.Preview;
        int n = Math.Max(8, (int)Math.Round(request.DeviceSize / LoupeMagnification));
        int x0 = (int)Math.Round(request.X * image.Width) - n / 2;
        int y0 = (int)Math.Round(request.Y * image.Height) - n / 2;

        int ix = Math.Max(0, x0), iy = Math.Max(0, y0);
        int iw = Math.Min(image.Width, x0 + n) - ix, ih = Math.Min(image.Height, y0 + n) - iy;

        if (_loupeBuffer.Length != n * n * 4) _loupeBuffer = new byte[n * n * 4];
        Array.Fill(_loupeBuffer, (byte)24);
        if (iw > 0 && ih > 0)
            source.Renderer.RenderBgra(image, new PixelRect(ix, iy, iw, ih), _loupeBuffer, n * 4, ix - x0, iy - y0);

        if (Loupe is null || Loupe.PixelSize.Width != n)
            Loupe = CreateBitmap(n, n, _loupeBuffer);
        else
            CopyInto(Loupe, _loupeBuffer, n, n);
        LoupeVersion++;
    }

    #endregion
}
