using NegativePro.Core.Imaging;

namespace NegativePro.App.ViewModels;

/// <summary>The part of the image that is on screen when zoomed in, and its size in device pixels.</summary>
public sealed record ViewportRequest(NormalizedRect Visible, int DeviceWidth, int DeviceHeight);

/// <summary>Where the loupe is (normalized image coordinates) and how many device pixels wide it is.</summary>
public sealed record LoupeRequest(double X, double Y, int DeviceSize);
