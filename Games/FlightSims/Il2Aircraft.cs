using System.IO;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace VisualControlsBinder.Games;

public sealed record Il2Aircraft(string Id, string Name, string? ProfileId = null, string? ProfilePath = null,
    bool Available = true)
{
    public static Il2Aircraft Global { get; } = new("", "Global bindings");
    public bool IsGlobal => Id.Length == 0;
}

public static class Il2AircraftCatalog
{
    private const string PlanesPath = "/swf/il2/worldobjects/planes/";
    private const string Info = "info.txt";
    private const string English = "info.locale=eng.txt";

    public static IReadOnlyList<Il2Aircraft> Load(string folder)
    {
        var data = Path.Combine(folder, "data");
        var catalog = LoosePlanes(data).Concat(ReadPlanes(data)).DistinctBy(plane => plane.Id, StringComparer.OrdinalIgnoreCase);
        var profiles = ReadProfiles(Path.Combine(data, "input"));
        var result = catalog.Select(plane =>
        {
            if (profiles.TryGetValue(plane.Id, out var profile))
                return new Il2Aircraft(plane.Id, plane.Name, profile.Id, profile.Path);
            return new Il2Aircraft(plane.Id, plane.Name);
        });
        return [Il2Aircraft.Global, .. result.OrderBy(plane => plane.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    internal static Il2Aircraft RefreshProfile(string folder, Il2Aircraft plane)
    {
        var assigned = ReadProfiles(Il2Game.BindingsDirectory(folder)).GetValueOrDefault(plane.Id);
        return plane with { ProfileId = assigned?.Id, ProfilePath = assigned?.Path };
    }

    internal static string? AssignedProfilePath(string folder, string aircraftId) =>
        ReadProfiles(Il2Game.BindingsDirectory(folder)).GetValueOrDefault(aircraftId)?.Path;

    private static IEnumerable<Plane> LoosePlanes(string data)
    {
        string folder = Path.Combine(data, "swf", "il2", "worldobjects", "planes");
        if (!Directory.Exists(folder))
            yield break;
        foreach (string item in Directory.EnumerateDirectories(folder, "*", new EnumerationOptions { IgnoreInaccessible = true }))
        {
            string id = Path.GetFileName(item);
            if (!IsPlaneId(id))
                continue;
            string? info = ReadLoose(Path.Combine(item, Info));
            string? gameId = Field(info, "id")?.Replace('\\', '/');
            if (Field(info, "isPlayerControlled") == "1" && Field(info, "isVirtual") != "1" &&
                string.Equals(gameId, $"luascripts/worldobjects/planes/{id}.txt", StringComparison.OrdinalIgnoreCase))
                yield return new Plane(id, Field(ReadLoose(Path.Combine(item, English)), "name") ?? id);
        }
    }

    private static string? ReadLoose(string path)
    {
        try { return new FileInfo(path) is { Exists: true, Length: <= 1024 * 1024 } ? File.ReadAllText(path) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private static IReadOnlyList<Plane> ReadPlanes(string data)
    {
        string archive = Path.Combine(data, "Swf.gtp");
        string views = Path.Combine(data, "LuaScripts", "snapviews", "defaults");
        if (!File.Exists(archive))
            return [];

        using var file = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var entries = Il2Archive.ReadEntries(file, path => path.StartsWith(PlanesPath, StringComparison.Ordinal)
            && (path.EndsWith("/" + Info, StringComparison.Ordinal) || path.EndsWith("/" + English, StringComparison.Ordinal)));
        var result = new List<Plane>();
        foreach (var (path, item) in entries)
        {
            if (!path.EndsWith('/' + Info, StringComparison.Ordinal))
                continue;
            string id = path[PlanesPath.Length..^(Info.Length + 1)];
            if (!IsPlaneId(id) || !File.Exists(Path.Combine(views, id + ".svc")))
                continue;
            string? info = Il2Archive.ReadText(file, item);
            string? gameId = Field(info, "id")?.Replace('\\', '/');
            if (Field(info, "isPlayerControlled") != "1" || gameId is null ||
                Field(info, "isVirtual") == "1" || !gameId.Equals($"luascripts/worldobjects/planes/{id}.txt", StringComparison.OrdinalIgnoreCase))
                continue;
            string localePath = $"{PlanesPath}{id}/{English}";
            string? name = entries.TryGetValue(localePath, out var localized) ? Field(Il2Archive.ReadText(file, localized), "name") : null;
            result.Add(new Plane(id, name ?? id));
        }
        return result;
    }

    private static string? Field(string? text, string name)
    {
        if (text is null)
            return null;
        string key = $"&{name}=";
        using var lines = new StringReader(text.TrimStart('\uFEFF'));
        while (lines.ReadLine() is { } line)
            if (line.StartsWith(key, StringComparison.Ordinal) && line[key.Length..].Trim() is { Length: > 0 } value)
                return value;
        return null;
    }

    private static bool IsPlaneId(string id) => id.Length > 0 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal static (string Destination, NativeBindingWrite Assignment) PrepareAssignment(string folder, string id)
    {
        if (!IsPlaneId(id))
            throw new InvalidDataException("Select an installed IL-2 aircraft.");
        string input = Il2Game.BindingsDirectory(folder);
        string path = Path.Combine(input, "profiling.txt");
        const string header = "actionsProfileId,pitchesProfileId,planeId";
        if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
            throw new InvalidDataException("The IL-2 aircraft list is too large.");
        byte[]? original = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var utf8 = new UTF8Encoding(false, true);
        string text = original is null ? header : utf8.GetString(original);
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var rows = text.Split('\n');
        if (rows[0].TrimStart('\uFEFF').TrimEnd('\r') != header)
            throw new InvalidDataException("Unknown IL-2 aircraft list. The existing file was left intact.");
        string name = "VCP-" + id;
        string directory = Path.Combine(input, "custom");
        string destination = Path.Combine(directory, name + ".actions");
        if (File.Exists(destination) || (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0))
            throw new IOException("The IL-2 aircraft profile destination is already in use. Reload the aircraft.");
        string plane = $"luascripts/worldobjects/planes/{id}.txt";
        int target = -1;
        for (int i = 1; i < rows.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(rows[i]))
                continue;
            using var parser = new TextFieldParser(new StringReader(rows[i])) { Delimiters = [","], HasFieldsEnclosedInQuotes = true };
            if (parser.ReadFields() is not [var action, _, var gameId] || action.Equals(name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The IL-2 aircraft list has an invalid or conflicting profile.");
            if (!gameId.Replace('\\', '/').Equals(plane, StringComparison.OrdinalIgnoreCase) &&
                !gameId.Equals(id, StringComparison.OrdinalIgnoreCase))
                continue;
            if (target >= 0 || action.Length != 0)
                throw new InvalidDataException("The aircraft already has an IL-2 profile. Reload the aircraft.");
            target = i;
        }
        if (target >= 0)
        {
            // A pitch-only assignment must retain its exact pitch profile and aircraft ID.
            rows[target] = name + rows[target][rows[target].IndexOf(',')..];
            text = string.Join('\n', rows);
        }
        else
            text += (text.EndsWith('\n') ? "" : newline) + name + ",," + plane + newline;
        return (destination, new NativeBindingWrite(path, original, utf8.GetBytes(text)));
    }

    private static Dictionary<string, AssignedProfile> ReadProfiles(string input)
    {
        string file = Path.Combine(input, "profiling.txt");
        string custom = Path.Combine(input, "custom");
        var result = new Dictionary<string, AssignedProfile>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(file) || !Directory.Exists(custom) || new FileInfo(file).Length > 1024 * 1024)
            return result;

        var paths = Directory.EnumerateFiles(custom, "*.actions").ToLookup(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase);
        using var parser = new TextFieldParser(file) { Delimiters = [","], HasFieldsEnclosedInQuotes = true };
        if (parser.ReadFields() is not ["actionsProfileId", "pitchesProfileId", "planeId"])
            return result;

        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!parser.EndOfData)
        {
            string[]? fields;
            try { fields = parser.ReadFields(); }
            catch (MalformedLineException) { continue; }
            if (fields is not [{ Length: > 0 } profileId, _, { Length: > 0 } gameId])
                continue;

            gameId = gameId.Replace('\\', '/');
            const string prefix = "luascripts/worldobjects/planes/";
            if (gameId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && gameId.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                gameId = gameId[prefix.Length..^4];
            if (!IsPlaneId(gameId))
                continue;
            var matches = paths[profileId].Take(2).ToArray();
            var profile = new AssignedProfile(profileId, matches.Length == 1 && Il2Game.IsActionFile(matches[0]) ? matches[0] : null);
            if (!result.TryAdd(gameId, profile) && result[gameId] != profile)
                ambiguous.Add(gameId);
        }
        foreach (var plane in ambiguous)
            result[plane] = new AssignedProfile("Conflicting profiles", null);
        return result;
    }

    private sealed record Plane(string Id, string Name);
    private sealed record AssignedProfile(string Id, string? Path);
}
