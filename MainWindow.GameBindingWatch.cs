using System.IO;
using VisualControlsBinder.Games;
using VisualControlsBinder.Inputs;
using VisualControlsBinder.Planner;

namespace VisualControlsBinder;

public partial class MainWindow
{
    private GameBindingWatch? _gameBindingWatch;
    private IReadOnlyDictionary<GremlinOutput, RoutedBindingRead> _lastGameBindings = new Dictionary<GremlinOutput, RoutedBindingRead>();
    private readonly Dictionary<GremlinOutput, GameBinding[]> _deviceBindings = [];

    private void StopGameBindingWatch()
    {
        _gameBindingWatch?.Dispose();
        _gameBindingWatch = null;
        _lastGameBindings = new Dictionary<GremlinOutput, RoutedBindingRead>();
        _deviceBindings.Clear();
    }

    private void TrackNewGameOutputs(GameTarget game)
    {
        if (_gameBindingWatch is null || SelectedGame != game || !UsesVirtualRoutes(game))
            return;
        try
        {
            // Keep the previous read for existing outputs. A save may still
            // be waiting for the file watcher when a new route is added.
            var previous = _lastGameBindings;
            _lastGameBindings = ReadGameSnapshot(game).ToDictionary(pair => pair.Key, pair =>
                previous.TryGetValue(pair.Key, out var known) && known.Status is null ? known : pair.Value);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException or
            UnauthorizedAccessException or SharpGen.Runtime.SharpGenException)
        {
            Notify($"Waiting for {game.Name} controller profiles. {error.Message}");
        }
    }

    private bool BindingRefreshBusy() =>
        _readingDiagramSources || _startingNative || _exportInProgress || IsGuidedLearning || _capture is not null;

    private void WatchGameBindings(GameTarget game)
    {
        if (_closed || !IsLoaded)
            return;
        var plan = _plan;
        string scope = ScopeOf(game);
        int request = _catalogRequest;
        var watch = _gameBindingWatch = new GameBindingWatch(Dispatcher,
            () => RefreshGameBindings(plan, game, scope, request), BindingRefreshBusy);
        try
        {
            var folder = GameFolder(game);
            if (game.IsMsfs)
            {
                string? selected = plan.SourceProfiles.GetValueOrDefault(MsfsBindingProfileKey(game));
                var saves = MsfsGame.LocateSaves(folder, game.Kind == GameKind.Msfs2024,
                    MsfsCloudBindingWrites.ResolveSelection(selected));
                foreach (var account in saves.Accounts())
                    watch.Add(Path.Combine(account, "containers.index"));
                foreach (var profile in _profiles.Msfs.Where(profile => !profile.IsCloudSave))
                    watch.Add(profile.Path);
                foreach (string location in new[] { saves.Local, saves.Input }.OfType<string>())
                {
                    watch.Add(Path.Combine(location, "*.xml"));
                    watch.Add(Path.Combine(location, "*.inputprofile"));
                }
                foreach (string location in saves.Steam)
                    watch.Add(Path.Combine(location, "inputprofile_*"));
            }
            else if (game.Kind == GameKind.Dcs && _aircraft is { } module)
            {
                watch.Add(Path.Combine(DcsGame.SavedJoystickDirectory(module), "*.diff.lua"));
                foreach (var selected in plan.DcsProfiles?.Where(p => p.ModuleId == module.Id) ?? [])
                    watch.Add(selected.Path);
            }
            else
            {
                watch.Add(CurrentProfilePath(game));
                if (UsesVirtualRoutes(game))
                    watch.Add(RoutedGameProfilePath(game));
                if (game.IsSwg && _profiles.SwgCatalog is { } catalog)
                    foreach (var file in catalog.SourceFiles)
                        watch.Add(file);
                if (game.Kind == GameKind.Il2)
                {
                    if (CurrentProfilePath(game) is { } actions && Il2Game.NeedsCompanion(actions))
                        watch.Add(Il2Profile.CompanionPath(actions));
                    watch.Add(Path.Combine(Il2Game.BindingsDirectory(folder), "profiling.txt"));
                    watch.Add(Path.Combine(Il2Game.BindingsDirectory(folder), "devices.txt"));
                }
                if (game.UsesFileActionCatalog)
                    watch.Add(NativeSettings(game).CustomBindingFile ?? CustomActionOrigin(plan, scope)?.File);
            }
            _lastGameBindings = ReadGameSnapshot(game);
        }
        catch (Exception error)
        {
            Notify($"Could not monitor {game.Name} bindings. {error.Message}");
        }
    }

