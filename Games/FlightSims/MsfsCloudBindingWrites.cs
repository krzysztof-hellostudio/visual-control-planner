using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace VisualControlsBinder.Games;

// Flight Simulator stores one controller profile per WGS container. Publish all
// new generations by replacing the index last, without touching other saves.
internal sealed class MsfsCloudBindingWrites
{
    private const int MaxBytes = 16 * 1024 * 1024;
    private const int ManifestLength = 168;
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private readonly string root;
    private readonly byte[] originalIndex;
    private readonly int timestampOffset;
    private readonly long timestamp;
    private readonly uint flags;
    private readonly long quota;
    private readonly long totalSize;
    private readonly string package;
    private readonly List<Entry> entries = [];
    private readonly List<Entry> playerProfiles = [];
    private readonly List<(string Name, int Start)> containers = [];

    // A new container has no original blob. Guard the account index instead, so a
    // second apply or a sync between planning and saving cannot create a duplicate.
    private sealed record NewPreset(string Path, byte[] Content, byte[] IndexSnapshot)
        : NativeBindingWrite(Path, null, Content);

    internal static NativeBindingWrite PrepareNew(string path, byte[] content)
    {
        string account = Directory.GetParent(path)!.Parent!.FullName;
        return new NewPreset(path, content, ReadFile(Path.Combine(account, "containers.index"), MaxBytes));
    }

    internal static string NewName() =>
        "inputprofile_" + Random.Shared.Next(1, int.MaxValue).ToString("D10", System.Globalization.CultureInfo.InvariantCulture);

    private sealed record Entry(string Name, string Directory, int Offset, byte Generation, int State,
        bool Tagged, long Size, long Time)
    {
        public string Manifest => Path.Combine(Directory, $"container.{Generation}");
    }

    private string Index => Path.Combine(root, "containers.index");

    private MsfsCloudBindingWrites(string directory)
    {
        root = directory;
        RejectLink(root);
        originalIndex = ReadFile(Index, MaxBytes);
        using var reader = new BinaryReader(new MemoryStream(originalIndex));
        if (reader.ReadInt32() != 14)
            throw Unsupported();
        int count = reader.ReadInt32();
        if (count is < 0 or > 65536 || reader.ReadInt32() != 0)
            throw Unsupported();
        package = Text().Split('!')[0];
        timestampOffset = (int)reader.BaseStream.Position;
        timestamp = reader.ReadInt64();
        flags = reader.ReadUInt32();
        Text();
        quota = reader.ReadInt64();
        var seen = new HashSet<Guid>();
        for (int i = 0; i < count; i++)
        {
            int start = (int)reader.BaseStream.Position;
            string name = Text();
            containers.Add((name, start));
            Text();
            bool tagged = Text().Length > 0;
            int offset = (int)reader.BaseStream.Position;
            byte number = reader.ReadByte();
            int state = reader.ReadInt32();
            Guid folder = new(Read(16));
            long time = reader.ReadInt64();
            reader.ReadInt64();
            long size = reader.ReadInt64();
            if (size < 0 || size > quota - totalSize)
                throw Unsupported();
            totalSize += size;
            if (state == 3 || number == 0)
                continue;
            if (folder == Guid.Empty || !seen.Add(folder))
                throw Unsupported();
            if (name.StartsWith("inputprofile_", StringComparison.OrdinalIgnoreCase) && name.Length > "inputprofile_".Length)
                entries.Add(new(name, Path.Combine(root, folder.ToString("N")), offset, number, state, tagged, size, time));
            else if (name.StartsWith("profile_", StringComparison.OrdinalIgnoreCase))
                playerProfiles.Add(new(name, Path.Combine(root, folder.ToString("N")), offset, number, state, tagged, size, time));
        }
        if (reader.BaseStream.Position != reader.BaseStream.Length)
            throw Unsupported();

        byte[] Read(int count)
        {
            byte[] bytes = reader.ReadBytes(count);
            return bytes.Length == count ? bytes : throw Unsupported();
        }

        string Text()
        {
            int length = reader.ReadInt32();
            return length is >= 0 and <= 32768 ? Encoding.Unicode.GetString(Read(length * 2)) : throw Unsupported();
        }
    }

