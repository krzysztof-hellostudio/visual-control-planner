using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace VisualControlsBinder.Games;

// Starting with the game's Space map retains its keyboard and mouse controls.
// Only a save for the same character or the installed default can supply it.
internal static class SwgSpaceDefaults
{
    private const string Resource = "input/spaceinputmap_default.iff";
    private const int Limit = 16 * 1024 * 1024;

    internal static byte[] Read(string folder, string destination)
    {
        var roots = SwgCatalog.ProfileFolders(folder);
        foreach (string root in roots)
        {
            string relative = Path.GetRelativePath(root, destination);
            if (Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                continue;
            foreach (var other in roots)
            {
                var copy = new FileInfo(Path.Combine(other, relative));
                if (copy.Exists && copy.Length <= Limit && !copy.FullName.Equals(destination, StringComparison.OrdinalIgnoreCase))
                    return File.ReadAllBytes(copy.FullName);
            }
        }
        var loose = new FileInfo(Path.Combine(folder, Resource));
        if (loose.Exists && loose.Length <= Limit)
            return File.ReadAllBytes(loose.FullName);
        if (Directory.Exists(folder))
            foreach (string archive in Directory.EnumerateFiles(folder, "patch_??_??.tre").OrderDescending(StringComparer.OrdinalIgnoreCase))
                if (ReadPatch(archive) is { } bytes)
                    return bytes;
        throw new InvalidOperationException("No Space map or readable game default was found for this SWG character. Choose its Space keymap in Binding location.");
    }

    private static byte[]? ReadPatch(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        if (!reader.ReadBytes(8).AsSpan().SequenceEqual("EERT5000"u8))
            return null;
        int count = reader.ReadInt32(), offset = reader.ReadInt32(), tableCompression = reader.ReadInt32();
        int tableSize = reader.ReadInt32(), namesCompression = reader.ReadInt32();
        int namesSize = reader.ReadInt32(), length = reader.ReadInt32();
        if (count is <= 0 or > Limit / 24 || offset < 36 || tableSize is <= 0 or > Limit ||
            namesSize is <= 0 or > Limit || length is <= 0 or > Limit || (long)offset + tableSize + namesSize > stream.Length)
            return null;
        var names = ReadBlock((long)offset + tableSize, namesSize, namesCompression, length);
        int fileName = names.AsSpan().IndexOf("input/spaceinputmap_default.iff\0"u8);
        if (fileName < 0 || fileName > 0 && names[fileName - 1] != 0)
            return null;
        var table = ReadBlock(offset, tableSize, tableCompression, count * 24);
        for (int row = 0; row < table.Length; row += 24)
        {
            int Field(int index) => BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(row + index * 4));
            if (Field(5) == fileName)
                return ReadBlock(Field(2), Field(3) == 0 ? Field(1) : Field(4), Field(3), Field(1));
        }
        return null;

        byte[] ReadBlock(long start, int size, int mode, int expected)
        {
            if (start < 36 || size is <= 0 or > Limit || expected is <= 0 or > Limit || start + size > stream.Length ||
                mode is not (0 or 2) || mode == 0 && expected != size)
                throw new InvalidDataException("Unrecognized SWG input archive.");
            stream.Position = start;
            var data = new byte[expected];
            if (mode == 0)
                stream.ReadExactly(data);
            else
            {
                using var packed = new MemoryStream(reader.ReadBytes(size));
                using var decoder = new ZLibStream(packed, CompressionMode.Decompress);
                decoder.ReadExactly(data);
                if (decoder.ReadByte() != -1)
                    throw new InvalidDataException("The SWG input archive has an invalid size.");
            }
            return data;
        }
    }
}
