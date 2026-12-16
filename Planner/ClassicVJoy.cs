using VisualControlsBinder.Games;
using VisualControlsBinder.Runtime;

namespace VisualControlsBinder.Planner;

internal static class ClassicVJoy
{
    internal static DriverVJoyDevice Layout(ClassicStarWarsEdition edition) =>
        new(1, 28, edition.DosConfig != null ? [1, 2] : edition.Id == "x-wing-alliance" ? [1, 2, 3, 6] : [1, 2, 3], 1, false);

    internal static bool Fits(DriverVJoyDevice device, GremlinOutput output) =>
        output.DeviceId == device.Id && output.Kind switch
        {
            "axis" => device.Axes.Contains(output.InputId),
            "button" => output.InputId >= 1 && output.InputId <= device.Buttons,
            "hat" => output.InputId == 1 && output.Direction.Length != 0,
            _ => false
        };

    internal static int Configure(BindingPlan plan, string scope, DriverVJoyDevice device)
    {
        var settings = plan.NativeSettings(scope);
        var outputs = settings.Profile.Routes.SelectMany(RuntimeStack.Outputs).Concat(settings.Profile.Scripts.SelectMany(s => s.Outputs.Values)).Select(FromRuntime).OfType<GremlinOutput>()
            .Concat(settings.ReservedOutputs.Select(item => item.Output))
            .Concat(settings.GameBindings.Concat(plan.Edits.Where(edit => edit.Game == scope && edit.ViaVJoy))
                .Select(edit => edit.RoutedOutput).OfType<GremlinOutput>()).Distinct().ToArray();
        var used = outputs.Where(output => Fits(device, output)).ToHashSet();
        var replacements = new Dictionary<GremlinOutput, GremlinOutput>();
        var axes = device.Axes.Select(index => new GremlinOutput(1, "axis", index));
        var hats = GremlinOutput.HatDirections(1, 1);
        var buttons = Enumerable.Range(1, device.Buttons).Select(index => new GremlinOutput(1, "button", index));
        int overflow = 0;
        foreach (var output in outputs.Where(output => !Fits(device, output)).OrderBy(output => output.Kind == "button"))
        {
            var choices = output.Kind switch { "axis" => axes, "hat" => hats, _ => buttons.Concat(hats) };
            var replacement = choices.OrderBy(candidate => candidate.Kind != output.Kind)
                .ThenBy(candidate => candidate.InputId != output.InputId || candidate.HatAngle != output.HatAngle)
                .FirstOrDefault(used.Add);
            if (replacement is null)
                overflow++;
            else
                replacements[output] = replacement;
        }

        GremlinOutput Map(GremlinOutput output) => replacements.GetValueOrDefault(output, output);
        BindingEdit Edit(BindingEdit edit) => edit.RoutedOutput is { } output && replacements.ContainsKey(output)
            ? edit with { RoutedOutput = Map(output) } : edit;
        RuntimeOutput Target(RuntimeOutput value) =>
            FromRuntime(value) is { } key && replacements.TryGetValue(key, out var next)
                ? value with { DeviceId = 1, Index = next.InputId, HatAngle = next.HatAngle,
                    Kind = next.Kind == "hat" ? RuntimeOutputKind.Hat : value.Kind } : value;
        RuntimeStackStep Step(RuntimeStackStep step) => step with
        {
            Transform = Route(step.Transform), SecondaryBranch = step.SecondaryBranch.Select(Step).ToArray()
        };
        RuntimeRoute Route(RuntimeRoute route) => route with
        {
            Output = Target(route.Output), SecondaryOutput = route.SecondaryOutput is { } second ? Target(second) : null,
            Stack = route.Stack.Select(Step).ToArray()
        };

        for (int i = 0; i < plan.Edits.Count; i++)
            if (plan.Edits[i].Game == scope && plan.Edits[i].ViaVJoy)
                plan.Edits[i] = Edit(plan.Edits[i]);
        plan.SetNativeSettings(scope, settings with
        {
            VirtualDevices = [device], DisabledVirtualDevices = Enumerable.Range(2, 15).ToArray(),
            GameVJoyDeviceId = 1, VJoyEnabled = true,
            Profile = settings.Profile with { Routes = settings.Profile.Routes.Select(Route).ToArray() },
            ReservedOutputs = settings.ReservedOutputs.Select(item => item with { Output = Map(item.Output) }).ToArray(),
            GameBindings = settings.GameBindings.Select(Edit).ToArray()
        });
        return overflow;
    }

    internal static GremlinOutput? FromRuntime(RuntimeOutput? output) => output?.Kind switch
    {
        RuntimeOutputKind.Axis => new GremlinOutput(output.DeviceId, "axis", output.Index),
        RuntimeOutputKind.Hat => new GremlinOutput(output.DeviceId, "hat", output.Index) { HatAngle = output.HatAngle },
        RuntimeOutputKind.Button => new GremlinOutput(output.DeviceId, "button", output.Index),
        _ => null
    };
}
