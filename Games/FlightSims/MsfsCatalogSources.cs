using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VisualControlsBinder.Games;

internal sealed partial class MsfsCatalogSources
{
    private const int MaxLocalizationBytes = 16 * 1024 * 1024;
    private const int MaxSettingsBytes = 1024 * 1024;
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private readonly string[] _contentFolders;
    private readonly string[] _packageFolders;
    private readonly string[] _installedPackagesFolders;
    private readonly string[] _addOnFolders;
    private readonly bool _is2024;
    private readonly MsfsGame.Storefront _store;

    public MsfsCatalogSources(string folder, bool is2024)
    {
        _is2024 = is2024;
        string selected = string.IsNullOrWhiteSpace(folder) ? MsfsGame.DefaultFolder(is2024) : Path.GetFullPath(folder);
        _store = MsfsGame.StoreOf(selected, is2024);
        _installedPackagesFolders = ConfiguredPackagesFolders(selected).Distinct(IgnoreCase).ToArray();
        _contentFolders = GameExecutables.MsfsContentFolders(selected, is2024).Distinct(IgnoreCase).Where(Directory.Exists).ToArray();
        _packageFolders = PackageFolders(selected).Distinct(IgnoreCase).Where(Directory.Exists).ToArray();
        string settings = MsfsGame.SettingsFolder(selected, is2024);
        var roots = _installedPackagesFolders.Concat(SettingsFolders(selected).Select(path => Path.Combine(path, "Packages")))
            .Append(selected).Append(settings).Distinct(IgnoreCase);
        string[] locations = is2024 ? ["Community2024", "Community", "StreamedPackages"] : ["Community"];
        var addOns = roots.SelectMany(root => locations.Concat(OfficialLocations()).Select(name => Path.Combine(root, name)));
        if (is2024 && _store == MsfsGame.Storefront.Microsoft)
            addOns = addOns.Append(Path.Combine(settings, "LocalState", "StreamedPackages"));
        _addOnFolders = addOns.Concat(_packageFolders).Where(Directory.Exists).Distinct(IgnoreCase).ToArray();
    }

    public IEnumerable<string> StockProfiles()
    {
        foreach (string content in _contentFolders)
            foreach (string path in ProfileXml(Path.Combine(content, "Input"), 3))
                yield return path;

        foreach (string packages in _packageFolders)
        {
            foreach (string package in new[] { "asobo-input-profiles-pc", "fs-input-profiles" })
                foreach (string path in ProfileXml(Path.Combine(packages, package, "InputProfiles"), 4))
                    yield return path;
        }
    }

    internal string? Community2024Folder() => _is2024 && _installedPackagesFolders.FirstOrDefault(Directory.Exists) is { } packages
        ? Path.Combine(packages, "Community2024") : null;

    public Dictionary<string, string> ReadEnglishLabels()
    {
        var result = new Dictionary<string, string>(IgnoreCase);
        foreach (string packages in _packageFolders)
        {
            foreach (string name in new[] { "fs-base", "fs-base-aircraft-common" })
                ReadStrings(Path.Combine(packages, name, "en-US.locPak"), result);
        }
        return result;
    }

    private IEnumerable<string> PackageFolders(string selected)
    {
        foreach (string content in _contentFolders)
            yield return Path.Combine(content, "Packages");

        foreach (string configured in _installedPackagesFolders)
            foreach (string relative in OfficialLocations())
                yield return Path.Combine(configured, relative);
        foreach (string location in SettingsFolders(selected))
            foreach (string relative in OfficialLocations())
                yield return Path.Combine(location, "Packages", relative);
    }

    private IEnumerable<string> ConfiguredPackagesFolders(string selected)
    {
        foreach (string location in SettingsFolders(selected))
            if (ConfiguredPackages(location) is { } path)
                yield return path;
    }

    private static string? ConfiguredPackages(string location)
    {
        if (ReadSmallFile(Path.Combine(location, "UserCfg.opt"), MaxSettingsBytes) is not { } options)
            return null;
        string configured = InstalledPackagesPath().Match(options).Groups["path"].Value;
        return Path.IsPathFullyQualified(configured) ? Path.GetFullPath(configured) : null;
    }

