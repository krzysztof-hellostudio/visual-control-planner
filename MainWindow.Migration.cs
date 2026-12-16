using System.Windows;
using VisualControlsBinder.Hardware;
using VisualControlsBinder.Planner;
using VisualControlsBinder.Runtime;

namespace VisualControlsBinder;

public partial class MainWindow
{
    private void MigrateControls(object sender, RoutedEventArgs e)
    {
        if (_hardware is not { } source || SelectedGame is not { } game || _startingNative || _exportInProgress || IsGuidedLearning)
        {
            Notify("Select the controller you want to move bindings from.");
            return;
        }
        var targets = PlannedLayouts().Where(layout => layout.Id != source.Id).ToArray();
        if (targets.Length == 0)
        {
            Notify("Use Add controllers to add a destination first.");
            return;
        }
        var scope = ScopeOf(game);
        var original = _plan;
        string Describe(ControlAddress address)
        {
            var settings = _plan.NativeSettings(scope);
            var names = _plan.Edits.Concat(settings.GameBindings).Where(edit => edit.Game == scope &&
                edit.Address == address && edit.RemoveInput == null).Select(edit => edit.Action.Name).ToList();
            names.AddRange(settings.Shortcuts.Where(s => s.Address == address).Select(s => s.Action.Name));
            names.AddRange(settings.Xbox.Where(m => m.Address == address).Select(m => "Xbox " + XboxRuntimeOutput.Labels[m.Target - 1]));
            names.AddRange(settings.ReservedOutputs.Where(r => r.Address == address).Select(r => r.Output.ToString()));
            names.AddRange(_plan.VirtualRoutes.Where(r => r.Game == scope && r.Address == address && r.Output != null)
                .Select(r => r.Output!.ToString()));
            if (MigrationSource(address) is { } input)
            {
                foreach (var route in settings.Profile.Routes.Where(r => MigrationMatches(r, input, address)))
                    names.AddRange(RuntimeStack.Outputs(route).Select(output => VirtualOutput(output)?.ToString() ?? "Keyboard"));
                if (settings.Profile.Shifts.Any(s => s.Source == input)) names.Add("Mode switch");
            }
            if (_plan.IsHardwareShift(address)) return "Hardware modifier";
            if (ActiveGremlinShift is { Behavior: not null } shift && shift.Address == address) names.Add("Software modifier");
            return string.Join(" · ", names.Distinct());
        }

        var window = new ControlMigrationWindow(source, targets, LoadPhoto, InputLayers, Describe, moves =>
        {
            if (_plan != original || SelectedGame != game || ScopeOf(game) != scope)
                throw new InvalidOperationException("The active plan changed. Reopen Migrate controls.");
            MoveBindings(scope, moves);
        }) { Owner = this };
        if (window.ShowDialog() != true) return;
        _nativeOutputSelections.Clear();
        _nativePlanDirty |= _liveScope == scope;
        RefreshNativePlay();
        UpdateControl();
        QueuePatchBayRefresh();
        Notify(_liveScope == scope ? "Moved bindings. Reactivate to use the changes." : "Moved bindings in this plan. Save when ready.");
    }

    private RuntimeSource? MigrationSource(ControlAddress address) =>
        (KnownSignal(address) ?? _plan.UnlearnedSignal(PhysicalAddress(address, FindPlannedLayout(address.Device)))) is { } signal
            ? new RuntimeSource(address.Device, signal.Token) : null;

    private static bool MigrationMatches(RuntimeRoute route, RuntimeSource source, ControlAddress from) =>
        (route.Mode == NativeShiftMode) == (from.Layer == GremlinShiftLayer) && RuntimeStack.Sources(route).Contains(source);

