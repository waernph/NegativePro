namespace NegativePro.App.ViewModels;

/// <summary>The two parts of the app, each with its own catalog.</summary>
public enum Workspace
{
    /// <summary>Film negatives (and slides) photographed or scanned: converted to positives.</summary>
    Negative,
    /// <summary>Ordinary digital photos: classic photo correction.</summary>
    Photo,
}
