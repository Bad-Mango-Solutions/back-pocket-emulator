// <copyright file="LanguageCardDevice.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;

/// <summary>
/// Language Card device providing 16KB of bank-switched RAM at $D000-$FFFF.
/// </summary>
/// <remarks>
/// <para>
/// The Language Card is a motherboard device that provides 16KB of RAM that can
/// overlay the ROM at $D000-$FFFF. It consists of:
/// </para>
/// <list type="bullet">
/// <item><description>Two 4KB banks for $D000-$DFFF (Bank 1 and Bank 2)</description></item>
/// <item><description>One 8KB bank for $E000-$FFFF</description></item>
/// </list>
/// <para>
/// Bank selection and RAM read/write enable are controlled through 16 soft switches
/// at $C080-$C08F (slot 0's I/O space). The R�2 (double-read) protocol provides
/// write-enable protection: write enable requires two consecutive reads of the
/// same odd address.
/// </para>
/// <para>
/// This device owns its physical memory and configures the bus layers and swap
/// groups during initialization. The main 16K is the motherboard language-card
/// RAM. A second 16K, owned here and selected by <see cref="IAuxiliaryLanguageCard.SetAuxiliaryBank"/>,
/// is what ALTZP maps at $D000-$FFFF. It is not a slice of the extended 80-column
/// card's 64K. Both banks share the $C080-$C08F switches. The page table names the
/// selected RAM directly, so a memory read does not consult ALTZP.
/// </para>
/// </remarks>
[DeviceType("languagecard")]
public sealed class LanguageCardDevice : IMotherboardDevice, ISoftSwitchProvider, ILanguageCardState, IAuxiliaryLanguageCard, IHardResetMemory, IResetReceiver
{
    /// <summary>
    /// The name of the Language Card RAM layer for $E000-$FFFF.
    /// </summary>
    public const string HighLayerName = "LC_E000";

    /// <summary>
    /// The name of the Language Card RAM layer for $D000-$DFFF.
    /// </summary>
    public const string LowLayerName = "LC_D000";

    /// <summary>
    /// The name of the swap group for the $D000-$DFFF bank switching.
    /// </summary>
    public const string SwapGroupName = "LC_D000_BANK";

    /// <summary>
    /// The name of the Bank 1 variant for full-RAM read mode on $D000-$DFFF.
    /// </summary>
    public const string Bank1VariantName = "BANK1";

    /// <summary>
    /// The name of the Bank 2 variant for full-RAM read mode on $D000-$DFFF.
    /// </summary>
    public const string Bank2VariantName = "BANK2";

    /// <summary>
    /// The name of the split-mode variant for Bank 1 on $D000-$DFFF (reads from ROM, writes to Bank 1 RAM).
    /// </summary>
    public const string SplitBank1VariantName = "SPLIT_BANK1";

    /// <summary>
    /// The name of the split-mode variant for Bank 2 on $D000-$DFFF (reads from ROM, writes to Bank 2 RAM).
    /// </summary>
    public const string SplitBank2VariantName = "SPLIT_BANK2";

    /// <summary>
    /// The name of the swap group for the $E000-$FFFF mode selection (RAM vs. split).
    /// </summary>
    public const string HighSwapGroupName = "LC_E000_MODE";

    /// <summary>
    /// The name of the full-RAM variant for $E000-$FFFF.
    /// </summary>
    public const string HighRamVariantName = "RAM";

    /// <summary>
    /// The name of the split-mode variant for $E000-$FFFF (reads from ROM, writes to LC RAM).
    /// </summary>
    public const string HighSplitVariantName = "SPLIT";

    /// <summary>
    /// Auxiliary bank 1 for $D000-$DFFF, selected when ALTZP is on.
    /// </summary>
    public const string AuxBank1VariantName = "AUX_BANK1";

    /// <summary>
    /// Auxiliary bank 2 for $D000-$DFFF, selected when ALTZP is on.
    /// </summary>
    public const string AuxBank2VariantName = "AUX_BANK2";

    /// <summary>
    /// Auxiliary split bank 1: ROM reads, auxiliary bank-1 writes.
    /// </summary>
    public const string AuxSplitBank1VariantName = "AUX_SPLIT_BANK1";

    /// <summary>
    /// Auxiliary split bank 2: ROM reads, auxiliary bank-2 writes.
    /// </summary>
    public const string AuxSplitBank2VariantName = "AUX_SPLIT_BANK2";

    /// <summary>
    /// Auxiliary RAM for $E000-$FFFF, selected when ALTZP is on.
    /// </summary>
    public const string AuxHighRamVariantName = "AUX_RAM";

    /// <summary>
    /// Auxiliary split mode for $E000-$FFFF: ROM reads, auxiliary RAM writes.
    /// </summary>
    public const string AuxHighSplitVariantName = "AUX_SPLIT";

    /// <summary>
    /// The layer priority for the Language Card layers.
    /// </summary>
    public const int LayerPriority = 20;

