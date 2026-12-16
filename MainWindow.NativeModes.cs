using System.Windows;
using VisualControlsBinder.Planner;
using VisualControlsBinder.Games;
using VisualControlsBinder.Runtime;

namespace VisualControlsBinder;

public partial class MainWindow
{
    private string? _editingMode;
    private BindingPlan? _modePlan;
    private string? _modeScope;
    private bool _loadingModes;

    private string EditingMode(GameTarget game, RuntimeProfile profile) =>
        _modePlan == _plan && _modeScope == ScopeOf(game) && _editingMode is { } name &&
        profile.Modes.Any(mode => mode.Name == name) ? name : profile.BaseMode;

    private void RefreshEditorModes(GameTarget game)
    {
        var profile = NativeSettings(game).Profile;
        var modes = profile.Modes.Select(mode => mode.Name).Prepend(profile.BaseMode)
            .Where(name => name != NativeShiftMode).Distinct().ToArray();
        _loadingModes = true;
        try
        {
            if (!EditModePicker.Items.Cast<string>().SequenceEqual(modes))
                EditModePicker.ItemsSource = modes;
            EditModePicker.SelectedItem = EditingMode(game, profile);
            EditModePicker.IsEnabled = modes.Length > 1 && Layer != GremlinShiftLayer;
            var activeMode = Layer == GremlinShiftLayer ? NativeShiftMode : EditingMode(game, profile);
            MacroButton.Content = CurrentAddress is { } selected && KnownSignal(selected) is { } input &&
                profile.Routes.Any(route => route.Source == new RuntimeSource(selected.Device, input.Token) &&
                    (route.Mode ?? profile.BaseMode) == activeMode && route.Output.Macro != null)
                ? "Edit macro…" : "Macro…";
            MacroButton.IsEnabled = CurrentAddress is { } address && !IsGremlinModifier(address) &&
                KnownSignal(address) is { Kind: "button" or "hat", IsButtonOffPosition: false };
        }
        finally { _loadingModes = false; }
    }

    private void EditModeChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loadingModes || EditModePicker.SelectedItem is not string name || SelectedGame is not { } game) return;
        _modePlan = _plan;
        _modeScope = ScopeOf(game);
        _editingMode = name;
        _nativeOutputSelections.Clear();
        UpdateControl();
        QueuePatchBayRefresh();
    }

    private void ManageModes(object sender, RoutedEventArgs e) => EditNativeModes(this);

    private void EditControlMacro(object sender, RoutedEventArgs e)
    {
        if (_startingNative || SelectedGame is not { } game || CurrentAddress is not { } address ||
            KnownSignal(address) is not { Kind: "button" or "hat", IsButtonOffPosition: false } signal) return;
        var settings = NativeSettings(game);
        var profile = settings.Profile;
        var mode = address.Layer == GremlinShiftLayer ? NativeShiftMode : EditingMode(game, profile);
        var source = new RuntimeSource(address.Device, signal.Token);
        var current = profile.Routes.FirstOrDefault(route => route.Source == source &&
            (route.Mode ?? profile.BaseMode) == mode && route.Stack.Count == 0 && route.Kind == RuntimeRouteKind.PassThrough &&
            route.Output.Kind == RuntimeOutputKind.Keyboard);
        var template = current ?? new RuntimeRoute(source, RuntimeRouteKind.PassThrough,
            new RuntimeOutput(0, RuntimeOutputKind.Keyboard, 0) { Macro = new KeyboardMacro([new MacroStep([], 80, 80)], 1) })
            { Mode = mode };
        var modes = EffectiveNativeProfile(game).Modes.Select(item => item.Name).Prepend(profile.BaseMode).Append(mode).Distinct().ToArray();
        if (NativeRouteEditor.Edit(this, template, NativeDeviceNames(game), modes, fixedPrimarySource: source) is not { } result)
            return;
        var routes = profile.Routes.ToList();
        if (current is null) routes.Add(result);
        else routes[routes.IndexOf(current)] = result;
        ApplyNativeEditorChanges(game, settings with { Profile = profile with { Routes = routes } });
    }

    internal void EditNativeModes(Window owner)
    {
        if (_startingNative || SelectedGame is not { } game)
            return;
        var settings = NativeSettings(game);
        if (NativeModesEditor.Edit(owner, settings.Profile, NativeDeviceNames(game), NativeShiftMode) is { } profile)
            ApplyNativeEditorChanges(game, settings with { Profile = profile });
    }
}
