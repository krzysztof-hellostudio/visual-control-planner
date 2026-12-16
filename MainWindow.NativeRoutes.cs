using System.Windows;
using VisualControlsBinder.Games;
using VisualControlsBinder.Hardware;
using VisualControlsBinder.Inputs;
using VisualControlsBinder.Planner;
using VisualControlsBinder.Runtime;

namespace VisualControlsBinder;

public partial class MainWindow
{
    private const string NativeShiftMode = "VCP Shift";
    private readonly Dictionary<(string Game, ControlAddress Address), int> _nativeOutputSelections = [];

    private NativePlanSettings NativeSettings(GameTarget game) => _plan.NativeSettings(ScopeOf(game));

    private RuntimeProfile EffectiveNativeProfile(GameTarget game, IReadOnlyList<NativeReservationResolution>? reservations = null)
    {
        var settings = NativeSettings(game);
        var profile = settings.Profile;
        profile = profile with
        {
            Routes = profile.Routes.Where(route =>
                RuntimeStack.Sources(route).All(source => !ControllerPlanInputs.IsAwaitingInput(_plan, source))).ToArray(),
            Shifts = profile.Shifts.Where(shift => !ControllerPlanInputs.IsAwaitingInput(_plan, shift.Source)).ToArray()
        };
        if (settings.ReservedOutputs.Count > 0)
        {
            reservations ??= ResolveNativeReservations(settings);
            profile = profile with { Routes = [.. profile.Routes, .. reservations.Select(item => item.Route).OfType<RuntimeRoute>()] };
        }
        if (game.ClassicEdition is { } edition)
        {
            var layout = ClassicVJoy.Layout(edition);
            var shortcuts = new List<RuntimeRoute>();
            foreach (var item in settings.Shortcuts)
            {
                if (KnownSignal(item.Address) is not { Kind: "button" or "hat", IsButtonOffPosition: false } input)
                    continue;
                shortcuts.Add(new RuntimeRoute(new RuntimeSource(item.Address.Device, input.Token), RuntimeRouteKind.PassThrough,
                    new RuntimeOutput(0, RuntimeOutputKind.Keyboard, 0) { Keys = ClassicShortcuts.Keys(item.Shortcut) })
                    { Mode = item.Address.Layer == GremlinShiftLayer ? NativeShiftMode : profile.BaseMode, Label = item.Action.Name });
            }
            // A key assignment replaces joystick output on this input while it is selected.
            var overridden = shortcuts.Select(route => (route.Source, route.Mode)).ToHashSet();
            profile = profile with { Routes = profile.Routes.Where(route =>
                !overridden.Contains((route.Source, route.Mode ?? profile.BaseMode)) && RuntimeStack.Outputs(route)
                    .All(target => VirtualOutput(target) is not { } output || ClassicVJoy.Fits(layout, output))).Concat(shortcuts).ToArray() };
        }
        return WithSoftwareShift(game, profile);
    }

    private RuntimeProfile WithSoftwareShift(GameTarget game, RuntimeProfile profile)
    {
        bool hasDormantShift = profile.Routes.Any(route => route.Mode == NativeShiftMode);
        var shift = _plan.GetGremlinShift(ScopeOf(game));
        var signal = shift is { Behavior: not null } ? KnownSignal(shift.Address) : null;
        if (shift is not { Behavior: { } behavior } || signal is not { Kind: "button" })
            return hasDormantShift && !profile.Modes.Any(mode => mode.Name == NativeShiftMode)
                ? profile with { Modes = [.. profile.Modes, new RuntimeMode(NativeShiftMode, profile.BaseMode)] }
                : profile;
        var source = new RuntimeSource(shift.Address.Device, signal.Token);
        var inherited = profile.Shifts.FirstOrDefault(item => item.Source == source && item.TargetMode != NativeShiftMode &&
            (item.SourceMode is null || item.SourceMode == profile.BaseMode));
        if (!profile.Modes.Any(mode => mode.Name == NativeShiftMode))
            profile = profile with { Modes = [.. profile.Modes, new RuntimeMode(NativeShiftMode, inherited?.TargetMode ?? profile.BaseMode)] };
        var shifts = profile.Shifts.Where(item => item.TargetMode != NativeShiftMode &&
            (item.Source != source || item.SourceMode is not null && item.SourceMode != profile.BaseMode)).Append(
            new RuntimeShift(source, NativeShiftMode,
                behavior == GremlinShiftBehavior.Toggle ? RuntimeShiftKind.Toggle : RuntimeShiftKind.Hold)
            { SourceMode = profile.BaseMode }).ToArray();
        return profile with { Shifts = shifts };
    }