    /// <summary>
    /// Size of each D000 bank (4KB).
    /// </summary>
    private const uint D000BankSize = 0x1000;

    /// <summary>
    /// Size of the E000-FFFF region (8KB).
    /// </summary>
    private const uint E000Size = 0x2000;

    /// <summary>
    /// The number of soft switches controlled by the Language Card.
    /// </summary>
    private const int SwitchCount = 16;

    private readonly SlotIOHandlers handlers;
    private readonly PhysicalMemory bank1Memory;
    private readonly PhysicalMemory bank2Memory;
    private readonly PhysicalMemory highMemory;
    private readonly RamTarget bank1Target;
    private readonly RamTarget bank2Target;
    private readonly RamTarget highTarget;
    private readonly PhysicalMemory auxBank1Memory;
    private readonly PhysicalMemory auxBank2Memory;
    private readonly PhysicalMemory auxHighMemory;
    private readonly RamTarget auxBank1Target;
    private readonly RamTarget auxBank2Target;
    private readonly RamTarget auxHighTarget;

    private IMemoryBus? bus;
    private IFloatingBusSource? floatingBusSource;
    private uint bankSwapGroupId;
    private uint highSwapGroupId;
    private int deviceId;
    private bool highSplitVariantRegistered;
    private bool lowSplitVariantsRegistered;

    private bool readRam;           // True = read from LC RAM
    private bool writeEnabled;      // True = writes go to LC RAM
    private bool bank2Selected;     // True = $D000 bank 2 (Bank 1 selected on power-on)
    private bool preWrite;          // Armed by an odd read; any later odd read enables writes
    private bool auxiliaryBank;     // True = ALTZP maps the auxiliary 16K at $D000-$FFFF

