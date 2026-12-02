// <copyright file="BootScanTrapController.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

using System.Globalization;
using System.Reflection;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Storage.Media;

using Serilog;
using Serilog.Events;

/// <summary>
/// Implements scan-initiated boot policy on top of a SLOOP trap at <c>$FABA</c>.
/// </summary>
public sealed class BootScanTrapController : IMachineBuiltCallback
{
    private const byte SloopLdyOpcode = 0xA0;
    private const byte SloopDecOpcode = 0xC6;
    private const byte SloopDecOperand = 0x01;
    private const Addr SloopAddress = 0xFABA;
    private const Addr SloopDecAddress = 0xFABC;
    private const Addr SloopDecOperandAddress = 0xFABD;
    private const Addr SlotPointerLow = 0x0000;
    private const Addr SlotPointerHigh = 0x0001;
    private const Addr MsLotAddress = 0x07F8;
    private const Addr BlockBootUnitLoadAddress = 0xC014;
    private const Addr BlockBootUnitContinueAddress = 0xC018;
    private const byte FirstScanHighByte = 0xC8;
    private const byte EndScanSentinel = 0xC1;
    private const byte ProdosSecondDriveMask = 0x80;

    private readonly Dictionary<int, int> pendingUnitBySlot = [];
    private readonly HashSet<int> attemptedSlots = [];
    private readonly HashSet<BootScanTarget> attemptedTargets = [];
    private readonly List<BootScanTarget> defaultOrder = [];

    private ISlotManager? slots;
    private ITrapRegistry? trapRegistry;
    private ILogger? logger;
    private IReadOnlyList<BootScanTarget> configuredOrder = [];
    private IReadOnlyList<BootScanTarget>? pendingOverride;
    private IReadOnlyList<BootScanTarget>? activeOverride;
    private bool skipEmptyDrives = true;
    private bool scanActive;

    /// <summary>
    /// Gets a value indicating whether the SLOOP trap is armed.
    /// </summary>
    public bool IsArmed { get; private set; }

    /// <summary>
    /// Gets a value indicating whether scan-initiated boot skips empty targets.
    /// </summary>
    public bool SkipEmptyDrives => this.skipEmptyDrives;

    /// <summary>
    /// Gets the configured profile order.
    /// </summary>
    public IReadOnlyList<string> ConfiguredOrder => this.configuredOrder.Select(static target => target.ToString()).ToArray();

    /// <summary>
    /// Gets the pending one-shot override order.
    /// </summary>
    public IReadOnlyList<string> PendingOverride => this.pendingOverride?.Select(static target => target.ToString()).ToArray() ?? [];

    /// <summary>
    /// Gets the current effective order preview.
    /// </summary>
    public IReadOnlyList<string> EffectiveOrderPreview
    {
        get
        {
            IReadOnlyList<BootScanTarget> custom = this.pendingOverride ?? this.configuredOrder;
            var targets = new List<string>(custom.Count + this.defaultOrder.Count);
            foreach (BootScanTarget target in custom)
            {
                targets.Add(target.ToString());
            }

            if (this.skipEmptyDrives)
            {
                this.BuildDefaultOrder();
                foreach (BootScanTarget target in this.defaultOrder)
                {
                    if (targets.Contains(target.ToString(), StringComparer.Ordinal))
                    {
                        continue;
                    }

                    targets.Add(target.ToString());
                }
            }

            return targets;
        }
    }

    /// <inheritdoc />
    public void OnMachineBuilt(IMachine machine)
    {
        ArgumentNullException.ThrowIfNull(machine);

        this.trapRegistry = machine.GetComponent<ITrapRegistry>();
        this.slots = machine.GetComponent<ISlotManager>();
        this.logger = machine.GetComponent<ILogger>();

        ProfileBootScanOptions? options = machine.GetComponent<ProfileBootScanOptions>();
        this.skipEmptyDrives = options?.SkipEmptyDrives ?? true;
        this.configuredOrder = options?.Order ?? [];

        if (this.trapRegistry is null)
        {
            return;
        }

        if (!IsAutostartSloop(machine.Cpu))
        {
            this.LogSloopUnarmed();
            return;
        }

        this.trapRegistry.Register(
            SloopAddress,
            "SLOOP_BOOTSCAN",
            TrapCategory.MonitorRom,
            this.HandleSloopTrap,
            "Boot scan policy at monitor ROM SLOOP.");

        this.RegisterBlockUnitOverrideTraps();
        this.IsArmed = true;
    }

