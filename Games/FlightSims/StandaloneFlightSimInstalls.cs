using System.IO;
using System.Text.Json;

namespace VisualControlsBinder.Games;

internal static class StandaloneFlightSimInstalls
{
    private const string WarThunderRegistry = @"Software\Gaijin\WarThunder";
    private const string Il2UninstallRegistry = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{66F649A9-0FA2-487E-BC0D-894BD7E89D5E}_is1";
    private static readonly string[] EliteProducts = ["elite-dangerous-odyssey-64", "elite-dangerous-64"];
    private static readonly string[] KerbalNames = ["Kerbal Space Program", "Kerbal Space Program Complete Edition"];
    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string? FindWarThunder() => GameInstallations.RegistryPaths(WarThunderRegistry, "InstallPath")
        .Concat(GameInstallations.RegisteredInstallPaths(["War Thunder", "War Thunder Launcher"], ["aces.exe"]))
        .Append(Path.Combine(LocalAppData, "Games", "WarThunder"))
        .Append(Path.Combine(LocalAppData, "WarThunder"))
        .Select(WarThunderFolder).FirstOrDefault(folder => folder is not null)
        ?? CommonInstall("WarThunder", IsWarThunder);

    public static bool IsWarThunder(string folder) => File.Exists(Path.Combine(folder, "gui.vromfs.bin"))
        && (File.Exists(Path.Combine(folder, "launcher.exe")) || File.Exists(Path.Combine(folder, "win64", "aces.exe"))
            || File.Exists(Path.Combine(folder, "win32", "aces.exe")) || File.Exists(Path.Combine(folder, "win-arm64ec", "aces.exe"))
            || File.Exists(Path.Combine(folder, "aces.exe")));

    internal static string? WarThunderFolder(string path)
    {
        string? folder = InstallFolder(path);
        if (folder is null || IsWarThunder(folder))
            return folder;
        return (Path.GetFileName(folder).ToLowerInvariant() is "win64" or "win32" or "win-arm64ec") &&
            Path.GetDirectoryName(folder) is { } root && IsWarThunder(root) ? root : null;
    }

    public static string? FindKerbal() => GameInstallations.RegisteredInstallPaths(KerbalNames, ["KSP_x64.exe", "KSP.exe"])
        .Concat(EpicInstallPaths(KerbalNames))
        .Concat(GameInstallations.GogFolders(KerbalNames))
        .Select(KerbalFolder).FirstOrDefault(folder => folder is not null)
        ?? KerbalFolder(GameInstallations.StandaloneGame(Path.Combine("Epic Games", "KerbalSpaceProgram"),
            folder => KerbalFolder(folder) is not null))
        ?? CommonInstall("Kerbal Space Program", IsKerbal);

    internal static string? KerbalExecutable(string folder)
    {
        string x64 = Path.Combine(folder, "KSP_x64.exe");
        string legacy = Path.Combine(folder, "KSP.exe");
        return File.Exists(x64) ? x64 : File.Exists(legacy) ? legacy : null;
    }

    public static bool IsKerbal(string folder) => KerbalExecutable(folder) is not null &&
        (Directory.Exists(Path.Combine(folder, "GameData")) || KerbalControlFiles.FindBindings(folder) is not null);