    /// <summary>
    /// Initializes a new instance of the <see cref="LanguageCardDevice"/> class.
    /// </summary>
    public LanguageCardDevice()
        : this(floatingBusSource: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="LanguageCardDevice"/> class with an explicit floating-bus source.
    /// </summary>
    /// <param name="floatingBusSource">The machine floating-bus source used by soft-switch reads.</param>
    /// <remarks>
    /// Dispatcher tests use this constructor. <see cref="Initialize"/> also assigns the source, but
    /// it requires the language-card swap groups to already exist on the bus, so a handler-only
    /// test cannot go through <see cref="Initialize"/>. Production machines use the parameterless
    /// constructor and then <see cref="Initialize"/>.
    /// </remarks>
    internal LanguageCardDevice(IFloatingBusSource? floatingBusSource)
    {
        this.floatingBusSource = floatingBusSource;
        handlers = new();
        InitializeHandlers();

        // Create the 16KB of Language Card RAM
        // Two 4KB banks for D000-DFFF, one 8KB bank for E000-FFFF
        bank1Memory = new(D000BankSize, "LC_Bank1");
        bank2Memory = new(D000BankSize, "LC_Bank2");
        highMemory = new(E000Size, "LC_E000");

        bank1Target = new(bank1Memory.Slice(0, D000BankSize), "LC_Bank1");
        bank2Target = new(bank2Memory.Slice(0, D000BankSize), "LC_Bank2");
        highTarget = new(highMemory.Slice(0, E000Size), "LC_E000");

        // Separate auxiliary language-card RAM. ALTZP selects these targets.
        // They are not stored in the extended 80-column card's 64K array.
        auxBank1Memory = new(D000BankSize, "LC_Aux_Bank1");
        auxBank2Memory = new(D000BankSize, "LC_Aux_Bank2");
        auxHighMemory = new(E000Size, "LC_Aux_E000");
        auxBank1Target = new(auxBank1Memory.Slice(0, D000BankSize), "LC_Aux_Bank1");
        auxBank2Target = new(auxBank2Memory.Slice(0, D000BankSize), "LC_Aux_Bank2");
        auxHighTarget = new(auxHighMemory.Slice(0, E000Size), "LC_Aux_E000");
    }

    // ??? IPeripheral ????????????????????????????????????????????????????????????

    /// <inheritdoc />
    public string Name => "Language Card";

    /// <inheritdoc />
    public string DeviceType => "LanguageCard";

    /// <inheritdoc />
    public PeripheralKind Kind => PeripheralKind.Motherboard;

    // ??? Public Properties ??????????????????????????????????????????????????????

    /// <summary>
    /// Gets a value indicating whether RAM read is enabled.
    /// </summary>
    /// <value><see langword="true"/> if RAM read is enabled; otherwise, <see langword="false"/>.</value>
    /// <remarks>
    /// When RAM read is enabled, reads from $D000-$FFFF return Language Card RAM.
    /// When disabled, reads return ROM.
    /// </remarks>
    public bool IsRamReadEnabled => readRam;

    /// <summary>
    /// Gets a value indicating whether RAM write is enabled.
    /// </summary>
    /// <value><see langword="true"/> if RAM write is enabled; otherwise, <see langword="false"/>.</value>
    /// <remarks>
    /// When RAM write is enabled, writes to $D000-$FFFF go to Language Card RAM.
    /// When disabled, writes are ignored.
    /// </remarks>
    public bool IsRamWriteEnabled => writeEnabled;

    /// <summary>
    /// Gets the currently selected bank (1 or 2) for the $D000-$DFFF region.
    /// </summary>
    /// <value>1 for Bank 1, 2 for Bank 2.</value>
    public int SelectedBank => bank2Selected ? 2 : 1;

    /// <summary>
    /// Gets the I/O handlers for the Language Card soft switches.
    /// </summary>
    /// <value>The slot I/O handlers for $C080-$C08F.</value>
    public SlotIOHandlers IOHandlers => handlers;

    /// <summary>
    /// Gets the Bank 1 RAM target.
    /// </summary>
    /// <value>The RAM target for Bank 1 ($D000-$DFFF when Bank 1 selected).</value>
    public RamTarget Bank1Target => bank1Target;

    /// <summary>
    /// Gets the Bank 2 RAM target.
    /// </summary>
    /// <value>The RAM target for Bank 2 ($D000-$DFFF when Bank 2 selected).</value>
    public RamTarget Bank2Target => bank2Target;

    /// <summary>
    /// Gets the high RAM target.
    /// </summary>
    /// <value>The RAM target for $E000-$FFFF.</value>
    public RamTarget HighTarget => highTarget;

    /// <summary>
    /// Gets the total size of Language Card RAM (16KB).
    /// </summary>
    /// <value>The total RAM size in bytes.</value>
    public uint TotalRamSize => D000BankSize + D000BankSize + E000Size;

    // ??? ISoftSwitchProvider ????????????????????????????????????????????????????

    /// <inheritdoc />
    public string ProviderName => "Language Card";

    /// <inheritdoc />
    public IReadOnlyList<SoftSwitchState> GetSoftSwitchStates()
    {
        // Display all 8 Language Card soft switches from the truth table.
        // The "value" indicates whether that switch's configuration is currently active.
        //
        // Truth Table:
        // | Softswitch | Bank | RAM Read | RAM Write | $D000-$DFFF Mapping            | $E000-$FFFF Mapping        |
        // | $C080      | 2    | Yes      | No        | Bank 2 RAM (read)              | RAM (read)                 |
        // | $C081      | 2    | No       | Yes*      | ROM (read), Bank 2 RAM (write) | ROM (read), RAM (write)    |
        // | $C082      | 2    | No       | No        | ROM (read-only)                | ROM (read-only)            |
        // | $C083      | 2    | Yes      | Yes*      | Bank 2 RAM (read/write)        | RAM (read/write)           |
        // | $C088      | 1    | Yes      | No        | Bank 1 RAM (read)              | RAM (read)                 |
        // | $C089      | 1    | No       | Yes*      | ROM (read), Bank 1 RAM (write) | ROM (read), RAM (write)    |
        // | $C08A      | 1    | No       | No        | ROM (read-only)                | ROM (read-only)            |
        // | $C08B      | 1    | Yes      | Yes*      | Bank 1 RAM (read/write)        | RAM (read/write)           |

        // Determine which switch configuration is currently active
        bool isC080 = bank2Selected && readRam && !writeEnabled;
        bool isC081 = bank2Selected && !readRam && writeEnabled;
        bool isC082 = bank2Selected && !readRam && !writeEnabled;
        bool isC083 = bank2Selected && readRam && writeEnabled;
        bool isC088 = !bank2Selected && readRam && !writeEnabled;
        bool isC089 = !bank2Selected && !readRam && writeEnabled;
        bool isC08A = !bank2Selected && !readRam && !writeEnabled;
        bool isC08B = !bank2Selected && readRam && writeEnabled;

#pragma warning disable SA1515 // Single-line comment should be preceded by blank line
        return
        [
            // Bank 2 switches ($C080-$C083)
            new(
                "LCBANK2RD",
                0xC080,
                isC080,
                "Bank 2 RAM read, write-protected"),
            new(
                "LCBANK2WR",
                0xC081,
                isC081,
                "ROM read, Bank 2 RAM write (R�2)"),
            new(
                "LCBANK2ROM",
                0xC082,
                isC082,
                "ROM read, RAM write-protected"),
            new(
                "LCBANK2RW",
                0xC083,
                isC083,
                "Bank 2 RAM read/write (R�2)"),

            // Bank 1 switches ($C088-$C08B)
            new(
                "LCBANK1RD",
                0xC088,
                isC088,
                "Bank 1 RAM read, write-protected"),
            new(
                "LCBANK1WR",
                0xC089,
                isC089,
                "ROM read, Bank 1 RAM write (R�2)"),
            new(
                "LCBANK1ROM",
                0xC08A,
                isC08A,
                "ROM read, RAM write-protected"),
            new(
                "LCBANK1RW",
                0xC08B,
                isC08B,
                "Bank 1 RAM read/write (R�2)"),
        ];
#pragma warning restore SA1515 // Single-line comment should be preceded by blank line
    }

    // ??? IMotherboardDevice ?????????????????????????????????????????????????????

    /// <inheritdoc />
    public void SetAuxiliaryBank(bool selected)
    {
        if (auxiliaryBank == selected)
        {
            return;
        }

        auxiliaryBank = selected;
        ApplyState();
    }

    /// <inheritdoc />
    public void RegisterHandlers(IOPageDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);

        // Language Card soft switches are at slot 0's I/O space ($C080-$C08F)
        dispatcher.InstallSlotHandlers(0, handlers);

        // Status reads report bank and RAM-read state. They do not change card state.
        dispatcher.RegisterRead(0x11, ReadLcBank2Status);   // $C011: RDLCBNK2
        dispatcher.RegisterRead(0x12, ReadLcRamStatus);     // $C012: RDLCRAM
    }