    private async Task<bool> RefreshGameBindings(BindingPlan plan, GameTarget game, string scope, int request)
    {
        bool Current() => !_closed && IsCurrentGameRequest(plan, game, request) && ScopeOf(game) == scope;
        if (!Current())
            return true;
        if (BindingRefreshBusy())
            return false;
        try
        {
            var previous = _lastGameBindings;
            if (game.IsMsfs)
            {
                // The game also updates containers.index for unrelated settings.
                // Re-read just the controls, not the entire installed package catalog.
                string folder = GameFolder(game);
                string? selected = plan.SourceProfiles.GetValueOrDefault(MsfsBindingProfileKey(game));
                var catalog = _actions;
                var pending = game.Kind == GameKind.Msfs2024 ? _pendingMsfsSelection : null;
                var (profiles, additions, confirmed) = await Task.Run(() =>
                {
                    bool modern = game.Kind == GameKind.Msfs2024;
                    var saved = GameProfiles.ReadMsfsProfiles(folder, modern, selected);
                    var known = catalog.Select(a => (a.Map, a.Id)).ToHashSet();
                    var extra = saved.SelectMany(p => p.CatalogActions())
                        .Select(a => modern ? MsfsGame.SharedAction(a) : a)
                        .Where(a => known.Add((a.Map, a.Id))).ToArray();
                    return (saved.Where(p => p.IsShared).ToArray(), extra, pending?.IsConfirmed() == true);
                });
                if (!Current())
                    return true;
                if (BindingRefreshBusy())
                    return false;
                if (!IsContinuousMsfsSave(_profiles.Msfs, profiles))
                    return false;
                if (confirmed && ReferenceEquals(pending, _pendingMsfsSelection))
                {
                    _pendingMsfsSelection = null;
                    Notify("MSFS 2024 saved the plan’s controller preset selections.");
                }
                if (additions.Length > 0)
                {
                    _actions = PlanningActionCatalog.Merge(_actions, additions);
                    RenderActionList();
                }
                if (profiles.Length == _profiles.Msfs.Length && profiles.All(next =>
                    _profiles.Msfs.Any(old => old.Path == next.Path && old.PresetName == next.PresetName &&
                        old.Instance == next.Instance && old.Category == next.Category && old.Bindings.SequenceEqual(next.Bindings))))
                    return true;
                _profiles = _profiles with { Msfs = profiles };
                RefreshMsfsBindings(game);
                _lastGameBindings = ReadGameSnapshot(game);
            }
            else
            {
                InvalidateRoutedGameBindings();
                await LoadGame();
                if (_closed || !ReferenceEquals(_plan, plan) || game != SelectedGame || request + 1 != _catalogRequest || ScopeOf(game) != scope)
                    return true;
            }
            int changed = 0;
            if (previous.Count > 0 && _lastGameBindings.Count > 0)
                changed = GameBindingChanges.Merge(plan, scope, RoutedGameProfilePath(game), previous, _lastGameBindings,
                    ReadGremlinRoutesForView(game, PlannedLayouts()), _actions);
            UpdateControl();
            QueueDiagramRefresh();
            UpdateProfileButton(game);
            Notify(changed > 0 ? $"Updated the current plan from {game.Name}. Save plan to keep the changes." :
                $"Refreshed {game.Name} bindings.");
            return true;
        }
        catch (Exception error)
        {
            if (Current())
                Notify($"Waiting for {game.Name} to finish saving. {error.Message}");
            return false;
        }
    }

    internal static bool IsContinuousMsfsSave(MsfsBindingProfile[] previous, MsfsBindingProfile[] current)
    {
        foreach (var old in previous)
        {
            bool SameDevice(MsfsBindingProfile next) => next.Instance == old.Instance &&
                next.Category == old.Category && next.SaveContext == old.SaveContext;
            if (current.Any(next => SameDevice(next) && next.IsSelected(old.Path)))
                continue;
            // The game can move a preset to a new container while saving a copy
            // on a second controller. Follow only a unique replacement on the
            // original device. A matching label on another device is insufficient.
            if (!old.IsCloudSave || old.Instance == Guid.Empty || previous.Count(SameDevice) != 1 ||
                current.Where(SameDevice).Take(2).ToArray() is not [var replacement] ||
                replacement.PresetName != old.PresetName)
                return false;
        }
        return true;
    }