    /// <summary>
    /// Sets a one-shot custom order consumed by the next scan-initiated boot.
    /// </summary>
    /// <param name="targets">The order tokens.</param>
    /// <param name="error">The validation error when setting fails.</param>
    /// <returns><see langword="true"/> when the override is accepted.</returns>
    public bool TrySetOneShotOverride(IEnumerable<string> targets, out string? error)
    {
        ArgumentNullException.ThrowIfNull(targets);

        var parsed = new List<BootScanTarget>();
        foreach (string token in targets)
        {
            if (!BootScanTarget.TryParse(token, out BootScanTarget target, out error))
            {
                return false;
            }

            if (!this.ValidateTargetAgainstInstalledCards(target, out error))
            {
                return false;
            }

            parsed.Add(target);
        }

        if (parsed.Count == 0)
        {
            error = "At least one boot target is required.";
            return false;
        }

        this.pendingOverride = parsed;
        error = null;
        return true;
    }

    /// <summary>
    /// Clears any pending one-shot override.
    /// </summary>
    public void ClearOneShotOverride() => this.pendingOverride = null;

    private static bool IsAutostartSloop(ICpu cpu)
    {
        byte sloop = cpu.Peek8(SloopAddress);
        byte dec = cpu.Peek8(SloopDecAddress);
        byte decOperand = cpu.Peek8(SloopDecOperandAddress);
        return sloop == SloopLdyOpcode && dec == SloopDecOpcode && decOperand == SloopDecOperand;
    }

    private void LogSloopUnarmed()
    {
        if (this.logger is null || !this.logger.IsEnabled(LogEventLevel.Debug))
        {
            return;
        }

        this.logger.Debug("Boot scan trap not armed because monitor ROM SLOOP signature at $FABA does not match.");
    }

    private TrapResult HandleSloopTrap(ICpu cpu, IMemoryBus bus, IEventContext context)
    {
        _ = bus;
        _ = context;
        byte slotPointer = cpu.Peek8(SlotPointerHigh);
        if (slotPointer == FirstScanHighByte)
        {
            this.BeginScan(consumeOverride: true);
        }
        else if (!this.scanActive)
        {
            this.BeginScan(consumeOverride: false);
        }

        if (!this.TryPickTarget(out BootScanTarget target))
        {
            if (this.skipEmptyDrives)
            {
                cpu.Poke8(SlotPointerHigh, EndScanSentinel);
                this.scanActive = false;
                this.activeOverride = null;
                this.pendingUnitBySlot.Clear();
            }

            return TrapResult.NotHandled;
        }

        this.MarkAttempt(target);
        if (target.Unit is int unit)
        {
            this.pendingUnitBySlot[target.Slot] = unit;
        }
        else
        {
            this.pendingUnitBySlot.Remove(target.Slot);
        }

        byte slotPage = (byte)(0xC0 | target.Slot);
        cpu.Poke8(SlotPointerLow, 0x00);
        cpu.Poke8(SlotPointerHigh, slotPage);
        cpu.Poke8(MsLotAddress, (byte)target.Slot);
        return TrapResult.SuccessWithRedirect(new Cycle(3), (Addr)(0xC000 | (target.Slot << 8)));
    }

    private void BeginScan(bool consumeOverride)
    {
        this.scanActive = true;
        this.attemptedSlots.Clear();
        this.attemptedTargets.Clear();
        this.pendingUnitBySlot.Clear();
        if (consumeOverride && this.pendingOverride is not null)
        {
            this.activeOverride = this.pendingOverride;
            this.pendingOverride = null;
        }
        else
        {
            this.activeOverride = this.configuredOrder;
        }
    }

    private bool TryPickTarget(out BootScanTarget target)
    {
        foreach (BootScanTarget custom in this.activeOverride ?? [])
        {
            if (!this.IsTargetAvailable(custom))
            {
                continue;
            }

            target = custom;
            return true;
        }

        if (!this.skipEmptyDrives)
        {
            target = default;
            return false;
        }

        this.BuildDefaultOrder();
        foreach (BootScanTarget candidate in this.defaultOrder)
        {
            if (!this.IsTargetAvailable(candidate))
            {
                continue;
            }

            target = candidate;
            return true;
        }

        target = default;
        return false;
    }

