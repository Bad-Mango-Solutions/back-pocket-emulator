// <copyright file="MachineBuilder.FromProfile.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

using System.Reflection;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Drives;

using Interfaces;

/// <content>
/// Profile processing methods for <see cref="MachineBuilder"/>.
/// </content>
public sealed partial class MachineBuilder
{
    private readonly HashSet<string> profileHardResetMemoryNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> profileRamPhysicalNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Configures the builder from a machine profile.
    /// </summary>
    /// <param name="profile">The machine profile to use for configuration.</param>
    /// <param name="pathResolver">
    /// Optional path resolver for loading ROM files. If <see langword="null"/>, uses the resolver
    /// provided to <see cref="Create"/>, or creates a default resolver with no library root.
    /// </param>
    /// <returns>This builder instance for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="profile"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the profile memory configuration is invalid or uses unsupported region types.
    /// </exception>
    /// <remarks>
    /// <para>
    /// This method configures the builder based on a machine profile, including:
    /// </para>
    /// <list type="bullet">
    /// <item><description>Address space size from <see cref="MachineProfile.AddressSpace"/></description></item>
    /// <item><description>CPU family from <see cref="CpuProfileSection.Type"/></description></item>
    /// <item><description>Physical memory from <see cref="MemoryProfileSection.Physical"/></description></item>
    /// <item><description>Memory regions from <see cref="MemoryProfileSection.Regions"/></description></item>
    /// </list>
    /// <para>
    /// The profile must use the regions-based memory configuration format with physical memory blocks.
    /// </para>
    /// <para>
    /// When using the builder created via <see cref="Create"/>, you typically don't need
    /// to pass a path resolver to this method:
    /// </para>
    /// <code>
    /// var machine = MachineBuilder.Create(pathResolver, cpuFactory)
    ///     .FromProfile(profile)  // Uses pre-configured resolver
    ///     .Build();
    /// </code>
    /// </remarks>
    public MachineBuilder FromProfile(MachineProfile profile, ProfilePathResolver? pathResolver = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        // Use provided resolver, or fall back to pre-configured resolver, or create default
        var effectiveResolver = pathResolver ?? profilePathResolver ?? new ProfilePathResolver(null);
        profilePathResolver = effectiveResolver;

        // Configure address space
        addressSpaceBits = profile.AddressSpace;

        // Configure CPU family
        cpuFamily = profile.Cpu.Type.ToUpperInvariant() switch
        {
            "65C02" => CpuFamily.Cpu65C02,
            "65816" => CpuFamily.Cpu65C816,
            "65832" => CpuFamily.Cpu65832,
            _ => throw new NotSupportedException($"CPU type '{profile.Cpu.Type}' is not supported."),
        };

        // Throttle target. 0 leaves the run loop unthrottled. This is not the clock used to
        // convert emulated milliseconds into cycles; see ProfileCpuClockHz.
        clockSpeedHz = profile.Cpu.ClockSpeed ?? 0;
        profileCpuClockHz = profile.Cpu.ClockSpeed is > 0 ? profile.Cpu.ClockSpeed.Value : DefaultProfileCpuClockHz;

        // Configure memory regions
        var memoryConfig = profile.Memory;
        if (!memoryConfig.UsesRegions)
        {
            throw new InvalidOperationException(
                "Memory configuration must use the 'regions' array format. " +
                "The legacy 'size' and 'type' properties are no longer supported.");
        }

        // Build ROM image lookup
        var romImages = BuildRomImageLookup(memoryConfig, effectiveResolver);

        // Create physical memory blocks
        if (memoryConfig.UsesPhysicalMemory)
        {
            foreach (var physical in memoryConfig.Physical!)
            {
                CreatePhysicalMemory(physical, romImages, effectiveResolver);
            }
        }

        // Configure regions
        foreach (var region in memoryConfig.Regions!)
        {
            ConfigureRegion(region, effectiveResolver);
        }

        // Configure devices (motherboard devices from the devices.motherboard section)
        if (profile.Devices?.Motherboard is not null)
        {
            foreach (var deviceEntry in profile.Devices.Motherboard)
            {
                ConfigureMotherboardDevice(deviceEntry, romImages, effectiveResolver);
            }
        }

        // Configure slot cards (from the devices.slots section).
        // internalC3Rom / internalCxRom select the composite handler's initial overlay
        // even when the slot system itself is disabled.
        if (profile.Devices?.Slots is { } slotProfile)
        {
            AddComponent(new ProfileSlotRomSelection(slotProfile.InternalC3Rom, slotProfile.InternalCxRom));

            if (slotProfile.Enabled)
            {
                var (cards, runtimeState) = ResolveEffectiveSlotCards(slotProfile);
                var declarationsByCard = new Dictionary<SlotCardProfile, IReadOnlyList<DriveDeclaration>>();
                AddBootScanOptions(profile, cards, declarationsByCard);
                if (runtimeState is not null)
                {
                    AddComponent(runtimeState);
                }

                foreach (var cardEntry in cards)
                {
                    ConfigureSlotCard(cardEntry, romImages, declarationsByCard);
                }
            }
            else
            {
                AddBootScanOptions(profile, []);
            }
        }
        else
        {
            AddBootScanOptions(profile, []);
        }

        AddComponentFactory<BootScanTrapController>(machine =>
            machine.GetComponent<BootScanTrapController>() is null ? new BootScanTrapController() : null);

#if DEBUG
        ValidateProfileHardResetCoverage();
#endif

        return this;
    }

