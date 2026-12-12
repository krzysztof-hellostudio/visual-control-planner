using Microsoft.Win32;
using System.IO;
using VisualControlsBinder.Games;
using VisualControlsBinder.Inputs;
using VisualControlsBinder.Planner;

namespace VisualControlsBinder;

public partial class MainWindow
{
    private static string MsfsBindingProfileKey(GameTarget game) => $"{game.Id}/native";

    internal static string MsfsPlanFolder(BindingPlan plan, GameTarget game)
    {
        string folder = plan.GameFolders.GetValueOrDefault(game.Id, game.Folder);
        if (!plan.SourceProfiles.TryGetValue(MsfsBindingProfileKey(game), out var preset))
            return folder;
        bool modern = game.Kind == GameKind.Msfs2024;
        // A preset picked from the other store must bring the catalog and
        // controller visibility with it. Ordinary exported XML has no store.
        if (MsfsGame.SteamRemote(preset, modern) is { } remote &&
            MsfsGame.StoreOf(folder, modern) != MsfsGame.Storefront.Steam)
            return remote;
        if (MsfsBindingProfile.IsCloudPath(preset) && Directory.Exists(Path.GetDirectoryName(preset)) &&
            MsfsGame.StoreOf(folder, modern) != MsfsGame.Storefront.Microsoft)
            return MsfsGame.SettingsFolder(preset, modern);
        return folder;
    }

    internal static void SetMsfsFolder(BindingPlan plan, GameTarget game, string folder)
    {
        // A previous file override otherwise keeps sending writes to the
        // previous account even after the user chooses a new game location.
        string prefix = MsfsBindingProfileKey(game);
        if (!string.Equals(MsfsPlanFolder(plan, game), folder, StringComparison.OrdinalIgnoreCase))
            foreach (string key in plan.SourceProfiles.Keys.Where(k => k == prefix ||
                k.StartsWith(prefix + "/", StringComparison.Ordinal)).ToArray())
                plan.SourceProfiles.Remove(key);
        plan.GameFolders[game.Id] = folder;
        plan.SourceProfiles.Remove(game.Id);
    }

    private readonly Dictionary<int, ILookup<string, GameBinding>> _msfsVJoyBindings = [];

    private readonly Dictionary<int, string> _msfsVJoyPresets = [];
    private MsfsPresetActivation? _pendingMsfsSelection;
    private readonly List<MsfsPresetActivation.Target> _msfsGuideTargets = [];
    private readonly HashSet<string> _seenMsfsPresets = new(StringComparer.Ordinal);
    private MsfsPresetGuideWindow? _msfsGuide;

    private void OfferMsfsPresetGuide(MsfsPresetActivation? selection)
    {
        if (selection is null || _closed || !IsLoaded || SelectedGame?.Kind != GameKind.Msfs2024)
            return;
        _pendingMsfsSelection = selection.NeedsSelection && selection.Account.Length > 0 ? selection : null;
        _msfsGuideTargets.Clear();
        _msfsGuideTargets.AddRange(selection.Targets);
        if (!selection.NeedsSelection)
            return;
        // This preference belongs to the Windows user, not to a shareable plan.
        // A fresh WGS generation of the same preset should not reopen the guide.
        const string key = "Msfs2024PresetGuides";
        bool remember = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VCP_WORKING_PLAN_PATH"));
        if (remember)
        {
            try
            {
                using var preferences = Registry.CurrentUser.OpenSubKey(SetupPreferenceKey);
                if (preferences?.GetValue(key) is string[] seen)
                    _seenMsfsPresets.UnionWith(seen);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidCastException)
            {
                remember = false;
            }
        }
        if (selection.PendingGuideKeys.All(_seenMsfsPresets.Contains))
            return;
        try
        {
            ShowMsfsPresetGuide(selection.Targets);
            _seenMsfsPresets.UnionWith(selection.Targets.Select(t => t.GuideKey));
            if (remember)
            {
                using var preferences = Registry.CurrentUser.CreateSubKey(SetupPreferenceKey);
                preferences.SetValue(key, _seenMsfsPresets.ToArray(), RegistryValueKind.MultiString);
            }
        }
        catch (Exception error)
        {
            // A help window or preference failure must never stop active remapping.
            Notify($"{selection.Guidance} {error.Message}");
        }
    }

