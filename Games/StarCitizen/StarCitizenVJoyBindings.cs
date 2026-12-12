using VisualControlsBinder.Inputs;

namespace VisualControlsBinder.Games;

internal sealed class StarCitizenVJoyBindings
{
    // A profile identifies vJoy by product GUID, which is shared by all vJoy devices.
    internal static readonly Guid ProductId = new("BEAD1234-0000-0000-0000-504944564944");
    private readonly StarCitizenProfile profile;
    private readonly Dictionary<int, int> slots;
    private readonly HashSet<int> routedDeviceIds;
    private readonly int? singleSlot;
    private readonly string? mappingError;
    private readonly HashSet<int> pending = [];
    internal Dictionary<int, int>? AppliedSlots
    {
        get
        {
            var applied = slots.Where(pair => profile.HasUniqueJoystickSlot(pair.Value)).ToDictionary();
            return applied.Count == 0 ? null : applied;
        }
    }

    public StarCitizenVJoyBindings(StarCitizenProfile profile, IReadOnlyCollection<int> routedDeviceIds,
        IReadOnlyDictionary<int, int>? confirmedSlots = null)
    {
        this.profile = profile;
        this.routedDeviceIds = routedDeviceIds.ToHashSet();
        slots = confirmedSlots is null ? new Dictionary<int, int>() : new Dictionary<int, int>(confirmedSlots);
        var registered = RegisteredSlots(profile);
        if (!ValidSlotMappings(slots))
            mappingError = "Each vJoy device needs its own valid Star Citizen joystick slot.";
        else if (slots.FirstOrDefault(pair => !registered.Contains(pair.Value)) is { Key: > 0 } invalid)
            mappingError = $"Star Citizen joystick slot {invalid.Value} for vJoy {invalid.Key} is no longer a unique vJoy slot. Re-select the game binding profile to confirm its slots.";
        if (mappingError is not null)
            return;
        singleSlot = SingleRegisteredSlot(profile);
        if (singleSlot is { } existing && slots.Count == 0 && this.routedDeviceIds.Count == 1)
            slots.Add(this.routedDeviceIds.Single(), existing);

        // New slots are safe only when every existing vJoy slot has an owner.
        // Never infer the order of identical controllers in an existing layout.
        if (!profile.IsActiveProfile || profile.Devices.Count(device => device.ProductGuid == ProductId) != slots.Count)
            return;
        foreach (int device in this.routedDeviceIds.Order())
        {
            if (slots.ContainsKey(device))
                continue;
            int free = profile.FreeJoystickSlot(slots.Values);
            if (free == 0)
                break;
            slots.Add(device, free);
            pending.Add(device);
        }
    }

    internal static int[] RegisteredSlots(StarCitizenProfile profile) => profile.Devices
        .Where(device => device.ProductGuid == ProductId && profile.HasUniqueJoystickSlot(device.Instance))
        .Select(device => device.Instance).ToArray();

    internal static int? SingleRegisteredSlot(StarCitizenProfile profile) =>
        profile.Devices.Where(device => device.ProductGuid == ProductId).Take(2).ToArray() is [var only] &&
        profile.HasUniqueJoystickSlot(only.Instance) ? only.Instance : null;

    internal static bool ValidSlotMappings(IReadOnlyDictionary<int, int> mappings) =>
        mappings.All(pair => pair.Key is >= 1 and <= 16 && pair.Value > 0) &&
        mappings.Values.Distinct().Count() == mappings.Count;

    public IReadOnlyDictionary<GremlinOutput, RoutedBindingRead> Read(IReadOnlyCollection<GremlinOutput> outputs) =>
        RoutedBindingRead.Read(outputs, Input, profile.Bindings, normalizeInput: true);

    public string Input(GremlinOutput output)
    {
        var signal = output.Kind switch
        {
            "button" when output.InputId is >= 1 and <= 128 => InputSignal.Button(output.InputId),
            "axis" when output.InputId is >= 1 and <= 8 => InputSignal.Axis(output.InputId),
            _ => null
        };
        if (signal is null || output.DeviceId is < 1 or > 16)
            throw new InvalidOperationException("Choose a valid vJoy button or axis for the Star Citizen action.");
        if (mappingError is not null)
            throw new InvalidOperationException(mappingError);
        if (slots.Count > 0)
        {
            if (slots.TryGetValue(output.DeviceId, out int slot))
                return $"js{slot}_{signal.Token}";
            throw new InvalidOperationException($"vJoy {output.DeviceId} is available for remapping. Confirm its joystick slot in the Star Citizen profile to write game bindings for it.");
        }
        if (routedDeviceIds.Count > 1 || (routedDeviceIds.Count == 1 && !routedDeviceIds.Contains(output.DeviceId)))
            throw new InvalidOperationException("Choose a Star Citizen game binding profile and confirm the joystick slot for each routed vJoy device.");
        if (singleSlot is not { } fallback)
            throw new InvalidOperationException("Choose a Star Citizen profile with one registered vJoy joystick slot, or confirm the slot for this vJoy device.");
        return $"js{fallback}_{signal.Token}";
    }

    public bool Apply(GameAction action, GremlinOutput output, BindingActivation activation, string? removeInput,
        string? nativeActivation)
    {
        if (action.IsAxis != (output.Kind == "axis"))
            throw new InvalidOperationException($"{action.Name} needs a vJoy {(action.IsAxis ? "axis" : "button")}.");

        string input = Input(output);
        if (removeInput is null)
        {
            if (pending.Contains(output.DeviceId))
                profile.RegisterDevice(slots[output.DeviceId], $"vJoy Device  {{{ProductId.ToString().ToUpperInvariant()}}}");
            return profile.ApplyActivation(action.Map, action.Id, input, activation);
        }
        if (!input.Equals(removeInput.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The vJoy input changed. Reload the Star Citizen profile before unassigning this binding.");
        if (pending.Contains(output.DeviceId))
            return false;
        int? slot = slots.Count > 0 ? slots[output.DeviceId] : singleSlot;
        return profile.RemoveActivationForDevice(action.Map, action.Id, input, ProductId, nativeActivation, slot);
    }

    public NativeBindingWrite? ToWrite(string? copyPath = null) => profile.ToWrite(copyPath);
}
