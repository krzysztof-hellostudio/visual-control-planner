using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using VisualControlsBinder.Inputs;

namespace VisualControlsBinder.Games;

internal sealed class MsfsBindingProfile
{
    private const int MaxSize = 16 * 1024 * 1024;
    private const int Analog = 1;
    private const int Digital = 2;
    private const int Axis = 4;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly byte[] Bom = Encoding.UTF8.GetPreamble();
    private static readonly int[] AxisCodes = [1026, 1042, 1058, 770, 786, 802, 514, 530];
    private static readonly string[] AxisNames =
    [
        "Joystick L-Axis X", "Joystick L-Axis Y", "Joystick L-Axis Z", "Joystick R-Axis X",
        "Joystick R-Axis Y", "Joystick R-Axis Z", "Joystick Slider X", "Joystick Slider Y"
    ];
    private static readonly string[] HatDirections = ["up", "right", "down", "left"];
    private static readonly string[] HatNames = ["Joystick Pov Up", "Joystick Pov Right", "Joystick Pov Down", "JoystickPov Left"];
    private static readonly string[] Slots = ["Primary", "Secondary"];

    private readonly byte[] _original;
    private readonly bool _hasBom;
    private readonly bool _usesCrlf;
    private readonly string _declaration;
    private readonly XElement _fragment;
    private readonly XElement _device;
    private readonly ushort _productId;
    private bool _changed;