    // ??? IScheduledDevice ???????????????????????????????????????????????????????

    /// <inheritdoc />
    public void Initialize(IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        bus = context.Bus;
        floatingBusSource = context.GetComponent<IFloatingBusSource>();

        // Save the current page table entries for $D000-$FFFF as base mappings.
        // This must be done during Initialize (not ConfigureMemory) because ROMs
        // are mapped AFTER memory configurations in MachineBuilder.Build().
        // At this point, the ROM is properly mapped and we can save it as the base.
        if (bus is MainBus mainBus)
        {
            // Pages $D through $F (3 pages covering $D000-$FFFF)
            mainBus.SaveBaseMappingRange(0xD, 3);
        }

        // Get the swap group IDs (created during configuration)
        try
        {
            bankSwapGroupId = bus.GetSwapGroupId(SwapGroupName);
            highSwapGroupId = bus.GetSwapGroupId(HighSwapGroupName);
        }
        catch (KeyNotFoundException ex)
        {
            throw new InvalidOperationException(
                $"Language Card swap groups not found. " +
                $"Ensure ConfigureMemory was called during machine configuration. " +
                $"Missing: {ex.Message}",
                ex);
        }

        // Now that ROMs are mapped, register the split-mode swap variants for both
        // layers. These variants implement the hardware $C081/$C089 split mode where
        // reads come from ROM and writes go to LC RAM.
        RegisterSplitVariantsIfNeeded();

        // Set initial state: RAM disabled, Bank 1 selected (default power-on state)
        readRam = false;
        writeEnabled = false;
        bank2Selected = false;
        preWrite = false;

        ApplyState();
    }

    /// <inheritdoc />
    public void Reset()
    {
        readRam = false;
        writeEnabled = false;
        bank2Selected = false;
        preWrite = false;

        ApplyState();
    }

    /// <inheritdoc />
    public void OnResetAsserted(Cycle cycle)
    {
    }

    /// <inheritdoc />
    /// <remarks>
    /// The bank switches live in the MMU, which is not connected to RESET'. The MMU recognizes a reset by
    /// the 6502's reset fingerprint (three page-1 stack accesses followed by the <c>$FFFC</c>
    /// vector fetch) and only then resets its switches (Sather, <i>Understanding the Apple IIe</i>,
    /// pp. 4-14 to 4-15). In this model that is the release of the RESET line, just before the CPU
    /// fetches the vector, so the switches are reset on release rather than on assertion.
    /// </remarks>
    public void OnResetReleased(Cycle cycle)
    {
        Reset();
    }

    /// <inheritdoc />
    public void ClearForHardReset()
    {
        bank1Memory.Clear();
        bank2Memory.Clear();
        highMemory.Clear();
        auxBank1Memory.Clear();
        auxBank2Memory.Clear();
        auxHighMemory.Clear();
    }

    /// <inheritdoc />
    public void ApplyPowerOnPattern(PowerOnMemoryPattern pattern)
    {
        pattern.Apply(bank1Memory.AsSpan());
        pattern.Apply(bank2Memory.AsSpan());
        pattern.Apply(highMemory.AsSpan());
        pattern.Apply(auxBank1Memory.AsSpan());
        pattern.Apply(auxBank2Memory.AsSpan());
        pattern.Apply(auxHighMemory.AsSpan());
    }

    // ??? Configuration Methods ??????????????????????????????????????????????????

