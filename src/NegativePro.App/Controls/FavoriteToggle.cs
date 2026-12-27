using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace NegativePro.App.Controls;

/// <summary>A heart button: checked = favourite. Uses the same plain template as <see cref="EyeToggle"/>.</summary>
public class FavoriteToggle : ToggleButton
{
    // Material Design Icons "heart" / "heart-outline" (Apache 2.0).
    private static readonly Geometry Heart = Geometry.Parse(
        "M12,21.35L10.55,20.03C5.4,15.36 2,12.27 2,8.5C2,5.41 4.42,3 7.5,3C9.24,3 10.91,3.81 12,5.08C13.09,3.81 14.76,3 16.5,3C19.58,3 22,5.41 22,8.5C22,12.27 18.6,15.36 13.45,20.03L12,21.35Z");
    private static readonly Geometry HeartOutline = Geometry.Parse(
        "M12.1,18.55L12,18.65L11.89,18.55C7.14,14.24 4,11.39 4,8.5C4,6.5 5.5,5 7.5,5C9.04,5 10.54,6 11.07,7.36H12.93C13.46,6 14.96,5 16.5,5C18.5,5 20,6.5 20,8.5C20,11.39 16.86,14.24 12.1,18.55M16.5,3C14.76,3 13.09,3.81 12,5.08C10.91,3.81 9.24,3 7.5,3C4.42,3 2,5.41 2,8.5C2,12.27 5.4,15.36 10.55,20.03L12,21.35L13.45,20.03C18.6,15.36 22,12.27 22,8.5C22,5.41 19.58,3 16.5,3Z");
    private static readonly IBrush Red = new SolidColorBrush(Color.FromRgb(0xF0, 0x4A, 0x5A));
    private static readonly IBrush Dim = new SolidColorBrush(Color.FromArgb(110, 255, 255, 255));

    private readonly PathIcon _icon = new() { Width = 14, Height = 14 };

    public FavoriteToggle()
    {
        Content = _icon;
        Update();
    }

    public double IconSize
    {
        get => _icon.Width;
        set { _icon.Width = value; _icon.Height = value; }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsCheckedProperty) Update();
    }

    private void Update()
    {
        bool on = IsChecked == true;
        _icon.Data = on ? Heart : HeartOutline;
        _icon.Foreground = on ? Red : Dim;
        ToolTip.SetTip(this, on ? "Favorit (F) – klicka för att ta bort" : "Markera som favorit (F)");
    }
}