    private IEnumerable<string> SettingsFolders(string selected)
    {
        string fallback = MsfsGame.SettingsFolder(selected, _is2024);
        foreach (string root in new[] { selected, fallback }.Distinct(IgnoreCase))
        {
            yield return root;
            yield return Path.Combine(root, "LocalCache");
        }
    }

    private IEnumerable<string> OfficialLocations()
    {
        string[] groups = _is2024 ? ["Official2024", "Official2020", "Official"] : ["Official"];
        foreach (string group in groups)
        {
            if (_store != MsfsGame.Storefront.Steam)
                yield return Path.Combine(group, "OneStore");
            if (_store != MsfsGame.Storefront.Microsoft)
                yield return Path.Combine(group, "Steam");
        }
    }

    internal IEnumerable<(string Folder, string[] Files)> AddOnControls()
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Offline };
        var recursive = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true,
            MaxRecursionDepth = 10, AttributesToSkip = options.AttributesToSkip };
        var seen = new HashSet<string>(IgnoreCase);
        foreach (string root in _addOnFolders)
        {
            string[] packages;
            try { packages = Directory.EnumerateDirectories(root, "*", options).ToArray(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            foreach (string folder in packages)
            {
                string package = Path.GetFileName(folder);
                if (!seen.Add(folder) || package.StartsWith("visual-control-planner-", StringComparison.OrdinalIgnoreCase) ||
                    package is "asobo-input-profiles-pc" or "fs-input-profiles")
                    continue;
                string[] files;
                try
                {
                    // Look for native definitions only. Do not load executable add-on code
                    // or request downloads of streamed content that is not on this PC.
                    files = Directory.EnumerateFiles(folder, "*", recursive)
                        .Where(path => IsControlSource(Path.GetRelativePath(folder, path)))
                        .OrderBy(path => Path.GetExtension(path).Equals(".actiondb", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                        .ThenBy(path => path, IgnoreCase).Take(512).ToArray();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
                if (files.Length > 0)
                    yield return (folder, files);
            }
        }

        static bool IsControlSource(string relative)
        {
            string extension = Path.GetExtension(relative);
            if (IgnoreCase.Equals(extension, ".actiondb") || IgnoreCase.Equals(extension, ".inputprofile"))
                return true;
            if (!IgnoreCase.Equals(extension, ".xml"))
                return false;
            return !relative.Contains(Path.DirectorySeparatorChar) ||
                new[] { "input", "actiondb", "simobjects", "modelbehavior", "simattachments" }
                    .Any(word => relative.Contains(word, StringComparison.OrdinalIgnoreCase));
        }
    }

    internal static Dictionary<string, string> AddOnLabels(string folder)
    {
        var labels = new Dictionary<string, string>(IgnoreCase);
        ReadStrings(Path.Combine(folder, "en-US.locPak"), labels);
        ReadStrings(Path.Combine(folder, "content", "en-US.locPak"), labels);
        return labels;
    }

    private static IEnumerable<string> ProfileXml(string folder, int depth) =>
        MsfsGame.Files(folder, depth, "*.xml");

    private static void ReadStrings(string path, Dictionary<string, string> destination)
    {
        if (ReadSmallFile(path, MaxLocalizationBytes) is not { } text)
            return;
        try
        {
            using var document = JsonDocument.Parse(text);
            if (!document.RootElement.TryGetProperty("LocalisationPackage", out var package)
                || !package.TryGetProperty("Strings", out var strings) || strings.ValueKind != JsonValueKind.Object)
                return;
            foreach (var entry in strings.EnumerateObject())
                if (entry.Value.ValueKind == JsonValueKind.String && entry.Value.GetString()?.Trim() is { Length: > 0 } label)
                    destination.TryAdd(entry.Name, label);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { }
    }

    private static string? ReadSmallFile(string path, int maximumBytes)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length <= maximumBytes ? File.ReadAllText(path) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex("^InstalledPackagesPath[ \\t]+\"(?<path>[^\"\\r\\n]+)\"", RegexOptions.Multiline)]
    private static partial Regex InstalledPackagesPath();
}