    private void ShowMsfsPresetGuide(IReadOnlyList<MsfsPresetActivation.Target> targets)
    {
        _msfsGuide?.Close();
        var guide = new MsfsPresetGuideWindow(this, targets);
        guide.Closed += (_, _) => _msfsGuide = null;
        guide.Show();
        _msfsGuide = guide;
    }

    private void RefreshMsfsBindings(GameTarget game)
    {
        _msfsVJoyBindings.Clear();
        _msfsVJoyPresets.Clear();
        _msfsGuideTargets.Clear();
        if (!game.IsMsfs || _profiles.Msfs.Length == 0)
            return;
        try
        {
            // Only read player selections if multiple presets need disambiguating.
            var selections = game.Kind == GameKind.Msfs2024
                ? new Lazy<IReadOnlyList<MsfsPresetSelection>>(() =>
                    _profiles.Msfs.Select(p => p.SaveContext).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                        is [string account] ? MsfsCloudBindingWrites.Selections(account) : [])
                : null;
            MsfsBindingProfile[] ReadPresets(JoystickDevice device, int number = 0)
            {
                var presets = VisibleMsfsProfiles(game, device, selections).ToArray();
                if (game.Kind == GameKind.Msfs2024)
                    _msfsGuideTargets.AddRange(presets.Where(p => p.IsShared && p.Bindings.Count > 0 &&
                            p.Category is "General" or "AIRPLANE")
                        .Select(p => MsfsPresetActivation.Target.For(p, device, number)));
                return presets;
            }

            if (!UsesVirtualRoutes(game))
            {
                if (game.Kind == GameKind.Msfs2024)
                    foreach (var device in PlannedLayouts().Select(ConnectedDevice).OfType<JoystickDevice>().DistinctBy(d => d.Id))
                        ReadPresets(device);
                return;
            }

            var connected = ConnectedVJoyDevices(_connected);
            var copies = game.Kind == GameKind.Msfs2024 ? CopiedPresets(_profiles.Msfs,
                connected.ToDictionary(x => x.Value.Controller.Id, x => x.Key)).ToDictionary(c => c.Copy) : [];
            var intended = NativeGameEdits(game, NativeSettings(game))
                .Where(e => e.RemoveInput is null && e.RoutedOutput is not null)
                .Select(e => (e.RoutedOutput!.DeviceId, new GameBinding(e.Action.Map, e.Action.Id,
                    ProfileSignal(e.RoutedOutput)?.Token ?? ""))).ToHashSet();
            foreach (var (id, pair) in connected)
            {
                var presets = ReadPresets(pair.Controller, id);
                var bindings = presets.SelectMany(profile => profile.Bindings.Where(binding =>
                    !copies.TryGetValue(profile, out var copy) || !copy.Duplicates.Contains(binding) ||
                    !intended.Contains((copy.SourceId, binding)) || intended.Contains((id, binding))));
                _msfsVJoyBindings.Add(id, bindings.Distinct().ToLookup(binding => binding.Input));
                if (presets.Length > 0)
                    _msfsVJoyPresets.Add(id, string.Join(", ", presets.Select(profile => profile.PresetName)));
            }
        }
        catch (Exception error) when (error is IOException or SharpGen.Runtime.SharpGenException)
        {
            // Offline planning still has the plan's assignments. Recheck the endpoints before writing.
            _msfsVJoyBindings.Clear();
            _msfsVJoyPresets.Clear();
            _msfsGuideTargets.Clear();
        }
    }

    private sealed record CopiedPreset(MsfsBindingProfile Source, MsfsBindingProfile Copy, int SourceId,
        int CopyId, HashSet<GameBinding> Duplicates);