    private bool IsTargetAvailable(BootScanTarget target)
    {
        if (this.attemptedSlots.Contains(target.Slot))
        {
            return false;
        }

        if (target.Unit.HasValue && this.attemptedTargets.Contains(target))
        {
            return false;
        }

        if (!this.TryGetSlotSnapshot(target.Slot, out SlotSnapshot snapshot))
        {
            return false;
        }

        if (!target.Unit.HasValue)
        {
            return !this.skipEmptyDrives || snapshot.HasAnyMedia;
        }

        return !this.skipEmptyDrives || snapshot.HasMedia(target.Unit.Value);
    }

    private void MarkAttempt(BootScanTarget target)
    {
        if (!target.Unit.HasValue)
        {
            this.attemptedSlots.Add(target.Slot);
            return;
        }

        this.attemptedTargets.Add(target);
    }

    private void BuildDefaultOrder()
    {
        this.defaultOrder.Clear();
        var ranked = new List<(int Slot, int Rank)>();
        if (this.slots is null)
        {
            return;
        }

        for (int slot = PeripheralSlots.Maximum; slot >= PeripheralSlots.Minimum; slot--)
        {
            if (!this.TryGetSlotSnapshot(slot, out SlotSnapshot snapshot) || !snapshot.HasAnyMedia)
            {
                continue;
            }

            ranked.Add((slot, Rank(snapshot.BestKind)));
        }

        foreach ((int slot, int _) in ranked.OrderBy(static candidate => candidate.Rank).ThenByDescending(static candidate => candidate.Slot))
        {
            this.defaultOrder.Add(new BootScanTarget(slot, null));
        }
    }

    private bool ValidateTargetAgainstInstalledCards(BootScanTarget target, out string? error)
    {
        if (!this.TryGetSlotSnapshot(target.Slot, out SlotSnapshot snapshot))
        {
            error = $"Slot {target.Slot} has no card installed.";
            return false;
        }

        if (!target.Unit.HasValue)
        {
            error = null;
            return true;
        }

        if (snapshot.IsDiskIiLike)
        {
            if (target.Unit.Value != 1)
            {
                error = $"Slot {target.Slot} is a Disk II style card; scan-initiated boot supports only drive 1.";
                return false;
            }

            error = null;
            return true;
        }

        if (!snapshot.SupportsBlockUnitOverride)
        {
            error = $"Slot {target.Slot} does not support selecting a specific boot unit.";
            return false;
        }

        if (target.Unit.Value is < 1 or > 2)
        {
            error = $"Slot {target.Slot} supports only unit 1 or 2 for scan-initiated block boot.";
            return false;
        }

        error = null;
        return true;
    }

    private void RegisterBlockUnitOverrideTraps()
    {
        if (this.trapRegistry is null || this.slots is null)
        {
            return;
        }

        for (int slot = PeripheralSlots.Minimum; slot <= PeripheralSlots.Maximum; slot++)
        {
            ISlotCard? card = this.slots.GetCard(slot);
            if (card is null || !TryCreateBlockSurface(card, out _))
            {
                continue;
            }

            Addr address = (Addr)((0xC000 | (slot << 8)) + 0x14);
            this.trapRegistry.RegisterSlotDependent(
                address,
                slot,
                "BLOCK_BOOT_UNIT_OVERRIDE",
                TrapCategory.SlotFirmware,
                this.CreateBlockUnitTrapHandler(slot),
                "Apply one-shot boot unit override before $Cn80.");
        }
    }

    private TrapHandler CreateBlockUnitTrapHandler(int slot)
    {
        return (cpu, bus, context) =>
        {
            _ = bus;
            _ = context;
            if (!this.pendingUnitBySlot.Remove(slot, out int unit))
            {
                return TrapResult.NotHandled;
            }

            byte unitByte = (byte)(slot << 4);
            if (unit == 2)
            {
                unitByte |= ProdosSecondDriveMask;
            }

            cpu.Poke8(0x0043, unitByte);
            return TrapResult.SuccessWithRedirect(new Cycle(2), (Addr)((0xC000 | (slot << 8)) + 0x18));
        };
    }

