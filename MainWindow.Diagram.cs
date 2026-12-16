using System.IO;
using System.Windows;
using System.Windows.Threading;
using VisualControlsBinder.Games;
using VisualControlsBinder.Hardware;
using VisualControlsBinder.Inputs;
using VisualControlsBinder.Planner;

namespace VisualControlsBinder;

public partial class MainWindow
{
    private BindingDiagramWindow? _bindingDiagram;
    private DispatcherOperation? _diagramRefresh;
    private bool _readingDiagramSources;

    private void OpenDiagram(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } game)
            return;
        if (_bindingDiagram is { } open)
        {
            if (open.WindowState == WindowState.Minimized)
                open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }

        try
        {
            var window = new BindingDiagramWindow(LoadPhoto, LibraryPreview) { Owner = this };
            RefreshDiagram(window, game);
            window.Closed += DiagramClosed;
            window.Show();
            _bindingDiagram = window;
        }
        catch (Exception error)
        {
            Notify(error.Message);
        }
    }

    private void DiagramClosed(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _bindingDiagram))
            return;
        _bindingDiagram = null;
        _diagramRefresh?.Abort();
        _diagramRefresh = null;
    }

    private void QueueDiagramRefresh()
    {
        if (_readingDiagramSources || _bindingDiagram is not { } window || _diagramRefresh is not null)
            return;
        _diagramRefresh = Dispatcher.InvokeAsync(() =>
        {
            _diagramRefresh = null;
            if (_readingDiagramSources || !ReferenceEquals(window, _bindingDiagram) || SelectedGame is not { } game)
                return;
            try { RefreshDiagram(window, game); }
            catch (Exception error) { Notify(error.Message); }
        }, DispatcherPriority.Background);
    }

    private void RefreshDiagram(BindingDiagramWindow window, GameTarget game)
    {
        string scope = ScopeOf(game);
        var hardware = PlannedLayouts();
        bool gremlin = UsesVirtualRoutes(game);
        bool IncludeGremlinAddress(ControlAddress address) => !IsGremlinModifier(address) &&
            (address.Layer != GremlinShiftLayer || ActiveGremlinShift is { Behavior: not null });
        var bindings = gremlin ? [] : DiagramBindings.ForNative(scope, _plan, hardware, [], CanUseReferenceInputs);
        string? shiftDescription = null;
        if (gremlin)
        {
            var routes = ReadGremlinRoutesForView(game, hardware);
            (bindings, _) = DiagramBindings.ForGremlin(scope, _plan, hardware, routes, PlannedOutputBindings(game),
                _actions, null, CanUseReferenceInputs, IncludeGremlinAddress, edit => EditForOutput(game, edit));
            if (game.ClassicEdition is not null)
            {
                var shortcuts = NativeSettings(game).Shortcuts;
                bindings = [.. bindings.Where(row => !shortcuts.Any(item => item.Address == row.Address)),
                    .. shortcuts.Select(item => new DiagramBinding(item.Address.Device, item.Address,
                        $"{KnownSignal(item.Address)} → Keyboard {item.Shortcut}", item.Action))];
            }
            shiftDescription = GremlinShiftDescription;
            if (ActiveGremlinShift is { Behavior: { } behavior, Address: { } address } &&
                hardware.FirstOrDefault(device => device.Id == address.Device) is { } source &&
                source.Controls.Any(control => control.Id == address.Control))
            {
                string label = behavior == GremlinShiftBehavior.Momentary ? "SOFTWARE SHIFT HOLD" : "SOFTWARE SHIFT TOGGLE";
                bindings = [.. bindings, new DiagramBinding(source.Id, address, KnownSignal(address, source)?.ToString(),
                    Action: null, ShiftModifier: label)];
            }
        }
        if (gremlin && game.ClassicEdition is { DosConfig: null } edition && _profiles.AllianceUpgrade == null)
        {
            var axes = ClassicStarWarsGame.FlightAxes(edition);
            bindings = [.. bindings.Select(row => row.Action == null && row.Route is { Kind: "axis", DeviceId: 1 } route
                ? row with { Action = axes.FirstOrDefault(a => ClassicStarWarsGame.FixedAxis(a) == route.InputId) } : row)];
        }
        if (OutputFor(game) == OutputMode.Xbox)
        {
            shiftDescription = GremlinShiftDescription;
            bindings = [.. NativeSettings(game).Xbox.Select(m => new DiagramBinding(m.Address.Device,
                m.Address, $"{KnownSignal(m.Address)}", new GameAction("Xbox", m.Target.ToString(), "Xbox", "",
                    "Xbox · " + Runtime.XboxRuntimeOutput.Labels[m.Target - 1])))];
        }
        var devices = hardware.Select(device => new DiagramDevice(device, FindCustom(device))).ToArray();
        string? path = game.Kind == GameKind.Dcs || OutputFor(game) == OutputMode.Xbox ? null : CurrentProfilePath(game);
        string subtitle = path is not null && File.Exists(path)
            ? $"{ActiveGameLabel(game)} · {FriendlyProfile(path)}" : ActiveGameLabel(game);
        window.UpdatePlan(scope, subtitle, devices, bindings, _hardware?.Id, shiftDescription);
    }

    private Guid? DiagramGremlinDevice(HardwareDefinition hardware)
    {
        if (ConnectedDevice(hardware) is { } connected)
            return connected.Id;
        var profile = _profiles.Gremlin;
        if (_plan.Devices.FirstOrDefault(slot => slot.Id == hardware.Id)?.InstanceId is { } instance &&
            profile?.Devices.Any(device => device.Id == instance) == true)
            return instance;
        if (FindCustom(hardware) is { DeviceId: { } customId })
            return customId;
        var name = KnownJoystickName(hardware);
        return name is null ? null : profile?.FindDevice(name)?.Id;
    }

    private static string? KnownJoystickName(HardwareDefinition hardware) => hardware.ModelId switch
        {
            "vkb-left" => "VKBsim Space Gunfighter L",
            "vkb-right" => "VKBsim Space Gunfighter",
            "virpil-cm3" => "L-VPC Throttle MT-50CM3",
            _ => null
        };
}
