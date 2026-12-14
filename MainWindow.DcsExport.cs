using Microsoft.Win32;
using System.IO;
using VisualControlsBinder.Games;
using VisualControlsBinder.Hardware;
using VisualControlsBinder.Inputs;
using VisualControlsBinder.Planner;

namespace VisualControlsBinder;

public partial class MainWindow
{
    internal static HashSet<string> LearnedDcsKeys(BindingPlan plan, HardwareDefinition hardware)
    {
        var controls = hardware.Controls.Select(control => control.Id).ToHashSet();
        var layers = HardwareLayers(hardware);
        var keys = new HashSet<string>();
        foreach (var learned in plan.Learned.Where(input => input.Address.Device == hardware.Id))
        {
            var address = learned.Address;
            if (!controls.Contains(address.Control) || !layers.Contains(address.Layer) || plan.IsHardwareShift(address) ||
                plan.UnlearnedSignal(address) != null || plan.GetSignal(address) is not { } signal ||
                DcsJoystickInputs.Encode(signal) is not { } key || DcsJoystickInputs.Parse(key) != signal)
                continue;
            keys.Add(key);
        }
        return keys;
    }

    private static IReadOnlyList<DcsSavedBinding> DcsDefaults(DcsModule module, JoystickDevice device, DcsSourceCommands source)
    {
        string name = string.IsNullOrWhiteSpace(device.InstanceName) ? device.NativeName ?? device.Name : device.InstanceName;
        return DcsGame.DeviceDefaults(module, name, $"{name} {device.Id:B}", source);
    }