    private static IReadOnlyList<BootScanTarget> ValidateAndParseBootOrder(
        BootProfile? boot,
        IReadOnlyList<SlotCardProfile> cards,
        Dictionary<SlotCardProfile, IReadOnlyList<DriveDeclaration>> declarationsByCard)
    {
        if (boot?.BootOrder is not { Count: > 0 } orderTokens)
        {
            return [];
        }

        var cardsBySlot = cards.ToDictionary(static card => card.Slot);
        var order = new List<BootScanTarget>(orderTokens.Count);
        foreach (string token in orderTokens)
        {
            if (!BootScanTarget.TryParse(token, out BootScanTarget target, out string? error))
            {
                throw new InvalidOperationException(error);
            }

            if (!cardsBySlot.TryGetValue(target.Slot, out SlotCardProfile? card))
            {
                throw new InvalidOperationException($"boot.bootOrder target '{token}' references slot {target.Slot}, but no card is configured in that slot.");
            }

            ValidateBootOrderTarget(token, card, target, declarationsByCard);
            order.Add(target);
        }

        return order;
    }

    private static void ValidateBootOrderTarget(
        string token,
        SlotCardProfile card,
        BootScanTarget target,
        Dictionary<SlotCardProfile, IReadOnlyList<DriveDeclaration>> declarationsByCard)
    {
        if (!target.Unit.HasValue)
        {
            return;
        }

        int unit = target.Unit.Value;
        if (string.Equals(card.Type, "disk-ii-compatible", StringComparison.OrdinalIgnoreCase))
        {
            if (unit != 1)
            {
                throw new InvalidOperationException(
                    $"boot.bootOrder target '{token}' is invalid: disk-ii-compatible scan boot supports only drive 1.");
            }

            return;
        }

        if (string.Equals(card.Type, "smartport", StringComparison.OrdinalIgnoreCase)
            || string.Equals(card.Type, "scsi", StringComparison.OrdinalIgnoreCase)
            || string.Equals(card.Type, "workstation", StringComparison.OrdinalIgnoreCase))
        {
            if (unit is < 1 or > 8)
            {
                throw new InvalidOperationException(
                    $"boot.bootOrder target '{token}' is invalid: {card.Type} scan boot supports only units 1 through 8.");
            }

            IReadOnlyList<DriveDeclaration> declarations = DriveDeclarationsFor(card, declarationsByCard);
            if (declarations.Count != 0 && !BootScanOrder.IsConfiguredUnit(declarations, unit))
            {
                throw new InvalidOperationException(
                    $"boot.bootOrder target '{token}' is invalid: unit {unit} is not configured in slot {card.Slot}.");
            }

            return;
        }

        if (string.Equals(card.Type, "driveport", StringComparison.OrdinalIgnoreCase))
        {
            IReadOnlyList<DriveDeclaration> declarations = DriveDeclarationsFor(card, declarationsByCard);
            if (!BootScanOrder.IsConfiguredUnit(declarations, unit))
            {
                throw new InvalidOperationException(
                    $"boot.bootOrder target '{token}' is invalid: {BootScanOrder.UnknownUnitMessage(card.Slot, unit)}");
            }

            return;
        }

        throw new InvalidOperationException(
            $"boot.bootOrder target '{token}' is invalid: slot {card.Slot} card type '{card.Type}' does not support selecting a boot unit.");
    }

    private static IReadOnlyList<DriveDeclaration> DriveDeclarationsFor(
        SlotCardProfile card,
        Dictionary<SlotCardProfile, IReadOnlyList<DriveDeclaration>> declarationsByCard)
    {
        if (declarationsByCard.TryGetValue(card, out IReadOnlyList<DriveDeclaration>? built))
        {
            return built;
        }

        IReadOnlyList<DriveDeclaration> declarations = SlotCardDriveParser.Parse(card);
        declarationsByCard[card] = declarations;
        return declarations;
    }

    private static (IReadOnlyList<SlotCardProfile> Cards, SlotSetRuntimeState? RuntimeState) ResolveEffectiveSlotCards(
        SlotSystemProfile slots)
    {
        ArgumentNullException.ThrowIfNull(slots);

        var baseCards = slots.Cards ?? [];
        if (slots.Sets is null || slots.Sets.Count == 0)
        {
            return (baseCards, null);
        }

        if (string.IsNullOrWhiteSpace(slots.DefaultSet))
        {
            throw new InvalidOperationException(
                "devices.slots.defaultSet is required when devices.slots.sets is configured.");
        }

        ValidateUniqueSlotSetNames(slots.Sets);
        string activeSetName = ResolveSlotSetName(slots.Sets, slots.DefaultSet);

        var resolved = new Dictionary<string, SlotSetRuntimeDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var (setName, setProfile) in slots.Sets)
        {
            ValidateSlotSet(setName, setProfile);
            resolved[setName] = BuildResolvedSet(setName, setProfile, baseCards);
        }

