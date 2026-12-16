using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace VisualControlsBinder.Runtime;

internal sealed class XboxRuntimeOutput : IRuntimeOutputSink
{
    // Stable plan IDs: 1–15 digital, 16–17 triggers, 18–21 thumb axes.
    internal static readonly string[] Labels = ["A", "B", "X", "Y", "D-pad up", "D-pad down", "D-pad left", "D-pad right",
        "LB", "RB", "Left click", "Right click", "Back", "Start", "Guide", "LT", "RT", "Left X", "Left Y", "Right X", "Right Y"];
    internal static string OutputLabel(RuntimeOutputKind kind, int index)
    {
        int target = kind == RuntimeOutputKind.Axis ? index <= 4 ? index + 17 : index + 11 : index;
        return target >= 1 && target <= Labels.Length ? Labels[target - 1] : $"{kind} {index}";
    }

    private static readonly Xbox360Button[] Buttons = [Xbox360Button.A, Xbox360Button.B, Xbox360Button.X, Xbox360Button.Y,
        Xbox360Button.Up, Xbox360Button.Down, Xbox360Button.Left, Xbox360Button.Right, Xbox360Button.LeftShoulder,
        Xbox360Button.RightShoulder, Xbox360Button.LeftThumb, Xbox360Button.RightThumb, Xbox360Button.Back,
        Xbox360Button.Start, Xbox360Button.Guide];
    private static readonly Xbox360Axis[] Sticks = [Xbox360Axis.LeftThumbX, Xbox360Axis.LeftThumbY, Xbox360Axis.RightThumbX, Xbox360Axis.RightThumbY];
    private ViGEmClient? client;
    private IXbox360Controller? pad;
    private bool dirty;

    public void Start(IReadOnlyCollection<int> devices)
    {
        try
        {
            client = new ViGEmClient();
            var controller = client.CreateXbox360Controller();
            controller.AutoSubmitReport = false;
            controller.Connect();
            pad = controller;
            pad.ResetReport();
            pad.SubmitReport();
        }
        catch (Exception error)
        {
            Stop();
            throw new InvalidOperationException("Xbox output requires a working ViGEmBus driver and a free gamepad slot. " + error.Message, error);
        }
    }

    public double NeutralAxis(int axis) => axis >= 5 ? -1 : 0;
    public void SetAxis(int device, int axis, double value)
    {
        value = Math.Clamp(value, -1, 1);
        if (axis >= 5)
            pad!.SetSliderValue(axis == 5 ? Xbox360Slider.LeftTrigger : Xbox360Slider.RightTrigger, (byte)Math.Round((value + 1) * 127.5));
        else
            pad!.SetAxisValue(Sticks[axis - 1], (short)Math.Round(value * (value < 0 ? 32768 : 32767)));
        dirty = true;
    }

    public void SetButton(int device, int button, bool pressed)
    {
        if (button >= 16) SetAxis(device, button - 11, pressed ? 1 : -1);
        else pad!.SetButtonState(Buttons[button - 1], pressed);
        dirty = true;
    }

    public void SetHat(int device, int hat, int angle) => throw new NotSupportedException();
    public void SetKey(RuntimeKey key, bool pressed) => throw new NotSupportedException();
    public void Flush()
    {
        if (dirty) pad!.SubmitReport();
        dirty = false;
    }

    public void Stop()
    {
        // Deactivation unplugs only the virtual target created by this session.
        // The engine can stop the worker and then dispose the sink a second time.
        var target = pad;
        var connection = client;
        pad = null;
        client = null;
        dirty = false;
        try { target?.Disconnect(); }
        finally { connection?.Dispose(); }
    }
    public void Dispose() => Stop();
}
