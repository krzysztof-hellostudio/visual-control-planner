using System.IO;
using System.Xml.Linq;

namespace VisualControlsBinder.Games;

public static class EliteDangerousGame
{
    public static string DefaultInstallDirectory { get; } = GameInstallations.SteamGame("Elite Dangerous", "359320",
        StandaloneFlightSimInstalls.IsEliteDangerous, StandaloneFlightSimInstalls.FindEliteDangerous);
    public static string BindingsDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Frontier Developments", "Elite Dangerous", "Options", "Bindings");

    public static string FindProfile(string folder)
    {
        if (Directory.Exists(BindingsDirectory))
        {
            string? profile = ActiveProfiles(BindingsDirectory, SchemeDirectory(folder)).FirstOrDefault()
                ?? UserPresets(BindingsDirectory, SelectedMajor(BindingsDirectory)).MaxBy(File.GetLastWriteTimeUtc);
            if (profile is not null)
                return profile;
        }

        return Path.Combine(SchemeDirectory(folder) ?? Path.Combine(folder, "ControlSchemes"), "GenericJoystick.binds");
    }

    public static IReadOnlyList<GameAction> LoadActions(string folder, string? sourceProfile = null)
    {
        string selected = sourceProfile ?? FindProfile(folder);
        string? schemes = SchemeDirectory(folder);
        if (sourceProfile is not null && !File.Exists(selected))
            throw new FileNotFoundException("Choose an existing Elite Dangerous .binds file.");

        string[] paths = new[] { selected }
            .Concat(sourceProfile is null ? ActiveProfiles(BindingsDirectory, schemes) : [])
            .Concat(schemes is null ? [] : Directory.EnumerateFiles(schemes, "*.binds"))
            .Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == 0)
            throw new FileNotFoundException("Choose an Elite Dangerous installation or a saved .binds profile.");

