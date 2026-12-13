using VisualControlsBinder.Games;

namespace VisualControlsBinder.Planner;

// Compare two successful reads of the same target. Neither a missing device
// nor a failed read is evidence that the player removed all its bindings.
internal static class GameBindingChanges
{
    // A custom plan stores its visible assignments in Edits. Rewired also
    // keeps the last applied outputs so the writer can undo just those rows.
    // Built-in vJoy writers keep applied assignments in GameBindings instead.
    internal static int ApplySaved(BindingPlan plan, string scope, string? profile,
        IReadOnlyDictionary<GremlinOutput, RoutedBindingRead> saved, IEnumerable<GremlinRouteView> routes,
        IReadOnlyList<GameAction> actions, bool custom, bool overwrite,
        IReadOnlyDictionary<GremlinOutput, RoutedBindingRead>? previous = null)
    {
        var settings = plan.NativeSettings(scope);
        var journal = settings.GameBindings.ToList();
        var edits = plan.Edits.ToList();
        var inputs = routes.Where(r => !r.Inherited && r.Address != null && r.Target.Output != null)
            .Select(r => (Address: r.Address!, Output: r.Target.Output!)).Distinct().ToArray();
        var addresses = inputs.ToLookup(r => r.Output, r => r.Address);
        var outputs = inputs.ToLookup(r => (r.Address, r.Output.Kind), r => r.Output);
        var catalog = actions.ToLookup(a => (a.Map, a.Id));
        int changed = 0;
        foreach (var (output, snapshot) in saved)
        {
            if (snapshot.Status != null || addresses[output].ToArray() is not [var address] ||
                custom && outputs[(address, output.Kind)].Count() != 1)
                continue;
            bool InPlan(BindingEdit edit) => edit.Game == scope && edit.Address == address &&
                (custom ? !edit.ViaVJoy && edit.Action.IsAxis == (output.Kind == "axis") :
                    edit.ViaVJoy && edit.RoutedOutput == output);
            bool Applied(BindingEdit edit) => edit.RoutedOutput == output &&
                (profile == null || edit.RoutedProfile == null ||
                    string.Equals(edit.RoutedProfile, profile, StringComparison.OrdinalIgnoreCase));
            bool Matches(BindingEdit edit, GameBinding row) =>
                edit.Action.Map == row.Map && edit.Action.Id == row.Action &&
                edit.Activation == row.Activation && edit.NativeActivation == row.NativeActivation;
            var rows = snapshot.Bindings.Distinct().ToArray();
            GameAction? Resolve(GameBinding row) =>
                catalog[(row.Map, row.Action)].FirstOrDefault(a => a.IsAxis == (output.Kind == "axis"));
            if (rows.Any(row => Resolve(row) == null))
                continue;
            bool occupied = edits.Any(InPlan) || (!custom && journal.Any(Applied));
            if (previous is not null)
            {
                if (!previous.TryGetValue(output, out var old) || old.Status != null)
                    continue;
                var removed = old.Bindings.Except(rows).ToArray();
                rows = rows.Except(old.Bindings).ToArray();
                if (removed.Length == 0 && rows.Length == 0)
                    continue;
                changed += edits.RemoveAll(e => InPlan(e) && removed.Any(row => Matches(e, row)));
                journal.RemoveAll(e => Applied(e) && removed.Any(row => Matches(e, row)));
            }
            else if (overwrite)
            {
                bool Keep(BindingEdit e) => e.RemoveInput == null && rows.Any(row => Matches(e, row));
                changed += edits.RemoveAll(e => InPlan(e) && (!custom || !Keep(e)));
                int removed = journal.RemoveAll(e => Applied(e) && (e.Address != address || !Keep(e)));
                if (!custom)
                    changed += removed;
            }

            foreach (var row in rows)
            {
                var action = Resolve(row)!;
                var pending = edits.FirstOrDefault(e => InPlan(e) && Matches(e, row));
                bool applied = journal.Any(e => Applied(e) && Matches(e, row));
                bool fill = previous is null && !overwrite;
                if (fill && occupied && (!custom || pending is null))
                    continue;
                var edit = pending ?? new BindingEdit(scope, address, action)
                {
                    OutputModeExplicit = true, Activation = row.Activation, NativeActivation = row.NativeActivation
                };
                if (custom && pending is null)
                {
                    edits.Add(edit);
                    changed++;
                }
                // Remember already-matching custom edits as well. Otherwise
                // subsequently unassigning one would leave the game row behind.
                if (!applied && (!custom || action.Rewired != null))
                {
                    journal.Add(edit with { ViaVJoy = true, RoutedOutput = output, RoutedProfile = profile });
                    if (!custom)
                        changed++;
                }
            }
        }
        if (!plan.Edits.SequenceEqual(edits))
        {
            plan.Edits.Clear();
            plan.Edits.AddRange(edits);
        }
        if (!settings.GameBindings.SequenceEqual(journal))
        {
            plan.SetNativeSettings(scope, settings with { GameBindings = journal });
            changed = Math.Max(1, changed);
        }
        return changed;
    }

    internal static int Merge(BindingPlan plan, string scope, string? profile,
        IReadOnlyDictionary<GremlinOutput, RoutedBindingRead> before,
        IReadOnlyDictionary<GremlinOutput, RoutedBindingRead> after,
        IEnumerable<GremlinRouteView> routes, IReadOnlyList<GameAction> actions)
    {
        var settings = plan.NativeSettings(scope);
        var applied = settings.GameBindings.ToList();
        var addresses = routes.Where(row => !row.Inherited && row.Target.Output is not null && row.Address is not null)
            .ToLookup(row => row.Target.Output!, row => row.Address!);
        var catalog = actions.ToLookup(action => (action.Map, action.Id));
        int changes = 0;
        foreach (var (output, current) in after)
        {
            if (current.Status is not null || !before.TryGetValue(output, out var old) || old.Status is not null)
                continue;
            var removed = old.Bindings.Except(current.Bindings).ToArray();
            var added = current.Bindings.Except(old.Bindings).ToArray();
            if (removed.Length == 0 && added.Length == 0)
                continue;

            // Pending edits are separate from the last applied plan. Retire an
            // old assignment only when it was actually seen in the previous save.
            bool Matches(BindingEdit edit, GameBinding row) =>
                edit.RoutedOutput == output && edit.Action.Map == row.Map && edit.Action.Id == row.Action &&
                edit.Activation == row.Activation && edit.NativeActivation == row.NativeActivation;
            changes += applied.RemoveAll(edit => edit.RemoveInput is null
                ? removed.Any(row => Matches(edit, row))
                : added.Any(row => Matches(edit, row)));

            if (addresses[output].Distinct().Take(2).ToArray() is not [var address])
                continue;
            foreach (var row in added)
            {
                if (applied.Any(edit => Matches(edit, row)) ||
                    plan.Edits.Any(edit => edit.Game == scope && edit.ViaVJoy && Matches(edit, row)))
                    continue;
                var action = catalog[(row.Map, row.Action)].FirstOrDefault(a => a.IsAxis == (output.Kind == "axis"));
                if (action is null)
                    continue;
                applied.Add(new BindingEdit(scope, address, action)
                {
                    OutputModeExplicit = true, ViaVJoy = true, RoutedOutput = output, RoutedProfile = profile,
                    Activation = row.Activation, NativeActivation = row.NativeActivation
                });
                changes++;
            }
        }
        if (changes > 0)
            plan.SetNativeSettings(scope, settings with { GameBindings = applied });
        return changes;
    }
}
