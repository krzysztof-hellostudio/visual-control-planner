using System.IO;
using System.Text.RegularExpressions;

namespace VisualControlsBinder.Games;

internal static partial class GameInstallations
{
    private static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private static string ProgramFilesX86 => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

    private static IEnumerable<string> InstallRoots()
    {
        yield return ProgramFiles;
        yield return ProgramFilesX86;
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            string root = drive.RootDirectory.FullName;
            yield return root;
            yield return Path.Combine(root, "Games");
            yield return Path.Combine(root, "Program Files");
            yield return Path.Combine(root, "Program Files (x86)");
        }
    }

    public static string SteamFolder() => RegistryPaths(@"Software\Valve\Steam", "SteamPath", "InstallPath")
        .Concat(InstallRoots().Select(root => Path.Combine(root, "Steam")))
        .FirstOrDefault(root => File.Exists(Path.Combine(root, "steamapps", "libraryfolders.vdf")) ||
            (File.Exists(Path.Combine(root, "steam.exe")) && Directory.Exists(Path.Combine(root, "steamapps"))))
        ?? Path.Combine(ProgramFilesX86, "Steam");

    private static string ReadSteamFile(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length <= 1024 * 1024 ? File.ReadAllText(path) : "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ""; }
    }

    public static IEnumerable<string> SteamLibraries() => SteamLibraries(SteamFolder(), InstallRoots());

    internal static IEnumerable<string> SteamLibraries(string steam, IEnumerable<string> roots)
    {
        yield return steam;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steam };
        foreach (string index in new[] { "steamapps", "config" })
        {
            string text = ReadSteamFile(Path.Combine(steam, index, "libraryfolders.vdf"));
            foreach (Match entry in SteamLibraryPath().Matches(text).Take(128))
            {
                var root = entry.Groups["path"].Value.Replace("\\\\", "\\");
                if (NormalizePath(root) is { } path && seen.Add(path))
                    yield return path;
            }
        }
        foreach (string root in roots)
            foreach (string name in new[] { "SteamLibrary", "Steam" })
            {
                string path = Path.Combine(root, name);
                if (seen.Add(path) && Directory.Exists(Path.Combine(path, "steamapps")))
                    yield return path;
            }
    }

    internal static string? SteamManifestFolder(string library, string appId)
    {
        if (appId.Length is 0 or > 10 || !appId.All(char.IsAsciiDigit))
            return null;
        string text = ReadSteamFile(Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf"));
        var fields = SteamInstallField().Matches(text);
        if (fields.Count != 2 || !fields.Any(m => m.Groups["id"].Value == appId))
            return null;
        string? name = fields.Select(m => m.Groups["dir"].Value).FirstOrDefault(s => s.Length > 0);
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;
        return Path.Combine(library, "steamapps", "common", name);
    }

    // An old default directory in one library can outlive a move to another.
    // Check every registered installation before trying conventional names.
    internal static IEnumerable<string> SteamFolders(string folder, string appId, IEnumerable<string>? libraries = null)
    {
        string[] roots = (libraries ?? SteamLibraries()).ToArray();
        return roots.Select(root => SteamManifestFolder(root, appId)).OfType<string>()
            .Concat(roots.Select(root => Path.Combine(root, "steamapps", "common", folder)))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    public static string SteamGame(string folder, string appId, Func<string, bool> matches, Func<string?>? findStandalone = null) =>
        SteamFolders(folder, appId).FirstOrDefault(matches) ?? findStandalone?.Invoke()
            ?? Path.Combine(SteamFolder(), "steamapps", "common", folder);

    public static string StandaloneGame(string relativePath, Func<string, bool> matches)
    {
        return InstallRoots().Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(root => Path.Combine(root, relativePath)).FirstOrDefault(matches)
            ?? Path.Combine(ProgramFiles, relativePath);
    }

    [GeneratedRegex("^[ \\t]*\"(?:path|[0-9]+)\"[ \\t]+\"(?<path>[^\"\\r\\n]+)\"", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex SteamLibraryPath();

    [GeneratedRegex("^[ \\t]*(?:\"appid\"[ \\t]+\"(?<id>[0-9]+)\"|\"installdir\"[ \\t]+\"(?<dir>[^\"\\r\\n]+)\")[ \\t]*\\r?$",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SteamInstallField();
}