    private static IEnumerable<CopiedPreset> CopiedPresets(MsfsBindingProfile[] profiles,
        IReadOnlyDictionary<Guid, int> devices, IReadOnlyList<MsfsPresetSelection>? selections = null)
    {
        // Only consider unambiguous, device-specific pairs within one account.
        foreach (var scope in profiles.Where(p => p.IsCloudSave && p.IsShared && devices.ContainsKey(p.Instance))
            .GroupBy(p => (p.SaveContext, p.Category)))
        {
            var unique = scope.GroupBy(p => p.Instance).Where(g => g.Count() == 1).Select(g => g.Single()).ToArray();
            foreach (var source in unique.Where(p => p.PresetName == $"VCP vJoy {devices[p.Instance]} {p.Category}"))
            {
                var bindings = source.Bindings;
                foreach (var copy in unique.Where(p => p != source && p.PresetName == source.PresetName))
                {
                    var slots = selections ?? MsfsCloudBindingWrites.Selections(copy.SaveContext!);
                    // On the same aircraft, the destination must have selected this
                    // copy and also selected a profile owned by the source device.
                    if (!slots.Any(s => s.Device == copy.Instance && s.PointsTo(copy) &&
                        slots.Any(other => other.Device == copy.Instance && other.Aircraft == s.Aircraft &&
                            profiles.Any(p => p.Instance == source.Instance && other.PointsTo(p)))))
                        continue;
                    var duplicates = copy.Bindings.Intersect(bindings).ToHashSet();
                    if (duplicates.Count > 0)
                        yield return new(source, copy, devices[source.Instance], devices[copy.Instance], duplicates);
                }
            }
        }
    }

    private MsfsBindingProfile[] MsfsProfilesFor(JoystickDevice device) =>
        MsfsBindingProfile.ForDevice(_profiles.Msfs, device, _connected);

    private MsfsBindingProfile? UniqueMsfsProfile(GameTarget game, JoystickDevice device) =>
        MsfsBindingProfile.Preferred(MsfsProfilesFor(device), _plan.SourceProfiles.GetValueOrDefault(MsfsBindingProfileKey(game)));

    private IEnumerable<MsfsBindingProfile> VisibleMsfsProfiles(GameTarget game, JoystickDevice device,
        Lazy<IReadOnlyList<MsfsPresetSelection>>? selections = null)
    {
        var candidates = MsfsProfilesFor(device);
        string? selected = _plan.SourceProfiles.GetValueOrDefault(MsfsBindingProfileKey(game));
        foreach (var group in candidates.GroupBy(profile => profile.Category))
        {
            var profile = PreferredMsfsProfile(game, group, selected);
            if (profile is null && selections is not null)
                profile = MsfsPresetActivation.CurrentProfile(device.Id, group.ToArray(), selections.Value);
            if (profile is not null)
                yield return profile;
        }
    }

    private async Task ChooseMsfsBindingProfile(GameTarget game)
    {
        if (_profiles.Msfs.Length > 0)
        {
            var choices = _profiles.Msfs.OrderBy(profile => profile.DisplayName).Cast<object>().Append("Browse for another file…").ToArray();
            var choice = ReviewWindow.Pick(this, "Choose a Flight Simulator preset", choices, 620);
            if (choice is null)
                return;
            if (choice is MsfsBindingProfile chosen)
            {
                RememberMsfsProfile(game, chosen);
                await LoadGame();
                return;
            }
        }
        var picker = new OpenFileDialog
        {
            Title = "Choose a Microsoft Flight Simulator device profile",
            Filter = "Named control files|*.xml;*.inputprofile;inputprofile_*|All files|*.*",
            FilterIndex = 2,
            InitialDirectory = ProfileDialogDirectory(game)
        };
        if (picker.ShowDialog(this) != true)
            return;
        var plan = _plan;
        int request = _catalogRequest;
        string file = picker.FileName;
        MsfsBindingProfile profile;
        try
        {
            profile = await Task.Run(() => MsfsBindingProfile.Load(file));
            profile.RequireShared();
        }
        catch (Exception error)
        {
            if (IsCurrentGameRequest(plan, game, request))
                Notify(error.Message);
            return;
        }
        if (!IsCurrentGameRequest(plan, game, request))
            return;
        RememberMsfsProfile(game, profile);
        await LoadGame();
    }