    private static InvalidDataException Unsupported() =>
        new("Flight Simulator's local save format is unrecognized or incomplete. No profiles were updated.");

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The Flight Simulator save contains a link to another location.");
    }

    private static byte[] ReadFile(string path, int limit)
    {
        RejectLink(path);
        using var stream = File.OpenRead(path);
        if (stream.Length > limit)
            throw Unsupported();
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static (string Path, byte[] Manifest) Active(Entry entry)
    {
        RejectLink(entry.Directory);
        byte[] data = ReadFile(entry.Manifest, ManifestLength);
        if (data.Length != ManifestLength || BitConverter.ToInt32(data) != 4 || BitConverter.ToInt32(data, 4) != 1)
            throw Unsupported();
        Guid local = new(data.AsSpan(152, 16));
        if (local == Guid.Empty)
            throw Unsupported();
        string path = Path.Combine(entry.Directory, local.ToString("N"));
        RejectLink(path);
        return (path, data);
    }

    internal static IEnumerable<string> Accounts(string wgs)
    {
        if (!Directory.Exists(wgs))
            yield break;
        RejectLink(wgs);
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (string directory in Directory.EnumerateDirectories(wgs, "*", options).Where(IsContext))
        {
            if (File.Exists(Path.Combine(directory, "containers.index")))
                yield return directory;
        }
    }

    internal static IEnumerable<string> Profiles(string wgs, string? account = null, bool requireReadable = false)
    {
        foreach (var directory in Accounts(wgs))
        {
            if (account is not null && !IgnoreCase.Equals(account, directory))
                continue;
            var store = new MsfsCloudBindingWrites(directory);
            foreach (var entry in store.entries)
            {
                string path;
                try { path = Active(entry).Path; }
                catch (Exception e) when (!requireReadable && e is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
                yield return path;
            }
        }
    }

    // Controller presets and the player's aircraft selections are separate saves.
    // The player save is read-only and deliberately excluded from Save's allowlist.
    internal static IReadOnlyList<MsfsPresetSelection> Selections(string account)
    {
        try
        {
            var store = new MsfsCloudBindingWrites(account);
            if (store.playerProfiles is not [var player])
                return [];
            var data = ReadFile(Active(player).Path, MaxBytes);
            if (data.Length != player.Size)
                return [];
            var folders = store.entries.GroupBy(e => e.Name, IgnoreCase).Where(g => g.Count() == 1)
                .ToDictionary(g => g.Key, g => g.Single().Directory, IgnoreCase);
            return MsfsPresetSelection.Read(data, folders);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // A plan may still name the previous generation after a write or a game sync.
    internal static string? ResolveSelection(string? selected)
    {
        if (selected is null || !MsfsBindingProfile.IsCloudPath(selected))
            return selected;
        var folder = Directory.GetParent(Path.GetFullPath(selected));
        if (folder?.Parent is not { } context || !IsContext(context.FullName) ||
            !Guid.TryParseExact(folder.Name, "N", out _) || !File.Exists(Path.Combine(context.FullName, "containers.index")))
            return null;
        var store = new MsfsCloudBindingWrites(context.FullName);
        var entry = store.entries.SingleOrDefault(item => IgnoreCase.Equals(item.Directory, folder.FullName));
        return entry is null ? null : Active(entry).Path;
    }

    private static bool IsContext(string path)
    {
        var parts = Path.GetFileName(path).Split('_');
        return parts is [var account, var service] && account.Length == 16 && account.All(char.IsAsciiHexDigit) &&
            Guid.TryParseExact(service, "N", out var id) && id != Guid.Empty;
    }

    public static string? Commit(IReadOnlyList<NativeBindingWrite> changes, bool is2024,
        MsfsPresetActivation? selection = null) =>
        CommitLocal(changes, is2024, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            MsfsBindingProfile.EnsureGameClosed, selection);

    internal static string? CommitLocal(IReadOnlyList<NativeBindingWrite> changes, bool is2024, string localData, Action checkTarget,
        MsfsPresetActivation? selection = null)
    {
        if (changes.Count == 0 && selection is null)
            return null;
        checkTarget();
        string package = is2024 ? "Microsoft.Limitless_8wekyb3d8bbwe" : "Microsoft.FlightSimulator_8wekyb3d8bbwe";
        string installation = Path.Combine(localData, "Packages", package);
        string data = Path.Combine(installation, "SystemAppData");
        string wgs = Path.Combine(data, "wgs");
        RejectLink(installation);
        RejectLink(data);
        RejectLink(wgs);
        string? context = changes.Count == 0 ? selection!.Account :
            Directory.GetParent(Path.GetFullPath(changes[0].Path))?.Parent?.FullName;
        if (context is null || !IgnoreCase.Equals(Path.GetDirectoryName(context), wgs) || !IsContext(context))
            throw Unsupported();
        if (selection is not null && (!is2024 || !IgnoreCase.Equals(context, selection.Account)))
            throw Unsupported();
        var store = new MsfsCloudBindingWrites(context);
        if (!IgnoreCase.Equals(store.package, package))
            throw Unsupported();
        string backup = Path.Combine(localData, "VisualControlsBinder", "Backups", is2024 ? "MSFS2024" : "MSFS2020",
            Guid.NewGuid().ToString("N"));
        return store.Save(changes, backup, checkTarget, selection);
    }

    private string? Save(IReadOnlyList<NativeBindingWrite> changes, string backup, Action checkTarget,
        MsfsPresetActivation? selection)
    {
        if (flags is not (2 or 3))
            throw new IOException("Finish Flight Simulator save sync and resolve any conflicts before applying bindings.");
        var updated = originalIndex.ToArray();
        var writes = new List<NativeBindingWrite>();
        var originals = new Dictionary<string, byte[]>(IgnoreCase);
        var targets = new HashSet<string>(IgnoreCase);
        var names = containers.Select(item => item.Name).ToHashSet(IgnoreCase);
        var additions = new List<(string Name, Guid Directory, int Length)>();
        long now = Math.Max(DateTime.UtcNow.ToFileTimeUtc(), checked(timestamp + 1));
        long total = totalSize;
        foreach (var change in changes)
        {
            var path = Path.GetFullPath(change.Path);
            if (change is NewPreset created)
            {
                if (!originalIndex.AsSpan().SequenceEqual(created.IndexSnapshot))
                    throw Stale();
                string dir = Path.GetDirectoryName(path)!;
                if (!IgnoreCase.Equals(Path.GetDirectoryName(dir), root) || !targets.Add(dir) ||
                    !Guid.TryParseExact(Path.GetFileName(dir), "N", out var id) || id == Guid.Empty ||
                    !Guid.TryParseExact(Path.GetFileName(path), "N", out var blob) || blob == Guid.Empty ||
                    created.Content.Length is 0 or > MaxBytes || Directory.Exists(dir) || File.Exists(dir))
                    throw Unsupported();
                string name;
                do { name = NewName(); } while (!names.Add(name));
                // As with a first save in the game, only the local data blob
                // has an ID until the first successful sync.
                byte[] first = new byte[ManifestLength];
                BinaryPrimitives.WriteInt32LittleEndian(first, 4);
                BinaryPrimitives.WriteInt32LittleEndian(first.AsSpan(4), 1);
                Encoding.Unicode.GetBytes("data", first.AsSpan(8));
                blob.TryWriteBytes(first.AsSpan(152));
                writes.Add(new(path, null, created.Content));
                writes.Add(new(Path.Combine(dir, "container.1"), null, first));
                additions.Add((name, id, created.Content.Length));
                total += created.Content.Length;
                continue;
            }
            var entry = entries.SingleOrDefault(item => IgnoreCase.Equals(item.Directory, Path.GetDirectoryName(path)));
            if (entry is null || !targets.Add(path) || change.Original is null ||
                entry.Size != change.Original.Length || change.Content.Length > MaxBytes ||
                (entry.State, entry.Tagged) is not ((1 or 2, true) or (5, false)))
                throw Unsupported();
            var active = Active(entry);
            if (!IgnoreCase.Equals(active.Path, path))
                throw Stale();
            var cloud = new Guid(active.Manifest.AsSpan(136, 16));
            if (entry.Tagged == (cloud == Guid.Empty) ||
                entry.State == 1 && cloud != Guid.ParseExact(Path.GetFileName(path), "N"))
                throw Stale();
            if (change.Content.AsSpan().SequenceEqual(change.Original))
                continue;

            originals.Add(path, change.Original);
            originals.Add(entry.Manifest, active.Manifest);
            var next = Guid.NewGuid();
            var manifest = active.Manifest.ToArray();
            next.TryWriteBytes(manifest.AsSpan(152));
            int generation = entry.Generation;
            string destination;
            do
            {
                generation = generation % 255 + 1;
                if (generation == entry.Generation)
                    throw new IOException("No free Flight Simulator profile generation is available. Finish syncing and try again.");
                destination = Path.Combine(entry.Directory, $"container.{generation}");
            } while (File.Exists(destination));

            writes.Add(new(Path.Combine(entry.Directory, next.ToString("N")), null, change.Content));
            writes.Add(new(destination, null, manifest));
            total += change.Content.Length - entry.Size;
            // Preserve the server's version tag and cloud blob ID until it confirms upload.
            int offset = entry.Offset;
            updated[offset] = (byte)generation;
            BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(offset + 1), entry.Tagged ? 2 : 5);
            long modified = Math.Max(now / 10000 * 10000, checked(entry.Time + 10000));
            BinaryPrimitives.WriteInt64LittleEndian(updated.AsSpan(offset + 21), modified);
            BinaryPrimitives.WriteInt64LittleEndian(updated.AsSpan(offset + 37), change.Content.Length);
            now = Math.Max(now, modified);
        }
        if (selection is not null)
        {
            string ContainerName(MsfsPresetActivation.Target target)
            {
                var entry = entries.SingleOrDefault(e => IgnoreCase.Equals(e.Directory, target.Folder));
                if (entry is null)
                    return additions.SingleOrDefault(a => IgnoreCase.Equals(Path.Combine(root, a.Directory.ToString("N")), target.Folder))
                        .Name ?? throw Stale();
                var path = Active(entry).Path;
                var profile = MsfsBindingProfile.Load(path);
                if (!IgnoreCase.Equals(path, target.Path) || !profile.IsShared ||
                    profile.Instance != target.ProfileInstance || profile.Category != target.Category)
                    throw Stale();
                return entry.Name;
            }
            selection.ValidateFiles(ContainerName);
        }
        if (writes.Count == 0)
            return null;
        if (total > quota)
            throw new IOException("Flight Simulator's save storage is full.");
        BinaryPrimitives.WriteInt64LittleEndian(updated.AsSpan(timestampOffset), now);
        BinaryPrimitives.WriteUInt32LittleEndian(updated.AsSpan(timestampOffset + 8), flags & ~1u);
        if (additions.Count > 0)
            updated = AddContainers(updated, additions, now);
        writes.Add(new(Index, originalIndex, updated));

        // Keep the old files locked while publishing. The shared writer rechecks
        // the original index immediately before switching both presets at once.
        var held = new List<FileStream>();
        try
        {
            foreach (var (path, original) in originals)
            {
                var stream = File.OpenRead(path);
                held.Add(stream);
                if (stream.Length != original.Length || !ReadFile(path, MaxBytes).AsSpan().SequenceEqual(original))
                    throw Stale();
            }
            var copies = originals.Append(new(Index, originalIndex)).Select(pair =>
                new NativeBindingWrite(Path.Combine(backup, Path.GetRelativePath(root, pair.Key)), null, pair.Value)).ToArray();
            NativeBindingWrites.Commit(copies, checkTarget, createBackups: false);
            NativeBindingWrites.Commit(writes, checkTarget, createBackups: false);
            if (writes.Any(item => !ReadFile(item.Path, MaxBytes).AsSpan().SequenceEqual(item.Content)))
                throw new IOException($"Flight Simulator's save changed during verification. Recovery files are in {backup}.");
        }
        finally
        {
            foreach (var file in held)
                file.Dispose();
        }
        ArchivePreviousGeneration(updated, originals, backup);
        return backup;
    }

    private byte[] AddContainers(byte[] updated, List<(string Name, Guid Directory, int Length)> additions, long now)
    {
        if (containers.Count + additions.Count > 65536)
            throw Unsupported();
        // Preserve every existing entry byte-for-byte, including unrelated saves
        // and tombstones. Only insert new names at their alphabetical positions.
        using var result = new MemoryStream();
        using var writer = new BinaryWriter(result, Encoding.Unicode, leaveOpen: true);
        int cursor = 0, current = 0;
        foreach (var (name, directory, length) in additions.OrderBy(item => item.Name, IgnoreCase))
        {
            while (current < containers.Count && IgnoreCase.Compare(containers[current].Name, name) < 0)
                current++;
            int position = current == containers.Count ? updated.Length : containers[current].Start;
            writer.Write(updated, cursor, position - cursor);
            cursor = position;
            for (int field = 0; field < 2; field++)
            {
                writer.Write(name.Length);
                writer.Write(Encoding.Unicode.GetBytes(name));
            }
            writer.Write(0); // no server version tag
            writer.Write((byte)1);
            writer.Write(5); // new, pending upload
            writer.Write(directory.ToByteArray());
            writer.Write(now / 10000 * 10000);
            writer.Write(0L);
            writer.Write((long)length);
        }
        writer.Write(updated, cursor, updated.Length - cursor);
        if (result.Length > MaxBytes)
            throw Unsupported();
        var index = result.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(index.AsSpan(4), containers.Count + additions.Count);
        return index;
    }

    private void ArchivePreviousGeneration(byte[] published, Dictionary<string, byte[]> originals, string backup)
    {
        // A rotating manifest number must be reusable. Only retire the generation
        // we replaced, and only while the verified index is still current.
        try
        {
            using var index = File.OpenRead(Index);
            if (!ReadFile(Index, MaxBytes).AsSpan().SequenceEqual(published))
                return;
            foreach (var (path, bytes) in originals)
            {
                string copy = Path.Combine(backup, Path.GetRelativePath(root, path));
                if (ReadFile(path, MaxBytes).AsSpan().SequenceEqual(bytes) &&
                    ReadFile(copy, MaxBytes).AsSpan().SequenceEqual(bytes))
                    File.Move(path, copy, overwrite: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Sync may have started. The backup is complete and the active index
            // already points to the new files. Leave any busy originals alone.
            System.Diagnostics.Trace.TraceWarning("Flight Simulator retained a prior save generation: {0}", error.Message);
        }
    }

    private static IOException Stale() =>
        new("A Flight Simulator profile changed or is still syncing. Reload the controls before applying bindings.");
}