    internal static string? KerbalFolder(string path)
    {
        string? folder = InstallFolder(path);
        if (folder is null || !Directory.Exists(folder))
            return null;
        if (IsKerbal(folder))
            return folder;
        if (Path.GetFileName(folder).Equals("PDLauncher", StringComparison.OrdinalIgnoreCase) &&
            Path.GetDirectoryName(folder) is { } root && IsKerbal(root))
            return root;

        // Epic installs the game itself below its language directory. Never
        // choose one language arbitrarily when several have active settings.
        try
        {
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            var candidates = Directory.EnumerateDirectories(folder, "*", options).Where(IsKerbal).ToArray();
            if (candidates.Length == 1)
                return candidates[0];
            var configured = candidates.Where(c => KerbalControlFiles.FindBindings(c) is not null).Take(2).ToArray();
            return configured.Length == 1 ? configured[0] : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    public static string? FindIl2() => GameInstallations.RegistryPaths(Il2UninstallRegistry, "InstallLocation")
        .Concat(GameInstallations.RegisteredInstallPaths(
            ["IL-2 Sturmovik Great Battles", "IL-2 Sturmovik: Great Battles", "IL-2 Sturmovik Battle of Stalingrad",
                "IL-2 Sturmovik: Battle of Stalingrad"], ["Il-2.exe"]))
        .Select(Il2Folder).FirstOrDefault(folder => folder is not null)
        ?? CommonInstall(Path.Combine("1C Game Studios", "IL-2 Sturmovik Great Battles"), IsIl2)
        ?? CommonInstall("IL-2 Sturmovik Great Battles", IsIl2)
        ?? CommonInstall("IL-2 Sturmovik Battle of Stalingrad", IsIl2);

    public static bool IsIl2(string folder) => File.Exists(Path.Combine(folder, "bin", "game", "Il-2.exe"))
        && (File.Exists(Path.Combine(folder, "data", "Swf.gtp")) || File.Exists(Path.Combine(folder, "data", "Scripts.gtp")));

    public static string? FindEliteDangerous() => GameInstallations.RegisteredInstallPaths(
            ["Elite Dangerous", "Elite: Dangerous", "Elite Dangerous Launcher", "Elite: Dangerous Launcher"],
            ["EDLaunch.exe", "EliteDangerous64.exe"])
        .Concat(EpicInstallPaths("Elite Dangerous"))
        .Append(Path.Combine(LocalAppData, "Frontier_Developments", "Products"))
        .Append(Path.Combine(LocalAppData, "Frontier Developments", "Products"))
        .Select(EliteFolder).FirstOrDefault(folder => folder is not null)
        ?? CommonInstall(Path.Combine("Frontier", "Products"), IsEliteDangerous)
        ?? CommonInstall(Path.Combine("Epic Games", "EliteDangerous"), IsEliteDangerous)
        ?? CommonInstall(Path.Combine("Oculus", "Software", "Software", "frontier-developments-plc-elite-dangerous"), IsEliteDangerous);

    public static bool IsEliteDangerous(string folder) => EliteFolder(folder) is not null;

    public static string? FindSwg(string gameId)
    {
        (string[] Names, string[] Executables) registration = gameId switch
        {
            "swg-legends" => (["SWG Legends"], ["SWGLegendsLauncher.exe"]),
            "swg-restoration" => (["SWG Restoration", "SWG Restoration Uninstall"], ["SWG Restoration.exe"]),
            _ => ([], [])
        };
        return GameInstallations.RegisteredInstallPaths(registration.Names, registration.Executables)
            .Select(InstallFolder).FirstOrDefault(folder => folder is not null && IsSwg(folder, gameId))
            ?? (gameId == "swg-legends" ? CommonInstall("StarWarsGalaxies", folder => IsSwg(folder, gameId))
                ?? CommonInstall("StarWarsGalaxiesLegends", folder => IsSwg(folder, gameId)) : null);
    }

    public static bool IsSwg(string folder, string gameId)
    {
        string? launcher = gameId switch
        {
            "swg-legends" => "SWGLegendsLauncher.exe",
            "swg-restoration" => "SWG Restoration.exe",
            _ => null
        };
        return launcher is not null && File.Exists(Path.Combine(folder, launcher))
            && GameExecutables.HasSwgClient(folder);
    }

    public static IEnumerable<string> EpicInstallPaths(params string[] displayNames)
    {
        var dataFolders = GameInstallations.RegistryPaths(@"Software\Epic Games\EpicGamesLauncher", "AppDataPath")
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic", "EpicGamesLauncher", "Data"))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string data in dataFolders)
            foreach (string manifest in EpicManifests(Path.Combine(data, "Manifests")))
                if (ReadEpicLocation(manifest, displayNames) is { } install)
                    yield return install;
    }

    internal static string? CommonInstall(string relative, Func<string, bool> matches)
    {
        string folder = GameInstallations.StandaloneGame(relative, matches);
        return matches(folder) ? folder : null;
    }

    private static string? InstallFolder(string path) =>
        Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(path) : path;

    internal static string? Il2Folder(string path)
    {
        string? folder = InstallFolder(path);
        if (folder is null || IsIl2(folder))
            return folder;
        if (!Path.GetFileName(folder).Equals("game", StringComparison.OrdinalIgnoreCase)
            || Path.GetDirectoryName(folder) is not { } bin
            || !Path.GetFileName(bin).Equals("bin", StringComparison.OrdinalIgnoreCase))
            return null;
        return Path.GetDirectoryName(bin) is { } root && IsIl2(root) ? root : null;
    }

    internal static string? EliteFolder(string path)
    {
        string? folder = InstallFolder(path);
        if (folder is null || HasEliteControls(folder))
            return folder;

        // The Frontier installer can put EDLaunch beside Products, while Steam and Epic put it above Products.
        string products = Path.GetFileName(folder).Equals("Products", StringComparison.OrdinalIgnoreCase)
            ? folder : Path.Combine(folder, "Products");
        string? product = EliteProducts.Select(name => Path.Combine(products, name)).FirstOrDefault(HasEliteControls);
        if (product is null && Path.GetFileName(folder).Equals("EDLaunch", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(folder) is { } parent)
            product = EliteProducts.Select(name => Path.Combine(parent, "Products", name)).FirstOrDefault(HasEliteControls);
        return product;
    }

    private static bool HasEliteControls(string folder) => File.Exists(Path.Combine(folder, "EliteDangerous64.exe"))
        && Directory.Exists(Path.Combine(folder, "ControlSchemes"));

    private static string[] EpicManifests(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.item") : []; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string? ReadEpicLocation(string path, string[] displayNames)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > 1024 * 1024)
                return null;
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("DisplayName", out var name) || name.ValueKind != JsonValueKind.String
                || !displayNames.Contains(name.GetString(), StringComparer.OrdinalIgnoreCase)
                || root.TryGetProperty("bIsIncompleteInstall", out var incomplete) && incomplete.ValueKind == JsonValueKind.True
                || !root.TryGetProperty("InstallLocation", out var location) || location.ValueKind != JsonValueKind.String)
                return null;
            return GameInstallations.NormalizePath(location.GetString());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