        return paths.SelectMany(path => LoadProfile(path).Actions).DistinctBy(action => action.Id)
            .OrderBy(action => action.Category).ThenBy(action => action.Name).ToArray();
    }

    public static EliteDangerousProfile LoadProfile(string path) => EliteDangerousProfile.Load(path);

    private static int? SelectedMajor(string directory) =>
        File.Exists(Path.Combine(directory, "StartPreset.4.start")) ? 4 :
        File.Exists(Path.Combine(directory, "StartPreset.start")) ? 3 : null;

    private static IEnumerable<string> UserPresets(string directory, int? major)
    {
        if (!Directory.Exists(directory))
            return [];
        // A newer timestamp on a legacy or backed-up preset doesn't make it
        // the active live preset. Retain unversioned user files as fallbacks.
        return Directory.EnumerateFiles(directory, "*.binds")
            .Select(path => (Path: path, Preset: PresetParts(path)))
            .Where(file => major is null || file.Preset.Major is null || file.Preset.Major == major)
            .OrderByDescending(file => file.Preset.Major).ThenByDescending(file => file.Preset.Minor)
            .DistinctBy(file => file.Preset.Name, StringComparer.OrdinalIgnoreCase)
            .Select(file => file.Path);
    }

    internal static IEnumerable<string> ActiveProfiles(string directory, string? schemes)
    {
        if (SelectedMajor(directory) is not { } major)
            yield break;
        string start = Path.Combine(directory, major == 4 ? "StartPreset.4.start" : "StartPreset.start");
        var profiles = UserPresets(directory, major).ToDictionary(PresetFileName, StringComparer.OrdinalIgnoreCase);
        if (schemes is not null)
            foreach (var stock in Directory.EnumerateFiles(schemes, "*.binds"))
                profiles.TryAdd(PresetFileName(stock), stock);
        // Odyssey stores the selected preset for each controls screen on its own line.
        foreach (string line in File.ReadLines(start))
            if (profiles.TryGetValue(line.Trim(), out string? active))
                yield return active;
    }

    internal static bool HasMultipleSelections(string directory)
    {
        string start = Path.Combine(directory, "StartPreset.4.start");
        return File.Exists(start) && File.ReadLines(start).Select(line => line.Trim()).Where(name => name.Length != 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();
    }

    internal static int PresetMinor(string directory, string name, int major)
    {
        var versions = UserPresets(directory, major).Select(PresetParts).Where(file => file.Major == major);
        return versions.OrderByDescending(file => file.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Select(file => file.Minor).FirstOrDefault();
    }

    internal static NativeBindingWrite? PreparePresetSelection(string path, string existingPreset, string replacement, int sections)
    {
        if (!File.Exists(path))
            return new(path, null, System.Text.Encoding.UTF8.GetBytes(string.Join("\n", Enumerable.Repeat(replacement, sections))));
        byte[] original = File.ReadAllBytes(path);
        var encoding = System.Text.Encoding.UTF8;
        var preamble = encoding.GetPreamble();
        bool hasPreamble = original.AsSpan().StartsWith(preamble);
        string source = encoding.GetString(original, hasPreamble ? preamble.Length : 0, original.Length - (hasPreamble ? preamble.Length : 0));
        string updated = System.Text.RegularExpressions.Regex.Replace(source, @"(?m)^[^\r\n]+",
            match => match.Value.Trim().Equals(existingPreset, StringComparison.OrdinalIgnoreCase) ? replacement : match.Value);
        if (source == updated)
            return null;
        byte[] bytes = encoding.GetBytes(updated);
        return new(path, original, hasPreamble ? [.. preamble, .. bytes] : bytes);
    }

    public static string JoystickKey(string kind, int index, string? direction = null) => (kind, index) switch
    {
        ("button", >= 1 and <= 128) => $"Joy_{index}",
        ("axis", >= 1 and <= 8) => $"Joy_{AxisNames[index - 1]}",
        ("hat", >= 1 and <= 4) when direction?.ToLowerInvariant() is "up" or "right" or "down" or "left" =>
            $"Joy_POV{index}{char.ToUpperInvariant(direction[0])}{direction[1..].ToLowerInvariant()}",
        _ => throw new InvalidOperationException("Choose a joystick button, axis, or cardinal POV direction for Elite Dangerous.")
    };

    internal static string PresetFileName(string path) => PresetParts(path).Name;

    private static (string Name, int? Major, int Minor) PresetParts(string path)
    {
        string fileName = Path.GetFileNameWithoutExtension(path);
        int minorSeparator = fileName.LastIndexOf('.');
        int majorSeparator = minorSeparator > 0 ? fileName.LastIndexOf('.', minorSeparator - 1) : -1;
        return majorSeparator >= 0 && int.TryParse(fileName.AsSpan(majorSeparator + 1, minorSeparator - majorSeparator - 1), out int major)
            && int.TryParse(fileName.AsSpan(minorSeparator + 1), out int minor) ? (fileName[..majorSeparator], major, minor) : (fileName, null, 0);
    }

    internal static GameAction Describe(XElement element)
    {
        string id = element.Name.LocalName;
        string section = id.StartsWith("Humanoid", StringComparison.Ordinal) ? "On Foot Controls"
            : id.Contains("Buggy", StringComparison.Ordinal) ? "SRV Controls"
            : id.StartsWith("MultiCrew", StringComparison.Ordinal) ? "Multicrew"
            : id.StartsWith("Exploration", StringComparison.Ordinal) ? "Exploration"
            : "Controls";
        return new GameAction("Controls", id, section, "", FlightActionNames.FromId(id), element.Element("Binding") is not null);
    }

    internal static string? SchemeDirectory(string folder)
    {
        string direct = Path.Combine(folder, "ControlSchemes");
        if (Directory.Exists(direct))
            return direct;
        if (StandaloneFlightSimInstalls.EliteFolder(folder) is { } product)
            return Path.Combine(product, "ControlSchemes");
        string products = Path.Combine(folder, "Products");
        if (!Directory.Exists(products))
            return null;
        return Directory.EnumerateDirectories(products).OrderByDescending(path => path.Contains("odyssey", StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.Combine(path, "ControlSchemes")).FirstOrDefault(Directory.Exists);
    }

    private static readonly string[] AxisNames = ["XAxis", "YAxis", "ZAxis", "RXAxis", "RYAxis", "RZAxis", "UAxis", "VAxis"];
}
