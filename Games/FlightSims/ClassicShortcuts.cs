using System.IO;
using System.Text;
using VisualControlsBinder.Runtime;

namespace VisualControlsBinder.Games;

internal static class ClassicShortcuts
{
    internal static Func<GameAction, string?> Read(ClassicStarWarsEdition edition, string root)
    {
        if (edition.DosConfig is not null)
        {
            if (ClassicStarWarsGame.BindingPath(edition, root) is { } path && File.Exists(path))
            {
                var mapper = ClassicDosBoxBindings.Load(path);
                return action => action.IsAxis ? null : mapper.KeyboardShortcut(action.Id);
            }
            return action => action.Id.StartsWith("key_", StringComparison.Ordinal) ? action.Id[4..].Replace("kp_", "Pad-") : null;
        }
        if (edition.ActionFile(edition.DataPath(root)) is { } file && File.Exists(file))
        {
            var keys = new Dictionary<string, string>();
            foreach (string line in File.ReadLines(file, Encoding.Latin1))
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                    keys.TryAdd(parts[0].Split('!')[^1], parts[1] == "(" ? "(" : parts[1].Split('(')[0]);
            }
            return action => keys.GetValueOrDefault(action.Id);
        }
        return action => DefaultKey(edition, action);
    }

    private static string? DefaultKey(ClassicStarWarsEdition edition, GameAction action)
    {
        if (!int.TryParse(action.Id, out int code))
            return null;
        // The two generations use different offsets for the extended command keys.
        bool old = edition.Id == "x-wing-vs-tie-fighter";
        int pad = code - (old ? 174 : 178);
        int fn = code - (old ? 190 : 194);
        int shifted = code - (old ? 202 : 206);
        return code switch
        {
            >= 97 and <= 122 => ((char)code).ToString(),
            >= 65 and <= 90 => "Shift-" + (char)code,
            >= 48 and <= 57 => ((char)code).ToString(),
            8 => "Backspace", 9 => "Tab", 13 => "Enter", 27 => "Escape", 32 => "Space",
            33 => "Shift-1", 35 => "Shift-3", 36 => "Shift-4", 64 => "Shift-2",
            34 => "Shift-quote", 39 => "quote", 44 => "comma", 45 => "minus", 46 => "period", 59 => "semicolon",
            60 => "Shift-comma", 61 => "equals", 91 => "lbracket", 92 => "backslash", 93 => "rbracket",
            _ when code >= (old ? 125 : 129) && code <= (old ? 145 : 149) => $"Alt-{(char)(code - (old ? 59 : 63))}",
            _ when code >= (old ? 151 : 155) && code <= (old ? 153 : 157) => $"Alt-{code - (old ? 150 : 154)}",
            168 => "Insert", 169 => "Delete", 170 => "Home", 171 => "End", 172 => "PageUp", 173 => "PageDown",
            175 when !old => "Scroll-Lock", 40 => "(", 41 => ")",
            _ when code == (old ? 185 : 189) => "Pad-/", _ when code == (old ? 186 : 190) => "Pad-*",
            _ when pad is >= 0 and < 10 => $"Pad-{pad}",
            _ when fn >= 1 && fn <= (old ? 10 : 12) => $"F{fn}",
            _ when shifted is >= 1 and <= 12 => $"Shift-F{shifted}",
            _ => null
        };
    }

    internal static RuntimeKey[] Keys(string? shortcut)
    {
        if (string.IsNullOrWhiteSpace(shortcut)) return [];
        string token = shortcut.ToLowerInvariant().Replace('_', '-');
        var keys = new List<RuntimeKey>();
        if (token.StartsWith("shift-") || token.StartsWith("alt-"))
        {
            keys.Add(new(token.StartsWith("shift-") ? 42 : 56));
            token = token[(token.IndexOf('-') + 1)..];
        }
        if (token is "\"" or "<" or "(" or ")")
        {
            keys.Add(new(42));
            token = token switch { "\"" => "quote", "<" => "comma", "(" => "9", _ => "0" };
        }
        const string letters = "qwertyuiop....asdfghjkl.....zxcvbnm";
        int index = token.Length == 1 && char.IsAsciiLetter(token[0]) ? letters.IndexOf(token[0]) : -1;
        int code = token switch
        {
            _ when index >= 0 => index + 16,
            _ when token.Length == 1 && char.IsAsciiDigit(token[0]) => token == "0" ? 11 : token[0] - '0' + 1,
            _ when token.StartsWith('f') && int.TryParse(token[1..], out int f) && f is >= 1 and <= 12 => f <= 10 ? 58 + f : 76 + f,
            _ when token.StartsWith("pad-") && token.Length == 5 && char.IsAsciiDigit(token[4]) =>
                new[] { 82,79,80,81,75,76,77,71,72,73 }[token[4] - '0'],
            "space" => 57, "bspace" or "backspace" => 14, "tab" => 15, "escape" => 1, "enter" => 28,
            "equals" or "=" => 13, "minus" or "-" => 12, "backslash" or "\\" => 43,
            "lbracket" or "[" => 26, "rbracket" or "]" => 27, "semicolon" or ";" => 39,
            "quote" or "'" => 40, "period" or "." => 52, "comma" or "," => 51, "pad-*" => 55,
            "pad-/" => 53, "scroll-lock" => 70, "delete" => 83, "insert" => 82,
            "home" => 71, "end" => 79, "pageup" => 73, "pagedown" => 81, _ => 0
        };
        if (code == 0) return [];
        keys.Add(new(code, token is "pad-/" or "delete" or "insert" or "home" or "end" or "pageup" or "pagedown"));
        return keys.ToArray();
    }
}