    private string? ExportDcs(GameTarget game, IReadOnlyList<BindingEdit> edits)
    {
        if (_aircraft is not { } module)
            throw new InvalidOperationException("Choose a DCS aircraft or input module first.");
        var commands = DcsNativeCommands.Read(module);
        var source = new DcsSourceCommands(module.InstallDirectory);
        var profiles = new List<(string Slot, Guid Device, DcsDiffProfile Profile)>();
        var byDevice = edits.ToLookup(edit => edit.Address.Device);
        var targets = edits.Select(edit => edit.Address.Device).Concat(PlannedLayouts()
            .Where(layout => ConnectedDevice(layout) != null && LearnedDcsKeys(_plan, layout).Count > 0)
            .Select(layout => layout.Id)).Distinct().ToArray();
        if (targets.Length == 0)
            throw new InvalidOperationException("Connect a controller with learned inputs or assign an action first.");
        foreach (var slot in targets)
        {
            var hardware = GetLayout(slot);
            var device = ConnectedDevice(hardware) ?? throw new InvalidOperationException($"Connect {hardware.Name} before writing its bindings.");
            var blank = LearnedDcsKeys(_plan, hardware);
            var profile = OpenDcsProfileForWrite(module, hardware, device);
            var savedBindings = profile.Bindings;
            bool changed = false;
            foreach (var edit in byDevice[slot])
            {
                var signal = edit.RemoveInput is { } token
                    ? InputSignal.Parse(token) ?? throw new InvalidDataException("The DCS binding to remove has an invalid input.")
                    : RequireInput(hardware, edit.Address).Signal;
                if (edit.RemoveInput == null && DcsJoystickInputs.Encode(signal) is { } assigned)
                    blank.Remove(assigned);
                changed |= ApplyDcsBinding(profile, commands, savedBindings, edit, signal);
            }
            if (blank.Count > 0)
            {
                var defaults = DcsDefaults(module, device, source);
                changed |= profile.ClearInputs(blank, savedBindings, defaults);
            }
            if (changed)
                profiles.Add((slot, device.Id, profile));
        }
        if (profiles.Count == 0)
            return "The DCS device profiles already match the plan.";

        if (edits.Count == 0)
            RefreshConnectedDevices();
        RequireLivePlanDevices(edits, game);
        foreach (var item in profiles)
        {
            var hardware = GetLayout(item.Slot);
            if (ConnectedDevice(hardware) is not { } device || device.Id != item.Device ||
                !item.Profile.Path.Equals(DcsProfilePathForWrite(module, hardware, device), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("A DCS controller or binding file changed. Reload the profile and write the bindings again.");
        }
        var writes = profiles.Select(item => item.Profile.ToWrite()).ToArray();
        NativeBindingWrites.Commit(writes, writes.Any(write => IsDcsInputPath(module, write.Path))
            ? DcsDiffProfile.EnsureDcsClosed : null);
        foreach (var write in writes)
            if (!File.ReadAllBytes(write.Path).AsSpan().SequenceEqual(write.Content))
                throw new IOException($"The saved bindings changed before VCP could verify {Path.GetFileName(write.Path)}. Reload and try again.");
        return $"Verified {edits.Count(e => e.RemoveInput == null)} assignments for {module.Name}. Updated {writes.Length} DCS controller file(s).";
    }

    private static bool ApplyDcsBinding(DcsDiffProfile profile, DcsNativeCommands commands,
        IReadOnlyList<DcsSavedBinding> savedBindings, BindingEdit edit, InputSignal signal)
    {
        string key = DcsJoystickInputs.Encode(signal)
            ?? throw new InvalidOperationException($"{signal} cannot be represented as a DCS joystick input.");
        var oldHashes = edit.RemoveInput is not null ? savedBindings
            .Where(binding => binding.ActionName == edit.Action.Name && binding.IsAxis == edit.Action.IsAxis &&
                binding.Key == key && binding.Reformers.Count == 0 && binding.Change is "added" or "changed")
            .Select(binding => binding.ActionId).Distinct().Take(2).ToArray() : [];
        string hash = oldHashes is [var saved] ? saved : commands.ResolveForProfile(edit.Action, savedBindings);
        return profile.Apply(hash, edit.Action, key, edit.RemoveInput is not null);
    }

    private string? CreateDcsProfile()
    {
        if (_aircraft is not { } module || _hardware is not { } hardware)
            throw new InvalidOperationException("Choose a DCS aircraft and controller first.");
        var source = DcsProfileFor(module, hardware);
        if (source?.Path is { } path)
        {
            var copy = new SaveFileDialog
            {
                Title = $"Save a new DCS profile for {hardware.Name}",
                Filter = FlightProfileFilter(GameKind.Dcs), DefaultExt = ".diff.lua", OverwritePrompt = false,
                InitialDirectory = ExistingProfileDirectory([IsDcsInputPath(module, path) ? null : Path.GetDirectoryName(path)]),
                FileName = Path.GetFileName(path)[..^".diff.lua".Length] + " - copy.diff.lua"
            };
            if (copy.ShowDialog(this) != true)
                return null;
            string destination = copy.FileName;
            if (IsDcsInputPath(module, destination) || !destination.EndsWith(".diff.lua", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Save the new .diff.lua profile outside the active DCS input directories.");
            NativeBindingWrites.Commit([DcsDiffProfile.Load(path).ToWrite(destination)]);
            _plan.SetDcsProfile(module.Id, hardware.Id, destination);
            return destination;
        }

        if (source?.Error is { } error)
            throw new InvalidOperationException(error);
        RefreshConnectedDevices();
        var device = ConnectedDevice(hardware) ?? throw new InvalidOperationException("Connect the controller before creating its active profile.");
        var profile = OpenDcsProfileForWrite(module, hardware, device);
        if (profile.Exists)
            throw new InvalidOperationException("The controller already has an active DCS profile. Reload to create a copy.");
        NativeBindingWrites.Commit([profile.ToWrite()], DcsDiffProfile.EnsureDcsClosed);
        return profile.Path;
    }

    private string DcsProfilePathForWrite(DcsModule module, HardwareDefinition hardware, JoystickDevice controller)
    {
        var selection = _plan.GetDcsProfile(module.Id, hardware.Id);
        if (selection is null)
            return DcsDeviceProfilePath(module, controller);
        if (!File.Exists(selection))
            throw new FileNotFoundException($"The selected DCS profile for {hardware.Name} is missing. Choose another file or use the active DCS profile.", selection);
        return selection;
    }

    private DcsDiffProfile OpenDcsProfileForWrite(DcsModule module, HardwareDefinition hardware, JoystickDevice controller)
    {
        string path = DcsProfilePathForWrite(module, hardware, controller);
        return _plan.GetDcsProfile(module.Id, hardware.Id) is null ? DcsDiffProfile.Open(path) : DcsDiffProfile.Load(path);
    }

    private static bool IsDcsInputPath(DcsModule module, string path)
    {
        string savedGames = Path.GetDirectoryName(module.SavedGamesDirectory) ?? module.SavedGamesDirectory;
        var relative = Path.GetRelativePath(savedGames, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return relative is [var variant, var config, var input, ..] &&
            (variant.Equals("DCS", StringComparison.OrdinalIgnoreCase) || variant.StartsWith("DCS.", StringComparison.OrdinalIgnoreCase)) &&
            config.Equals("Config", StringComparison.OrdinalIgnoreCase) && input.Equals("Input", StringComparison.OrdinalIgnoreCase);
    }

    internal static string DcsDeviceProfilePath(DcsModule module, JoystickDevice device)
    {
        if (DcsGame.FindSavedJoystickProfile(module, device.Id) is { } existing)
            return existing;
        string directory = DcsGame.SavedJoystickDirectory(module);
        string? parent = Path.GetDirectoryName(Path.GetDirectoryName(directory));
        string guid = device.Id.ToString("B").ToUpperInvariant();
        string suffix = guid[..15] + guid[15..19].ToLowerInvariant() + guid[19..] + ".diff.lua";
        var names = parent is not null && Directory.Exists(parent)
            ? Directory.EnumerateDirectories(parent).Select(path => Path.Combine(path, "joystick")).Where(Directory.Exists)
                .SelectMany(path => Directory.EnumerateFiles(path, "*.diff.lua")).Select(Path.GetFileName)
                .OfType<string>().Where(name => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray()
            : [];
        if (names.Length > 1)
            throw new InvalidOperationException($"DCS uses more than one filename for {device.Name}. Save a change to that controller in the selected aircraft first.");
        if (names is [var file])
            return Path.Combine(directory, file);
        // DCS uses the untrimmed DirectInput instance name, including any padding.
        string name = string.IsNullOrWhiteSpace(device.InstanceName) ? device.NativeName ?? device.Name : device.InstanceName;
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidOperationException($"Save a change to {device.Name} in DCS first so VCP can identify the filename.");
        return Path.Combine(directory, $"{name} {suffix}");
    }
}
