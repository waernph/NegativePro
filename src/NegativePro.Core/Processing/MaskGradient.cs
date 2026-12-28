namespace NegativePro.Core.Processing;

/// <summary>What one step of a layer mask draws.</summary>
public enum MaskShape
{
    /// <summary>A painted path.</summary>
    Brush,
    /// <summary>Full at the first point, fading to nothing at the second; the same across the whole picture.</summary>
    Linear,
    /// <summary>A circle: its centre and a point on its edge.</summary>
    Radial,
    /// <summary>An ellipse at any angle: its centre and the end points of its two (perpendicular) half axes.</summary>
    Elliptical,
}

/// <summary>
/// Creates and reshapes the gradients of a layer mask. Points are normalized source coordinates, like brush strokes;
/// the size of the source image is needed because circles and right angles are measured in pixels.
/// </summary>
public static class MaskGradient
{
    /// <summary>Shortest allowed length or radius, as a fraction of the image's long edge.</summary>
    private const double MinLength = 0.01;

    /// <summary>A new gradient from a drag. Linear: from full to none. Radial and elliptical: from the centre outwards.
    /// <paramref name="constrain"/> snaps a linear gradient to 45° steps and makes an ellipse a circle.</summary>
    public static BrushStroke Create(MaskShape shape, (double X, double Y) from, (double X, double Y) to,
        double width, double height, bool constrain, double hardness, double flow, bool erase)
    {
        double min = MinLength * Math.Max(width, height);
        double dx = (to.X - from.X) * width, dy = (to.Y - from.Y) * height;
        double[] points;
        switch (shape)
        {
            case MaskShape.Elliptical:
                double rx = Math.Max(min, Math.Abs(dx)), ry = Math.Max(min, Math.Abs(dy));
                if (constrain) rx = ry = Math.Max(rx, ry);
                points = [from.X, from.Y, from.X + rx / width, from.Y, from.X, from.Y + ry / height];
                break;
            case MaskShape.Linear or MaskShape.Radial:
                (dx, dy) = AtLeast(dx, dy, min, 1, 0);
                if (constrain && shape == MaskShape.Linear) (dx, dy) = Snap(dx, dy);
                points = [from.X, from.Y, from.X + dx / width, from.Y + dy / height];
                break;
            default:
                throw new ArgumentException("Not a gradient.", nameof(shape));
        }
        return new BrushStroke { Shape = shape, Points = points, Hardness = hardness, Flow = flow, Erase = erase };
    }

    /// <summary>
    /// The gradient with one handle dragged to (<paramref name="x"/>, <paramref name="y"/>). Handles: linear 0 = start,
    /// 1 = end, 2 = middle (moves it all); radial 0 = centre, 1 = edge; elliptical 0 = centre, 1 and 2 = the half axes,
    /// 3 and 4 = their opposite ends. An axis handle also turns the ellipse unless <paramref name="constrain"/> is set;
    /// for a linear gradient that snaps to 45° steps.
    /// </summary>
    public static BrushStroke MoveHandle(BrushStroke gradient, int handle, double x, double y, double width, double height, bool constrain)
    {
        var p = (double[])gradient.Points.Clone();
        double min = MinLength * Math.Max(width, height);
        if (gradient.Shape == MaskShape.Linear && handle < 2)
        {
            int moved = handle * 2, other = 2 - moved;
            double dx = (x - p[other]) * width, dy = (y - p[other + 1]) * height;
            (dx, dy) = AtLeast(dx, dy, min, 1, 0);
            if (constrain) (dx, dy) = Snap(dx, dy);
            p[moved] = p[other] + dx / width;
            p[moved + 1] = p[other + 1] + dy / height;
        }
        else if (handle == 0 || gradient.Shape == MaskShape.Linear)
        {
            // Move everything: the grabbed point (centre, or the middle of a linear gradient) follows the pointer.
            bool linear = gradient.Shape == MaskShape.Linear;
            double mx = x - (linear ? (p[0] + p[2]) / 2 : p[0]), my = y - (linear ? (p[1] + p[3]) / 2 : p[1]);
            for (int i = 0; i < p.Length; i += 2) { p[i] += mx; p[i + 1] += my; }
        }
        else
        {
            double dx = (x - p[0]) * width, dy = (y - p[1]) * height;
            if (handle > 2) (dx, dy, handle) = (-dx, -dy, handle - 2);
            int own = handle * 2;
            double ox = (p[own] - p[0]) * width, oy = (p[own + 1] - p[1]) * height, old = Math.Sqrt(ox * ox + oy * oy);
            if (constrain && gradient.Shape == MaskShape.Elliptical && old > 0)
            {
                double along = Math.Max(min, (dx * ox + dy * oy) / old);
                (dx, dy) = (ox / old * along, oy / old * along);
            }
            (dx, dy) = AtLeast(dx, dy, min, ox, oy);
            p[own] = p[0] + dx / width;
            p[own + 1] = p[1] + dy / height;
            if (gradient.Shape == MaskShape.Elliptical)
            {
                // The other axis keeps its length and stays at a right angle, on the side it was.
                int second = own == 2 ? 4 : 2;
                double sx = (p[second] - p[0]) * width, sy = (p[second + 1] - p[1]) * height;
                double length = Math.Sqrt(sx * sx + sy * sy), d = Math.Sqrt(dx * dx + dy * dy);
                double side = ox * sy - oy * sx >= 0 ? 1 : -1;
                p[second] = p[0] - side * dy / d * length / width;
                p[second + 1] = p[1] + side * dx / d * length / height;
            }
        }
        return gradient.WithPoints(p);
    }

    private static (double, double) AtLeast(double dx, double dy, double min, double fallbackX, double fallbackY)
    {
        double d = Math.Sqrt(dx * dx + dy * dy);
        if (d >= min) return (dx, dy);
        if (d < 1e-9) (dx, dy, d) = (fallbackX, fallbackY, Math.Sqrt(fallbackX * fallbackX + fallbackY * fallbackY));
        return d < 1e-9 ? (min, 0) : (dx / d * min, dy / d * min);
    }

    private static (double, double) Snap(double dx, double dy)
    {
        double angle = Math.Round(Math.Atan2(dy, dx) / (Math.PI / 4)) * (Math.PI / 4), d = Math.Sqrt(dx * dx + dy * dy);
        return (Math.Cos(angle) * d, Math.Sin(angle) * d);
    }
}