    private bool HasOutputInAnyMode(GameTarget game, ControlAddress address, GremlinOutput output)
    {
        if (OutputFor(game) != OutputMode.VcpNative || NativeSettings(game).Profile.Modes.Count == 0 ||
            KnownSignal(address) is not { } signal) return false;
        var source = new RuntimeSource(address.Device, signal.Token);
        return NativeSettings(game).Profile.Routes.Any(route =>
            RuntimeStack.Sources(route).Contains(source) && RuntimeStack.Outputs(route).Any(target => VirtualOutput(target) == output));
    }

    private VirtualRoute? VisualRouteSelection(GameTarget game, ControlAddress address)
    {
        string scope = ScopeOf(game);
        if (OutputFor(game) != OutputMode.VcpNative)
            return _plan.GetVirtualRoute(scope, address);
        if (_nativeOutputSelections.TryGetValue((scope, address), out int id) && id > 0)
            return new VirtualRoute(scope, address, id, null);
        if (EditingMode(game, NativeSettings(game).Profile) != NativeSettings(game).Profile.BaseMode) return null;
        var reserved = NativeSettings(game).ReservedOutputs.FirstOrDefault(item => item.Address == address);
        return reserved is null ? null : new VirtualRoute(scope, address, reserved.Output.DeviceId, reserved.Output);
    }

    private void ApplyNativeAutoMap(GameTarget game, VJoyInputPlan planned, NativePlanSettings settings)
    {
        var routes = settings.Profile.Routes.ToList();
        var reservations = settings.ReservedOutputs.ToList();
        foreach (var (input, output) in planned.Routes)
        {
            _nativeOutputSelections.Remove((ScopeOf(game), input.Address));
            if (input.Signal is { } signal)
                routes.Add(NativePassThrough(input.Address, signal, output, settings.Profile.BaseMode));
            else
                reservations.Add(new NativeOutputReservation(input.Address, output));
        }
        SaveNativeSettings(game, settings with
        {
            Profile = settings.Profile with { Routes = routes }, ReservedOutputs = reservations,
            VirtualDevices = planned.VirtualDevices, VJoyEnabled = settings.VJoyEnabled ?? true
        });
        QueueDiagramRefresh();
        QueuePatchBayRefresh();
    }

    private static RuntimeOutput RuntimeDestination(GremlinOutput output) =>
        new(output.DeviceId, output.Kind switch { "axis" => RuntimeOutputKind.Axis, "hat" => RuntimeOutputKind.Hat,
            _ => RuntimeOutputKind.Button }, output.InputId) { HatAngle = output.HatAngle };

    private static RuntimeRoute NativePassThrough(ControlAddress address, InputSignal signal, GremlinOutput output, string baseMode) =>
        new(new RuntimeSource(address.Device, signal.Token), RuntimeRouteKind.PassThrough, RuntimeDestination(output))
            { Mode = address.Layer == GremlinShiftLayer ? NativeShiftMode : baseMode };

    private IReadOnlyList<NativeReservationResolution> ResolveNativeReservations(NativePlanSettings settings)
    {
        if (settings.ReservedOutputs.Count == 0)
            return [];
        var layouts = PlannedLayouts().ToDictionary(layout => layout.Id, StringComparer.Ordinal);
        var usedInputs = settings.Profile.Routes.SelectMany(r => RuntimeStack.Sources(r)
            .Select(source => (source, r.Mode == NativeShiftMode))).ToHashSet();
        var usedOutputs = settings.Profile.Routes.SelectMany(RuntimeStack.Outputs).Concat(settings.Profile.Scripts.SelectMany(s => s.Outputs.Values)).Select(VirtualOutput)
            .OfType<GremlinOutput>().ToHashSet();
        var resolved = new List<NativeReservationResolution>(settings.ReservedOutputs.Count);
        foreach (var reservation in settings.ReservedOutputs)
        {
            var address = reservation.Address;
            layouts.TryGetValue(address.Device, out var layout);
            var control = layout?.Controls.FirstOrDefault(item => item.Id == address.Control);
            var signal = control is not null ? KnownSignal(address, layout) : null;
            var position = _plan.GetPhysicalSignal(PhysicalAddress(address, layout));
            bool compatible = reservation.Output.Kind == "axis" ? signal?.Kind == "axis" : signal?.Kind is "button" or "hat";
            var route = compatible && signal is not null
                ? NativePassThrough(address, signal, reservation.Output, settings.Profile.BaseMode) : null;
            string? reason = control is null ? "Control unavailable"
                : IsGremlinModifier(address) ? "Used as the software shift control"
                : position is { IsButtonOffPosition: true } ? position.ToString()
                : signal is null ? "Awaiting physical input"
                : route is null ? reservation.Output.Kind == "axis" ? "Learn an axis" : "Learn a button or POV direction"
                : usedInputs.Contains((route.Source, route.Mode == NativeShiftMode)) ? "Physical input already routed"
                : usedOutputs.Contains(reservation.Output) ? "vJoy output already assigned"
                : null;
            if (reason is null && route is not null)
            {
                usedInputs.Add((route.Source, route.Mode == NativeShiftMode));
                usedOutputs.Add(reservation.Output);
            }
            resolved.Add(new NativeReservationResolution(reservation, control?.Name ?? address.Control, signal,
                reason is null ? route : null, reason));
        }
        return resolved;
    }