    /// <summary>
    /// Configures the Language Card memory layers and swap groups on the bus.
    /// </summary>
    /// <param name="bus">The memory bus to configure.</param>
    /// <param name="registry">The device registry for ID generation.</param>
    /// <remarks>
    /// <para>
    /// This method must be called during machine configuration, before the device
    /// is initialized. It sets up:
    /// </para>
    /// <list type="bullet">
    /// <item><description>The E000-FFFF layer for RAM/ROM switching</description></item>
    /// <item><description>The D000-DFFF layer for RAM/ROM switching</description></item>
    /// <item><description>The D000-DFFF swap group for Bank1/Bank2 selection within the layer</description></item>
    /// </list>
    /// <para>
    /// When RAM read is disabled, both layers are deactivated, allowing reads to
    /// fall through to the underlying base ROM mapping. This ensures the <c>pages</c>
    /// command shows the actual ROM source rather than a placeholder.
    /// </para>
    /// <para>
    /// Note: This method does NOT register the device in the registry. Device registration
    /// is handled by the profile loader's ConfigureMotherboardDevice method to avoid
    /// duplicate registry entries.
    /// </para>
    /// <para>
    /// <b>Important:</b> The base ROM mappings for $D000-$FFFF are saved during
    /// <see cref="Initialize"/> (not here) because ROMs are mapped after memory
    /// configurations in MachineBuilder.Build().
    /// </para>
    /// </remarks>
    public void ConfigureMemory(IMemoryBus bus, IDeviceRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(registry);

        // Generate a device ID for internal use in layered mappings.
        // Note: Do NOT call registry.Register() here - device registration is handled
        // by ConfigureMotherboardDevice in MachineBuilder.FromProfile.cs to avoid
        // duplicate registry entries when loading from profiles.
        deviceId = registry.GenerateId();

        // Note: SaveBaseMappingRange is called in Initialize(), not here.
        // This is because ROMs are mapped AFTER memory configurations in
        // MachineBuilder.Build(), so the ROM won't be visible yet at this point.

        // Create the layer for E000-FFFF RAM overlay
        var highLayer = bus.CreateLayer(HighLayerName, LayerPriority);

        // Add the E000-FFFF mapping to the layer
        bus.AddLayeredMapping(new(
            VirtualBase: 0xE000,
            Size: E000Size,
            Layer: highLayer,
            DeviceId: deviceId,
            RegionTag: RegionTag.Ram,
            Perms: PagePerms.ReadExecute, // Initial: read-only until write enabled
            Caps: highTarget.Capabilities,
            Target: highTarget,
            PhysBase: 0));

        // Create the layer for D000-DFFF RAM overlay
        // When this layer is inactive, reads fall through to the base ROM mapping
        var lowLayer = bus.CreateLayer(LowLayerName, LayerPriority);

        // Add Bank1 mapping to the D000 layer (Bank1 is default)
        bus.AddLayeredMapping(new(
            VirtualBase: 0xD000,
            Size: D000BankSize,
            Layer: lowLayer,
            DeviceId: deviceId,
            RegionTag: RegionTag.Ram,
            Perms: PagePerms.ReadExecute,
            Caps: bank1Target.Capabilities,
            Target: bank1Target,
            PhysBase: 0));

        // Create swap group for D000-DFFF bank switching (Bank1/Bank2 within the layer).
        // The split-mode variants (SPLIT_BANK1 / SPLIT_BANK2) are registered later in
        // Initialize() once the underlying ROM target is known.
        // Note: We don't select a variant here because the layer is inactive.
        // The swap group variants will be selected in ApplyState() when the layer becomes active.
        uint groupId = bus.CreateSwapGroup(SwapGroupName, virtualBase: 0xD000, size: D000BankSize);

        // Add Bank1 variant
        bus.AddSwapVariant(groupId, Bank1VariantName, bank1Target, physBase: 0, perms: PagePerms.ReadExecute);

        // Add Bank2 variant
        bus.AddSwapVariant(groupId, Bank2VariantName, bank2Target, physBase: 0, perms: PagePerms.ReadExecute);

        // Auxiliary $D000 banks. ALTZP selects these instead of the main banks.
        bus.AddSwapVariant(groupId, AuxBank1VariantName, auxBank1Target, physBase: 0, perms: PagePerms.ReadExecute);
        bus.AddSwapVariant(groupId, AuxBank2VariantName, auxBank2Target, physBase: 0, perms: PagePerms.ReadExecute);

        // Create swap group for E000-FFFF mode selection (RAM vs. split). The "RAM"
        // variant is registered immediately and matches the default layer mapping;
        // the "SPLIT" variant is registered in Initialize() once the ROM is mapped.
        uint highGroupId = bus.CreateSwapGroup(HighSwapGroupName, virtualBase: 0xE000, size: E000Size);
        bus.AddSwapVariant(highGroupId, HighRamVariantName, highTarget, physBase: 0, perms: PagePerms.ReadExecute);
        bus.AddSwapVariant(highGroupId, AuxHighRamVariantName, auxHighTarget, physBase: 0, perms: PagePerms.ReadExecute);

        // DO NOT call SelectSwapVariant here - the layer is inactive and we don't want
        // to overwrite the base ROM mapping in the page table. The variant will be
        // selected in ApplyState() when the layer becomes active.

        // Both layers start deactivated (LC RAM disabled at power-on, ROM visible)
        // Note: Layers are inactive by default, so we don't need to explicitly deactivate
    }

    //// ??? Private Methods ????????????????????????????????????????????????????????

    private void InitializeHandlers()
    {
        for (byte i = 0; i < SwitchCount; i++)
        {
            byte offset = i;
            handlers.Set(
                i,
                (o, in ctx) => HandleRead(offset, in ctx),
                (o, v, in ctx) => HandleWrite(offset, v, in ctx));
        }
    }

