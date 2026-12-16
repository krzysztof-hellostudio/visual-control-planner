using System.Windows;
using System.Windows.Media;

namespace VisualControlsBinder.Hardware;

/// <summary>A motion seen by the camera, independent of the button number learned from Windows.</summary>
internal readonly record struct PhotoGuide(double Angle, int Sweep = 0)
{
    private static Vector Unit(double angle)
    {
        double radians = angle * Math.PI / 180;
        return new Vector(Math.Cos(radians), Math.Sin(radians));
    }

    // Some switches name the function of each end (e.g. Start/Crank).
    // Preserve those names in the picker while cueing their physical positions.
    internal static string Direction(HardwareControl c)
    {
        var label = ControlGesture.Label(c);
        if (c.GestureLabel is null && label == c.Name &&
            (c.Kind == "Switch" || c.IsLatchingSwitch || c.Name.Contains("switch", StringComparison.OrdinalIgnoreCase)
                || c.Name.Contains("toggle", StringComparison.OrdinalIgnoreCase)))
            return ControlGesture.Part(c) switch { "up" => "Up", "down" => "Down", _ => label };
        return label;
    }

    internal static PhotoGuide? For(HardwareControl c, HardwareHotspot spot, bool mirror)
    {
        if (c.Kind.Equals("axis", StringComparison.OrdinalIgnoreCase) || spot.PlacementNote != null) return null;
        var label = Direction(c);
        double Reflect(double angle) => mirror ? 180 - angle : angle;
        if (label is "Clockwise" or "Counterclockwise")
            return new(Reflect(spot.ArcAngle), label == "Clockwise" ? 1 : -1);
        if (label is "Forward" or "Backward")
        {
            int sign = label == "Forward" ? 1 : -1;
            if (spot.ForwardAngle is double angle)
                return new(Reflect(angle) + (sign < 0 ? 180 : 0));
            return new(Reflect(spot.ArcAngle), sign * (spot.ArcClockwise != mirror ? 1 : -1));
        }

        // A mirrored left grip reflects the photo AND the handedness of the horizontal axis.
        // Physical right still means screen right in a pilot-facing photo of either grip.
        double right = mirror ? -spot.RightAngle : spot.RightAngle;
        double up = Reflect(spot.UpAngle);
        if (label is "Right" or "Left") return new(right + (label == "Left" ? 180 : 0));
        if (label is "Up" or "Down") return new(up + (label == "Down" ? 180 : 0));
        if (label is not ("Up-right" or "Down-right" or "Up-left" or "Down-left")) return null;
        var diagonal = Unit(right) * (label.EndsWith("right") ? 1 : -1)
                     + Unit(up) * (label.StartsWith("Up") ? 1 : -1);
        return new(Math.Atan2(diagonal.Y, diagonal.X) * 180 / Math.PI);
    }

    internal StreamGeometry Geometry(Rect bounds, Size canvas)
    {
        var center = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        double rx = bounds.Width / 2, ry = bounds.Height / 2;
        double scale = Math.Clamp(Math.Min(rx, ry) / 36, .76, 1.25);
        List<Point> polygon = [];
        if (Sweep == 0)
        {
            Vector d = Unit(Angle), normal = new(-d.Y, d.X);
            double edge = 1 / Math.Sqrt(d.X * d.X / (rx * rx) + d.Y * d.Y / (ry * ry));
            Point start = center + d * (edge + 2);
            Point neck = start + d * (16 * scale);
            polygon.AddRange([start - normal * (3 * scale), neck - normal * (3 * scale),
                neck - normal * (10 * scale), neck + d * (16 * scale), neck + normal * (10 * scale),
                neck + normal * (3 * scale), start + normal * (3 * scale)]);
        }
        else
        {
            // Follow the visible rim. The last segment of the arc is the arrowhead.
            rx = Math.Max(21, rx + 12);
            ry = Math.Max(21, ry + 12);
            var angle = Angle;
            int sweep = Sweep;
            Point Rim(double degrees, double offset)
            {
                var d = Unit(angle + sweep * degrees);
                return center + new Vector((rx + offset * scale) * d.X, (ry + offset * scale) * d.Y);
            }
            double head = Math.Clamp(900 * scale / Math.Min(rx, ry), 12, 33);
            for (double i = -47; i < 47 - head; i += 3) polygon.Add(Rim(i, 3));
            polygon.AddRange([Rim(47 - head, 3), Rim(47 - head, 10), Rim(47, 0),
                Rim(47 - head, -10), Rim(47 - head, -3)]);
            for (double i = 47 - head; i > -47; i -= 3) polygon.Add(Rim(i, -3));
            polygon.Add(Rim(-47, -3));
        }
        var path = new StreamGeometry();
        using (var context = path.Open())
        {
            context.BeginFigure(polygon[0], true, true);
            context.PolyLineTo(polygon.Skip(1).ToArray(), true, false);
        }
        // At the canvas edge bring the tail back over the control, never reverse the cue.
        var box = path.Bounds;
        double fit = Math.Min(1, Math.Min((canvas.Width - 4) / box.Width, (canvas.Height - 4) / box.Height));
        if (fit > 0)
        {
            double x = Math.Clamp(box.Left, 2, Math.Max(2, canvas.Width - box.Width * fit - 2));
            double y = Math.Clamp(box.Top, 2, Math.Max(2, canvas.Height - box.Height * fit - 2));
            path.Transform = new MatrixTransform(fit, 0, 0, fit, x - box.Left * fit, y - box.Top * fit);
        }
        path.Freeze();
        return path;
    }
}