    private void SetNativeVisualRoute(GameTarget game, ControlAddress address, int deviceId, GremlinOutput? output)
    {
        string scope = ScopeOf(game);
        var settings = NativeSettings(game);
        var reserved = EditingMode(game, settings.Profile) == settings.Profile.BaseMode
            ? settings.ReservedOutputs.FirstOrDefault(item => item.Address == address) : null;
        if (output is null)
        {
            if (deviceId == 0 && reserved is not null)
            {
                RemoveNativeVisualRoute(game, address, reserved.Output);
                return;
            }
            _nativeOutputSelections[(scope, address)] = deviceId;
            return;
        }
        if (reserved is not null)
        {
            if (!CanReserveOutput(settings, address, output))
            {
                Notify($"Choose a free vJoy {reserved.Output.Kind} for this reservation.");
                return;
            }
            _nativeOutputSelections.Remove((scope, address));
            SaveNativeSettings(game, settings with
            {
                ReservedOutputs = settings.ReservedOutputs.Select(item => item.Address == address ? item with { Output = output } : item).ToArray()
            });
            QueueDiagramRefresh();
            QueuePatchBayRefresh();
            return;
        }
        if (KnownSignal(address) is not { } signal)
        {
            Notify("Learn or choose the physical input before routing it.");
            return;
        }
        if (output.Kind == "axis" ? signal.Kind != "axis" : signal.Kind is not ("button" or "hat"))
        {
            Notify("Choose an output compatible with the physical input.");
            return;
        }
        _nativeOutputSelections.Remove((scope, address));
        var planned = NativePassThrough(address, signal, output, EditingMode(game, settings.Profile));
        var routes = settings.Profile.Routes.ToList();
        int index = routes.FindIndex(route => route.Source == planned.Source &&
            (route.Mode ?? settings.Profile.BaseMode) == planned.Mode &&
            (route.Stack.Count > 0 || route.Kind == RuntimeRouteKind.PassThrough) &&
            RuntimeStack.Outputs(route).ToArray() is [var existing] && (existing.Kind == planned.Output.Kind ||
                existing.Kind is RuntimeOutputKind.Button or RuntimeOutputKind.Hat && planned.Output.Kind is RuntimeOutputKind.Button or RuntimeOutputKind.Hat));
        bool live = false;
        if (index < 0)
            routes.Add(planned);
        else
        {
            var previous = RuntimeStack.Outputs(routes[index]).Single();
            if (previous.Kind == RuntimeOutputKind.Axis && previous != planned.Output &&
                !_nativePlanDirty && _liveScope == scope && _nativeEngine is { IsRunning: true } engine &&
                !routes.Where(r => (r.Mode ?? settings.Profile.BaseMode) == planned.Mode)
                    .SelectMany(RuntimeStack.Outputs).Contains(planned.Output) &&
                !settings.ReservedOutputs.Any(item => item.Output == output))
                live = engine.RetargetAxes(planned.Mode ?? settings.Profile.BaseMode, new() { [previous] = planned.Output });
            routes[index] = WithTerminalOutputs(routes[index], [planned.Output]);
        }
        SaveNativeSettings(game, settings with { Profile = settings.Profile with { Routes = routes } });
        if (live) _nativePlanDirty = false;
        QueueDiagramRefresh();
        QueuePatchBayRefresh();
    }

