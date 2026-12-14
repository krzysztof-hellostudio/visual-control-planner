using System.IO;
using System.Text.Json;

namespace VisualControlsBinder.Planner;

internal sealed record DeviceAssembly(string BaseId, string? LeftPanelId = null, string? RightPanelId = null);

internal sealed class OwnedDeviceStore
{
    private readonly string _path;
    private readonly string _bases;

    public OwnedDeviceStore(string? path = null)
    {
        _path = Path.GetFullPath(path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VisualControlsBinder", "my-devices.json"));
        _bases = Path.ChangeExtension(_path, "bases.json");
    }

    private HashSet<string> LoadIds()
    {
        try
        {
            using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var ids = JsonSerializer.Deserialize<string[]>(file);
            if (ids is null || ids.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("The saved device list has an invalid entry.");
            return new HashSet<string>(ids, StringComparer.Ordinal);
        }
        catch (FileNotFoundException) { return new(StringComparer.Ordinal); }
        catch (DirectoryNotFoundException) { return new(StringComparer.Ordinal); }
    }

    private Dictionary<string, DeviceAssembly> LoadBases()
    {
        try
        {
            using var file = new FileStream(_bases, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var choices = JsonSerializer.Deserialize<Dictionary<string, DeviceAssembly>>(file);
            if (choices is null || choices.Values.Any(choice => choice?.BaseId is null))
                throw new InvalidDataException("The saved base list has an invalid entry.");
            return choices;
        }
        catch (FileNotFoundException) { return new(StringComparer.Ordinal); }
        catch (DirectoryNotFoundException) { return new(StringComparer.Ordinal); }
    }

    public Dictionary<string, DeviceAssembly?> Load()
    {
        var ids = LoadIds();
        var choices = LoadBases();
        return ids.ToDictionary(id => id, id => choices.GetValueOrDefault(id), StringComparer.Ordinal);
    }

    public Dictionary<string, DeviceAssembly?> Update(IReadOnlyDictionary<string, DeviceAssembly?> selected, bool remove)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        using var writeLock = PlanSessionStore.LockForWrite(_path);
        var ids = LoadIds();
        var choices = LoadBases();
        bool changed = false;
        foreach (var (id, assembly) in selected)
        {
            if (remove)
                changed |= ids.Remove(id);
            else
            {
                changed |= ids.Add(id);
                if (assembly is not null)
                    choices[id] = assembly;
            }
        }
        // Keep the original ID list compatible with earlier versions. Only listed IDs
        // expose a saved choice, so publish new choices before adding their IDs.
        if (!remove && selected.Values.Any(choice => choice is not null))
            PlanSessionStore.WriteAtomically(_bases, JsonSerializer.SerializeToUtf8Bytes(choices));
        if (changed)
            PlanSessionStore.WriteAtomically(_path, JsonSerializer.SerializeToUtf8Bytes(ids.Order(StringComparer.Ordinal)));
        return ids.ToDictionary(id => id, id => choices.GetValueOrDefault(id), StringComparer.Ordinal);
    }
}