        return (resolved[activeSetName].Cards, new SlotSetRuntimeState(resolved, activeSetName));
    }

    private static void ValidateUniqueSlotSetNames(IReadOnlyDictionary<string, SlotCardSetProfile> sets)
    {
        ArgumentNullException.ThrowIfNull(sets);

        // JSON dictionaries compare keys with ordinal case. Runtime lookup does not,
        // so two names that differ only by case would collapse into one set.
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string setName in sets.Keys)
        {
            if (!seen.TryAdd(setName, setName))
            {
                throw new InvalidOperationException(
                    "devices.slots.sets names must be unique ignoring case. " +
                    $"'{seen[setName]}' and '{setName}' differ only by case.");
            }
        }
    }

    private static string ResolveSlotSetName(
        IReadOnlyDictionary<string, SlotCardSetProfile> sets,
        string requestedName)
    {
        ArgumentNullException.ThrowIfNull(sets);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedName);

        foreach (string setName in sets.Keys)
        {
            if (string.Equals(setName, requestedName, StringComparison.OrdinalIgnoreCase))
            {
                return setName;
            }
        }

        throw new InvalidOperationException(
            $"devices.slots.defaultSet '{requestedName}' does not match any configured set.");
    }

    private static void ValidateSlotSet(string setName, SlotCardSetProfile setProfile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(setName);
        ArgumentNullException.ThrowIfNull(setProfile);

        var seenSlots = new HashSet<int>();
        if (setProfile.Cards is null)
        {
            return;
        }

        foreach (var card in setProfile.Cards)
        {
            if (card.Slot < PeripheralSlots.Minimum || card.Slot > PeripheralSlots.Maximum)
            {
                throw new InvalidOperationException(
                    $"Invalid slot number {card.Slot} in set '{setName}'. Slot must be between " +
                    $"{PeripheralSlots.Minimum} and {PeripheralSlots.Maximum}.");
            }

            if (!seenSlots.Add(card.Slot))
            {
                throw new InvalidOperationException(
                    $"Duplicate slot {card.Slot} in set '{setName}'. Each set may declare a slot at most once.");
            }
        }
    }

    private static SlotSetRuntimeDefinition BuildResolvedSet(
        string setName,
        SlotCardSetProfile setProfile,
        IReadOnlyList<SlotCardProfile> baseCards)
    {
        var mergedCards = new Dictionary<int, SlotCardProfile>();
        foreach (var baseCard in baseCards)
        {
            mergedCards[baseCard.Slot] = CloneSlotCard(baseCard);
        }

        if (setProfile.Cards is not null)
        {
            foreach (var card in setProfile.Cards)
            {
                if (string.IsNullOrWhiteSpace(card.Type))
                {
                    mergedCards.Remove(card.Slot);
                    continue;
                }

                mergedCards[card.Slot] = new SlotCardProfile
                {
                    Slot = card.Slot,
                    Type = card.Type,
                    Id = card.Id,
                    Preset = card.Preset,
                    Config = card.Config.HasValue ? card.Config.Value.Clone() : null,
                };
            }
        }

        var cards = mergedCards.Values
            .OrderBy(static card => card.Slot)
            .Select(CloneSlotCard)
            .ToList();

        return new SlotSetRuntimeDefinition(setName, setProfile.Description, cards);
    }

    private static SlotCardProfile CloneSlotCard(SlotCardProfile card)
    {
        ArgumentNullException.ThrowIfNull(card);

        return new SlotCardProfile
        {
            Slot = card.Slot,
            Type = card.Type,
            Id = card.Id,
            Preset = card.Preset,
            Config = card.Config.HasValue ? card.Config.Value.Clone() : null,
        };
    }

    private static Dictionary<string, RomImageInfo> BuildRomImageLookup(
        MemoryProfileSection memoryConfig,
        ProfilePathResolver pathResolver)
    {
        var lookup = new Dictionary<string, RomImageInfo>(StringComparer.OrdinalIgnoreCase);

        if (memoryConfig.RomImages is null)
        {
            return lookup;
        }

        foreach (var romImage in memoryConfig.RomImages)
        {
            if (string.IsNullOrEmpty(romImage.Name))
            {
                throw new InvalidOperationException("ROM image must have a name.");
            }

            if (lookup.ContainsKey(romImage.Name))
            {
                throw new InvalidOperationException($"Duplicate ROM image name: '{romImage.Name}'.");
            }

            uint size = HexParser.ParseUInt32(romImage.Size);

            // Check if this is an embedded resource
            if (ProfilePathResolver.IsEmbeddedResource(romImage.Source))
            {
                if (!ProfilePathResolver.TryParseEmbeddedResource(
                    romImage.Source,
                    out string? assemblyName,
                    out string? resourceName))
                {
                    throw new InvalidOperationException(
                        $"Invalid embedded resource path '{romImage.Source}' for ROM image '{romImage.Name}'. " +
                        $"Expected format: embedded://AssemblyName/Resource.Name");
                }

                // Validate that the assembly and resource exist
                Assembly? assembly = FindAssembly(assemblyName!);
                if (assembly is null)
                {
                    throw new InvalidOperationException(
                        $"Assembly '{assemblyName}' not found for embedded ROM image '{romImage.Name}'.");
                }

                using var stream = assembly.GetManifestResourceStream(resourceName!);
                if (stream is null)
                {
                    throw new InvalidOperationException(
                        $"Embedded resource '{resourceName}' not found in assembly '{assemblyName}' " +
                        $"for ROM image '{romImage.Name}'.");
                }

                lookup[romImage.Name] = new RomImageInfo(
                    Source: romImage.Source,
                    Size: size,
                    IsEmbedded: true,
                    AssemblyName: assemblyName,
                    ResourceName: resourceName,
                    ResolvedPath: null);
            }
            else
            {
                // File-based ROM
                string resolvedPath = pathResolver.Resolve(romImage.Source);

                // Validate that the ROM file exists
                if (!File.Exists(resolvedPath))
                {
                    throw new FileNotFoundException(
                        $"ROM image '{romImage.Name}' not found at '{resolvedPath}'. " +
                        $"Source path: '{romImage.Source}'.",
                        resolvedPath);
                }

                lookup[romImage.Name] = new RomImageInfo(
                    Source: romImage.Source,
                    Size: size,
                    IsEmbedded: false,
                    AssemblyName: null,
                    ResourceName: null,
                    ResolvedPath: resolvedPath);
            }
        }

        return lookup;
    }

    private static Assembly? FindAssembly(string assemblyName)
    {
        // Security: Only search among already-loaded assemblies to prevent
        // arbitrary assembly loading from user-controlled profile configuration.
        // This ensures that only assemblies that are part of the running application
        // can be used for embedded resource loading.
        return AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => string.Equals(a.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
    }

    private static byte[] LoadRomData(RomImageInfo romInfo)
    {
        if (romInfo.IsEmbedded)
        {
            Assembly? assembly = FindAssembly(romInfo.AssemblyName!);
            if (assembly is null)
            {
                throw new InvalidOperationException(
                    $"Assembly '{romInfo.AssemblyName}' not found for embedded ROM.");
            }

            using var stream = assembly.GetManifestResourceStream(romInfo.ResourceName!)
                ?? throw new InvalidOperationException(
                    $"Embedded resource '{romInfo.ResourceName}' not found in assembly '{romInfo.AssemblyName}'.");

            byte[] data = new byte[stream.Length];
            int bytesRead = stream.Read(data, 0, data.Length);
            if (bytesRead != data.Length)
            {
                throw new InvalidOperationException(
                    $"Failed to read complete embedded resource '{romInfo.ResourceName}'. " +
                    $"Read {bytesRead} of {data.Length} bytes.");
            }

            return data;
        }
        else
        {
            return File.ReadAllBytes(romInfo.ResolvedPath!);
        }
    }

    private static void LoadSourceIntoPhysicalMemory(
        PhysicalMemory physical,
        PhysicalMemorySourceProfile source,
        Dictionary<string, RomImageInfo> romImages)
    {
        if (!string.Equals(source.Type, "rom-image", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Unsupported physical memory source type: '{source.Type}'. Only 'rom-image' is supported.");
        }

        if (string.IsNullOrEmpty(source.RomImage))
        {
            throw new InvalidOperationException(
                $"Physical memory source '{source.Name}' must specify a 'rom-image' reference.");
        }

        if (!romImages.TryGetValue(source.RomImage, out var romInfo))
        {
            throw new InvalidOperationException(
                $"ROM image '{source.RomImage}' referenced by source '{source.Name}' is not defined in rom-images.");
        }

        uint offset = HexParser.ParseUInt32(source.Offset);

        // Validate bounds
        if (offset + romInfo.Size > physical.Size)
        {
            throw new InvalidOperationException(
                $"ROM image '{source.RomImage}' (size 0x{romInfo.Size:X}) at offset 0x{offset:X} " +
                $"would exceed physical memory '{physical.Name}' (size 0x{physical.Size:X}).");
        }

        // Load the ROM data
        byte[] romData = LoadRomData(romInfo);

        // Validate size
        if (romData.Length < romInfo.Size)
        {
            throw new InvalidOperationException(
                $"ROM '{romInfo.Source}' is too small ({romData.Length} bytes). " +
                $"Expected {romInfo.Size} bytes for ROM image '{source.RomImage}'.");
        }

        // Truncate if larger
        if (romData.Length > romInfo.Size)
        {
            romData = romData.Take((int)romInfo.Size).ToArray();
        }

        // Write ROM data into physical memory at the specified offset
        physical.WriteSpan(offset, romData);
    }

    /// <summary>
    /// Loads device-specific ROM images into a device.
    /// </summary>
    /// <param name="device">The device to configure.</param>
    /// <param name="deviceEntry">The device entry from the profile.</param>
    /// <param name="romImages">The ROM image lookup table.</param>
    private static void LoadDeviceRoms(
        IMotherboardDevice device,
        MotherboardDeviceEntry deviceEntry,
        Dictionary<string, RomImageInfo> romImages)
    {
        // Check for character ROM configuration on character devices
        // Use reflection to avoid circular dependency with Devices project
        if (string.Equals(device.DeviceType, "Character", StringComparison.OrdinalIgnoreCase) &&
            deviceEntry.Config?.TryGetProperty("character-rom", out var charRomProp) == true)
        {
            string? romName = charRomProp.GetString();
            if (!string.IsNullOrEmpty(romName) && romImages.TryGetValue(romName, out var romInfo))
            {
                byte[] romData = LoadRomData(romInfo);

                // Validate and potentially truncate the ROM data
                if (romData.Length > romInfo.Size)
                {
                    romData = romData.Take((int)romInfo.Size).ToArray();
                }
                else if (romData.Length < romInfo.Size)
                {
                    throw new InvalidOperationException(
                        $"Character ROM '{romInfo.Source}' is too small ({romData.Length} bytes). " +
                        $"Expected {romInfo.Size} bytes for ROM image '{romName}'.");
                }

                // Use reflection to call LoadCharacterRom(byte[]) method
                // This avoids issues with ReadOnlySpan<T> and dynamic dispatch
                MethodInfo? loadMethod = device.GetType().GetMethod(
                    "LoadCharacterRom",
                    BindingFlags.Public | BindingFlags.Instance,
                    [typeof(byte[])]);

                if (loadMethod is null)
                {
                    throw new InvalidOperationException(
                        $"Device type '{device.GetType().FullName}' does not implement the required " +
                        "'LoadCharacterRom(byte[])' method, but a character ROM '{romName}' was configured.");
                }

                loadMethod.Invoke(device, [romData]);
            }
        }

        // Check for expansion ROM configuration on extended 80-column devices
        // Use reflection to avoid circular dependency with Devices project
        if (string.Equals(device.DeviceType, "Extended80Column", StringComparison.OrdinalIgnoreCase) &&
            deviceEntry.Config?.TryGetProperty("expansion-rom", out var expRomProp) == true)
        {
            string? romName = expRomProp.GetString();
            if (!string.IsNullOrEmpty(romName) && romImages.TryGetValue(romName, out var romInfo))
            {
                byte[] romData = LoadRomData(romInfo);

                // Validate and potentially truncate the ROM data
                if (romData.Length > romInfo.Size)
                {
                    romData = romData.Take((int)romInfo.Size).ToArray();
                }
                else if (romData.Length < romInfo.Size)
                {
                    throw new InvalidOperationException(
                        $"Expansion ROM '{romInfo.Source}' is too small ({romData.Length} bytes). " +
                        $"Expected {romInfo.Size} bytes for ROM image '{romName}'.");
                }

                // Use reflection to call LoadExpansionRom(byte[]) method
                MethodInfo? loadMethod = device.GetType().GetMethod(
                    "LoadExpansionRom",
                    BindingFlags.Public | BindingFlags.Instance,
                    [typeof(byte[])]);

                if (loadMethod is null)
                {
                    throw new InvalidOperationException(
                        $"Device type '{device.GetType().FullName}' does not implement the required " +
                        $"'LoadExpansionRom(byte[])' method, but an expansion ROM '{romName}' was configured.");
                }

                loadMethod.Invoke(device, [romData]);
            }
        }
    }

    /// <summary>
    /// Applies card-specific ROM bindings declared via <see cref="SlotCardProfile.Config"/>.
    /// Currently recognises a single <c>"rom"</c> string property naming an entry in
    /// <c>memory.rom-images</c>; the bytes are loaded and pushed into the card via
    /// reflection on a public <c>LoadBootRom(byte[])</c> method (mirroring the
    /// motherboard-device <c>LoadCharacterRom</c>/<c>LoadExpansionRom</c> plumbing so
    /// the bus assembly does not need to take a compile-time dependency on individual
    /// device implementations).
    /// </summary>
    /// <param name="card">The freshly constructed slot card.</param>
    /// <param name="cardEntry">The profile entry describing the slot card.</param>
    /// <param name="romImages">The ROM image lookup table built from <c>memory.rom-images</c>.</param>
    /// <exception cref="InvalidOperationException">
    /// If <c>config.rom</c> references an unknown ROM image, the loaded ROM does not
    /// match the declared <c>size</c>, or the card type does not expose a
    /// <c>LoadBootRom(byte[])</c> method to receive the bytes.
    /// </exception>
    private static void LoadSlotCardRoms(
        ISlotCard card,
        SlotCardProfile cardEntry,
        Dictionary<string, RomImageInfo> romImages)
    {
        if (cardEntry.Config is not { } config ||
            !config.TryGetProperty("rom", out var romProp) ||
            romProp.ValueKind != System.Text.Json.JsonValueKind.String)
        {
            LoadSlotCardExpansionRom(card, cardEntry, romImages);
            return;
        }

        string? romName = romProp.GetString();
        if (string.IsNullOrEmpty(romName))
        {
            LoadSlotCardExpansionRom(card, cardEntry, romImages);
            return;
        }

        if (!romImages.TryGetValue(romName, out var romInfo))
        {
            if (TryLoadHostRomFile(romName, out byte[] hostRom))
            {
                InvokeSlotCardRomLoader(card, cardEntry, "LoadBootRom", hostRom, romName);
                LoadSlotCardExpansionRom(card, cardEntry, romImages);
                return;
            }

            throw new InvalidOperationException(
                $"Slot {cardEntry.Slot} card '{cardEntry.Type}' references ROM image '{romName}', " +
                $"but no entry with that name was declared in 'memory.rom-images'.");
        }

        byte[] romData = LoadRomData(romInfo);

        if (romData.Length > romInfo.Size)
        {
            throw new InvalidOperationException(
                $"Slot card boot ROM '{romInfo.Source}' is too large ({romData.Length} bytes). " +
                $"Expected exactly {romInfo.Size} bytes for ROM image '{romName}'.");
        }

        if (romData.Length < romInfo.Size)
        {
            throw new InvalidOperationException(
                $"Slot card boot ROM '{romInfo.Source}' is too small ({romData.Length} bytes). " +
                $"Expected exactly {romInfo.Size} bytes for ROM image '{romName}'.");
        }

        // Use reflection to call LoadBootRom(byte[]) so the Bus assembly stays decoupled
        // from individual device implementations. The same pattern is used by
        // LoadDeviceRoms for character / expansion ROMs.
        MethodInfo? loadMethod = card.GetType().GetMethod(
            "LoadBootRom",
            BindingFlags.Public | BindingFlags.Instance,
            [typeof(byte[])]);

        if (loadMethod is null)
        {
            throw new InvalidOperationException(
                $"Slot {cardEntry.Slot} card '{cardEntry.Type}' (type '{card.GetType().FullName}') " +
                $"does not implement the required 'LoadBootRom(byte[])' method, but a boot ROM " +
                $"'{romName}' was configured.");
        }

        loadMethod.Invoke(card, [romData]);
        LoadSlotCardExpansionRom(card, cardEntry, romImages);
    }

    /// <summary>
    /// Loads an optional slot-card expansion ROM named by <c>config.expansionRom</c>.
    /// </summary>
    /// <param name="card">The freshly constructed slot card.</param>
    /// <param name="cardEntry">The profile entry describing the slot card.</param>
    /// <param name="romImages">The ROM image lookup table built from <c>memory.rom-images</c>.</param>
    private static void LoadSlotCardExpansionRom(
        ISlotCard card,
        SlotCardProfile cardEntry,
        Dictionary<string, RomImageInfo> romImages)
    {
        if (cardEntry.Config is not { } config ||
            !config.TryGetProperty("expansionRom", out var romProp) ||
            romProp.ValueKind != System.Text.Json.JsonValueKind.String)
        {
            return;
        }

        string? romName = romProp.GetString();
        if (string.IsNullOrEmpty(romName))
        {
            return;
        }

        byte[] romData;
        if (romImages.TryGetValue(romName, out var romInfo))
        {
            romData = LoadRomData(romInfo);
            if (romData.Length != romInfo.Size)
            {
                throw new InvalidOperationException(
                    $"Slot card expansion ROM '{romInfo.Source}' is {romData.Length} bytes. " +
                    $"Expected exactly {romInfo.Size} bytes for ROM image '{romName}'.");
            }
        }
        else if (!TryLoadHostRomFile(romName, out romData))
        {
            throw new InvalidOperationException(
                $"Slot {cardEntry.Slot} card '{cardEntry.Type}' references expansion ROM '{romName}', " +
                $"but no entry with that name was declared in 'memory.rom-images' and the host path was not found.");
        }

        InvokeSlotCardRomLoader(card, cardEntry, "LoadExpansionRom", romData, romName);
    }

    private static void InvokeSlotCardRomLoader(
        ISlotCard card,
        SlotCardProfile cardEntry,
        string methodName,
        byte[] romData,
        string romName)
    {
        MethodInfo? loadMethod = card.GetType().GetMethod(
            methodName,
            BindingFlags.Public | BindingFlags.Instance,
            [typeof(byte[])]);

        if (loadMethod is null)
        {
            throw new InvalidOperationException(
                $"Slot {cardEntry.Slot} card '{cardEntry.Type}' (type '{card.GetType().FullName}') " +
                $"does not implement the required '{methodName}(byte[])' method, but ROM " +
                $"'{romName}' was configured.");
        }

        loadMethod.Invoke(card, [romData]);
    }

    private static bool TryLoadHostRomFile(string path, out byte[] romData)
    {
        romData = [];
        if (!File.Exists(path))
        {
            return false;
        }

        romData = File.ReadAllBytes(path);
        return true;
    }

    private void AddBootScanOptions(MachineProfile profile, IReadOnlyList<SlotCardProfile> cards)
        => AddBootScanOptions(profile, cards, new Dictionary<SlotCardProfile, IReadOnlyList<DriveDeclaration>>());

    private void AddBootScanOptions(
        MachineProfile profile,
        IReadOnlyList<SlotCardProfile> cards,
        Dictionary<SlotCardProfile, IReadOnlyList<DriveDeclaration>> declarationsByCard)
    {
        AddComponent(new ProfileBootScanOptions(
            profile.Boot?.SkipEmptyDrives ?? true,
            profile.Boot?.RemovableMediaPrecedence ?? false,
            ValidateAndParseBootOrder(profile.Boot, cards, declarationsByCard)));
    }

    private void CreatePhysicalMemory(
        PhysicalMemoryProfile physicalProfile,
        Dictionary<string, RomImageInfo> romImages,
        ProfilePathResolver pathResolver)
    {
        if (string.IsNullOrEmpty(physicalProfile.Name))
        {
            throw new InvalidOperationException("Physical memory must have a name.");
        }

        if (physicalMemoryBlocks.ContainsKey(physicalProfile.Name))
        {
            throw new InvalidOperationException($"Duplicate physical memory name: '{physicalProfile.Name}'.");
        }

        uint size = HexParser.ParseUInt32(physicalProfile.Size);

        // Create the physical memory instance
        var physical = new PhysicalMemory(size, physicalProfile.Name);

        // Apply fill pattern if specified
        if (!string.IsNullOrEmpty(physicalProfile.Fill))
        {
            byte fillValue = HexParser.ParseByte(physicalProfile.Fill);
            physical.Fill(fillValue);
        }

        // Load sources (ROM images) into the physical memory
        if (physicalProfile.Sources is not null)
        {
            foreach (var source in physicalProfile.Sources)
            {
                LoadSourceIntoPhysicalMemory(physical, source, romImages);
            }
        }

        physicalMemoryBlocks[physicalProfile.Name] = physical;

        // Profile physical blocks without explicit ROM sources are RAM-backed stores.
        // Register them so hard reset clears their underlying storage.
        if (physicalProfile.Sources is null || physicalProfile.Sources.Count == 0)
        {
            RegisterProfileHardResetMemory(physicalProfile.Name, physical);
            profileRamPhysicalNames.Add(physicalProfile.Name);
        }
    }

    private void ConfigureRegion(MemoryRegionProfile region, ProfilePathResolver pathResolver)
    {
        uint start = HexParser.ParseUInt32(region.Start);
        uint size = HexParser.ParseUInt32(region.Size);
        var perms = PermissionParser.Parse(region.Permissions);

        // Validate page alignment (4KB = 0x1000)
        const uint pageSize = 0x1000;
        if ((start % pageSize) != 0)
        {
            throw new InvalidOperationException(
                $"Region '{region.Name}' start address 0x{start:X} is not page-aligned (must be multiple of 0x1000).");
        }

        if ((size % pageSize) != 0)
        {
            throw new InvalidOperationException(
                $"Region '{region.Name}' size 0x{size:X} is not page-aligned (must be multiple of 0x1000).");
        }

        string regionType = region.Type.ToLowerInvariant();

        switch (regionType)
        {
            case "ram":
                ConfigureRamRegion(region, start, size, perms);
                break;

            case "rom":
                ConfigureRomRegion(region, start, size, perms);
                break;

            case "composite":
                ConfigureCompositeRegion(region, start, size, perms);
                break;

            case "io":
                throw new NotSupportedException($"I/O region type is not yet supported for region '{region.Name}'.");

            default:
                throw new NotSupportedException($"Unknown memory region type '{region.Type}' for region '{region.Name}'.");
        }
    }

    private void ConfigureCompositeRegion(MemoryRegionProfile region, uint start, uint size, PagePerms perms)
    {
        // Determine the target factory based on the handler
        Func<MachineBuilder, IBusTarget>? factory = null;

        if (string.IsNullOrEmpty(region.Handler) ||
            string.Equals(region.Handler, "default", StringComparison.OrdinalIgnoreCase))
        {
            // Use a new DefaultCompositeTarget with the region name
            // (captures region.Name in the closure)
            var regionName = region.Name;
            factory = _ => new DefaultCompositeTarget(regionName);
        }
        else if (!compositeHandlerFactories.TryGetValue(region.Handler, out factory))
        {
            throw new InvalidOperationException(
                $"No handler registered for composite region '{region.Name}' with handler '{region.Handler}'. " +
                $"Use RegisterCompositeHandler to register the handler before calling FromProfile, " +
                $"or use 'default' (or omit the handler) for open-bus behavior.");
        }

        // Capture factory for the closure
        var targetFactory = factory;

        // Defer the handler creation to the memory configuration phase
        // so that required components are available
        memoryConfigurations.Add((bus, registry) =>
        {
            var target = targetFactory(this);

            // If the target implements IInternalRomHandler, register it as a component
            // so devices like Extended80ColumnDevice can access it.
            if (target is IInternalRomHandler internalRomHandler)
            {
                ApplyProfileSlotRomSelection(internalRomHandler);
                AddComponent<IInternalRomHandler>(internalRomHandler);
            }

            int deviceId = registry.GenerateId();
            registry.Register(deviceId, "Composite", region.Name, $"Memory/{start:X4}");

            int pageCount = (int)(size / 0x1000);
            int startPage = (int)(start / 0x1000);

            bus.MapPageRange(
                startPage: startPage,
                pageCount: pageCount,
                deviceId: deviceId,
                regionTag: RegionTag.Composite,
                perms: perms,
                caps: target.Capabilities,
                target: target,
                physicalBase: 0);
        });
    }

    private void ApplyProfileSlotRomSelection(IInternalRomHandler handler)
    {
        foreach (object component in components)
        {
            if (component is ProfileSlotRomSelection selection)
            {
                handler.SetIntC3Rom(selection.InternalC3Rom);
                handler.SetIntCxRom(selection.InternalCxRom);
                return;
            }
        }
    }

    private void ConfigureRamRegion(MemoryRegionProfile region, uint start, uint size, PagePerms perms)
    {
        // Get physical memory backing
        var (physical, sourceOffset) = GetPhysicalMemoryForRegion(region, size);
        RegisterProfileHardResetMemory(region.Source!, physical);
        profileRamPhysicalNames.Add(region.Source!);

        var target = new RamTarget(physical.Slice(sourceOffset, size), physical.Name);

        // Add memory configuration callback
        memoryConfigurations.Add((bus, registry) =>
        {
            int deviceId = registry.GenerateId();
            registry.Register(deviceId, "RAM", region.Name, $"Memory/{start:X4}");

            int pageCount = (int)(size / 0x1000);
            int startPage = (int)(start / 0x1000);

            bus.MapPageRange(
                startPage: startPage,
                pageCount: pageCount,
                deviceId: deviceId,
                regionTag: RegionTag.Ram,
                perms: perms,
                caps: target.Capabilities,
                target: target,
                physicalBase: 0);
        });
    }

    private void RegisterProfileHardResetMemory(string physicalName, PhysicalMemory physical)
    {
        if (profileHardResetMemoryNames.Add(physicalName))
        {
            AddComponent(new ProfilePhysicalRamHardResetMemory(physical));
        }
    }

#if DEBUG
    private void ValidateProfileHardResetCoverage()
    {
        foreach (string physicalName in profileRamPhysicalNames)
        {
            if (!profileHardResetMemoryNames.Contains(physicalName))
            {
                throw new InvalidOperationException(
                    $"RAM physical memory '{physicalName}' is not registered for hard reset clearing.");
            }
        }
    }
#endif

    private void ConfigureRomRegion(MemoryRegionProfile region, uint start, uint size, PagePerms perms)
    {
        // Get physical memory backing
        var (physical, sourceOffset) = GetPhysicalMemoryForRegion(region, size);

        // Use Slice (writable) instead of ReadOnlySlice to allow debug writes (Poke8) to ROM.
        // The RomTarget will still ignore normal writes, but debug writes will work.
        var target = new RomTarget(physical.Slice(sourceOffset, size), physical.Name);

        // Add memory configuration callback
        memoryConfigurations.Add((bus, registry) =>
        {
            int deviceId = registry.GenerateId();
            registry.Register(deviceId, "ROM", region.Name, $"Memory/{start:X4}");

            int pageCount = (int)(size / 0x1000);
            int startPage = (int)(start / 0x1000);

            bus.MapPageRange(
                startPage: startPage,
                pageCount: pageCount,
                deviceId: deviceId,
                regionTag: RegionTag.Rom,
                perms: perms,
                caps: target.Capabilities,
                target: target,
                physicalBase: 0);
        });
    }

    private (PhysicalMemory Physical, uint SourceOffset) GetPhysicalMemoryForRegion(
        MemoryRegionProfile region,
        uint regionSize)
    {
        if (string.IsNullOrEmpty(region.Source))
        {
            throw new InvalidOperationException(
                $"Region '{region.Name}' of type '{region.Type}' must specify a 'source' " +
                $"referencing a physical memory block.");
        }

        if (!physicalMemoryBlocks.TryGetValue(region.Source, out var physical))
        {
            throw new InvalidOperationException(
                $"Physical memory '{region.Source}' referenced by region '{region.Name}' " +
                $"is not defined in the physical memory array.");
        }

        uint sourceOffset = 0;
        if (!string.IsNullOrEmpty(region.SourceOffset))
        {
            sourceOffset = HexParser.ParseUInt32(region.SourceOffset);

            // Validate page alignment
            const uint pageSize = 0x1000;
            if ((sourceOffset % pageSize) != 0)
            {
                throw new InvalidOperationException(
                    $"Region '{region.Name}' source-offset 0x{sourceOffset:X} is not page-aligned " +
                    $"(must be multiple of 0x1000).");
            }
        }

        // Validate bounds
        if (sourceOffset + regionSize > physical.Size)
        {
            throw new InvalidOperationException(
                $"Region '{region.Name}' (size 0x{regionSize:X}) at source-offset 0x{sourceOffset:X} " +
                $"would exceed physical memory '{region.Source}' (size 0x{physical.Size:X}).");
        }

        return (physical, sourceOffset);
    }

    private void ConfigureMotherboardDevice(
        MotherboardDeviceEntry deviceEntry,
        Dictionary<string, RomImageInfo> romImages,
        ProfilePathResolver pathResolver)
    {
        // Skip disabled devices
        if (!deviceEntry.Enabled)
        {
            return;
        }

        // Look up the device factory
        if (!motherboardDeviceFactories.TryGetValue(deviceEntry.Type, out var factory))
        {
            // No factory registered - silently skip
            // This allows profiles to declare devices that may not be supported by all hosts
            return;
        }

        // Create the device instance
        var device = factory(this);
        if (device is IProfileConfiguredDevice configured)
        {
            configured.ApplyProfileConfig(deviceEntry.Config);
        }

        ProfileIdentity.Apply(device, deviceEntry.Id);

        // Load device-specific ROMs (e.g., character ROM for video device)
        LoadDeviceRoms(device, deviceEntry, romImages);

        // Add the device as both a component and a scheduled device
        AddComponent(device);
        AddDevice(device);

        // Register the device in the device registry during build
        var capturedName = deviceEntry.Name ?? device.Name;
        var capturedType = device.DeviceType;
        memoryConfigurations.Add((bus, registry) =>
        {
            int deviceId = registry.GenerateId();
            registry.Register(deviceId, capturedType, capturedName, $"Motherboard/{capturedType}");
        });
    }

    private void ConfigureSlotCard(
        SlotCardProfile cardEntry,
        Dictionary<string, RomImageInfo> romImages,
        Dictionary<SlotCardProfile, IReadOnlyList<DriveDeclaration>> declarationsByCard)
    {
        if (string.IsNullOrWhiteSpace(cardEntry.Type))
        {
            return;
        }

        // Validate slot number
        if (cardEntry.Slot < PeripheralSlots.Minimum || cardEntry.Slot > PeripheralSlots.Maximum)
        {
            throw new InvalidOperationException(
                $"Invalid slot number {cardEntry.Slot} for card type '{cardEntry.Type}'. " +
                $"Slot must be between {PeripheralSlots.Minimum} and {PeripheralSlots.Maximum}.");
        }

        IReadOnlyList<DriveDeclaration> driveDeclarations = DriveDeclarationsFor(cardEntry, declarationsByCard);

        ISlotCard card;
        try
        {
            if (!SlotCardFactory.TryCreate(this, slotCardFactories, cardEntry.Type, cardEntry.Config, out card))
            {
                // No factory registered - silently skip
                // This allows profiles to declare cards that may not be supported by all hosts
                logger?.Warning(
                    "Skipped slot card type {CardType} in slot {Slot}: no factory is registered.",
                    cardEntry.Type,
                    cardEntry.Slot);
                return;
            }
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException(
                $"Slot {cardEntry.Slot} ({cardEntry.Type}) configuration is invalid: {ex.Message}",
                ex);
        }

        ProfileIdentity.Apply(card, cardEntry.Id);

        // Apply per-card ROM bindings declared in config (e.g. `"rom": "<rom-image-name>"`)
        // before the card is installed so that ISlotManager.GetSlotRomRegion sees the
        // populated ROMRegion the first time the CPU reads $Cn00.
        LoadSlotCardRoms(card, cardEntry, romImages);

        // Add as a pending slot card (will be installed during build when SlotManager is available)
        AddComponent(new PendingSlotCardFromProfile(cardEntry.Slot, card));
        if (driveDeclarations.Count > 0)
        {
            AddComponent(new PendingStorageMountFromProfile(cardEntry.Slot, cardEntry.Type, driveDeclarations));
        }

        // Also add the card as a device so it gets initialized
        AddDevice(card);

        // Register the card in the device registry during build
        var capturedSlot = cardEntry.Slot;
        var capturedName = card.Name;
        var capturedType = card.DeviceType;
        memoryConfigurations.Add((bus, registry) =>
        {
            int deviceId = registry.GenerateId();
            registry.Register(deviceId, capturedType, capturedName, $"Slot/{capturedSlot}/{capturedType}");
        });
    }

    /// <summary>
    /// Represents a slot card pending installation during profile-based machine build.
    /// </summary>
    /// <param name="Slot">The slot number (1-7).</param>
    /// <param name="Card">The slot card to install.</param>
    private sealed record PendingSlotCardFromProfile(int Slot, ISlotCard Card) : IPendingSlotCard;

    private sealed record PendingStorageMountFromProfile(int Slot, string CardType, IReadOnlyList<DriveDeclaration> Drives);

    private sealed record ProfilePhysicalRamHardResetMemory(PhysicalMemory Memory) : IHardResetMemory
    {
        public void ClearForHardReset() => Memory.Clear();

        public void ApplyPowerOnPattern(PowerOnMemoryPattern pattern) => pattern.Apply(Memory.AsSpan());
    }

    /// <summary>
    /// Information about a ROM image, supporting both file-based and embedded resources.
    /// </summary>
    /// <param name="Source">The original source path from the profile.</param>
    /// <param name="Size">The expected size of the ROM in bytes.</param>
    /// <param name="IsEmbedded">Whether this is an embedded resource.</param>
    /// <param name="AssemblyName">The assembly name for embedded resources.</param>
    /// <param name="ResourceName">The resource name for embedded resources.</param>
    /// <param name="ResolvedPath">The resolved file path for file-based ROMs.</param>
    private sealed record RomImageInfo(
        string Source,
        uint Size,
        bool IsEmbedded,
        string? AssemblyName,
        string? ResourceName,
        string? ResolvedPath);
}