    private static bool CanReserveOutput(NativePlanSettings settings, ControlAddress address, GremlinOutput output) =>
        settings.ReservedOutputs.Any(item => item.Address == address && (item.Output.Kind == "axis") == (output.Kind == "axis")) &&
        !settings.ReservedOutputs.Any(item => item.Address != address && item.Output == output) &&
        !settings.Profile.Routes.SelectMany(RuntimeStack.Outputs).Concat(settings.Profile.Scripts.SelectMany(s => s.Outputs.Values)).Any(target => VirtualOutput(target) == output);

    internal void EditNativeOutputReservation(Window owner, NativeOutputReservation reservation)
    {
        if (_startingNative || SelectedGame is not { } game)
            return;
        var settings = NativeSettings(game);
        var choices = VisibleVJoyOutputs(game).Where(output => (output.Kind != "button" || output.InputId <= GremlinButtonLimit(game)) &&
            CanReserveOutput(settings, reservation.Address, output)).Distinct()
            .OrderBy(output => output != reservation.Output).ThenBy(output => output.DeviceId).ThenBy(output => output.InputId).ToArray();
        if (choices.Length == 0)
        {
            ShowNativeMessage($"No free vJoy {reservation.Output.Kind} outputs are available for this reservation.");
            return;
        }
        if (ReviewWindow.Pick(owner, "Reassign reserved output", choices) is { } output && output != reservation.Output)
        {
            SetNativeVisualRoute(game, reservation.Address, output.DeviceId, output);
            UpdateControl();
        }
    }

    internal void RemoveNativeOutputReservation(NativeOutputReservation reservation)
    {
        if (!_startingNative && SelectedGame is { } game &&
            NativeSettings(game).ReservedOutputs.Contains(reservation) &&
            RemoveNativeVisualRoute(game, reservation.Address, reservation.Output))
            UpdateControl();
    }

    private bool RemoveNativeVisualRoute(GameTarget game, ControlAddress address, GremlinOutput output)
    {
        var settings = NativeSettings(game);
        var reserved = settings.ReservedOutputs.Where(item => item.Address != address || item.Output != output).ToArray();
        if (reserved.Length < settings.ReservedOutputs.Count)
        {
            _nativeOutputSelections.Remove((ScopeOf(game), address));
            SaveNativeSettings(game, settings with { ReservedOutputs = reserved });
            QueueDiagramRefresh();
            QueuePatchBayRefresh();
            return true;
        }
        if (KnownSignal(address) is not { } signal)
            return false;
        var mode = address.Layer == GremlinShiftLayer ? NativeShiftMode : EditingMode(game, settings.Profile);
        var source = new RuntimeSource(address.Device, signal.Token);
        var routes = settings.Profile.Routes.Where(route => route.Source != source ||
            (route.Mode ?? settings.Profile.BaseMode) != mode || route.Stack.Count > 0 ||
            route.Kind != RuntimeRouteKind.PassThrough || VirtualOutput(route.Output) != output).ToArray();
        if (routes.Length == settings.Profile.Routes.Count)
            return false;
        SaveNativeSettings(game, settings with { Profile = settings.Profile with { Routes = routes } });
        QueueDiagramRefresh();
        return true;
    }