    private MsfsBindingProfile(string path, byte[] original)
    {
        Path = path;
        _original = original;
        _hasBom = original.AsSpan().StartsWith(Bom);
        string text = Utf8.GetString(original.AsSpan(_hasBom ? Bom.Length : 0));
        _usesCrlf = text.Contains("\r\n", StringComparison.Ordinal);
        var declaration = Regex.Match(text, @"\A<\?xml\s[^?]*\?>", RegexOptions.CultureInvariant);
        _declaration = declaration.Value;
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxSize + 80
        };
        // Retail exports use adjacent top-level elements, while SDK profiles wrap the same entries.
        using var reader = XmlReader.Create(new StringReader($"<VcpProfile>{text[_declaration.Length..]}</VcpProfile>"), settings);
        _fragment = XElement.Load(reader, LoadOptions.PreserveWhitespace);
        var devices = Children(_fragment, "Device").Concat(_fragment.Elements()
            .Where(node => node.Name.LocalName is "DefaultInput" or "DefaulftInput").SelectMany(node => Children(node, "Device")))
            .Take(2).ToArray();
        if (devices.Length != 1 || string.IsNullOrWhiteSpace((string?)devices[0].Attribute("DeviceName")) ||
            !ReadProductId((string?)devices[0].Attribute("ProductID"), out _productId))
            throw new InvalidDataException("Choose an MSFS control profile for one named device with its product ID.");
        _device = devices[0];
        if (_device.Attribute("GUID") is { } guid && !string.IsNullOrWhiteSpace(guid.Value) && !Guid.TryParse(guid.Value, out _))
            throw new InvalidDataException("The Flight Simulator preset has an invalid controller ID.");
    }

    public string Path { get; }
    public bool IsCloudSave => IsCloudPath(Path);

    public static MsfsBindingProfile Load(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxSize)
            throw new InvalidDataException("The Microsoft Flight Simulator control profile exceeds 16 MB.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        try { return new MsfsBindingProfile(System.IO.Path.GetFullPath(path), bytes); }
        catch (Exception ex) when (ex is XmlException or DecoderFallbackException)
        {
            throw new InvalidDataException("Choose a valid Microsoft Flight Simulator UTF-8 control profile.", ex);
        }
    }

    internal Guid Instance => Guid.TryParse((string?)_device.Attribute("GUID"), out var id) ? id : Guid.Empty;
    internal string DeviceName => ((string)_device.Attribute("DeviceName")!).Trim();
    private XElement? AircraftInfo => Children(_device, "AircraftInfo").FirstOrDefault();
    internal string Category => ((string?)AircraftInfo?.Attribute("CategoryName"))?.Trim().ToUpperInvariant() ??
        (string?)AircraftInfo?.Attribute("AircraftPackageName") ?? "General";

    // An aircraft preset may list the same empty command rows as a category preset.
    // Its presence is not permission to target that particular aircraft.
    private static bool SharedCategory(string category) => category is
        "AIRPLANE" or "HELICOPTER" or "GLIDER" or "LIGHTERTHANAIR" or "BALLOON" or "AIRSHIP" or "OTHER";

    internal bool IsShared => AircraftInfo is null ||
        (Children(_device, "AircraftInfo").Count() == 1 && AircraftInfo.Attribute("AircraftPackageName") is null &&
         AircraftInfo.Attribute("CategoryName") is not null && SharedCategory(Category));

    internal void RequireShared()
    {
        if (!IsShared)
            throw new InvalidOperationException("Choose General or an aircraft category. VCP leaves individual aircraft presets unchanged.");
    }
    internal bool IsNew { get; private init; }
    internal string? SaveContext => IsCloudSave ? Directory.GetParent(Path)?.Parent?.FullName : null;
    internal string PresetName => _fragment.Element("FriendlyName")?.Value.Trim() is { Length: > 0 } name
        ? name : System.IO.Path.GetFileName(Path);
    internal string DisplayName => $"{DeviceName} · {PresetName}";

    // A duplicate made in the simulator may still carry the source controller's VCP title.
    internal void RelabelCopy(int source, int destination)
    {
        RequireShared();
        if (_fragment.Element("FriendlyName") is not { } title || title.Value != $"VCP vJoy {source} {Category}")
            throw new InvalidDataException("The Flight Simulator preset name changed. Reload before applying.");
        title.Value = $"VCP vJoy {destination} {Category}";
        _changed = true;
    }

    // The Controls menu can display just one choice for two same-named
    // presets. Keep the original containers so saved references stay valid.
    internal static void DistinguishVJoyPresets(IReadOnlyList<MsfsBindingProfile> assigned,
        IEnumerable<MsfsBindingProfile> available, IReadOnlyDictionary<Guid, int> devices)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var collisions = assigned.Where(p => p.IsShared && p.IsCloudSave && devices.ContainsKey(p.Instance) &&
                p.Category is "General" or "AIRPLANE")
            .GroupBy(p => p.Category)
            .SelectMany(group => group.GroupBy(p => p.PresetName, comparer))
            .Where(group => group.Select(p => p.Instance).Distinct().Count() > 1)
            .SelectMany(group => group).ToArray();
        if (collisions.Length == 0)
            return;
        var reserved = available.Concat(assigned).Except(collisions).Select(p => p.PresetName).ToHashSet(comparer);
        foreach (var profile in collisions.OrderBy(p => devices[p.Instance]))
        {
            if (profile._fragment.Element("FriendlyName") is not { } title || title.HasElements ||
                (string?)title.Attribute("Locked") is "1" or "true" or "True")
                throw new InvalidDataException("Unlock the same-named vJoy presets in MSFS Controls before applying.");
            string category = profile.Category == "AIRPLANE" ? "Airplane" : "General";
            string preferred = $"VCP vJoy {devices[profile.Instance]} {category}";
            string label = preferred;
            for (int suffix = 2; !reserved.Add(label); suffix++)
                label = $"{preferred} ({suffix})";
            if (title.Value == label)
                continue;
            title.Value = label;
            profile._changed = true;
        }
    }

    internal IEnumerable<GameAction> CatalogActions() => MsfsGame.DeviceActions(_device, null);
    internal bool Contains(GameAction action) => Actions().Any(row => row.Map == action.Map && row.Id == action.Id);

    internal static MsfsBindingProfile Create(string path, JoystickDevice device, string label, string category,
        MsfsBindingProfile? identity, MsfsBindingProfile? template, bool modern)
    {
        if (device.Id == Guid.Empty || string.IsNullOrWhiteSpace(device.Name))
            throw new InvalidOperationException("Connect the controller so Flight Simulator can identify it.");
        ushort product = identity?._productId ?? (modern && device.Product == StarCitizenVJoyBindings.ProductId
            ? (ushort)0 : BitConverter.ToUInt16(device.Product.ToByteArray(), 2));
        var controller = new XElement("Device",
            new XAttribute("DeviceName", (string?)identity?._device.Attribute("DeviceName") ?? device.NativeName ?? device.Name),
            new XAttribute("GUID", device.Id.ToString("B").ToUpperInvariant()),
            new XAttribute("ProductID", product),
            new XAttribute("CompositeID", (string?)identity?._device.Attribute("CompositeID") ?? "0"),
            new XAttribute("HWVer", (string?)identity?._device.Attribute("HWVer") ?? "1.0.0.0"));
        if (modern)
        {
            template?.RequireShared();
            if (category != "General")
            {
                if (!SharedCategory(category))
                    throw new InvalidOperationException("Flight Simulator requires a shared aircraft category.");
                controller.Add(new XElement("AircraftInfo", new XAttribute("CategoryName", category)));
            }
        }
        controller.Add(identity?._device.Element("Axes") is { } axes ? new XElement(axes) : new XElement("Axes"));

        // Reuse the game's action layout, never another device's keys, curves or modifiers.
        if (template is not null)
            foreach (var (map, id, _) in template.Actions().DistinctBy(row => (row.Map, row.Id)))
                AddRow(controller, map, id);

        string friendlyName = $"VCP {label} {category}";
        var friendly = new XElement("FriendlyName", new XAttribute("PlatformAvailability", 1),
            new XAttribute("Locked", false), friendlyName);
        string xml = $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Version Num=\"-1\"/>\n{friendly}\n{controller}\n";
        return new MsfsBindingProfile(path, Utf8.GetBytes(xml)) { IsNew = true };
    }

    private static void AddRow(XElement device, string map, string id)
    {
        if (string.IsNullOrWhiteSpace(map) || string.IsNullOrWhiteSpace(id))
            throw new InvalidDataException("Flight Simulator requires an action ID and context.");
        var ns = device.Name.Namespace;
        var section = Children(device, "Context").FirstOrDefault(row => (string?)row.Attribute("ContextName") == map);
        if (section is null)
        {
            section = new XElement(ns + "Context", new XAttribute("ContextName", map));
            device.Add(section);
        }
        section.Add(new XElement(ns + "Action", new XAttribute("ActionName", id),
            new XAttribute("ValueEvent", "0.000000"), new XAttribute("Delay", "0.000000"), new XAttribute("Flag", Digital)));
    }

    internal static MsfsBindingProfile[] ForDevice(IEnumerable<MsfsBindingProfile> profiles,
        JoystickDevice device, IReadOnlyList<JoystickDevice> visible)
    {
        // MSFS 2024 can save ProductID="0" for vJoy. Its GUID is the Windows
        // instance, shared by the device's general and aircraft-specific presets.
        var exact = profiles.Where(profile => device.Id != Guid.Empty && profile.Instance == device.Id).ToArray();
        if (exact.Length != 0)
            return exact;
        if (visible.Any(other => other.Id != device.Id && other.Product == device.Product))
            return [];
        ushort productId = BitConverter.ToUInt16(device.Product.ToByteArray(), 2);
        return profiles.Where(profile => (profile.Instance == Guid.Empty || profile.Instance == device.Product) &&
            profile._productId == productId && profile.DeviceName.Equals(device.Name.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    internal static MsfsBindingProfile? Preferred(IEnumerable<MsfsBindingProfile> candidates, string? selected)
    {
        var profiles = candidates.ToArray();
        return profiles.FirstOrDefault(profile => profile.IsSelected(selected)) ?? (profiles.Length == 1 ? profiles[0] : null);
    }

    public override string ToString() => $"{DisplayName} · {Category}";

    internal bool IsSelected(string? selected) =>
        string.Equals(Path, selected, StringComparison.OrdinalIgnoreCase) ||
        (selected is not null && IsCloudSave && IsCloudPath(selected) &&
         string.Equals(System.IO.Path.GetDirectoryName(Path), System.IO.Path.GetDirectoryName(selected),
            StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<GameBinding> Bindings => Actions().Where(item => SupportsPlainRow(item.Action)).SelectMany(item =>
        Inputs(item.Action).Select(slot => ReadInput(slot))
            .OfType<InputSignal>().Select(signal => new GameBinding(item.Map, item.Id, signal.Token)))
        .Distinct().ToArray();

    public bool Apply(GameAction action, InputSignal signal, bool remove)
    {
        RequireShared();
        bool axis = signal.Kind == "axis";
        if (action.IsAxis != axis)
            throw new InvalidOperationException($"{action.Name} needs a matching physical input.");
        var rows = Actions().Where(row => row.Map == action.Map && row.Id == action.Id).Select(row => row.Action).ToArray();
        if (rows.Length == 0 && !remove)
        {
            AddRow(_device, action.Map, action.Id);
            rows = Actions().Where(row => row.Map == action.Map && row.Id == action.Id).Select(row => row.Action).ToArray();
        }
        var matching = rows.Where(SupportsPlainRow).SelectMany(Inputs).Where(slot => ReadInput(slot) == signal).ToArray();
        if (remove)
        {
            foreach (var slot in matching)
                Children(slot, "KEY").Single().Remove();
            bool removed = matching.Length > 0;
            _changed |= removed;
            return removed;
        }
        if (matching.Length > 0)
            return false;

        var candidates = rows.Where(row => HasCompatibleFlag(row, axis) && FreeSlot(row) is not null).ToArray();
        if (candidates.Length != 1)
            throw new InvalidOperationException($"{action.Name} needs one available matching binding row in the selected MSFS profile. Clear a slot or select the correct profile type.");
        var target = candidates[0];
        var (slotName, slotNode) = FreeSlot(target)!.Value;
        var (code, information) = Encode(signal);
        var key = new XElement(target.Name.Namespace + "KEY", new XAttribute("Information", information), code);
        if (axis && ReadFlags(target) == Digital)
            target.SetAttributeValue("Flag", Axis);
        // Retail profiles use a two-second delay parameter on newly populated
        // rows. Only the delayed-input flag enables that behavior.
        if (IsCloudSave && ReadFlags(target) is Axis or Digital && Inputs(target).All(IsEmptySlot) &&
            (string?)target.Attribute("Delay") == "0.000000")
            target.SetAttributeValue("Delay", "2.000000");
        if (slotNode is null)
        {
            var created = new XElement(target.Name.Namespace + slotName, key);
            if (slotName == Slots[0] && Children(target, Slots[1]).FirstOrDefault() is { } secondary)
                secondary.AddBeforeSelf(created);
            else
                target.Add(created);
        }
        else
            slotNode.Add(key);
        _changed = true;
        return true;
    }

    public NativeBindingWrite ToWrite()
    {
        if (IsCloudSave)
            throw new InvalidOperationException("Save the controls as an importable XML copy outside Xbox Cloud Saves.");
        return new NativeBindingWrite(Path, IsNew ? null : _original, Content());
    }

    internal NativeBindingWrite ToCopy(string path)
    {
        if (IsCloudSave || IsCloudPath(path) || !System.IO.Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a local .xml file outside Xbox cloud saves.");
        return new NativeBindingWrite(path, null, Content());
    }

    public NativeBindingWrite ToCloudWrite()
    {
        if (!IsCloudSave)
            throw new InvalidOperationException("This controller profile is not in Microsoft Store/Xbox storage.");
        return IsNew ? MsfsCloudBindingWrites.PrepareNew(Path, Content()) : new NativeBindingWrite(Path, _original, Content());
    }

    private byte[] Content()
    {
        if (!_changed)
            return _original;
        string body = string.Concat(_fragment.Nodes().Select(node => node.ToString(SaveOptions.DisableFormatting)));
        string text = (_declaration + body).Replace("\r\n", "\n", StringComparison.Ordinal);
        if (_usesCrlf)
            text = text.Replace("\n", "\r\n", StringComparison.Ordinal);
        byte[] bytes = Utf8.GetBytes(text);
        return _hasBom ? [.. Bom, .. bytes] : bytes;
    }

    public static void EnsureGameClosed()
    {
        foreach (string name in new[] { "FlightSimulator", "FlightSimulator2024" })
            foreach (var process in Process.GetProcessesByName(name))
                using (process)
                    if (!process.HasExited)
                        throw new InvalidOperationException("Close Microsoft Flight Simulator before writing its active controls.");
    }

    internal static bool IsCloudPath(string path)
    {
        string[] parts = System.IO.Path.GetFullPath(path)
            .Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        for (int index = 1; index < parts.Length; index++)
            if (parts[index - 1].Equals("SystemAppData", StringComparison.OrdinalIgnoreCase) &&
                parts[index].Equals("wgs", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private IEnumerable<(string Map, string Id, XElement Action)> Actions() =>
        from context in Children(_device, "Context")
        let map = ((string?)context.Attribute("ContextName"))?.Trim()
        where !string.IsNullOrEmpty(map)
        from action in Children(context, "Action")
        let name = ((string?)action.Attribute("ActionName"))?.Trim()
        where !string.IsNullOrEmpty(name)
        select (map, name, action);

    private static IEnumerable<XElement> Inputs(XElement action) => action.Elements().Where(node => Slots.Contains(node.Name.LocalName));

    private static (string Name, XElement? Node)? FreeSlot(XElement row)
    {
        // Do not use a duplicate or conditional slot when the profile does not identify a unique target.
        if (Slots.Any(name => Children(row, name).Skip(1).Any()))
            return null;
        foreach (var name in Slots)
        {
            var slot = Children(row, name).FirstOrDefault();
            if (slot is null || IsEmptySlot(slot))
                return (name, slot);
        }
        return null;
    }

    internal static bool UsesAxis(XElement row, int flags)
    {
        // The simulator also writes FL_ANALOG for held buttons such as trim.
        // In that case keep the recorded input type when filling a second slot.
        return (flags & Axis) != 0 || (flags & Analog) != 0 &&
            Inputs(row).Any(slot => ReadInput(slot)?.Kind == "axis");
    }

    private static bool HasCompatibleFlag(XElement row, bool axis)
    {
        int flags = ReadFlags(row);
        if (!SupportsPlainFlags(flags))
            return false;
        if ((flags & (Analog | Axis)) != 0)
            return axis ? UsesAxis(row, flags) || Inputs(row).All(IsEmptySlot) : (flags & Axis) == 0 &&
                Inputs(row).Any(slot => ReadInput(slot)?.Kind is "button" or "hat");
        // A game-generated empty row starts digital even when the exact catalog action is an axis.
        return axis ? flags == Digital && Inputs(row).All(IsEmptySlot) : (flags & Digital) != 0;
    }

    private static bool IsEmptySlot(XElement slot) => !slot.HasElements && !slot.HasAttributes && string.IsNullOrWhiteSpace(slot.Value);

    private static bool SupportsPlainRow(XElement row) => SupportsPlainFlags(ReadFlags(row));

    private static bool SupportsPlainFlags(int flags) => flags >= 0 && (flags & (16 | 32 | 64)) == 0;

    private static int ReadFlags(XElement row) =>
        int.TryParse((string?)row.Attribute("Flag"), NumberStyles.None, CultureInfo.InvariantCulture, out int flags) ? flags : -1;

    private static InputSignal? ReadInput(XElement slot)
    {
        var keys = slot.Elements().Take(2).ToArray();
        if (keys.Length != 1 || keys[0].Name.LocalName != "KEY" || keys[0].HasElements || slot.HasAttributes ||
            keys[0].Attributes().Any(attribute => attribute.Name != "Information"))
            return null;
        if ((string?)keys[0].Attribute("Information") is { Length: > 0 } information &&
            !information.StartsWith("Joystick", StringComparison.OrdinalIgnoreCase))
            return null;
        if (!int.TryParse(keys[0].Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int code))
            return null;
        int axis = Array.IndexOf(AxisCodes, code);
        if (axis >= 0)
            return InputSignal.Axis(axis + 1);
        return code switch
        {
            >= 0 and <= 127 => InputSignal.Button(code + 1),
            >= 256 and <= 259 => InputSignal.Hat(1, HatDirections[code - 256]),
            _ => null
        };
    }

    internal static (int Code, string Information) Encode(InputSignal signal)
    {
        if (signal.Kind == "axis" && signal.Index is >= 1 and <= 8)
            return (AxisCodes[signal.Index - 1], AxisNames[signal.Index - 1]);
        if (signal.Kind == "button" && signal.Index is >= 1 and <= 128)
            return (signal.Index - 1, $"Joystick Button {signal.Index}");
        if (signal.Kind == "hat" && signal.Index == 1 && Array.IndexOf(HatDirections, signal.Direction) is var direction && direction >= 0)
            return (256 + direction, HatNames[direction]);
        throw new InvalidOperationException("The MSFS native mapping supports numbered buttons, eight axes, and the first POV hat.");
    }

    private static IEnumerable<XElement> Children(XElement parent, string name) =>
        parent.Elements().Where(child => child.Name.LocalName == name);

    private static bool ReadProductId(string? value, out ushort productId)
    {
        string text = value?.Trim() ?? "";
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ushort.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out productId);
        return ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out productId) ||
            ushort.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out productId);
    }
}
