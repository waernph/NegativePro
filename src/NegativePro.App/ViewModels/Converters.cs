using System;
using Avalonia.Data.Converters;

namespace NegativePro.App.ViewModels;

public static class Converters
{
    /// <summary>Reset dot: clearly visible when the value differs from the default (the parameter), faint otherwise.</summary>
    public static readonly IValueConverter ChangedOpacity = new FuncValueConverter<double, string?, double>((value, def) =>
        Math.Abs(value - double.Parse(def ?? "0", System.Globalization.CultureInfo.InvariantCulture)) > 1e-6 ? 0.9 : 0.25);

    /// <summary>Dims the thumbnail of a frame whose file can't be found.</summary>
    public static readonly IValueConverter MissingOpacity =
        new FuncValueConverter<bool, double>(missing => missing ? 0.35 : 1.0);
}
