using VisualControlsBinder.Games;

namespace VisualControlsBinder.Planner;

// Compare two successful reads of the same target. Neither a missing device
// nor a failed read is evidence that the player removed all its bindings.
internal static class GameBindingChanges
{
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
