using System.IO;
using System.Security.Cryptography;
using System.Text;
using VisualControlsBinder.Inputs;

namespace VisualControlsBinder.Games;

// The controller XML and MSFS's references to it live in separate containers.
// A title can be shared or stale. Match the selected file and its actual owner.
internal sealed class MsfsPresetActivation
{
    internal sealed record Target(Guid Device, Guid ProfileInstance, string DeviceName, string Path,
        string Category, string Title, int Number)
    {
        // A stock profile can carry a product GUID. MSFS saves the selection
        // against the connected device instance even in that case.
        internal static Target For(MsfsBindingProfile profile, JoystickDevice device, int number = 0) =>
            new(device.Id, profile.Instance, number > 0 ? $"vJoy {number}" : device.Name,
                profile.Path, profile.Category, profile.PresetName, number);

        public string Folder => System.IO.Path.GetDirectoryName(Path)!;

        // WGS changes the blob filename on each save. The container stays the same.
        internal string GuideKey => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{Device:N}|{Number}|{Category}|{(MsfsBindingProfile.IsCloudPath(Path) ? Folder : Path).ToUpperInvariant()}")));

        public bool Matches(IReadOnlyList<MsfsPresetSelection> selections)
        {
            var slots = selections.Where(s => s.Device == Device && s.Category == Category).ToArray();
            return slots.Count(s => s.Aircraft == "") == 1 && slots.All(s =>
                string.Equals(s.PresetFolder, Folder, StringComparison.OrdinalIgnoreCase));
        }

        public string Label
        {
            get
            {
                var label = $"{DeviceName} {(Category == "AIRPLANE" ? "Airplane" : Category)}";
                return Title.Equals("VCP " + label, StringComparison.OrdinalIgnoreCase)
                    ? Title : $"{label} → {Title}";
            }
        }
    }

    internal string Account { get; }
    private readonly Target[] targets;
    private readonly Target[] missing;
    internal IReadOnlyList<Target> Targets => targets;
    internal IEnumerable<string> PendingGuideKeys => missing.Select(t => t.GuideKey);
    internal bool NeedsSelection => missing.Length > 0;
    internal string Guidance => $"Match {string.Join(", ", missing.Select(t => t.Label))} in MSFS Settings → Controls. See Binding location for steps.";

    private MsfsPresetActivation(string account, Target[] targets, IReadOnlyList<MsfsPresetSelection> saved)
    {
        Account = account;
        this.targets = targets.OrderBy(t => t.Number).ThenBy(t => t.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Category != "General").ToArray();
        missing = this.targets.Where(t => !t.Matches(saved)).ToArray();
    }

    internal static MsfsPresetActivation? Create(string? account, IEnumerable<Target> targets,
        IReadOnlyList<MsfsPresetSelection> saved)
    {
        var planned = targets.Where(t => t.Category is "General" or "AIRPLANE").Distinct().ToArray();
        if (planned.Length == 0 || planned.GroupBy(t => (t.Device, t.Category)).Any(g => g.Count() > 1))
            return null;
        return new(account ?? "", planned, saved);
    }

    // Use an existing selection only when the saved references agree and the
    // selected file belongs to this controller. An explicit plan choice wins.
    internal static MsfsBindingProfile? CurrentProfile(Guid device, MsfsBindingProfile[] candidates,
        IReadOnlyList<MsfsPresetSelection> saved)
    {
        if (candidates.Length == 0 || candidates.Any(p => p.Category != candidates[0].Category))
            return null;
        var used = saved.Where(s => s.Device == device && s.Category == candidates[0].Category &&
            s.PresetFolder.Length != 0).ToArray();
        if (used.Length == 0)
            return null;
        var matches = candidates.Where(p => p.Instance == device && p.IsShared &&
            used.All(s => s.PointsTo(p))).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal bool IsConfirmed()
    {
        var saved = MsfsCloudBindingWrites.Selections(Account);
        return targets.All(t => t.Matches(saved));
    }

    internal void ValidateFiles(Func<Target, string> lookup)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets)
        {
            string name = lookup(target);
            if (!name.StartsWith("inputprofile_", StringComparison.OrdinalIgnoreCase) ||
                name.Length is < 14 or > 33 || !name[13..].All(char.IsAsciiDigit) || !names.Add(name))
                throw new InvalidDataException("Cannot identify a unique Flight Simulator input preset.");
        }
    }
}
