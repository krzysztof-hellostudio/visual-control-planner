using System.IO;

namespace VisualControlsBinder.Games;

// A device diff omits unchanged factory assignments. Read only literal keys and
// known assignment tables, never execute a module's Lua or infer a command ID.
internal sealed class DcsDefaultInputs
{
    private readonly Dictionary<string, string> _keys = new(StringComparer.Ordinal);

    public DcsDefaultInputs(DcsModule module, string deviceName, string profileName)
    {
        string path = Path.Combine(module.InstallDirectory, "Scripts", "Input", "DefaultAssignments.lua");
        if (File.Exists(path))
        {
            var lua = DcsLua.Read(path);
            var tables = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < lua.Count; i++)
            {
                if (!lua[i].Is("default_assignments"))
                    continue;
                if (lua[i + 1].Is("=") && lua[i + 2].Is("{"))
                {
                    foreach (var field in lua.Fields(i + 2))
                        tables[field.Key] = field.Value.Start;
                    continue;
                }
                if (!lua[i + 1].Is("[") || !lua[i + 2].Literal || !lua[i + 3].Is("]") || !lua[i + 4].Is("="))
                    continue;
                int value = i + 5;
                string name = lua[i + 2].Text;
                if (lua[value].Is("default_assignments") && lua[value + 1].Is("[") && lua[value + 2].Literal)
                    tables[name] = tables.GetValueOrDefault(lua[value + 2].Text, -1);
                else
                    tables[name] = lua[value + 1].Is("(") ? value + 2 : value;
            }
            string fallback = deviceName.Contains("throttle", StringComparison.OrdinalIgnoreCase) ? "unknown_throttle"
                : deviceName.Contains("rudder", StringComparison.OrdinalIgnoreCase) ||
                  deviceName.Contains("pedals", StringComparison.OrdinalIgnoreCase) ? "unknown_pedals" : "default";
            ReadTable(lua, tables.GetValueOrDefault(deviceName, tables.GetValueOrDefault(fallback, -1)));
        }
        string wizard = Path.Combine(module.SavedGamesDirectory, "Config", "Input", "wizard.lua");
        if (File.Exists(wizard))
        {
            var lua = DcsLua.Read(wizard);
            if (lua[0].Is("return") && lua[1].Is("{"))
                foreach (var field in lua.Fields(1).Where(f => f.Key.Equals(profileName, StringComparison.OrdinalIgnoreCase)))
                    ReadTable(lua, field.Value.Start);
        }
    }

    private void ReadTable(DcsLua lua, int table)
    {
        if (!lua[table].Is("{"))
            return;
        foreach (var (name, slice) in lua.Fields(table))
        {
            int i = slice.Start;
            string? key = lua[i].Is("{") ? PlainKey(lua, i)
                : lua[i].Is("INVERTED") && lua[i + 1].Is("(") && lua[i + 2].Literal ? lua[i + 2].Text
                : lua.Label(slice);
            if (key != null)
                _keys[name] = key;
        }
    }

    private static string? PlainKey(DcsLua lua, int table)
    {
        if (!lua[table].Is("{"))
            return null;
        var fields = lua.Fields(table).ToArray();
        return fields.Any(field => field.Key == "reformers") ? null :
            lua.Label(fields.FirstOrDefault(field => field.Key == "key").Value);
    }

    public string[] Keys(DcsLua lua, DcsLua.Slice combos, bool axis)
    {
        int i = combos.Start;
        if (combos.Length == 0)
            return [];
        bool Compatible(string? key) => key != null && DcsJoystickInputs.Parse(key) is { } signal &&
            (signal.Kind == "axis") == axis;
        if (lua[i].Is("{"))
            return lua.Parts(i).Select(part => PlainKey(lua, (lua.Field(part)?.Value ?? part).Start))
                .OfType<string>().Where(Compatible).Distinct().ToArray();
        if (!lua[i].Is("defaultDeviceAssignmentFor") || !lua[i + 1].Is("(") || lua.Match(i + 1) != combos.End - 1)
            return [];
        var args = lua.Parts(i + 1).Select(lua.Label).ToArray();
        if (args.FirstOrDefault() is not { } name)
            return [];
        string? key = _keys.GetValueOrDefault(name) ?? args.ElementAtOrDefault(1);
        return Compatible(key) ? [key!] : [];
    }
}
