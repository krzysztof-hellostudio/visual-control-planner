using System.IO;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace VisualControlsBinder.Games;

internal static partial class GameInstallations
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string AppPathsKey = @"Software\Microsoft\Windows\CurrentVersion\App Paths";

    public static IEnumerable<string> RegisteredInstallPaths(string[] displayNames, string[] executableNames)
    {
        var names = displayNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return executableNames.SelectMany(name => RegistryPaths($@"{AppPathsKey}\{name}", ""))
            .Concat(UninstallPaths(names))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    internal static IEnumerable<string> GogFolders(params string[] displayNames)
    {
        static string Key(string name) => string.Concat(name.Where(char.IsLetterOrDigit));
        var titles = displayNames.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, view) in RegistryLocations())
        {
            using var games = OpenKey(hive, view, @"Software\GOG.com\Games");
            if (games is null)
                continue;
            foreach (string id in RegistryRead(games.GetSubKeyNames) ?? [])
            {
                using var game = RegistryRead(() => games.OpenSubKey(id));
                if (game is null || ReadString(game, "gameName") is not { } title || !titles.Contains(Key(title)))
                    continue;
                if (NormalizePath(ReadString(game, "path")) is { } folder)
                    yield return folder;
                if (NormalizePath(ReadString(game, "exe")) is { } exe && Path.GetDirectoryName(exe) is { } parent)
                    yield return parent;
            }
        }
        foreach (var path in RegisteredInstallPaths(displayNames, []))
            yield return InstallDirectory(path);
        foreach (var path in CommonInstallFolders(["GOG Games", @"GOG Galaxy\Games"], displayNames))
            yield return path;
    }

    private static string InstallDirectory(string path) =>
        path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(path)! : path;

    private static IEnumerable<string> CommonInstallFolders(string[] parents, string[] names)
    {
        foreach (var root in InstallRoots().Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var parent in parents)
                foreach (var name in names.Where(n => n.IndexOfAny(Path.GetInvalidFileNameChars()) < 0))
                {
                    string path = Path.Combine(root, parent, name);
                    if (Directory.Exists(path))
                        yield return path;
                }
    }

    internal static IEnumerable<string> CustomGameFolders(string product)
    {
        // Probe known library roots only. Unity's publisher and product must
        // match the save before any of these candidates is used.
        foreach (var folder in StandaloneFlightSimInstalls.EpicInstallPaths(product).Concat(GogFolders(product)))
            yield return folder;
        foreach (var folder in CommonInstallFolders(["EA Games", "Origin Games", "Epic Games", ""], [product]))
            yield return folder;
        foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed))
        {
            string root = drive.RootDirectory.FullName;
            string library = GameExecutables.XboxLibrary(root) ?? Path.Combine(root, "XboxGames");
            yield return Path.Combine(library, product, "Content");
        }
    }

    internal static IEnumerable<string> SquadronsFolders()
    {
        const string title = "STAR WARS Squadrons";
        const string client = "starwarssquadrons.exe";
        string[] names = [title, "STAR WARS™: Squadrons", "STAR WARS: Squadrons", "STAR WARS™ Squadrons"];
        return SteamFolders(title, "1222730")
            .Concat(RegistryPaths(@"Software\EA Games\STAR WARS Squadrons", "Install Dir", "InstallDir"))
            .Concat(RegistryPaths(@"Software\Electronic Arts\EA Games\STAR WARS Squadrons", "Install Dir", "InstallDir"))
            .Concat(RegisteredInstallPaths(names, [client]))
            .Concat(StandaloneFlightSimInstalls.EpicInstallPaths(names))
            .Concat(CommonInstallFolders(["EA Games", "Origin Games", "Epic Games"], names))
            .Select(InstallDirectory).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => File.Exists(Path.Combine(path, client)));
    }

    internal static IEnumerable<string> FlightSimulatorPackages(bool modern)
    {
        const string repository = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
        string prefix = modern ? "Microsoft.Limitless_" : "Microsoft.FlightSimulator_";
        using var packages = OpenKey(RegistryHive.CurrentUser, RegistryView.Registry64, repository);
        if (packages is null)
            yield break;
        foreach (string name in RegistryRead(packages.GetSubKeyNames) ?? [])
        {
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !name.EndsWith("__8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase))
                continue;
            using var entry = RegistryRead(() => packages.OpenSubKey(name));
            if (entry is not null && NormalizePath(ReadString(entry, "PackageRootFolder")) is { } folder)
                yield return folder;
        }
    }

    public static IEnumerable<string> RegistryPaths(string subkey, params string[] valueNames)
    {
        foreach (var (hive, view) in RegistryLocations())
        {
            using var key = OpenKey(hive, view, subkey);
            if (key is null)
                continue;
            foreach (string name in valueNames)
                if (NormalizePath(ReadString(key, name)) is { } path)
                    yield return path;
        }
    }

    public static string? NormalizePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        string path = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
        if (!Path.IsPathFullyQualified(path))
            return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    private static IEnumerable<string> UninstallPaths(HashSet<string> displayNames)
    {
        foreach (var (hive, view) in RegistryLocations())
        {
            using var root = OpenKey(hive, view, UninstallKey);
            if (root is null)
                continue;
            foreach (string name in RegistryRead(root.GetSubKeyNames) ?? [])
            {
                using var entry = RegistryRead(() => root.OpenSubKey(name));
                if (entry is null || ReadString(entry, "DisplayName") is not { } displayName ||
                    !MatchesDisplayName(displayName.Trim(), displayNames))
                    continue;

                foreach (string property in new[] { "InstallLocation", "Inno Setup: App Path" })
                    if (NormalizePath(ReadString(entry, property)) is { } install)
                        yield return install;
                foreach (string value in new[] { "DisplayIcon", "UninstallString" })
                    if (ExecutablePath(ReadString(entry, value)) is { } executable)
                        yield return executable;
            }
        }
    }

    private static bool MatchesDisplayName(string displayName, HashSet<string> names) =>
        names.Contains(displayName) || names.Any(name => displayName.Length > name.Length + 1 &&
            displayName.StartsWith(name, StringComparison.OrdinalIgnoreCase) && displayName[name.Length] == ' ' &&
            Version.TryParse(displayName.AsSpan(name.Length + 1), out _));

    private static string? ExecutablePath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;
        var match = ExecutableCommand().Match(command.Trim());
        return match.Success ? NormalizePath(match.Groups["path"].Value) : null;
    }

    private static IEnumerable<(RegistryHive Hive, RegistryView View)> RegistryLocations()
    {
        if (!OperatingSystem.IsWindows())
            yield break;
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            if (Environment.Is64BitOperatingSystem)
                yield return (hive, RegistryView.Registry64);
            yield return (hive, RegistryView.Registry32);
        }
    }

    private static RegistryKey? OpenKey(RegistryHive hive, RegistryView view, string path) => RegistryRead(() =>
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        return root.OpenSubKey(path);
    });

    private static string? ReadString(RegistryKey key, string name) =>
        RegistryRead(() => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string);

    private static T? RegistryRead<T>(Func<T?> read) where T : class
    {
        try { return read(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { return null; }
    }

    [GeneratedRegex(@"^(?:""(?<path>[^""]+\.exe)""|(?<path>[^""]+?\.exe)(?=[\s,]|$))", RegexOptions.IgnoreCase)]
    private static partial Regex ExecutableCommand();
}
