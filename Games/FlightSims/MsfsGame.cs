using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace VisualControlsBinder.Games;

public static class MsfsGame
{
    private const int MaxSourceBytes = 16 * 1024 * 1024;
    private const int MaxCandidates = 128;
    private const string Aircraft = "AIRCRAFT";
    private const string Basic = "BASIC_CONTROL";
    private const string Surfaces = "SURFACES";
    private const string Always = "ALWAYS";
    private const string Plane = "PLANE";
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    internal enum Storefront { Unknown, Microsoft, Steam }

    private static string AppId(bool is2024) => is2024 ? "2537590" : "1250410";
    private static string PackageName(bool is2024) =>
        is2024 ? "Microsoft.Limitless_8wekyb3d8bbwe" : "Microsoft.FlightSimulator_8wekyb3d8bbwe";
    private static string MicrosoftSettings(bool is2024) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", PackageName(is2024));
    private static string SteamSettings(bool is2024) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        is2024 ? "Microsoft Flight Simulator 2024" : "Microsoft Flight Simulator");

    public static string DefaultFolder(bool is2024)
    {
        string package = MicrosoftSettings(is2024), roaming = SteamSettings(is2024);
        if (Directory.Exists(WgsFolder(package)) || File.Exists(Path.Combine(package, "LocalCache", "UserCfg.opt")))
            return package;
        return Directory.Exists(roaming) || GameInstallations.SteamLibraries().Any(root =>
            File.Exists(Path.Combine(root, "steamapps", $"appmanifest_{AppId(is2024)}.acf"))) ? roaming : package;
    }

    internal static Storefront StoreOf(string selected, bool is2024)
    {
        if (string.IsNullOrWhiteSpace(selected))
            return Storefront.Unknown;
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selected));
        string[] parts = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (parts.Contains(PackageName(is2024), IgnoreCase) || MsfsBindingProfile.IsCloudPath(path) ||
            Directory.Exists(WgsFolder(path)))
            return Storefront.Microsoft;
        if (IgnoreCase.Equals(path, SteamSettings(is2024)) ||
            path.StartsWith(SteamSettings(is2024) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            parts.Contains("steamapps", IgnoreCase) ||
            SteamRemote(path, is2024) is not null)
            return Storefront.Steam;
        if (parts.Contains("XboxGames", IgnoreCase) || parts.Contains("Xbox Games", IgnoreCase) ||
            parts.Any(name => name.StartsWith(is2024 ? "Microsoft.Limitless_" : "Microsoft.FlightSimulator_",
                StringComparison.OrdinalIgnoreCase)) ||
            File.Exists(Path.Combine(path, "MicrosoftGame.config")) ||
            File.Exists(Path.Combine(path, "Content", "MicrosoftGame.config")))
            return Storefront.Microsoft;
        return Storefront.Unknown;
    }

    internal static string? SteamRemote(string path, bool is2024)
    {
        var item = new DirectoryInfo(path);
        if (item.Parent is { } parent && IgnoreCase.Equals(parent.Name, "remote"))
            item = parent;
        if (IgnoreCase.Equals(item.Name, "remote") && IgnoreCase.Equals(item.Parent?.Name, AppId(is2024)))
            return item.FullName;
        return IgnoreCase.Equals(item.Name, AppId(is2024)) && IgnoreCase.Equals(item.Parent?.Parent?.Name, "userdata")
            ? Path.Combine(item.FullName, "remote") : null;
    }

    internal static string SettingsFolder(string selected, bool is2024)
    {
        string path = string.IsNullOrWhiteSpace(selected) ? DefaultFolder(is2024) :
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(selected));
        for (var current = new DirectoryInfo(path); current is not null; current = current.Parent)
        {
            if (IgnoreCase.Equals(current.Name, PackageName(is2024)))
                return current.FullName;
            if (IgnoreCase.Equals(current.Name, "wgs") && current.Parent?.Parent is { } package &&
                IgnoreCase.Equals(current.Parent.Name, "SystemAppData"))
                return package.FullName;
        }
        if (IgnoreCase.Equals(Path.GetFileName(path), "LocalCache"))
            path = Path.GetDirectoryName(path)!;
        // Keep a selected package or stand-alone save local. An Xbox install's
        // Content directory, on the other hand, is separate from its WGS data.
        if (Directory.Exists(WgsFolder(path)) ||
            File.Exists(Path.Combine(path, "UserCfg.opt")) || File.Exists(Path.Combine(path, "LocalCache", "UserCfg.opt")))
            return path;
        return StoreOf(path, is2024) switch
        {
            Storefront.Microsoft => MicrosoftSettings(is2024),
            Storefront.Steam => SteamSettings(is2024),
            _ => path
        };
    }

    // Keep valid profiles with zero assigned commands so clearing the last
    // assignment is distinguishable from a missing or incomplete save.
    internal static IEnumerable<string> ProfileCandidates(string folder, bool is2024, string? selected = null,
        bool requireReadable = false) =>
        UserProfileCandidates(folder, is2024, selected, requireReadable).Distinct(IgnoreCase)
            .Take(requireReadable ? 1024 : MaxCandidates);

    public static IReadOnlyList<string> FindProfiles(string folder, bool is2024) =>
        GameProfiles.ReadMsfsProfiles(folder, is2024, null).Select(source => source.Path).ToArray();

    public static string? FindProfileFolder(string folder, bool is2024)
    {
        SaveLocations saves;
        try { saves = LocateSaves(folder, is2024); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
        try
        {
            var profile = ReadProfiles(UserProfileCandidates(folder, is2024), MaxCandidates, null).FirstOrDefault().Path;
            if (profile is not null)
                return Path.GetDirectoryName(profile);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // Keep the file picker available even when the local save is unreadable or busy.
        }

        return saves.Steam.Concat(new[] { saves.Wgs, saves.Input, saves.Local }.OfType<string>()).FirstOrDefault(Directory.Exists);
    }

    // Some MSFS 2024 input events duplicate standard aircraft commands.
    // Only translate verified equivalents. Other events retain their actual IDs.
    internal static GameAction SharedAction(GameAction action)
    {
        if (action.Map != "INPUT_EVENTS")
            return action;
        string? command = action.Id switch
        {
            "LANDING_GEAR_GEAR_UP" => "KEY_GEAR_UP",
            "LANDING_GEAR_GEAR_DOWN" => "KEY_GEAR_DOWN",
            "LANDING_GEAR_GEAR_TOGGLE" => "KEY_GEAR_TOGGLE",
            _ => null
        };
        if (command is null || action.IsAxis)
            return action with { Category = "Input Events (aircraft dependent)" };
        var standard = StarterById[command];
        return new GameAction(standard.Context, command, standard.Category, "Aircraft Controls", standard.Name);
    }

    public static IReadOnlyList<GameAction> LoadActions(string folder, string? profile = null, bool is2024 = false)
    {
        var sources = new MsfsCatalogSources(folder, is2024);
        var labels = sources.ReadEnglishLabels();
        var imported = string.IsNullOrWhiteSpace(profile)
            ? ReadProfiles(UserProfileCandidates(folder, is2024), MaxCandidates, labels)
                .Concat(ReadProfiles(sources.StockProfiles(), 1024, labels)).SelectMany(source => source.Actions)
            : ReadActions(profile, labels);
        imported = imported.Concat(AddOnActions(sources));
        if (is2024)
            imported = imported.Select(SharedAction);
        var actions = imported.GroupBy(row => (row.Map, row.Id)).Select(group =>
        {
            var first = group.First();
            if (first.Map == "INPUT_EVENTS" && first.Section.Length == 0)
                first = group.FirstOrDefault(row => row.Section.Length > 0) ?? first;
            return first with { IsAxis = group.Any(row => row.IsAxis) };
        }).ToArray();
        if (actions.Length > 0)
            return actions.OrderBy(action => action.Category, IgnoreCase).ThenBy(action => action.Name, IgnoreCase).ToArray();
        if (!string.IsNullOrWhiteSpace(profile))
            throw new InvalidDataException("No Microsoft Flight Simulator actions were found in this control profile or ActionDB.");

        return StarterEvents.Where(row => is2024 || !row.Requires2024).Select(row => new GameAction(
            is2024 ? row.Context : Plane, row.Id, row.Category, "", row.Name, row.IsAxis)).ToArray();
    }

    private static IEnumerable<GameAction> AddOnActions(MsfsCatalogSources sources)
    {
        long remaining = 128L * 1024 * 1024;
        foreach (var (folder, files) in sources.AddOnControls())
        {
            var labels = MsfsCatalogSources.AddOnLabels(folder);
            string source = FlightActionNames.FromId(Path.GetFileName(folder).Replace('-', '_'));
            foreach (string file in files)
            {
                GameAction[] rows;
                try
                {
                    long bytes = new FileInfo(file).Length;
                    if (bytes <= 0 || bytes > MaxSourceBytes || bytes > remaining)
                        continue;
                    remaining -= bytes;
                    rows = ReadActions(file, labels, addOn: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or InvalidDataException)
                { continue; }
                foreach (var row in rows)
                    if (!row.Id.Contains('#') && !row.Id.Contains('$') && !row.Map.Contains('#'))
                        yield return row with { Section = row.Section.Length == 0 ? source : $"{source} · {row.Section}" };
            }
        }
    }

    private static IEnumerable<(string Path, GameAction[] Actions)> ReadProfiles(IEnumerable<string> candidates,
        int limit, IReadOnlyDictionary<string, string>? labels)
    {
        foreach (string path in candidates.Distinct(IgnoreCase).Take(limit))
        {
            GameAction[] rows;
            try { rows = ReadActions(path, labels); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or InvalidDataException)
            {
                continue;
            }
            if (rows.Length > 0)
                yield return (path, rows);
        }
    }

    internal sealed record SaveLocations(string? Wgs, string? Local, string[] Steam)
    {
        public string? Input => Local is null ? null : Path.Combine(Local, "Input");
        public IEnumerable<string> Accounts() => Wgs is null ? [] : MsfsCloudBindingWrites.Accounts(Wgs);
    }

    // Discover the same save locations for the picker, live refresh and writes.
    // A manually chosen file scopes the batch to that account or export directory.
    internal static SaveLocations LocateSaves(string folder, bool is2024, string? selected = null)
    {
        string location = Path.TrimEndingDirectorySeparator(Path.GetFullPath(!string.IsNullOrWhiteSpace(selected)
            ? selected : string.IsNullOrWhiteSpace(folder) ? DefaultFolder(is2024) : folder));
        if (SteamRemote(location, !is2024) is not null ||
            location.Split(Path.DirectorySeparatorChar).Contains(PackageName(!is2024), IgnoreCase))
            throw new InvalidDataException("Choose the save folder for the selected Flight Simulator edition.");
        if (!string.IsNullOrWhiteSpace(selected))
        {
            var parent = Directory.GetParent(location) ?? throw new InvalidDataException("Choose a Flight Simulator preset.");
            if (MsfsBindingProfile.IsCloudPath(selected))
                return new(parent.Parent?.Parent?.FullName, null, []);
            return SteamRemote(parent.FullName, is2024) is { } remote
                ? new(null, null, [remote]) : new(null, parent.FullName, []);
        }

        if (SteamRemote(location, is2024) is { } selectedRemote)
            return new(null, null, [selectedRemote]);
        if (StoreOf(location, is2024) == Storefront.Steam)
            return new(null, null, SteamRemoteFolders(location, is2024).ToArray());

        string settings = SettingsFolder(location, is2024);
        string wgs = WgsFolder(settings);
        if (!MsfsBindingProfile.IsCloudPath(wgs))
            throw new InvalidDataException("Choose the Flight Simulator package containing SystemAppData and wgs.");
        // Never offer the game's bundled Input defaults as writable presets.
        string exe = is2024 ? "FlightSimulator2024.exe" : "FlightSimulator.exe";
        bool installation = File.Exists(Path.Combine(settings, exe)) ||
            File.Exists(Path.Combine(settings, "Content", exe));
        return new(wgs, installation || Directory.Exists(wgs) ? null : settings, []);
    }

    private static IEnumerable<string> UserProfileCandidates(string folder, bool is2024, string? selected = null,
        bool requireReadable = false)
    {
        var saves = LocateSaves(folder, is2024, selected);
        if (saves.Wgs is { } wgs)
        {
            string? account = selected is null ? null : Directory.GetParent(selected)?.Parent?.FullName;
            foreach (string path in MsfsCloudBindingWrites.Profiles(wgs, account, requireReadable))
                yield return path;
        }
        if (saves.Local is { } local)
        {
            foreach (string path in Files(local, 0).Where(IsNamedProfile))
                yield return path;
            if (selected is null)
                foreach (string path in Files(saves.Input!, 2).Where(IsNamedProfile))
                    yield return path;
        }
        foreach (string remote in saves.Steam)
            foreach (string path in Files(remote, 0, "inputprofile_*"))
                if (Path.GetFileName(path)["inputprofile_".Length..] is { Length: > 0 } suffix && suffix.All(char.IsAsciiDigit))
                    yield return path;
    }

    internal static string WgsFolder(string folder)
    {
        string package = IgnoreCase.Equals(Path.GetFileName(folder), "LocalCache")
            ? Path.GetDirectoryName(folder) ?? folder : folder;
        return IgnoreCase.Equals(Path.GetFileName(package), "wgs") ? package : Path.Combine(package, "SystemAppData", "wgs");
    }

    private static IEnumerable<string> SteamRemoteFolders(string selected, bool is2024)
    {
        if (!OperatingSystem.IsWindows())
            yield break;
        var users = Path.Combine(GameInstallations.SteamFolder(), "userdata");
        for (var dir = new DirectoryInfo(selected); dir is not null; dir = dir.Parent)
            if (IgnoreCase.Equals(dir.Name, "steamapps") && dir.Parent is { } library)
            {
                string sibling = Path.Combine(library.FullName, "userdata");
                if (Directory.Exists(sibling))
                    users = sibling;
                break;
            }
        if (!Directory.Exists(users))
            yield break;
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string user in Directory.EnumerateDirectories(users, "*", options))
        {
            string remote = Path.Combine(user, AppId(is2024), "remote");
            if (Path.GetFileName(user).All(char.IsAsciiDigit) && Directory.Exists(remote))
                yield return remote;
        }
    }

    internal static IEnumerable<string> Files(string path, int levels, string pattern = "*")
    {
        if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            return [];
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = levels,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        return Directory.EnumerateFiles(path, pattern, options).Take(1024);
    }

    private static bool IsNamedProfile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".xml" or ".actiondb" or ".inputprofile" ||
        Path.GetFileName(path).StartsWith("inputprofile_", StringComparison.OrdinalIgnoreCase);

    private static GameAction[] ReadActions(string path, IReadOnlyDictionary<string, string>? labels, bool addOn = false)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > MaxSourceBytes)
            throw new InvalidDataException("The Microsoft Flight Simulator control profile exceeds 16 MB.");
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            ConformanceLevel = ConformanceLevel.Fragment, DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null, MaxCharactersInDocument = MaxSourceBytes, IgnoreComments = true, IgnoreWhitespace = true
        });

        // Controller exports/WGS entries use Version, FriendlyName and Device as adjacent top-level elements.
        var rows = new List<GameAction>();
        while (reader.MoveToContent() == XmlNodeType.Element)
        {
            var item = (XElement)XNode.ReadFrom(reader);
            if (addOn)
            {
                // A model may contain many internal behaviors. Only an explicit
                // binding Action has a game action ID and input type.
                foreach (var node in item.Descendants("Binding").Elements("Action"))
                    if (node.Element("TT_Name")?.Value.Trim().Length > 0 &&
                        node.Element("Type")?.Value.Trim().ToUpperInvariant() is "AXIS" or "DIGITAL" &&
                        ActionDefinition(node, labels) is { Map: "INPUT_EVENTS" } action)
                        rows.Add(action);
            }
            switch (item.Name.LocalName)
            {
                case "Device" when item.Attribute("DeviceName") is not null:
                    rows.AddRange(DeviceActions(item, labels));
                    break;
                case "DefaultInput":
                case "DefaulftInput": // Spelling in the bundled MSFS 2024 PC profile package.
                    rows.AddRange(item.Elements("Device").SelectMany(device => DeviceActions(device, labels)));
                    break;
                case "ActionDB":
                case "ActionDefinition":
                    rows.AddRange(item.Descendants("Actions").Elements("Action").Select(action => ActionDefinition(action, labels))
                        .OfType<GameAction>());
                    break;
            }
        }
        return rows.ToArray();
    }

    internal static IEnumerable<GameAction> DeviceActions(XElement device, IReadOnlyDictionary<string, string>? labels)
    {
        string? aircraft = ((string?)device.Element("AircraftInfo")?.Attribute("AircraftPackageName"))?.Trim();
        foreach (var context in device.Elements("Context"))
        {
            string? map = ((string?)context.Attribute("ContextName"))?.Trim();
            if (string.IsNullOrWhiteSpace(map))
                continue;
            foreach (var action in context.Elements("Action"))
            {
                string? id = ((string?)action.Attribute("ActionName"))?.Trim();
                if (string.IsNullOrWhiteSpace(id))
                    continue;
                int.TryParse((string?)action.Attribute("Flag"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int flags);
                var known = StarterById.GetValueOrDefault(id);
                string categoryFromContext = CategoryName(map);
                string category = known?.Category ?? categoryFromContext;
                string section = map == "INPUT_EVENTS" && !string.IsNullOrEmpty(aircraft)
                    ? FlightActionNames.FromId(aircraft.Replace('-', '_')) : category == categoryFromContext ? "" : categoryFromContext;
                yield return new GameAction(map, id, category, section,
                    labels?.GetValueOrDefault("INPUT." + id) ?? known?.Name ?? HumanName(id),
                    known?.IsAxis ?? (MsfsBindingProfile.UsesAxis(action, flags) || AxisName(id)));
            }
        }
    }

    private static GameAction? ActionDefinition(XElement action, IReadOnlyDictionary<string, string>? labels)
    {
        string? id = ((string?)action.Element("Name"))?.Trim();
        string? map = ((string?)action.Element("Context"))?.Trim();
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(map))
            return null;
        string category = DisplayText(action.Element("TT_Category_Main"), labels) ?? CategoryName(map);
        string section = DisplayText(action.Element("TT_Category_Sub"), labels) ?? "";
        string name = DisplayText(action.Element("TT_Name"), labels) ?? HumanName(id);
        bool axis = IgnoreCase.Equals(((string?)action.Element("Type"))?.Trim(), "AXIS");
        return new GameAction(map, id, category, section, name, axis);
    }

    private static string? DisplayText(XElement? element, IReadOnlyDictionary<string, string>? labels)
    {
        string? text = ((string?)element)?.Trim();
        if (string.IsNullOrWhiteSpace(text))
            return null;
        return text.StartsWith("TT:", StringComparison.OrdinalIgnoreCase) ? labels?.GetValueOrDefault(text[3..]) : text;
    }

    private static bool AxisName(string id) => id.Contains("_AXIS_", StringComparison.OrdinalIgnoreCase)
        || id.StartsWith("AXIS_", StringComparison.OrdinalIgnoreCase)
        || id.EndsWith("_AXIS", StringComparison.OrdinalIgnoreCase);

    private static string CategoryName(string context) => context switch
    {
        Surfaces => "Flight Control Surfaces",
        Basic => "Basic Controls",
        Always => "General Controls",
        Plane or Aircraft => "Aircraft Controls",
        _ => HumanName(context)
    };

    private static string HumanName(string id) =>
        FlightActionNames.FromId(id.StartsWith("KEY_", StringComparison.OrdinalIgnoreCase) ? id[4..] : id);

    // Common assignable events from the 2020 and 2024 SDK key event references.
    private static readonly StarterEvent[] StarterEvents =
    [
        new("KEY_AXIS_AILERONS_SET", Surfaces, "Flight Control Surfaces", "Ailerons Axis", true),
        new("KEY_AXIS_ELEVATOR_SET", Surfaces, "Flight Control Surfaces", "Elevator Axis", true),
        new("KEY_AXIS_RUDDER_SET", Basic, "Flight Control Surfaces", "Rudder Axis", true),
        new("KEY_ELEV_TRIM_UP", Aircraft, "Flight Control Surfaces", "Elevator Trim Up"),
        new("KEY_ELEV_TRIM_DN", Aircraft, "Flight Control Surfaces", "Elevator Trim Down"),
        new("KEY_AILERON_TRIM_LEFT", Aircraft, "Flight Control Surfaces", "Aileron Trim Left"),
        new("KEY_AILERON_TRIM_RIGHT", Aircraft, "Flight Control Surfaces", "Aileron Trim Right"),
        new("KEY_RUDDER_TRIM_LEFT", Aircraft, "Flight Control Surfaces", "Rudder Trim Left"),
        new("KEY_RUDDER_TRIM_RIGHT", Aircraft, "Flight Control Surfaces", "Rudder Trim Right"),
        new("KEY_FLAPS_INCR", Aircraft, "Flight Control Surfaces", "Increase Flaps"),
        new("KEY_FLAPS_DECR", Aircraft, "Flight Control Surfaces", "Decrease Flaps"),
        new("KEY_FLAPS_UP", Aircraft, "Flight Control Surfaces", "Retract Flaps"),
        new("KEY_FLAPS_DOWN", Aircraft, "Flight Control Surfaces", "Extend Flaps"),
        new("KEY_AXIS_SPOILER_SET", Aircraft, "Flight Control Surfaces", "Spoilers Axis", true),
        new("KEY_SPOILERS_TOGGLE", Aircraft, "Flight Control Surfaces", "Toggle Spoilers"),
        new("KEY_SPOILERS_ARM_TOGGLE", Aircraft, "Flight Control Surfaces", "Toggle Arm Spoilers"),
        new("KEY_GEAR_TOGGLE", Aircraft, "Landing Gear", "Toggle Landing Gear"),
        new("KEY_GEAR_UP", Aircraft, "Landing Gear", "Landing Gear Up"),
        new("KEY_GEAR_DOWN", Aircraft, "Landing Gear", "Landing Gear Down"),
        new("KEY_BRAKES", Basic, "Brakes", "Brakes"),
        new("KEY_PARKING_BRAKES", Aircraft, "Brakes", "Toggle Parking Brakes"),
        new("KEY_AXIS_LEFT_BRAKE_SET", Basic, "Brakes", "Left Brake Axis", true),
        new("KEY_AXIS_RIGHT_BRAKE_SET", Basic, "Brakes", "Right Brake Axis", true),
        new("KEY_THROTTLE_AXIS_SET_EX1", Aircraft, "Power Management", "Throttle Axis", true),
        new("KEY_THROTTLE1_AXIS_SET_EX1", Aircraft, "Power Management", "Throttle 1 Axis", true),
        new("KEY_THROTTLE2_AXIS_SET_EX1", Aircraft, "Power Management", "Throttle 2 Axis", true),
        new("KEY_AXIS_MIXTURE_SET", Aircraft, "Power Management", "Mixture Axis", true),
        new("KEY_PROP_PITCH_AXIS_SET_EX1", Aircraft, "Power Management", "Propeller Axis", true),
        new("KEY_THROTTLE_INCR", "THROTTLE", "Power Management", "Increase Throttle"),
        new("KEY_THROTTLE_DECR", "THROTTLE", "Power Management", "Decrease Throttle"),
        new("KEY_AP_MASTER", Aircraft, "Autopilot", "Toggle Autopilot Master"),
        new("KEY_AP_HDG_HOLD", Aircraft, "Autopilot", "Toggle Heading Hold"),
        new("KEY_AP_ALT_HOLD", Aircraft, "Autopilot", "Toggle Altitude Hold"),
        new("KEY_AP_NAV1_HOLD", Aircraft, "Autopilot", "Toggle NAV1 Hold"),
        new("KEY_AP_APR_HOLD", Aircraft, "Autopilot", "Toggle Approach Hold"),
        new("KEY_HEADING_BUG_INC", Aircraft, "Autopilot", "Increase Heading Bug"),
        new("KEY_HEADING_BUG_DEC", Aircraft, "Autopilot", "Decrease Heading Bug"),
        new("KEY_TOGGLE_FLIGHT_DIRECTOR", Aircraft, "Autopilot", "Toggle Flight Director"),
        new("KEY_TOGGLE_BEACON_LIGHTS", Aircraft, "Lights", "Toggle Beacon Lights"),
        new("KEY_LANDING_LIGHTS_TOGGLE", Aircraft, "Lights", "Toggle Landing Lights"),
        new("KEY_TOGGLE_NAV_LIGHTS", Aircraft, "Lights", "Toggle Navigation Lights"),
        new("KEY_TOGGLE_TAXI_LIGHTS", Aircraft, "Lights", "Toggle Taxi Lights"),
        new("KEY_STROBES_TOGGLE", Aircraft, "Lights", "Toggle Strobes"),
        new("KEY_TOGGLE_MASTER_BATTERY", Aircraft, "Electrical", "Toggle Master Battery"),
        new("KEY_TOGGLE_MASTER_ALTERNATOR", Aircraft, "Electrical", "Toggle Master Alternator"),
        new("KEY_PITOT_HEAT_TOGGLE", Aircraft, "Aircraft Systems", "Toggle Pitot Heat"),
        new("KEY_PUSHBACK_SET", "SIM_SHORTCUT", "Ground Operations", "Toggle Pushback"),
        new("KEY_ATC", "INGAME_UI", "Communications", "Toggle ATC Panel"),
        new("KEY_PAUSE_TOGGLE", "MODE_PAUSE", "General Controls", "Toggle Pause"),
        new("KEY_MENU_SR_EFB_TOGGLE", Always, "General Controls", "Toggle EFB", Requires2024: true),
        new("KEY_PC_CROUCH_TOGGLE", "PLAYER_CHARACTER_MOVEMENT", "Walkaround", "Toggle Crouch", Requires2024: true)
    ];

    private static readonly IReadOnlyDictionary<string, StarterEvent> StarterById = StarterEvents.ToDictionary(row => row.Id, IgnoreCase);
    private sealed record StarterEvent(string Id, string Context, string Category, string Name, bool IsAxis = false,
        bool Requires2024 = false);
}