    internal void MoveBindings(string scope, IReadOnlyDictionary<ControlAddress, ControlAddress> moves)
    {
        var settings = _plan.NativeSettings(scope);
        var profile = settings.Profile;
        var shift = _plan.GetGremlinShift(scope);
        var reserved = settings.ReservedOutputs.ToList();
        ControlAddress Move(ControlAddress a) => moves.TryGetValue(a, out var target) ? target : a;
        static InvalidOperationException Occupied(ControlAddress a) =>
            new($"The destination {a.Control} already has a binding on this layer. Pick a free control or clear it first.");
        if (moves.Values.Distinct().Count() != moves.Count) throw new InvalidOperationException("Choose a separate destination for each input.");
        var translations = new Dictionary<(RuntimeSource Input, bool Software), (ControlAddress Target, RuntimeSource? Input)>();
        foreach (var (from, to) in moves)
        {
            if (from.Device == to.Device || _plan.IsHardwareShift(from) || _plan.IsHardwareShift(to))
                throw new InvalidOperationException("Choose a different controller and leave hardware modifiers on their own devices.");
            if (to.Layer == GremlinShiftLayer && (shift?.Behavior == null || from == shift.Address))
                throw new InvalidOperationException("Set up a separate software modifier first.");
            if (_plan.Edits.Concat(settings.GameBindings).Any(e => e.Game == scope && e.Address == to && e.RemoveInput == null) ||
                settings.Xbox.Any(m => m.Address == to) || settings.Shortcuts.Any(s => s.Address == to) ||
                reserved.Any(r => r.Address == to) || _plan.VirtualRoutes.Any(r => r.Game == scope && r.Address == to && r.Output != null) ||
                shift is { Behavior: not null } && shift.Address == to) throw Occupied(to);
            var target = KnownSignal(to) is { } signal ? new RuntimeSource(to.Device, signal.Token) : null;
            if (target != null && (profile.Routes.Any(r => MigrationMatches(r, target, to)) || profile.Shifts.Any(s => s.Source == target)))
                throw Occupied(to);
            if (MigrationSource(from) is { } input && !translations.TryAdd((input, from.Layer == GremlinShiftLayer), (to, target)))
                throw new InvalidOperationException("Two source controls share an input. Move one at a time.");
        }

        List<RuntimeRoute> changed = [];
        RuntimeSource Translate(RuntimeSource source, bool software)
        {
            if (!translations.TryGetValue((source, software), out var move)) return source;
            return move.Input ?? throw new InvalidOperationException($"Learn {move.Target.Control} on the destination first to move this route stack or mode switch.");
        }
        foreach (var route in profile.Routes)
        {
            bool software = route.Mode == NativeShiftMode;
            if (!RuntimeStack.Sources(route).Any(s => translations.ContainsKey((s, software))))
            {
                changed.Add(route);
                continue;
            }
            string? mode = route.Mode;
            if (translations.TryGetValue((route.Source, software), out var mapping))
            {
                if (mapping.Input == null && route.Stack.Count == 0 && route.Kind == RuntimeRouteKind.PassThrough &&
                    route.Curve == null && (software || mode == null || mode == profile.BaseMode) && VirtualOutput(route.Output) is { } output)
                {
                    reserved.Add(new NativeOutputReservation(mapping.Target, output));
                    continue;
                }
                if (mapping.Target.Layer == GremlinShiftLayer && !software && mode != null && mode != profile.BaseMode)
                    throw new InvalidOperationException("A custom mode cannot be folded into software shift. Choose a regular or hardware layer.");
                mode = mapping.Target.Layer == GremlinShiftLayer ? NativeShiftMode : software ? profile.BaseMode : mode;
            }
            foreach (var other in RuntimeStack.Sources(route).Skip(1))
                if (translations.TryGetValue((other, software), out var otherMove) &&
                    (otherMove.Target.Layer == GremlinShiftLayer) != (mode == NativeShiftMode))
                    throw new InvalidOperationException("Move both inputs of this combined route to the same software layer.");
            RuntimeStackStep Step(RuntimeStackStep step) => step with
            {
                Transform = Rewrite(step.Transform),
                SecondaryBranch = step.SecondaryBranch.Select(Step).ToArray()
            };
            RuntimeRoute Rewrite(RuntimeRoute r) => r with
            {
                Source = Translate(r.Source, software),
                Secondary = r.Secondary == null ? null : Translate(r.Secondary, software),
                Stack = r.Stack.Select(Step).ToArray()
            };
            changed.Add(Rewrite(route) with { Mode = mode });
        }
        BindingEdit Edit(BindingEdit edit) => edit.Game == scope && edit.RemoveInput == null
            ? edit with { Address = Move(edit.Address) } : edit;
        var next = settings with
        {
            Profile = profile with { Routes = changed, Shifts = profile.Shifts.Select(s =>
                s with { Source = Translate(s.Source, false) }).ToArray() },
            GameBindings = settings.GameBindings.Select(Edit).ToArray(),
            ReservedOutputs = reserved.Select(r => r with { Address = Move(r.Address) }).ToArray(),
            Xbox = settings.Xbox.Select(m => m with { Address = Move(m.Address) }).ToArray(),
            Shortcuts = settings.Shortcuts.Select(s => s with { Address = Move(s.Address) }).ToArray()
        };
        if (!next.IsValid()) throw new InvalidOperationException("These moves conflict with another assignment. Pick separate destinations.");
        var edits = _plan.Edits.Select(Edit).ToList();
        var routes = _plan.VirtualRoutes.Select(r => r.Game == scope ? r with { Address = Move(r.Address) } : r).ToList();
        _plan.SetNativeSettings(scope, next);
        _plan.Edits = edits;
        _plan.VirtualRoutes = routes;
        if (shift?.Behavior != null && moves.TryGetValue(shift.Address, out var modifier))
            _plan.SetGremlinShift(scope, modifier, shift.Behavior, shift.BaseMode);
    }
}