    private IReadOnlyDictionary<GremlinOutput, RoutedBindingRead> ReadGameSnapshot(GameTarget game)
    {
        _deviceBindings.Clear();
        if (!UsesVirtualRoutes(game) || !SupportsRoutedGameBindings(game))
            return new Dictionary<GremlinOutput, RoutedBindingRead>();
        var outputs = ReadGremlinRoutesForView(game, PlannedLayouts()).Select(row => row.Target.Output)
            .OfType<GremlinOutput>().Distinct().ToArray();
        if (!UsesDeviceProfileWriter(game))
            return ReadRoutedGameBindings(game, RoutedGameProfilePath(game), outputs);
        var devices = ConnectedVJoyDevices(_connected);
        foreach (var group in outputs.GroupBy(output => output.DeviceId))
        {
            if (!devices.TryGetValue(group.Key, out var pair))
                continue;
            var device = pair.Controller;
            var dcs = game.Kind == GameKind.Dcs && _aircraft is { } module &&
                DcsGame.FindSavedJoystickProfile(module, device.Id) is { } path
                ? DcsGame.LoadSavedBindings(path) : null;
            foreach (var output in group)
            {
                if (ProfileSignal(output) is not { } signal)
                    continue;
                string token = signal.Token;
                if (game.IsMsfs)
                {
                    if (_msfsVJoyBindings.TryGetValue(group.Key, out var msfs))
                        _deviceBindings[output] = msfs[token].ToArray();
                    else if (_profiles.Msfs.Length == 0)
                        _deviceBindings[output] = [];
                }
                else if (dcs is not null)
                {
                    var rows = dcs.Where(b => b.Change is "added" or "changed" && b.Reformers.Count == 0 &&
                        DcsJoystickInputs.Parse(b.Key) == signal);
                    _deviceBindings[output] = rows.Select(b => _actions.FirstOrDefault(a => a.Name == b.ActionName && a.IsAxis == b.IsAxis))
                        .OfType<GameAction>().Select(a => new GameBinding(a.Map, a.Id, token)).ToArray();
                }
                else if (_profiles.Cliffs is { } cliffs && cliffs.FindDevice(device) is { } slot &&
                    CliffsBindingProfile.EncodeInput(slot, signal) is { } cliffsInput)
                    _deviceBindings[output] = cliffs.Bindings.Where(b => b.Input.Equals(cliffsInput, StringComparison.OrdinalIgnoreCase))
                        .Select(b => b with { Input = token }).ToArray();
                else if (_profiles.Il2Slots is { } slots && slots.FindSlot(device.Id, device.Name) is { } il2 &&
                    Il2JoystickSlots.Encode(il2, signal) is { } il2Input)
                    _deviceBindings[output] = _profiles.Il2Bindings.Where(b => b.Input == il2Input)
                        .Select(b => b with { Input = token }).ToArray();
                else if (outputs.All(other => other.DeviceId == output.DeviceId))
                {
                    if (_profiles.Elite is { } elite)
                        _deviceBindings[output] = elite.Bindings.Where(b => !b.HasModifiers &&
                            b.Key == EliteDangerousGame.JoystickKey(signal.Kind, signal.Index, signal.Direction) &&
                            b.Device.Equals(EliteDeviceId(device.Product), StringComparison.OrdinalIgnoreCase))
                            .Select(b => new GameBinding("Controls", b.Action, token)).ToArray();
                    else if (_profiles.Squadrons?.FindDeviceSlot(device.Name) is { } squad)
                        _deviceBindings[output] = _profiles.SquadronsBindings.Where(b => b.DeviceSlot == squad && b.Token == token)
                            .Select(b => new GameBinding(b.Map, b.Action, token)).ToArray();
                    else if (_profiles.AllianceUpgrade is { } upgrade)
                        _deviceBindings[output] = upgrade.Bindings(ClassicAllianceBindings.ControllerId(
                            BitConverter.ToUInt16(device.Product.ToByteArray(), 0), BitConverter.ToUInt16(device.Product.ToByteArray(), 2)),
                            signal, _connected.Count == 1).ToArray();
                    else if (game.ClassicEdition is not null && File.Exists(FlightProfilePath(game)))
                        _deviceBindings[output] = _profiles.ClassicStarWarsBindings.Where(b => b.Input == token).ToArray();
                }
            }
        }
        return _deviceBindings.ToDictionary(pair => pair.Key, pair => new RoutedBindingRead(pair.Value));
    }
}