    private bool TryGetSlotSnapshot(int slot, out SlotSnapshot snapshot)
    {
        snapshot = default;
        if (this.slots?.GetCard(slot) is not ISlotCard card)
        {
            return false;
        }

        bool hasCandidate = false;
        bool hasMedia = false;
        bool isDiskIiLike = card is IDiskController;
        bool supportsBlockOverride = false;
        VolumeKind best = VolumeKind.Network;

        if (card is IDiskController disk && disk.DriveCount > 0)
        {
            DriveSnapshot drive = disk.GetDriveSnapshot(0);
            hasCandidate = true;
            hasMedia |= drive.HasMedia;
            best = VolumeKind.Floppy525;
        }

        if (this.TryCreateBlockSurface(card, out BlockSurface block))
        {
            supportsBlockOverride = true;
            for (int unitIndex = 0; unitIndex < block.UnitCount; unitIndex++)
            {
                (bool unitHasMedia, VolumeKind kind) = block.Read(unitIndex);
                hasCandidate = true;
                hasMedia |= unitHasMedia;
                if (Rank(kind) < Rank(best))
                {
                    best = kind;
                }
            }
        }

        if (!hasCandidate)
        {
            return false;
        }

        snapshot = new SlotSnapshot(card, slot, hasMedia, best, isDiskIiLike, supportsBlockOverride)
        {
            Owner = this,
        };
        return true;
    }

    private bool TryCreateBlockSurface(ISlotCard card, out BlockSurface surface)
    {
        surface = default;
        Type type = card.GetType();
        PropertyInfo? unitCountProperty = type.GetProperty("UnitCount", BindingFlags.Instance | BindingFlags.Public);
        MethodInfo? getUnitMethod = type.GetMethod("GetUnit", BindingFlags.Instance | BindingFlags.Public, [typeof(int)]);
        if (unitCountProperty is null || unitCountProperty.PropertyType != typeof(int) || getUnitMethod is null)
        {
            return false;
        }

        PropertyInfo? hasMediaProperty = getUnitMethod.ReturnType.GetProperty("HasMedia", BindingFlags.Instance | BindingFlags.Public);
        PropertyInfo? kindProperty = getUnitMethod.ReturnType.GetProperty("Kind", BindingFlags.Instance | BindingFlags.Public);
        if (hasMediaProperty is null || hasMediaProperty.PropertyType != typeof(bool) || kindProperty is null)
        {
            return false;
        }

        int unitCount = (int)unitCountProperty.GetValue(card)!;
        surface = new BlockSurface(
            unitCount,
            unitIndex =>
            {
                object unit = getUnitMethod.Invoke(card, [unitIndex])!;
                bool hasMedia = (bool)hasMediaProperty.GetValue(unit)!;
                object? kindValue = kindProperty.GetValue(unit);
                VolumeKind kind = kindValue switch
                {
                    VolumeKind parsed => parsed,
                    Enum named when Enum.TryParse<VolumeKind>(named.ToString(), ignoreCase: true, out VolumeKind cast) => cast,
                    _ => VolumeKind.HardDisk,
                };
                return (hasMedia, kind);
            });
        return true;
    }

    private int Rank(VolumeKind kind) => kind switch
    {
        VolumeKind.Floppy525 => 0,
        VolumeKind.Floppy35 => 1,
        _ => 2,
    };

    private readonly record struct BlockSurface(int UnitCount, Func<int, (bool HasMedia, VolumeKind Kind)> Read);

    private readonly record struct SlotSnapshot(
        ISlotCard Card,
        int Slot,
        bool HasAnyMedia,
        VolumeKind BestKind,
        bool IsDiskIiLike,
        bool SupportsBlockUnitOverride)
    {
        public BootScanTrapController? Owner { get; init; }

        public bool HasMedia(int unit)
        {
            if (this.IsDiskIiLike)
            {
                return unit == 1 && this.HasAnyMedia;
            }

            if (this.Owner is null || !this.Owner.TryCreateBlockSurface(this.Card, out BlockSurface block))
            {
                return false;
            }

            int index = unit - 1;
            if (index < 0 || index >= block.UnitCount)
            {
                return false;
            }

            return block.Read(index).HasMedia;
        }
    }
}