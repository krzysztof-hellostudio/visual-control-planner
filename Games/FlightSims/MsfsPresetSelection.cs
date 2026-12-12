using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace VisualControlsBinder.Games;

// MSFS 2024 stores preset references as tagged records in the player profile.
// Resolve references by container ID. Different controllers can share a title.
internal sealed record MsfsPresetSelection(Guid Device, string Category, string Aircraft, string PresetFolder)
{
    internal bool PointsTo(MsfsBindingProfile profile) => profile.Category == Category &&
        string.Equals(Path.GetDirectoryName(profile.Path), PresetFolder, StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<MsfsPresetSelection> Read(ReadOnlyMemory<byte> bytes,
        IReadOnlyDictionary<string, string> folders)
    {
        var result = new List<MsfsPresetSelection>();
        if (bytes.Length < 21 || bytes.Span[^5] != 0x32 || Tag(bytes) != 0x94438D991BB0815F)
            return result;
        var root = Fields(bytes[..^5]);
        var controls = Fields(Find(root, 0xA532EC6925941962));
        foreach (var group in controls)
        {
            switch (Tag(group))
            {
                case 0xA46C8BF66A7DB8CE: // General defaults
                case 0x4F1FD58AAA70B44E: // Category defaults
                    foreach (var slot in Fields(group))
                        Add(slot, "", null);
                    break;
                case 0xA9281CFF465213E7: // Saved aircraft selections
                    foreach (var item in Fields(group))
                    {
                        var row = Fields(item);
                        if (!Guid.TryParse(Text(row, 0xE494A07827809546), out var id) || id == Guid.Empty)
                            continue;
                        var aircraft = Text(row, 0x6EF48B11820C125D);
                        if (aircraft.Length == 0 || !aircraft.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
                            continue;
                        Add(Find(row, 0xAE7F5B37A56A781C), aircraft, id);
                        Add(Find(row, 0x8B57821791389404), aircraft, id);
                    }
                    break;
            }
        }
        return result;

        void Add(ReadOnlyMemory<byte> slot, string aircraft, Guid? expected)
        {
            var row = Fields(slot);
            var kind = Find(row, 0x00D10BECC027D54F);
            if (row.Length is not (8 or 9) || kind.Length != 16 || Number(kind, 12) is not (0 or 1 or 3) ||
                !Guid.TryParse(Text(row, 0xE494A07827809546), out var device) || device == Guid.Empty ||
                (expected.HasValue && device != expected))
                return;
            // A default or unassigned override still needs the plan's preset.
            var folder = Number(kind, 12) == 3
                ? folders.GetValueOrDefault(Text(row, 0xE5374A443EE0986E), "") : "";
            var category = row.Length == 8 ? "General" : Text(row, 0xDD0E07AE6AD0A4FC);
            if (category.Length > 0)
                result.Add(new(device, category, aircraft, folder));
        }
    }

    private static ulong Tag(ReadOnlyMemory<byte> node) => BinaryPrimitives.ReadUInt64BigEndian(node.Span);
    private static int Number(ReadOnlyMemory<byte> node, int start) =>
        BinaryPrimitives.ReadInt32LittleEndian(node.Span[start..]);

    private static ReadOnlyMemory<byte>[] Fields(ReadOnlyMemory<byte> node)
    {
        if (node.Length < 16 || Number(node, 8) != node.Length)
            return [];
        int count = Number(node, 12);
        if (count < 1 || count > 16384 || count > (node.Length - 16) / 12)
            return [];
        var fields = new ReadOnlyMemory<byte>[count];
        int offset = 16;
        for (int i = 0; i < count; i++)
        {
            if (offset > node.Length - 12)
                return [];
            int length = Number(node, offset + 8);
            if (length < 12 || length > node.Length - offset)
                return [];
            fields[i] = node.Slice(offset, length);
            offset += length;
        }
        return offset == node.Length ? fields : [];
    }

    private static ReadOnlyMemory<byte> Find(ReadOnlyMemory<byte>[] fields, ulong tag) =>
        fields.FirstOrDefault(f => Tag(f) == tag);

    private static string Text(ReadOnlyMemory<byte>[] fields, ulong tag)
    {
        var field = Find(fields, tag);
        return field.Length is > 13 and <= 256 && field.Span[^1] == 0
            ? Encoding.ASCII.GetString(field.Span[12..^1]) : "";
    }
}
