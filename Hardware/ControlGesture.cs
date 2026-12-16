namespace VisualControlsBinder.Hardware;

internal static class ControlGesture
{
    internal static readonly (string Direction, int Row, int Column, string Glyph)[] HatCells =
    [
        ("nw", 0, 0, "↖"), ("up", 0, 1, "▲"), ("ne", 0, 2, "↗"),
        ("left", 1, 0, "◀"), ("press", 1, 1, "●"), ("right", 1, 2, "▶"),
        ("sw", 2, 0, "↙"), ("down", 2, 1, "▼"), ("se", 2, 2, "↘")
    ];

    internal static string Part(string id) => id[(id.LastIndexOf('-') + 1)..] switch
    {
        "push" or "center" => "press",
        "clockwise" => "cw",
        "counterclockwise" => "ccw",
        var part => part
    };

    internal static string Part(HardwareControl c)
    {
        // Some layouts keep the location ID on the first direction to preserve older plans.
        var name = c.Name.ToLowerInvariant();
        if (c.Id.EndsWith("-up-right")) return "ne";
        if (c.Id.EndsWith("-down-right")) return "se";
        if (c.Id.EndsWith("-up-left")) return "nw";
        if (c.Id.EndsWith("-down-left")) return "sw";
        if (name.EndsWith(" counterclockwise")) return "ccw";
        if (name.EndsWith(" clockwise")) return "cw";
        if (name.EndsWith(" press")) return "press";
        if (name.EndsWith(" wheel forward")) return "forward";
        if (name.EndsWith(" wheel back")) return "back";
        if (name.Contains(" · ") || name.Contains("selector ") || name.Contains("hat ") || name.Contains("pov "))
        {
            var last = name[(name.LastIndexOf(' ') + 1)..];
            if (last is "left" or "right" or "up" or "down") return last;
        }
        if (c.Id.EndsWith("-center") && c.IsLatchingSwitch) return "center";
        return Part(c.Id);
    }

    internal static bool IsHat(IReadOnlyList<HardwareControl> controls)
    {
        if (controls.Count is < 4 or > 9) return false;
        var directions = controls.Select(c => Part(c)).ToHashSet();
        return directions.Count == controls.Count && directions.IsSupersetOf(["up","right","down","left"]) &&
            directions.All(d => HatCells.Any(cell => cell.Direction == d));
    }

    internal static string Label(HardwareControl c)
    {
        if (c.GestureLabel != null) return c.GestureLabel;
        var part = Part(c);
        string name = c.Name.ToLowerInvariant().Replace(" · digital mode", "").Replace(", digital mode", "");
        if (name.EndsWith(" upper press")) return "Upper press";
        if (name.EndsWith(" lower press")) return "Lower press";
        if (name.EndsWith(" increase")) return "Increase";
        if (name.EndsWith(" decrease")) return "Decrease";
        return part switch
        {
            "first" => "First detent", "second" => "Second detent",
            "cw" => "Clockwise", "ccw" => "Counterclockwise",
            "press" => "Press",
            "forward" when name.EndsWith("wheel forward") => "Forward",
            "back" when name.EndsWith("wheel back") => "Backward",
            "ne" => "Up-right", "nw" => "Up-left", "se" => "Down-right", "sw" => "Down-left",
            "up" or "down" or "left" or "right" when name.EndsWith(" " + part) || name.Contains(" " + part + " (")
                => char.ToUpperInvariant(part[0]) + part[1..],
            "x" or "horizontal" when c.Kind == "Axis" => "Horizontal axis",
            "y" or "vertical" when c.Kind == "Axis" => "Vertical axis",
            _ => c.Name
        };
    }
}