    private IReadOnlyList<GremlinRouteView> ProjectNativeRoutes(GameTarget game, IReadOnlyList<HardwareDefinition> layouts,
        ControlAddress? only)
    {
        var settings = NativeSettings(game);
        var profile = settings.Profile;
        var reservations = ResolveNativeReservations(settings).ToDictionary(item => item.Reservation.Address);
        var routes = profile.Routes.Concat(reservations.Values.Select(item => item.Route).OfType<RuntimeRoute>())
            .SelectMany(route => RuntimeStack.Sources(route).Distinct()
            .Select(source => (source, route))).ToLookup(item => item.source, item => item.route);
        var placed = new HashSet<(RuntimeSource Source, RuntimeRoute Route)>();
        var rows = new List<GremlinRouteView>();
        foreach (var layout in layouts)
        {
            if (only is not null && only.Device != layout.Id)
                continue;
            var addresses = only is not null ? [only] : InputLayers(layout)
                .SelectMany(layer => layout.Controls.Select(control => new ControlAddress(layout.Id, control.Id, layer)));
            foreach (var address in addresses)
            {
                if (IsGremlinModifier(address))
                    continue;
                if (reservations.TryGetValue(address, out var reserved) && EditingMode(game, profile) == profile.BaseMode)
                    rows.Add(new GremlinRouteView(layout.Id, address, reserved.Signal, new SwgTarget(reserved.Reservation.Output, null),
                        false, false, false, layout.Name, profile.BaseMode, reserved.PendingReason));
                var signal = KnownSignal(address, layout);
                var physicalAddress = PhysicalAddress(address, layout);
                var previous = _plan.GetPhysicalSignal(physicalAddress) ?? _plan.UnlearnedSignal(physicalAddress);
                if ((signal ?? previous) is not { } sourceSignal)
                    continue;
                var source = new RuntimeSource(layout.Id, sourceSignal.Token);
                var mode = address.Layer == GremlinShiftLayer ? NativeShiftMode : EditingMode(game, profile);
                var matching = routes[source].Where(route => (route.Mode ?? profile.BaseMode) == mode).ToArray();
                bool inherited = false;
                var seen = new HashSet<string>();
                while (matching.Length == 0 && seen.Add(mode))
                {
                    string? parent = mode == NativeShiftMode ? profile.BaseMode : profile.Modes.FirstOrDefault(m => m.Name == mode)?.Parent;
                    if (parent is null) break;
                    mode = parent;
                    inherited = true;
                    matching = routes[source].Where(route => (route.Mode ?? profile.BaseMode) == mode).ToArray();
                }
                foreach (var route in matching)
                {
                    placed.Add((source, route));
                    if (ReferenceEquals(route, reserved?.Route))
                        continue;
                    foreach (var target in NativeRouteTargets(route))
                        rows.Add(new GremlinRouteView(layout.Id, address, signal, target,
                            inherited, false, signal is not null && _plan.GetSignal(PhysicalAddress(address, layout)) is null,
                            layout.Name, mode, previous is { IsButtonOffPosition: true } ? previous.ToString() :
                                signal is null ? "Awaiting physical input" : null));
                }
            }
        }
        if (only is null)
        {
            var names = NativeDeviceNames(game);
            foreach (var route in profile.Routes)
                if (!placed.Contains((route.Source, route)))
                    foreach (var target in NativeRouteTargets(route))
                        rows.Add(new GremlinRouteView(route.Source.DeviceSlot, null, InputSignal.Parse(route.Source.Input),
                            target, false, false, false, names.GetValueOrDefault(route.Source.DeviceSlot), route.Mode));
        }
        return rows;
    }

    private IReadOnlyList<GremlinOutput> VisibleVJoyOutputs(GameTarget game)
    {
        if (OutputFor(game) != OutputMode.VcpNative)
            return _profiles.Gremlin?.Outputs ?? VJoyOutputs.Read() ?? [];
        var settings = NativeSettings(game);
        if (settings.VJoyEnabled == false)
            return [];
        var installedHats = DriverVJoyConfiguration.Read().Devices.SelectMany(device =>
            Enumerable.Range(1, device.Hats).SelectMany(index => GremlinOutput.HatDirections(device.Id, index)));
        return (VJoyOutputs.Read() ?? []).Concat(installedHats).Where(output => !settings.DisabledVirtualDevices.Contains(output.DeviceId) &&
            !settings.VirtualDevices.Any(device => device.Id == output.DeviceId))
            .Concat(settings.VirtualDevices.SelectMany(device => device.Axes.Select(axis => new GremlinOutput(device.Id, "axis", axis))
                .Concat(Enumerable.Range(1, device.Buttons).Select(button => new GremlinOutput(device.Id, "button", button)))
                .Concat(Enumerable.Range(1, device.Hats).SelectMany(index => GremlinOutput.HatDirections(device.Id, index)))))
            .ToArray();
    }

    private static IEnumerable<SwgTarget> NativeRouteTargets(RuntimeRoute route) =>
        RuntimeStack.Outputs(route).Select(output =>
            VirtualOutput(output) is { } target ? new SwgTarget(target, null) :
            output.Kind == RuntimeOutputKind.Keyboard && output.Keys is [var key] ?
                new SwgTarget(null, new SwgKey(key.Code, key.Extended)) : null).OfType<SwgTarget>().Distinct();

    private static GremlinOutput? VirtualOutput(RuntimeOutput? output) => ClassicVJoy.FromRuntime(output);
}
