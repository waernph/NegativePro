using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NegativePro.App.ViewModels;

namespace NegativePro.App.Views;

/// <summary>One workspace (Negativ or Foto): toolbar, film strip, preview and adjustments.</summary>
public partial class WorkspaceView : UserControl
{
    public WorkspaceView()
    {
        InitializeComponent();
        FrameList.AddHandler(PointerWheelChangedEvent, OnFrameListWheel, RoutingStrategies.Tunnel);
        // Keys typed into a text box (layer name) must not reach the window's single-key shortcuts.
        AddHandler(KeyDownEvent, (_, e) => { if (e.Source is TextBox) e.Handled = true; }, RoutingStrategies.Bubble, handledEventsToo: true);
        AttachGrip(StripGrip, vm => vm.StripWidth, (vm, w) => vm.StripWidth = w, +1, vm => vm.ResetStripWidth());
        AttachGrip(PanelGrip, vm => vm.PanelWidth, (vm, w) => vm.PanelWidth = w, -1, vm => vm.ResetPanelWidth());
    }

    /// <summary>
    /// Lets <paramref name="grip"/> resize a side panel: dragging changes the width by the pointer's horizontal
    /// movement (<paramref name="direction"/> −1 for a panel on the right), a double-click restores the default.
    /// </summary>
    private void AttachGrip(Border grip, Func<MainViewModel, double> get, Action<MainViewModel, double> set,
                            int direction, Action<MainViewModel> reset)
    {
        double startX = 0, startWidth = 0;
        bool dragging = false;
        grip.PointerPressed += (_, e) =>
        {
            if (DataContext is not MainViewModel vm || !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2) { reset(vm); e.Handled = true; return; }
            dragging = true;
            startX = e.GetPosition(this).X;
            startWidth = get(vm);
            e.Pointer.Capture(grip);
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (!dragging || DataContext is not MainViewModel vm) return;
            set(vm, startWidth + direction * (e.GetPosition(this).X - startX));
        };
        grip.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            e.Pointer.Capture(null);
        };
        grip.PointerCaptureLost += (_, _) => dragging = false;
    }

    public void ZoomToFit() => PreviewCanvas.ZoomToFit();

    public void ZoomToActualPixels() => PreviewCanvas.ZoomToActualPixels();

    public void ZoomBy(double factor) => PreviewCanvas.ZoomBy(factor);

    /// <summary>Ctrl + scroll wheel over the film strip changes the thumbnail size.</summary>
    private void OnFrameListWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || DataContext is not MainViewModel vm) return;
        vm.ThumbnailHeight += Math.Sign(e.Delta.Y) * 15;
        e.Handled = true;
    }

    private void OnZoomFit(object? sender, RoutedEventArgs e) => ZoomToFit();

    private void OnZoomActual(object? sender, RoutedEventArgs e) => ZoomToActualPixels();
}
