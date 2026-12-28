namespace NegativePro.App.ViewModels;

public enum ToolMode
{
    None,
    Crop,
    FilmBase,
    GreyPoint,
    ColorChecker,
    /// <summary>Foto: pick a colour in the image to create a selective colour range.</summary>
    ColourPick,
    /// <summary>Foto: paint (or erase) the mask of the selected adjustment layer.</summary>
    Brush,
    /// <summary>Foto: draw (or adjust) a gradient in the mask of the selected adjustment layer.</summary>
    LinearGradient,
    RadialGradient,
    EllipticalGradient,
}

public static class ToolModeExtensions
{
    public static bool IsGradient(this ToolMode tool) =>
        tool is ToolMode.LinearGradient or ToolMode.RadialGradient or ToolMode.EllipticalGradient;
}
