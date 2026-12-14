using VisualControlsBinder.Inputs;

namespace VisualControlsBinder.Games;

internal static class DcsJoystickInputs
{
    private static readonly string[] AxisKeys =
        ["JOY_X", "JOY_Y", "JOY_Z", "JOY_RX", "JOY_RY", "JOY_RZ", "JOY_SLIDER1", "JOY_SLIDER2"];

    public static string? Encode(InputSignal signal) => signal.Kind switch
    {
        "button" => $"JOY_BTN{signal.Index}",
        "axis" when signal.Index >= 1 && signal.Index <= AxisKeys.Length => AxisKeys[signal.Index - 1],
        "hat" when signal.Direction is { Length: > 0 } direction => $"JOY_BTN_POV{signal.Index}_{char.ToUpperInvariant(direction[0])}",
        _ => null
    };

    public static InputSignal? Parse(string key)
    {
        if (key.StartsWith("JOY_BTN", StringComparison.Ordinal) &&
            int.TryParse(key.AsSpan(7), out int button) && button is >= 1 and <= 128)
            return InputSignal.Button(button);

        if (key.StartsWith("JOY_BTN_POV", StringComparison.Ordinal) && key.Length == 14 && key[12] == '_' &&
            key[11] is >= '1' and <= '4')
        {
            string? direction = key[13] switch
            {
                'U' => "up", 'R' => "right", 'D' => "down", 'L' => "left", _ => null
            };
            return direction is null ? null : InputSignal.Hat(key[11] - '0', direction);
        }

        int axis = Array.IndexOf(AxisKeys, key);
        return axis >= 0 ? InputSignal.Axis(axis + 1) : null;
    }
}
