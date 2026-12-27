// <copyright file="PocketSerialFirmware.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces.Cpu;

using Serilog;

/// <summary>
/// Selects PocketSerial firmware mode, loads user ROM images, and registers Pascal 1.1 traps.
/// </summary>
internal sealed class PocketSerialFirmware
{
    /// <summary>
    /// Generated stub firmware.
    /// </summary>
    public const string Stub = "stub";

    /// <summary>
    /// User-supplied ROM images.
    /// </summary>
    public const string UserRom = "user-rom";

    /// <summary>
    /// Generated stubs plus Pascal 1.1 call traps.
    /// </summary>
    public const string Traps = "traps";

    private const ulong TrapCycles = 6;
    private readonly PocketSerialCard card;
    private readonly PocketSerialConfig config;
    private readonly PocketSerialDip dip;
    private readonly ILogger? logger;
    private IBusTarget romRegion;
    private IBusTarget expansionRomRegion;
    private IEventContext? eventContext;
    private int slotNumber;
    private bool userRomLoaded;
    private bool trapsRegistered;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialFirmware"/> class.
    /// </summary>
    /// <param name="card">The owning card.</param>
    /// <param name="config">The card configuration.</param>
    /// <param name="dip">The DIP state used by Pascal INIT.</param>
    /// <param name="logger">Optional logger.</param>
    public PocketSerialFirmware(
        PocketSerialCard card,
        PocketSerialConfig config,
        PocketSerialDip dip,
        ILogger? logger)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(dip);
        this.card = card;
        this.config = config;
        this.dip = dip;
        this.logger = logger;
        Mode = ResolveMode(config.Firmware, logger);
        romRegion = new PocketSerialRom();
        expansionRomRegion = new PocketSerialExpansionRom();
        LoadConfiguredImages();
    }

    /// <summary>
    /// Gets the resolved firmware mode.
    /// </summary>
    public string Mode { get; }

    /// <summary>
    /// Gets the slot ROM bus target.
    /// </summary>
    public IBusTarget RomRegion => romRegion;

    /// <summary>
    /// Gets the expansion ROM bus target.
    /// </summary>
    public IBusTarget ExpansionRomRegion => expansionRomRegion;

    /// <summary>
    /// Replaces the slot ROM with a 256-byte user image.
    /// </summary>
    /// <param name="romBytes">The slot ROM bytes.</param>
    public void LoadBootRom(byte[] romBytes)
    {
        romRegion = new PocketSerialRom(romBytes);
        userRomLoaded = true;
    }

    /// <summary>
    /// Replaces the expansion ROM with a 2048-byte user image.
    /// </summary>
    /// <param name="romBytes">The expansion ROM bytes.</param>
    public void LoadExpansionRom(byte[] romBytes)
        => expansionRomRegion = new PocketSerialExpansionRom(romBytes);

    /// <summary>
    /// Records the machine context used to register traps.
    /// </summary>
    /// <param name="context">The event context.</param>
    public void Attach(IEventContext context)
    {
        eventContext = context;
        EnsureUserRomReady();
        RegisterTrapsIfReady();
    }

    /// <summary>
    /// Records the slot number used to register traps.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    public void SetSlot(int slot)
    {
        slotNumber = slot;
        RegisterTrapsIfReady();
    }

    /// <summary>
    /// Clears trap-registration state after the card is removed.
    /// </summary>
    public void Detach()
    {
        trapsRegistered = false;
        eventContext = null;
    }

    private static string ResolveMode(string? firmware, ILogger? logger)
    {
        if (string.Equals(firmware, UserRom, StringComparison.OrdinalIgnoreCase))
        {
            return UserRom;
        }

        if (string.Equals(firmware, Traps, StringComparison.OrdinalIgnoreCase))
        {
            return Traps;
        }

        if (!string.IsNullOrWhiteSpace(firmware)
            && !string.Equals(firmware, Stub, StringComparison.OrdinalIgnoreCase))
        {
            logger?.Warning(
                "PocketSerial firmware {Firmware} is unknown. Using the generated stub.",
                firmware);
        }

        return Stub;
    }

    private static byte[] ReadRomFile(string path, int expectedSize, string imageKind)
    {
        byte[] data;
        try
        {
            data = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"PocketSerial {imageKind} '{path}' could not be read.",
                ex);
        }

        return data.Length == expectedSize
            ? data
            : throw new InvalidOperationException(
                $"PocketSerial {imageKind} '{path}' is {data.Length} bytes; expected {expectedSize}.");
    }

    private static bool LooksLikeHostPath(string value)
        => Path.IsPathRooted(value)
            || value.Contains(Path.DirectorySeparatorChar)
            || value.Contains(Path.AltDirectorySeparatorChar)
            || File.Exists(value);

    private void LoadConfiguredImages()
    {
        if (Mode != UserRom)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(config.Rom))
        {
            throw new InvalidOperationException(
                "PocketSerial firmware 'user-rom' requires config.rom to name a rom-images entry or a host path.");
        }

        if (LooksLikeHostPath(config.Rom))
        {
            if (!File.Exists(config.Rom))
            {
                throw new InvalidOperationException(
                    $"PocketSerial user ROM '{config.Rom}' was not found.");
            }

            LoadBootRom(ReadRomFile(config.Rom, PocketSerialRom.RomSize, "slot ROM"));
        }

        if (!string.IsNullOrWhiteSpace(config.ExpansionRom) && LooksLikeHostPath(config.ExpansionRom))
        {
            if (!File.Exists(config.ExpansionRom))
            {
                throw new InvalidOperationException(
                    $"PocketSerial expansion ROM '{config.ExpansionRom}' was not found.");
            }

            LoadExpansionRom(ReadRomFile(config.ExpansionRom, PocketSerialExpansionRom.RomSize, "expansion ROM"));
        }
    }

    private void EnsureUserRomReady()
    {
        if (Mode == UserRom && !userRomLoaded)
        {
            throw new InvalidOperationException(
                $"PocketSerial firmware 'user-rom' did not load slot ROM '{config.Rom}'.");
        }
    }

    private void RegisterTrapsIfReady()
    {
        if (trapsRegistered || Mode != Traps || eventContext is null || slotNumber is < 1 or > 7)
        {
            return;
        }

        ITrapRegistry? registry = eventContext.GetComponent<ITrapRegistry>();
        if (registry is null)
        {
            return;
        }

        Addr slotBase = 0xC000u + ((uint)slotNumber << 8);
        registry.RegisterSlotDependent(
            slotBase + PocketSerialRom.InitEntryOffset,
            slotNumber,
            "POCKETSERIAL_INIT",
            TrapCategory.SlotFirmware,
            HandleInit,
            "PocketSerial Pascal 1.1 INIT: program the 6551 from the DIP switches.");
        registry.RegisterSlotDependent(
            slotBase + PocketSerialRom.ReadEntryOffset,
            slotNumber,
            "POCKETSERIAL_READ",
            TrapCategory.SlotFirmware,
            HandleRead,
            "PocketSerial Pascal 1.1 READ: return one received byte in A.");
        registry.RegisterSlotDependent(
            slotBase + PocketSerialRom.WriteEntryOffset,
            slotNumber,
            "POCKETSERIAL_WRITE",
            TrapCategory.SlotFirmware,
            HandleWrite,
            "PocketSerial Pascal 1.1 WRITE: transmit the byte in A.");
        registry.RegisterSlotDependent(
            slotBase + PocketSerialRom.StatusEntryOffset,
            slotNumber,
            "POCKETSERIAL_STATUS",
            TrapCategory.SlotFirmware,
            HandleStatus,
            "PocketSerial Pascal 1.1 STATUS: carry set when input or output is ready.");
        trapsRegistered = true;
        logger?.Debug("PocketSerial Pascal 1.1 traps registered for slot {Slot}.", slotNumber);
    }

    private TrapResult HandleInit(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);
        byte control = (byte)(PocketSerialDip.BaudBits(dip.Baud) | 0x10);
        if (dip.StopBits == 2)
        {
            control |= 0x80;
        }

        card.Acia.WriteControl(control, sideEffectFree: false);
        card.Acia.WriteCommand(0x09, sideEffectFree: false);
        cpu.Registers.X.SetByte(0);
        return TrapResult.Success(new Cycle(TrapCycles));
    }

    private TrapResult HandleRead(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);
        if ((card.Acia.PeekStatus() & Acia6551.StatusRdrf) == 0)
        {
            return Retry(PocketSerialRom.ReadEntryOffset);
        }

        cpu.Registers.A.SetByte(card.Acia.ReadData(sideEffectFree: false));
        cpu.Registers.X.SetByte(0);
        return TrapResult.Success(new Cycle(TrapCycles));
    }

    private TrapResult HandleWrite(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);
        if ((card.Acia.PeekStatus() & Acia6551.StatusTdre) == 0)
        {
            return Retry(PocketSerialRom.WriteEntryOffset);
        }

        card.Acia.WriteData(cpu.Registers.A.GetByte(), sideEffectFree: false);
        cpu.Registers.X.SetByte(0);
        return TrapResult.Success(new Cycle(TrapCycles));
    }

    private TrapResult Retry(byte entryOffset)
        => TrapResult.SuccessWithRedirect(
            new Cycle(TrapCycles),
            0xC000u + ((uint)slotNumber << 8) + entryOffset);

    private TrapResult HandleStatus(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(context);
        byte status = card.Acia.PeekStatus();
        bool ready = cpu.Registers.A.GetByte() == 1
            ? (status & Acia6551.StatusRdrf) != 0
            : (status & Acia6551.StatusTdre) != 0;
        cpu.Registers.P.SetCarry(ready);
        cpu.Registers.X.SetByte(0);
        return TrapResult.Success(new Cycle(TrapCycles));
    }
}