    private RoutedGameExport PrepareMsfsDeviceProfile(GameTarget game, IReadOnlyList<ProfileControllerInput> inputs,
        string folder, IReadOnlyList<JoystickDevice> visible)
    {
        bool is2024 = game.Kind == GameKind.Msfs2024;
        string? selected = _plan.SourceProfiles.GetValueOrDefault(MsfsBindingProfileKey(game));
        var profiles = GameProfiles.ReadMsfsProfiles(folder, is2024, selected, requireReadable: true);
        // Select one save location for the whole batch, including devices for
        // which there is no saved profile to locate the account yet.
        var chosen = profiles.FirstOrDefault(profile => profile.IsSelected(selected));
        var saves = MsfsGame.LocateSaves(folder, is2024, chosen?.Path);
        var accounts = saves.Accounts()
            .Concat(profiles.Select(p => p.SaveContext).OfType<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (chosen is null && (accounts.Length > 1 || saves.Steam.Length > 1))
            throw new InvalidOperationException("Several Flight Simulator accounts have saved presets. Choose one in Binding location first.");
        string? account = chosen is null ? accounts.SingleOrDefault() : chosen.SaveContext;
        if (account is not null)
            profiles = profiles.Where(p => string.Equals(p.SaveContext, account, StringComparison.OrdinalIgnoreCase)).ToArray();
        else
            profiles = profiles.Where(p => !p.IsCloudSave).ToArray();

        var targets = new Dictionary<MsfsBindingProfile, Guid>();
        var writes = new List<NativeBindingWrite>();
        var devices = inputs.Select(input => is2024
            ? input with { Edit = input.Edit with { Action = MsfsGame.SharedAction(input.Action) } }
            : input).GroupBy(input => input.Device).ToArray();
        // An older plan may point to an aircraft file. Keep the save location,
        // but never use its model-specific contents as a destination or template.
        string? directory = account is null ? LocalMsfsDestination(profiles, chosen, saves) : null;
        // Before the first Steam player save, use the same bundled-device
        // mechanism as other fresh 2024 installs. An unreferenced XML file
        // next to a Steam player save would not select a preset.
        if (is2024 && profiles.Length == 0 && saves.Steam is [var remote] &&
            !File.Exists(Path.Combine(remote, "profile_00")))
            directory = null;
        profiles = profiles.Where(profile => profile.IsShared).ToArray();
        if (account is null && directory is null && is2024)
        {
            // Packaged defaults match by product. Only player saves can distinguish
            // two units of the same model, including separate vJoy instances.
            if (devices.GroupBy(group => Msfs2024DevicePackage.ProductId(group.Key)).Any(group => group.Count() > 1))
                throw new InvalidOperationException("These controllers share a product ID. Flight Simulator needs a player save folder to distinguish them. Sign in once, then apply again. You do not need to create presets.");
            string community = new MsfsCatalogSources(folder, true).Community2024Folder() ??
                throw new InvalidOperationException("Choose the Flight Simulator 2024 save location or its configured packages folder.");
            var packages = devices.SelectMany(group => Msfs2024DevicePackage.Prepare(community, group.Key,
                group.Where(input => !input.Remove).Select(input => (input.Action, input.Signal)).ToArray())).ToArray();
            return DeviceProfileExport(packages, MsfsBindingProfile.EnsureGameClosed) with
            {
                SuccessStatus = "Updated the VCP controller presets. Start Flight Simulator 2024 to use them."
            };
        }

        var selections = is2024 && account is not null ? MsfsCloudBindingWrites.Selections(account) : [];
        var virtualIds = devices.Where(g => IsVJoy(g.Key) && g.First().Edit.RoutedOutput is not null)
            .ToDictionary(g => g.Key.Id, g => g.First().Edit.RoutedOutput!.DeviceId);
        // Compare the original files before applying new assignments.
        var copies = selections.Count == 0 ? [] : CopiedPresets(profiles, virtualIds, selections).ToArray();
        foreach (var group in devices)
        {
            var matches = MsfsBindingProfile.ForDevice(profiles, group.Key, visible).ToList();
            string label = group.First().Edit.RoutedOutput is { } output ? $"vJoy {output.DeviceId}" : group.Key.Name;
            foreach (var input in group.OrderByDescending(item => item.Remove))
            {
                var candidates = matches.Where(profile => profile.Contains(input.Action) &&
                    (!is2024 || input.Action.Map != "INPUT_EVENTS" || profile.Category == "General")).ToArray();
                if (candidates.Length == 0)
                {
                    if (input.Remove)
                        continue;
                    var (category, template) = MissingMsfsCategory(input.Action, is2024, profiles, matches);
                    candidates = matches.Where(p => p.Category == category).ToArray();
                    if (candidates.Length == 0)
                    {
                        if (saves.Steam.Length > 0)
                        {
                            string preset = is2024 ? $"{category} preset" : "controller preset";
                            throw new InvalidOperationException($"Save a {preset} for {label} in Flight Simulator on Steam, then apply again. No bindings were changed.");
                        }
                        string path = account is not null
                            ? Path.Combine(account, Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"))
                            : NewLocalMsfsPath(directory);
                        var created = MsfsBindingProfile.Create(path, group.Key, label, category,
                            matches.FirstOrDefault(p => p.Instance == group.Key.Id), template, is2024);
                        matches.Add(created);
                        candidates = [created];
                    }
                }
                var profile = PreferredMsfsProfile(game, candidates, selected);
                if (profile is null && is2024)
                    profile = MsfsPresetActivation.CurrentProfile(group.Key.Id, candidates, selections);
                if (profile is null)
                {
                    profile = ReviewWindow.Pick(this, $"Choose the {label} preset for {input.Action.Name}", candidates, 620)
                        ?? throw new InvalidOperationException("Preset selection cancelled. No bindings were written.");
                    RememberMsfsProfile(game, profile);
                }
                if (!targets.TryAdd(profile, group.Key.Id) && targets[profile] != group.Key.Id)
                    throw new InvalidOperationException("Two controllers point to one Flight Simulator preset. Choose a separate preset for each.");
                profile.Apply(input.Action, input.Signal, input.Remove);
            }
        }
        bool cloud = targets.Keys.Any(profile => profile.IsCloudSave);
        if (cloud && targets.Keys.Any(profile => !profile.IsCloudSave))
            throw new InvalidOperationException("Apply local XML files and Microsoft Store profiles separately.");
        string? selectionWarning = null;
        MsfsPresetActivation? activation = null;
        if (is2024 && cloud && account is not null)
        {
            var labels = devices.ToDictionary(g => g.Key.Id, g => g.First().Edit.RoutedOutput is { } output
                ? $"vJoy {output.DeviceId}" : g.Key.Name);
            foreach (var slot in selections)
            {
                var source = profiles.FirstOrDefault(slot.PointsTo);
                if (source is null || source.Instance == slot.Device || !labels.TryGetValue(slot.Device, out var destination) ||
                    !labels.TryGetValue(source.Instance, out var original))
                    continue;
                string aircraft = string.IsNullOrEmpty(slot.Aircraft) ? "" :
                    $" for {slot.Aircraft.Split("-aircraft-").Last().ToUpperInvariant()}";
                string category = slot.Category == "AIRPLANE" ? "Airplane" : slot.Category;
                selectionWarning ??= $"In MSFS Controls{aircraft}, select {destination}’s {category} preset. " +
                    $"MSFS still has {original}’s preset selected for {destination}.";
            }

            // A shared title alone proves nothing. Only correct a copied assignment
            // when the selector also crosses these two devices and the plan confirms
            // its exact action and input on the source alone.
            foreach (var copy in copies)
            {
                if (!targets.ContainsKey(copy.Source))
                    continue;
                bool corrected = false;
                foreach (var input in inputs.Where(i => i.Device.Id == copy.Source.Instance && !i.Remove))
                {
                    var binding = new GameBinding(input.Action.Map, input.Action.Id, input.Signal.Token);
                    if (!copy.Duplicates.Contains(binding) || inputs.Any(i => i.Device.Id == copy.Copy.Instance &&
                        !i.Remove && i.Action.Map == binding.Map && i.Action.Id == binding.Action && i.Signal == input.Signal))
                        continue;
                    corrected |= copy.Copy.Apply(input.Action, input.Signal, remove: true);
                }
                if (corrected)
                {
                    copy.Copy.RelabelCopy(copy.SourceId, copy.CopyId);
                    targets[copy.Copy] = copy.Copy.Instance;
                }
            }
        }
        if (is2024 && (cloud || saves.Steam.Length > 0))
        {
            var controllers = devices.ToDictionary(g => g.Key.Id, g => g.Key);
            var assigned = targets.Keys.Where(p => p.IsShared && p.Bindings.Count > 0 &&
                string.Equals(p.SaveContext, account, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (cloud && virtualIds.Count > 0)
                MsfsBindingProfile.DistinguishVJoyPresets(assigned, profiles, virtualIds);
            // The plan may only edit one category. Keep the other VCP preset
            // on the same controller in the selection check, without editing it.
            var companions = profiles.Where(p => p.IsShared && p.Bindings.Count > 0 &&
                p.Category is "General" or "AIRPLANE" && virtualIds.TryGetValue(p.Instance, out var number) &&
                string.Equals(p.SaveContext, account, StringComparison.OrdinalIgnoreCase) &&
                p.PresetName.Equals($"VCP vJoy {number} {p.Category}", StringComparison.OrdinalIgnoreCase) &&
                assigned.Any(t => t.Instance == p.Instance) &&
                !targets.Keys.Any(t => t.Instance == p.Instance && t.Category == p.Category))
                .GroupBy(p => (p.Instance, p.Category)).Where(g => g.Count() == 1).Select(g => g.Single());
            var requested = assigned.Concat(companions).Select(p =>
            {
                var id = targets.GetValueOrDefault(p, p.Instance);
                return MsfsPresetActivation.Target.For(p, controllers[id], virtualIds.GetValueOrDefault(id));
            });
            activation = MsfsPresetActivation.Create(account, requested, selections);
            if (cloud && activation?.NeedsSelection == true)
                selectionWarning = activation.Guidance;
            else if (activation is null && assigned.Length > 0)
                selectionWarning ??= "Check the controller presets in MSFS Settings → Controls.";
        }
        foreach (var profile in targets.Keys)
            writes.Add(cloud ? profile.ToCloudWrite() : profile.ToWrite());
        var export = DeviceProfileExport(writes, MsfsBindingProfile.EnsureGameClosed);
        return export with
        {
            MsfsCloudVersion = cloud ? is2024 : null,
            PresetActivation = activation,
            SelectionWarning = selectionWarning,
            SuccessStatus = export.Writes.Count == 1 ? "Updated one Flight Simulator preset." :
                $"Updated {export.Writes.Count} Flight Simulator presets."
        };
    }

    private static (string Category, MsfsBindingProfile? Template) MissingMsfsCategory(GameAction action,
        bool modern, MsfsBindingProfile[] profiles, List<MsfsBindingProfile> matches)
    {
        var sources = profiles.Where(profile => profile.Contains(action)).ToArray();
        string category = "General";
        if (modern)
        {
            var known = Msfs2024DevicePackage.Categories(action.Map);
            var actual = sources.Select(source => source.Category).Distinct().ToArray();
            if (known.Length > 0)
            {
                var allowed = known.Select(name => name == "Transversal" ? "General" : name.ToUpperInvariant()).ToArray();
                category = allowed.FirstOrDefault(name => matches.Any(profile => profile.Category == name))
                    ?? allowed.FirstOrDefault(actual.Contains) ?? allowed[0];
            }
            else if (actual.Length == 1)
                category = actual[0];
            else
                throw new InvalidOperationException($"Flight Simulator has no identifiable control category for {action.Name}.");
        }
        var template = sources.FirstOrDefault(profile => profile.Category == category) ??
            profiles.FirstOrDefault(profile => profile.Category == category);
        return (category, template);
    }

    private static string? LocalMsfsDestination(MsfsBindingProfile[] profiles, MsfsBindingProfile? chosen,
        MsfsGame.SaveLocations saves)
    {
        if (chosen is not null)
            return Path.GetDirectoryName(chosen.Path);
        var locations = profiles.Select(profile => Path.GetDirectoryName(profile.Path)!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (locations.Length == 0)
            return Directory.Exists(saves.Input) ? saves.Input : saves.Steam.SingleOrDefault();
        if (locations.Length > 1)
            throw new InvalidOperationException("Choose a Flight Simulator preset in Binding location to identify the save folder.");
        return locations.SingleOrDefault();
    }

    private static string NewLocalMsfsPath(string? directory)
    {
        if (directory is null)
            throw new InvalidOperationException("No Flight Simulator save location was found. Choose the game folder in Binding location.");
        string extension = Path.GetFileName(directory).Equals("remote", StringComparison.OrdinalIgnoreCase) ||
            Directory.EnumerateFiles(directory, "inputprofile_*").Any() ? "" : ".xml";
        return Path.Combine(directory, MsfsCloudBindingWrites.NewName() + extension);
    }

    private static string MsfsSelectionKey(GameTarget game, MsfsBindingProfile profile) =>
        $"{MsfsBindingProfileKey(game)}/{profile.Instance:N}/{profile.Category}";

    private void RememberMsfsProfile(GameTarget game, MsfsBindingProfile profile)
    {
        if (profile.Instance != Guid.Empty)
            _plan.SourceProfiles[MsfsSelectionKey(game, profile)] = profile.Path;
        _plan.SourceProfiles[MsfsBindingProfileKey(game)] = profile.Path;
    }

    private MsfsBindingProfile? PreferredMsfsProfile(GameTarget game, IEnumerable<MsfsBindingProfile> candidates, string? selected)
    {
        var profiles = candidates.ToArray();
        var preferred = MsfsBindingProfile.Preferred(profiles, selected);
        if (preferred is not null)
            return preferred;
        var remembered = profiles.Where(profile => _plan.SourceProfiles.TryGetValue(MsfsSelectionKey(game, profile), out var path)
            && profile.IsSelected(path)).Take(2).ToArray();
        return remembered.Length == 1 ? remembered[0] : null;
    }

    private async Task<(string Message, MsfsPresetActivation? Guide)> ExportMsfs(GameTarget game, IReadOnlyList<BindingEdit> edits)
    {
        var inputs = edits.Select(edit =>
        {
            var hardware = GetLayout(edit.Address.Device);
            var device = ConnectedDevice(hardware) ?? throw new InvalidOperationException($"Connect {hardware.Name} first.");
            var signal = edit.RemoveInput is { } token
                ? InputSignal.Parse(token) ?? throw new InvalidDataException("The Flight Simulator binding to remove has an invalid input.")
                : RequireInput(hardware, edit.Address).Signal;
            return new ProfileControllerInput(device, signal, edit);
        }).ToArray();
        var export = PrepareMsfsDeviceProfile(game, inputs, GameFolder(game), _connected);
        RequireLivePlanDevices(edits, game);
        if (inputs.Any(input => ConnectedDevice(GetLayout(input.Edit.Address.Device))?.Id != input.Device.Id))
            throw new InvalidOperationException("A controller changed. Check the Flight Simulator preset and apply again.");
        if (export.Writes.Count > 0)
            await CommitDeviceProfileWrites(export);
        string message = export.Writes.Count == 0 ? "The Flight Simulator presets already match the plan." :
            export.SuccessStatus ?? "Updated Flight Simulator presets.";
        return (export.SelectionWarning ?? message, export.PresetActivation);
    }
}
