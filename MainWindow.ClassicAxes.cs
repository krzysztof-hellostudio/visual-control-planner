using VisualControlsBinder.Games;
using VisualControlsBinder.Inputs;
using VisualControlsBinder.Planner;
using VisualControlsBinder.Runtime;

namespace VisualControlsBinder;

public partial class MainWindow
{
    private GameAction? FixedFlightAction(GameTarget game, InputSignal? signal, IReadOnlyList<GremlinRouteView> routes)
    {
        int axis = UsesVirtualRoutes(game)
            ? routes.Select(r => r.Target.Output).FirstOrDefault(o => o is { DeviceId: 1, Kind: "axis" })?.InputId ?? 0
            : signal is { Kind: "axis" } && _plan.NativeJoysticks.GetValueOrDefault(game.Id) == _hardware?.Id ? signal.Index : 0;
        return axis == 0 ? null : _actions.FirstOrDefault(a => ClassicStarWarsGame.FixedAxis(a) == axis);
    }

    internal void AssignClassicAxis(GameTarget game, ControlAddress address, GameAction action)
    {
        int index = ClassicStarWarsGame.FixedAxis(action);
        var edition = game.ClassicEdition!;
        if (!ClassicVJoy.Layout(edition).Axes.Contains(index)) throw new InvalidOperationException("Choose an available flight axis.");
        var desired = new GremlinOutput(1, "axis", index);
        var signal = KnownSignal(address);
        if (!UsesVirtualRoutes(game))
        {
            if (signal is not { Kind: "axis" } || signal.Index != index)
                throw new InvalidOperationException($"{action.Name} is fixed to {GremlinOutput.AxisLabel(index)}. Use vJoy to assign another axis.");
            _plan.NativeJoysticks[game.Id] = address.Device;
            UpdateControl();
            Notify($"{action.Name} uses {GremlinOutput.AxisLabel(index)} directly. No game file change is needed.");
            return;
        }
        var settings = NativeSettings(game);
        var profile = settings.Profile;
        string mode = address.Layer == GremlinShiftLayer ? NativeShiftMode : EditingMode(game, profile);
        bool InMode(RuntimeRoute route) => (route.Mode ?? profile.BaseMode) == mode;
        var sources = profile.Routes.Where(r => InMode(r) && signal != null && r.Source == new RuntimeSource(address.Device, signal.Token) &&
            RuntimeStack.Outputs(r).Any(o => o.Kind == RuntimeOutputKind.Axis)).ToArray();
        var reserved = settings.ReservedOutputs.FirstOrDefault(r => r.Address == address);
        if (sources.Length > 1 || sources.Any(r => RuntimeStack.Outputs(r).Count() != 1) ||
            reserved != null && (reserved.Output.Kind != "axis" || sources.Length > 0 || mode != profile.BaseMode))
            throw new InvalidOperationException("Use vJoy settings to choose the axis for this split or multi-output control.");
        var source = sources.FirstOrDefault();
        var old = source == null ? reserved?.Output : VirtualOutput(RuntimeStack.Outputs(source).Single());
        if (old == desired) { Notify($"{action.Name} is already assigned here."); return; }
        var occupied = profile.Routes.Where(r => InMode(r) && RuntimeStack.Outputs(r).Any(o => VirtualOutput(o) == desired)).ToArray();
        var held = settings.ReservedOutputs.FirstOrDefault(r => r.Output == desired);
        if (occupied.Length + (held == null ? 0 : 1) > 1 || occupied.Any(r => RuntimeStack.Outputs(r).Count() != 1) ||
            held != null && mode != profile.BaseMode)
            throw new InvalidOperationException("This axis is shared. Choose its output in vJoy settings.");
        bool swap = occupied.Length != 0 || held != null;
        if (swap && old == null && !ReviewWindow.Confirm(this, "Reassign flight axis",
            $"{action.Name} is already assigned. Move it to this control and disconnect its previous input?", "Move axis")) return;
        var routes = profile.Routes.ToList();
        var reservations = settings.ReservedOutputs.ToList();
        if (held != null)
        {
            reservations.Remove(held);
            if (old != null) reservations.Add(held with { Output = old });
        }
        foreach (var other in occupied)
        {
            if (old == null) routes.Remove(other);
            else routes[routes.IndexOf(other)] = WithTerminalOutputs(other, [RuntimeDestination(old)]);
        }
        if (source != null) routes[routes.IndexOf(source)] = WithTerminalOutputs(source, [RuntimeDestination(desired)]);
        else if (reserved != null) reservations[reservations.IndexOf(reserved)] = reserved with { Output = desired };
        else if (signal is { Kind: "axis" }) routes.Add(NativePassThrough(address, signal, desired, mode));
        else if (signal == null && mode == profile.BaseMode) reservations.Add(new NativeOutputReservation(address, desired));
        else throw new InvalidOperationException("Learn the physical axis first.");
        bool live = false;
        if (!_nativePlanDirty && _liveScope == ScopeOf(game) && _nativeEngine is { IsRunning: true } engine &&
            old != null && source != null && held == null)
        {
            var map = new Dictionary<RuntimeOutput, RuntimeOutput> { [RuntimeDestination(old)] = RuntimeDestination(desired) };
            if (swap) map.Add(RuntimeDestination(desired), RuntimeDestination(old));
            live = engine.RetargetAxes(mode, map);
        }
        SaveNativeSettings(game, settings with { Profile = profile with { Routes = routes }, ReservedOutputs = reservations });
        if (live) _nativePlanDirty = false;
        _nativeOutputSelections.Remove((ScopeOf(game), address));
        UpdateControl();
        Notify($"{action.Name} · {desired}" + (swap && old != null ? $" · Previous input moved to {old}" : "") +
            (live ? " · Live" : _liveScope == ScopeOf(game) ? " · Reactivate to use this change." : ""));
    }
}