    private byte ReadLcBank2Status(byte offset, in BusAccess context)
    {
        return bank2Selected ? (byte)0x80 : (byte)0x00;
    }

    private byte ReadLcRamStatus(byte offset, in BusAccess context)
    {
        return readRam ? (byte)0x80 : (byte)0x00;
    }

    private byte HandleRead(byte offset, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            ProcessSwitch(offset, isWrite: false);
        }

        // Language Card soft switches return floating bus value
        return FloatingBus.Read(floatingBusSource, context.Cycle);
    }

    private void HandleWrite(byte offset, byte value, in BusAccess context)
    {
        // A write strobes the same bank and read-source select as a read.
        // It never arms pre-write: any write clears that latch, and only a
        // second odd read enables RAM writes (Sather p. 5-23; MAME lc_update).
        _ = value;

        if (!context.IsSideEffectFree)
        {
            ProcessSwitch(offset, isWrite: true);
        }
    }

    /// <summary>
    /// Processes a soft switch access and updates internal state.
    /// </summary>
    /// <param name="offset">The offset within the I/O page (0x80-0x8F for slot 0).</param>
    /// <param name="isWrite">True when the CPU wrote the switch. Writes never arm pre-write.</param>
    /// <remarks>
    /// <para>
    /// The Language Card soft switch encoding uses the low 4 bits of the address:
    /// </para>
    /// <list type="bullet">
    /// <item><description>Bit 0: Odd address. Any odd read arms pre-write; the next odd read, at any address, enables writes. A write never does.</description></item>
    /// <item><description>Bits 0 and 1: Read source - RAM when bits are equal (00 or 11), ROM when different (01 or 10)</description></item>
    /// <item><description>Bit 3: Bank select (0 = Bank 2, 1 = Bank 1)</description></item>
    /// </list>
    /// <para>
    /// Reads and writes both select the bank and the read source. Pre-write is a single flag:
    /// any odd read arms it, and any following odd read enables writing, even at a different
    /// address. Any write clears the flag. An even access also write-protects RAM. An odd
    /// write leaves an already-enabled write alone.
    /// </para>
    /// </remarks>
    private void ProcessSwitch(byte offset, bool isWrite)
    {
        // The offset from the dispatcher is 0x80-0x8F for slot 0.
        // We need to mask to get the low 4 bits (0x0-0xF) for switch decoding.
        byte switchIndex = (byte)(offset & 0x0F);
        bool odd = (switchIndex & 0x01) != 0;

        if (!odd)
        {
            // Even access write-protects and clears pre-write.
            preWrite = false;
            writeEnabled = false;
        }
        else if (isWrite)
        {
            // Odd write selects the bank below, but only resets pre-write.
            preWrite = false;
        }
        else if (!preWrite)
        {
            preWrite = true;
        }
        else
        {
            // Any later odd read enables writes. The address does not have to match.
            writeEnabled = true;
        }

        // Decode state from offset bits
        // RAM read is enabled when bits 0 and 1 are the same (both 0 or both 1)
        bool bit0 = (switchIndex & 0x01) != 0;
        bool bit1 = (switchIndex & 0x02) != 0;
        readRam = bit0 == bit1;

        // Bank 2 is selected when bit 3 is 0 (addresses $C080-$C087)
        // Bank 1 is selected when bit 3 is 1 (addresses $C088-$C08F)
        bank2Selected = (switchIndex & 0x08) == 0;

        ApplyState();
    }

    private void RegisterSplitVariantsIfNeeded()
    {
        if ((highSplitVariantRegistered && lowSplitVariantsRegistered) || bus is null)
        {
            return;
        }

        // Capture the underlying base mappings for $D000, $E000, and $F000.
        // At this point in Initialize, the LC layers have not yet been activated, so
        // GetEffectiveMapping returns the base ROM mapping installed by WithRom().
        PageEntry lowRomPage = bus.GetEffectiveMapping(0xD000);
        PageEntry highRomPage = bus.GetEffectiveMapping(0xE000);
        PageEntry topRomPage = bus.GetEffectiveMapping(0xF000);

        // Build a per-page ROM binding list for the $E000-$FFFF region.
        // Each page is captured independently so the split target can correctly
        // dispatch reads when $E000-$EFFF and $F000-$FFFF are backed by different
        // ROM targets (or have non-consecutive physical bases).
        if (!highSplitVariantRegistered)
        {
            var highRomBindings = new List<RomPageBinding>(2);
            if (highRomPage.Target is not null)
            {
                highRomBindings.Add(new(0xE000, highRomPage.Target, highRomPage.PhysicalBase));
            }

            if (topRomPage.Target is not null)
            {
                highRomBindings.Add(new(0xF000, topRomPage.Target, topRomPage.PhysicalBase));
            }

            // Register the high split variant only when at least one page in $E000-$FFFF
            // has a ROM target. Pages with no binding return $FF (floating bus) in split mode.
            if (highRomBindings.Count > 0)
            {
                var highSplitTarget = new LanguageCardSplitTarget(
                    romBindings: highRomBindings,
                    writeTarget: highTarget,
                    writePhysBaseAtRegion: 0,
                    regionVirtualBase: 0xE000,
                    regionSize: E000Size,
                    name: "LC_E000_Split");

                bus.AddSwapVariant(
                    highSwapGroupId,
                    HighSplitVariantName,
                    highSplitTarget,
                    physBase: 0,
                    perms: PagePerms.ReadWrite);

                var auxHighSplitTarget = new LanguageCardSplitTarget(
                    romBindings: highRomBindings,
                    writeTarget: auxHighTarget,
                    writePhysBaseAtRegion: 0,
                    regionVirtualBase: 0xE000,
                    regionSize: E000Size,
                    name: "LC_Aux_E000_Split");
                bus.AddSwapVariant(
                    highSwapGroupId,
                    AuxHighSplitVariantName,
                    auxHighSplitTarget,
                    physBase: 0,
                    perms: PagePerms.ReadWrite);

                highSplitVariantRegistered = true;
            }
        }

        // Register the low split variants for $D000-$DFFF. This is a single 4 KB page
        // so a single binding per bank is sufficient.
        if (!lowSplitVariantsRegistered && lowRomPage.Target is not null)
        {
            var bank1Binding = new RomPageBinding(0xD000, lowRomPage.Target, lowRomPage.PhysicalBase);
            var bank2Binding = new RomPageBinding(0xD000, lowRomPage.Target, lowRomPage.PhysicalBase);

            var lowSplitBank1Target = new LanguageCardSplitTarget(
                romBindings: [bank1Binding],
                writeTarget: bank1Target,
                writePhysBaseAtRegion: 0,
                regionVirtualBase: 0xD000,
                regionSize: D000BankSize,
                name: "LC_D000_Bank1_Split");

            bus.AddSwapVariant(
                bankSwapGroupId,
                SplitBank1VariantName,
                lowSplitBank1Target,
                physBase: 0,
                perms: PagePerms.ReadWrite);

            var lowSplitBank2Target = new LanguageCardSplitTarget(
                romBindings: [bank2Binding],
                writeTarget: bank2Target,
                writePhysBaseAtRegion: 0,
                regionVirtualBase: 0xD000,
                regionSize: D000BankSize,
                name: "LC_D000_Bank2_Split");

            bus.AddSwapVariant(
                bankSwapGroupId,
                SplitBank2VariantName,
                lowSplitBank2Target,
                physBase: 0,
                perms: PagePerms.ReadWrite);

            var auxLowSplitBank1Target = new LanguageCardSplitTarget(
                romBindings: [bank1Binding],
                writeTarget: auxBank1Target,
                writePhysBaseAtRegion: 0,
                regionVirtualBase: 0xD000,
                regionSize: D000BankSize,
                name: "LC_Aux_D000_Bank1_Split");
            var auxLowSplitBank2Target = new LanguageCardSplitTarget(
                romBindings: [bank2Binding],
                writeTarget: auxBank2Target,
                writePhysBaseAtRegion: 0,
                regionVirtualBase: 0xD000,
                regionSize: D000BankSize,
                name: "LC_Aux_D000_Bank2_Split");
            bus.AddSwapVariant(
                bankSwapGroupId,
                AuxSplitBank1VariantName,
                auxLowSplitBank1Target,
                physBase: 0,
                perms: PagePerms.ReadWrite);
            bus.AddSwapVariant(
                bankSwapGroupId,
                AuxSplitBank2VariantName,
                auxLowSplitBank2Target,
                physBase: 0,
                perms: PagePerms.ReadWrite);

            lowSplitVariantsRegistered = true;
        }
    }

    private void ApplyState()
    {
        if (bus is null)
        {
            return;
        }

        //// The Language Card overlays $D000-$FFFF with 16KB of bank-switched RAM.
        //// The read source and write destination are controlled independently by the
        //// readRam and writeEnabled flags, and the same flags govern both halves of
        //// the overlay ($D000-$DFFF and $E000-$FFFF). The only asymmetry between the
        //// two regions is that $D000-$DFFF is bank-switched (Bank 1 / Bank 2) while
        //// $E000-$FFFF is a single 8KB region.
        ////
        //// Truth Table (from spec):
        //// | Softswitch | RAM Read | RAM Write | $D000-$DFFF                  | $E000-$FFFF                  |
        //// | $C080      | Yes      | No        | Bank RAM (read)              | RAM (read)                   |
        //// | $C081      | No       | Yes*      | ROM (read), Bank RAM (write) | ROM (read), RAM (write)      |
        //// | $C082      | No       | No        | ROM                          | ROM                          |
        //// | $C083      | Yes      | Yes*      | Bank RAM (read/write)        | RAM (read/write)             |
        ////
        //// The $C081/$C089 "split" mode is implemented via dedicated swap variants
        //// (SPLIT / SPLIT_BANK1 / SPLIT_BANK2) backed by LanguageCardSplitTarget,
        //// which forwards reads to the underlying system ROM and writes to LC RAM.

        bool lcLayerActive = readRam || writeEnabled;

        if (lcLayerActive)
        {
            // Compose permissions for the full-RAM modes ($C080/$C083 family).
            PagePerms fullRamPerms = PagePerms.None;
            if (readRam)
            {
                fullRamPerms |= PagePerms.ReadExecute;
            }

            if (writeEnabled)
            {
                fullRamPerms |= PagePerms.Write;
            }

            // Activate both layers; the swap-variant selection below decides whether
            // reads land in RAM or in ROM (via the split target).
            if (!bus.IsLayerActive(HighLayerName))
            {
                bus.ActivateLayer(HighLayerName);
            }

            if (!bus.IsLayerActive(LowLayerName))
            {
                bus.ActivateLayer(LowLayerName);
            }

            if (readRam)
            {
                // Full-RAM mode: route both reads and writes to the selected LC RAM.
                // ALTZP chooses the auxiliary targets. The published page is that RAM.
                SelectVariantIfChanged(highSwapGroupId, HighRamVariant());
                SelectVariantIfChanged(bankSwapGroupId, LowRamVariant());

                bus.SetLayerPermissions(HighLayerName, fullRamPerms);
                bus.SetLayerPermissions(LowLayerName, fullRamPerms);
            }
            else
            {
                // Split mode (writeEnabled && !readRam): reads from ROM, writes to LC RAM.
                // The split-target swap variants encode both routings, so the layer needs
                // full ReadWrite permissions to allow the target to receive the access.
                // The variant itself routes reads to ROM and writes to RAM.
                //
                // If split variants could not be registered for a given region (no ROM
                // mapped there), fall back to write-only RAM for that region; this preserves
                // the critical invariant that ROM is NEVER silently shadowed by zero-filled
                // LC RAM (the previous bug that turned DOS 3.3's R*2 at $BFCB into a
                // cascade of BRK $00 monitor calls).
                if (highSplitVariantRegistered)
                {
                    SelectVariantIfChanged(highSwapGroupId, HighSplitVariant());
                    bus.SetLayerPermissions(HighLayerName, PagePerms.ReadWrite);
                }
                else
                {
                    SelectVariantIfChanged(highSwapGroupId, HighRamVariant());
                    bus.SetLayerPermissions(HighLayerName, PagePerms.Write);
                }

                if (lowSplitVariantsRegistered)
                {
                    SelectVariantIfChanged(bankSwapGroupId, LowSplitVariant());
                    bus.SetLayerPermissions(LowLayerName, PagePerms.ReadWrite);
                }
                else
                {
                    SelectVariantIfChanged(bankSwapGroupId, LowRamVariant());
                    bus.SetLayerPermissions(LowLayerName, PagePerms.Write);
                }
            }
        }
        else
        {
            // Full ROM mode ($C082/$C08A): deactivate both layers so the underlying
            // base ROM mapping shows through.
            if (bus.IsLayerActive(HighLayerName))
            {
                bus.DeactivateLayer(HighLayerName);
            }

            if (bus.IsLayerActive(LowLayerName))
            {
                bus.DeactivateLayer(LowLayerName);
            }
        }
    }

    /// <summary>
    /// Returns the $E000-$FFFF RAM variant for the bank ALTZP currently selects.
    /// </summary>
    /// <returns>The main or auxiliary full-RAM variant name.</returns>
    private string HighRamVariant() => auxiliaryBank ? AuxHighRamVariantName : HighRamVariantName;

    /// <summary>
    /// Returns the $E000-$FFFF split variant for the bank ALTZP currently selects.
    /// </summary>
    /// <returns>The main or auxiliary split variant name.</returns>
    private string HighSplitVariant() => auxiliaryBank ? AuxHighSplitVariantName : HighSplitVariantName;

    /// <summary>
    /// Returns the $D000-$DFFF RAM variant for the selected bank and ALTZP state.
    /// </summary>
    /// <returns>The main or auxiliary full-RAM variant name.</returns>
    private string LowRamVariant()
    {
        if (auxiliaryBank)
        {
            return bank2Selected ? AuxBank2VariantName : AuxBank1VariantName;
        }

        return bank2Selected ? Bank2VariantName : Bank1VariantName;
    }

    /// <summary>
    /// Returns the $D000-$DFFF split variant for the selected bank and ALTZP state.
    /// </summary>
    /// <returns>The main or auxiliary split variant name.</returns>
    private string LowSplitVariant()
    {
        if (auxiliaryBank)
        {
            return bank2Selected ? AuxSplitBank2VariantName : AuxSplitBank1VariantName;
        }

        return bank2Selected ? SplitBank2VariantName : SplitBank1VariantName;
    }

    private void SelectVariantIfChanged(uint groupId, string variantName)
    {
        if (bus is null)
        {
            return;
        }

        if (bus.GetActiveSwapVariant(groupId) != variantName)
        {
            bus.SelectSwapVariant(groupId, variantName);
        }
    }
}