// <copyright file="BootScanTrapController.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Storage.Media;

using Serilog;
using Serilog.Events;

/// <summary>
/// Implements scan-initiated boot policy on top of a SLOOP trap at <c>$FABA</c>.
/// </summary>
/// <remarks>
/// <para>
/// The trap is armed only when <c>$FABA</c> is <c>$A0</c> and <c>$FABC</c>..<c>$FABD</c>
/// are <c>$C6 $01</c>. It runs only when that address is fetched, so the CPU hot loop
/// is unchanged. A separate slot-firmware trap at <c>$Cn14</c> applies a pending block
/// unit, or clears a stale boot-unit swap when the entry has none. It is not on the
/// instruction hot path. A warm reset drops a unit the scan selected but <c>$Cn14</c>
/// has not applied.
/// </para>
/// <para>
/// <see cref="SkipEmptyDrives"/> only skips empty targets. <see cref="RemovableMediaPrecedence"/>
/// opts into 5.25", then 3.5", then fixed media, regardless of slot. <see cref="ConfiguredBootOrder"/>
/// replaces both of those orders. After that list is exhausted, the scan falls back to the
/// remaining slots and still honors the other two settings. A unit-specific attempt consumes
/// the slot-level retry. Later units on the same card stay eligible.
/// </para>
/// <para>
/// With the defaults (skip empty, no precedence, no boot order) the scan is slot 7 down to 1
/// and empty drives are skipped. Turning skip-empty off, with the other two settings left off,
/// leaves the monitor ROM's own scan in place.
/// </para>
/// </remarks>
public sealed class BootScanTrapController : IMachineBuiltCallback, IResetReceiver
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
    private const Addr ProdosUnitNumber = 0x0043;
    private const int BlockBootUnitLoadOffset = 0x14;
    private const int BlockBootUnitContinueOffset = 0x18;
    private const byte FirstScanHighByte = 0xC8;
    private const byte EndScanSentinel = 0xC1;
    private const byte ProdosSecondDriveMask = 0x80;

    private readonly Dictionary<int, int> pendingUnitBySlot = [];
    private readonly HashSet<int> pendingScanSlots = [];
    private readonly HashSet<int> attemptedSlots = [];
    private readonly HashSet<int> consumedSlotLevel = [];
    private readonly HashSet<BootScanTarget> attemptedTargets = [];
    private readonly List<BootScanTarget> fallbackOrder = [];

    private ISlotManager? slots;
    private ITrapRegistry? trapRegistry;
    private ILogger? logger;
    private IReadOnlyList<BootScanTarget> configuredOrder = [];
    private IReadOnlyList<BootScanTarget>? pendingOverride;
    private IReadOnlyList<BootScanTarget>? activeOverride;
    private bool skipEmptyDrives = true;
    private bool removableMediaPrecedence;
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
    /// Gets a value indicating whether inserted removable media boot before fixed disks.
    /// </summary>
    public bool RemovableMediaPrecedence => this.removableMediaPrecedence;

    /// <summary>
    /// Gets the configured profile boot order.
    /// </summary>
    public IReadOnlyList<string> ConfiguredBootOrder => this.configuredOrder.Select(static target => target.ToString()).ToArray();

    /// <summary>
    /// Gets the pending one-shot override order.
    /// </summary>
    public IReadOnlyList<string> PendingOverride => this.pendingOverride?.Select(static target => target.ToString()).ToArray() ?? [];

    /// <summary>
    /// Gets a value indicating whether the next scan leaves ordering to the monitor ROM.
    /// </summary>
    /// <remarks>
    /// This is the authentic path: skip-empty is off, removable-media precedence is off,
    /// and neither <c>bootOrder</c> nor a one-shot override is set.
    /// </remarks>
    public bool UsesAuthenticSlotScan =>
        !this.skipEmptyDrives
        && !this.removableMediaPrecedence
        && this.configuredOrder.Count == 0
        && this.pendingOverride is not { Count: > 0 };

    /// <summary>
    /// Gets the current effective order preview.
    /// </summary>
    /// <remarks>
    /// Custom entries come first. A slot-level entry consumes that slot, so its fallback
    /// units are omitted. A unit-specific entry leaves the card's other units eligible.
    /// The fallback is the remaining targets in slot order, or in removable-media order
    /// when that setting is on, and it skips empty targets only when <see cref="SkipEmptyDrives"/> is on.
    /// </remarks>
    public IReadOnlyList<string> EffectiveOrderPreview
    {
        get
        {
            IReadOnlyList<BootScanTarget> custom = this.pendingOverride ?? this.configuredOrder;
            var targets = new List<string>(custom.Count + PeripheralSlots.Maximum);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var consumedSlots = new HashSet<int>();
            foreach (BootScanTarget target in custom)
            {
                string text = target.ToString();
                if (seen.Add(text))
                {
                    targets.Add(text);
                }

                if (!target.Unit.HasValue)
                {
                    consumedSlots.Add(target.Slot);
                }
            }

            if (!this.PreviewDrivesPolicy(custom.Count))
            {
                return targets;
            }

            var fallback = new List<BootScanTarget>();
            this.BuildFallbackOrder(fallback);
            foreach (BootScanTarget target in fallback)
            {
                if (consumedSlots.Contains(target.Slot))
                {
                    continue;
                }

                string text = target.ToString();
                if (seen.Add(text))
                {
                    targets.Add(text);
                }
            }

            return targets;
        }
    }

    /// <summary>
    /// Gets the profile boot units in policy order for a slot.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <returns>The ordered configured unit ids.</returns>
    /// <remarks>
    /// One-shot overrides are intentionally excluded because they apply only to the
    /// autostart scan. Cards use this plan for direct <c>$Cn00</c> entries.
    /// </remarks>
    public IReadOnlyList<int> GetDirectSlotBootOrder(int slot)
        => GetSlotBootOrder(slot, this.configuredOrder);

    /// <summary>
    /// Gets the active scan boot units in policy order for a slot.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <returns>The ordered configured unit ids.</returns>
    public IReadOnlyList<int> GetScanSlotBootOrder(int slot)
        => GetSlotBootOrder(slot, this.activeOverride ?? this.configuredOrder);

    /// <summary>
    /// Reports whether the controller selected this slot during an active autostart scan.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <returns><see langword="true"/> when a pending scan unit exists for the slot.</returns>
    public bool HasPendingScanSlot(int slot) => this.pendingScanSlots.Contains(slot);

    /// <summary>
    /// Consumes the pending autostart entry for a slot.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <param name="unit">The targeted unit, or <see langword="null"/> for a slot-level entry.</param>
    /// <returns><see langword="true"/> when the slot was scan-selected.</returns>
    public bool ConsumePendingScanSlot(int slot, out int? unit)
    {
        unit = null;
        if (!this.pendingScanSlots.Remove(slot))
        {
            return false;
        }

        if (this.pendingUnitBySlot.Remove(slot, out int selected))
        {
            unit = selected;
        }

        return true;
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
        this.removableMediaPrecedence = options?.RemovableMediaPrecedence ?? false;
        this.configuredOrder = options?.BootOrder ?? [];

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

    /// <inheritdoc />
    public void OnResetAsserted(Cycle cycle)
    {
        _ = cycle;
        this.pendingUnitBySlot.Clear();
        this.pendingScanSlots.Clear();
    }

    /// <inheritdoc />
    public void OnResetReleased(Cycle cycle)
    {
        _ = cycle;
        this.pendingUnitBySlot.Clear();
        this.pendingScanSlots.Clear();
    }

    /// <summary>
    /// Sets a one-shot custom order consumed by the next scan-initiated boot.
    /// </summary>
    /// <param name="targets">The order tokens.</param>
    /// <param name="error">The validation error when setting fails.</param>
    /// <returns><see langword="true"/> when the override is accepted.</returns>
    /// <remarks>
    /// The override replaces <c>bootOrder</c> for one scan, then falls back to the
    /// remaining slots under the other two settings.
    /// </remarks>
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
            if (this.DrivesPolicyScan())
            {
                cpu.Poke8(SlotPointerHigh, EndScanSentinel);
                this.scanActive = false;
                this.activeOverride = null;
                this.pendingUnitBySlot.Clear();
            }

            return TrapResult.NotHandled;
        }

        this.MarkAttempt(target);
        this.pendingScanSlots.Add(target.Slot);
        if (this.slots?.GetCard(target.Slot) is IBootableStorageSurface storageSurface)
        {
            storageSurface.SetPendingBootCandidate(target.Unit);
            this.pendingUnitBySlot.Remove(target.Slot);
        }
        else if (target.Unit is int unit)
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
        this.consumedSlotLevel.Clear();
        this.attemptedTargets.Clear();
        this.pendingUnitBySlot.Clear();
        this.pendingScanSlots.Clear();
        this.ClearBootUnitOverrides();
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

    private bool DrivesPolicyScan() =>
        this.skipEmptyDrives
        || this.removableMediaPrecedence
        || (this.activeOverride?.Count ?? 0) > 0;

    private IReadOnlyList<int> GetSlotBootOrder(int slot, IReadOnlyList<BootScanTarget> order)
    {
        if (!this.TryGetSlotSnapshot(slot, out SlotSnapshot snapshot))
        {
            return [];
        }

        var candidates = new List<BootableUnit>(snapshot.UnitOrder.Count);
        foreach (int unit in snapshot.UnitOrder)
        {
            candidates.Add(new BootableUnit(
                unit,
                snapshot.HasMedia(unit),
                snapshot.KindOf(unit),
                BootAccessPath.Block));
        }

        return BootScanOrder.BuildSlotOrder(
            slot,
            candidates,
            this.skipEmptyDrives,
            this.removableMediaPrecedence,
            order,
            rankWithinSlot: snapshot.SupportsStorageBoot);
    }

    private void ClearBootUnitOverrides()
    {
        if (this.slots is null)
        {
            return;
        }

        for (int slot = PeripheralSlots.Minimum; slot <= PeripheralSlots.Maximum; slot++)
        {
            if (this.slots.GetCard(slot) is IBlockBootSurface blockSurface)
            {
                blockSurface.ClearPendingBootUnit();
            }

            if (this.slots.GetCard(slot) is IBootableStorageSurface storageSurface)
            {
                storageSurface.ClearPendingBootCandidate();
            }
        }
    }

    private bool PreviewDrivesPolicy(int customCount) =>
        this.skipEmptyDrives || this.removableMediaPrecedence || customCount > 0;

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

        if (!this.DrivesPolicyScan())
        {
            target = default;
            return false;
        }

        this.BuildFallbackOrder(this.fallbackOrder);
        foreach (BootScanTarget candidate in this.fallbackOrder)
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
        if (this.attemptedTargets.Contains(target))
        {
            return false;
        }

        if (!target.Unit.HasValue
            && (this.attemptedSlots.Contains(target.Slot) || this.consumedSlotLevel.Contains(target.Slot)))
        {
            return false;
        }

        if (target.Unit.HasValue && this.attemptedSlots.Contains(target.Slot))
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
        this.attemptedTargets.Add(target);
        if (target.Unit.HasValue)
        {
            // A unit-specific entry consumes the slot-level target. The card is not
            // entered again when the fallback reaches that slot, which is what used
            // to loop when the firmware gave up and the slot was still eligible.
            this.consumedSlotLevel.Add(target.Slot);
            return;
        }

        this.attemptedSlots.Add(target.Slot);
    }

    private void BuildFallbackOrder(List<BootScanTarget> destination)
    {
        destination.Clear();
        if (this.slots is null)
        {
            return;
        }

        var ranked = new List<SlotRank>(PeripheralSlots.Maximum);
        for (int slot = PeripheralSlots.Maximum; slot >= PeripheralSlots.Minimum; slot--)
        {
            if (!this.TryGetSlotSnapshot(slot, out SlotSnapshot snapshot))
            {
                continue;
            }

            if (this.skipEmptyDrives && !snapshot.HasAnyMedia)
            {
                continue;
            }

            if (snapshot.SupportsStorageBoot)
            {
                IEnumerable<int> orderedUnits = snapshot.UnitOrder
                    .Where(snapshot.HasUnit)
                    .Where(unit => !this.skipEmptyDrives || snapshot.HasMedia(unit))
                    .OrderBy(unit => BootScanOrder.Rank(snapshot.KindOf(unit)));
                foreach (int unit in orderedUnits)
                {
                    int rank = this.removableMediaPrecedence ? BootScanOrder.Rank(snapshot.KindOf(unit)) : 0;
                    ranked.Add(new SlotRank(slot, rank, unit));
                }

                continue;
            }

            if (this.slots.GetCard(slot) is IBlockBootSurface block)
            {
                for (int unit = 1; unit <= block.HighestConfiguredUnit; unit++)
                {
                    if (!snapshot.HasUnit(unit))
                    {
                        continue;
                    }

                    if (this.skipEmptyDrives && !snapshot.HasMedia(unit))
                    {
                        continue;
                    }

                    if (block.TryGetBootUnit(unit, out BlockBootUnit bootUnit))
                    {
                        int rank = this.removableMediaPrecedence ? BootScanOrder.Rank(bootUnit.Kind) : 0;
                        ranked.Add(new SlotRank(slot, rank, unit));
                    }
                }

                if (snapshot.IsDiskIiLike)
                {
                    int rank = this.removableMediaPrecedence ? BootScanOrder.Rank(VolumeKind.Floppy525) : 0;
                    ranked.Add(new SlotRank(slot, rank, null));
                }

                continue;
            }

            VolumeKind kind = this.skipEmptyDrives ? snapshot.BestPresentKind : snapshot.BestKind;
            int slotRank = this.removableMediaPrecedence ? BootScanOrder.Rank(kind) : 0;
            ranked.Add(new SlotRank(slot, slotRank, null));
        }

        foreach (SlotRank candidate in ranked
            .OrderBy(static entry => entry.Rank)
            .ThenByDescending(static entry => entry.Slot))
        {
            destination.Add(new BootScanTarget(candidate.Slot, candidate.Unit));
        }
    }

    private bool ValidateTargetAgainstInstalledCards(BootScanTarget target, out string? error)
    {
        if (!this.TryGetSlotSnapshot(target.Slot, out SlotSnapshot snapshot))
        {
            error = $"Slot {target.Slot} has no scan-initiated boot device.";
            return false;
        }

        if (!target.Unit.HasValue)
        {
            error = null;
            return true;
        }

        if (snapshot.IsDiskIiLike && !snapshot.SupportsBlockUnitOverride)
        {
            if (target.Unit.Value != 1)
            {
                error = $"Slot {target.Slot} is a Disk II style card; scan-initiated boot supports only drive 1.";
                return false;
            }

            error = null;
            return true;
        }

        if (snapshot.SupportsStorageBoot)
        {
            if (!BootScanOrder.IsConfiguredUnit(snapshot.UnitOrder, target.Unit.Value))
            {
                error = BootScanOrder.UnknownUnitMessage(target.Slot, target.Unit.Value);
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

        if (target.Unit.Value is < 1 or > 8)
        {
            error = $"Slot {target.Slot} supports only block units 1 through 8.";
            return false;
        }

        if (!BootScanOrder.IsConfiguredUnit(snapshot.UnitOrder, target.Unit.Value))
        {
            error = BootScanOrder.UnknownUnitMessage(target.Slot, target.Unit.Value);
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
            if (card is not IBlockBootSurface)
            {
                continue;
            }

            Addr address = (Addr)((0xC000 | (slot << 8)) + BlockBootUnitLoadOffset);
            this.trapRegistry.RegisterSlotDependent(
                address,
                slot,
                "BLOCK_BOOT_UNIT_OVERRIDE",
                TrapCategory.SlotFirmware,
                this.CreateBlockUnitTrapHandler(slot),
                "Apply the scan boot unit, or clear a stale swap when this entry has no pending unit.");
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
                if (this.slots?.GetCard(slot) is IBlockBootSurface clearableBlockSurface)
                {
                    clearableBlockSurface.ClearPendingBootUnit();
                }

                if (this.slots?.GetCard(slot) is IBootableStorageSurface clearableStorageSurface)
                {
                    clearableStorageSurface.ClearPendingBootCandidate();
                }

                return TrapResult.NotHandled;
            }

            if (this.slots?.GetCard(slot) is IBlockBootSurface blockSurface)
            {
                blockSurface.SetPendingBootUnit(unit);
            }

            byte unitByte = (byte)(slot << 4);
            if (unit == 2)
            {
                unitByte |= ProdosSecondDriveMask;
            }

            cpu.Poke8(ProdosUnitNumber, unitByte);
            return TrapResult.SuccessWithRedirect(
                new Cycle(2),
                (Addr)((0xC000 | (slot << 8)) + BlockBootUnitContinueOffset));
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
        bool diskDrive1HasMedia = false;
        bool isDiskIiLike = card is IDiskController;
        bool supportsBlockOverride = false;
        bool supportsStorageBoot = false;
        VolumeKind bestKind = VolumeKind.Network;
        VolumeKind bestPresentKind = VolumeKind.Network;
        bool sawKind = false;
        bool sawPresentKind = false;
        var units = new Dictionary<int, BlockUnitMedia>();
        var unitOrder = new List<int>();

        if (card is IDiskController disk && disk.DriveCount > 0)
        {
            DriveSnapshot drive = disk.GetDriveSnapshot(0);
            hasCandidate = true;
            diskDrive1HasMedia = drive.HasMedia;
            Consider(VolumeKind.Floppy525, drive.HasMedia);
        }

        if (card is IBootableStorageSurface storageSurface)
        {
            supportsStorageBoot = true;
            IReadOnlyList<BootableUnit> candidates = storageSurface.GetBootCandidates();
            foreach (BootableUnit candidate in candidates)
            {
                hasCandidate = true;
                units[candidate.Unit] = new BlockUnitMedia(candidate.HasMedia, candidate.Kind);
                unitOrder.Add(candidate.Unit);
                Consider(candidate.Kind, candidate.HasMedia);
            }
        }
        else if (card is IBlockBootSurface block)
        {
            supportsBlockOverride = true;
            for (int unit = 1; unit <= block.HighestConfiguredUnit; unit++)
            {
                if (!block.TryGetBootUnit(unit, out BlockBootUnit bootUnit))
                {
                    continue;
                }

                hasCandidate = true;
                units[unit] = new BlockUnitMedia(bootUnit.HasMedia, bootUnit.Kind);
                unitOrder.Add(unit);
                Consider(bootUnit.Kind, bootUnit.HasMedia);
            }
        }

        if (!hasCandidate)
        {
            return false;
        }

        bool hasAnyMedia = diskDrive1HasMedia || units.Values.Any(static unit => unit.HasMedia);
        snapshot = new SlotSnapshot(
            hasAnyMedia,
            sawKind ? bestKind : VolumeKind.Network,
            sawPresentKind ? bestPresentKind : VolumeKind.Network,
            isDiskIiLike,
            supportsBlockOverride,
            supportsStorageBoot,
            diskDrive1HasMedia,
            units,
            unitOrder);
        return true;

        void Consider(VolumeKind kind, bool unitHasMedia)
        {
            if (!sawKind || BootScanOrder.Rank(kind) < BootScanOrder.Rank(bestKind))
            {
                bestKind = kind;
                sawKind = true;
            }

            if (unitHasMedia && (!sawPresentKind || BootScanOrder.Rank(kind) < BootScanOrder.Rank(bestPresentKind)))
            {
                bestPresentKind = kind;
                sawPresentKind = true;
            }
        }
    }

    private readonly record struct SlotRank(int Slot, int Rank, int? Unit);

    private readonly record struct BlockUnitMedia(bool HasMedia, VolumeKind Kind);

    private readonly record struct SlotSnapshot(
        bool HasAnyMedia,
        VolumeKind BestKind,
        VolumeKind BestPresentKind,
        bool IsDiskIiLike,
        bool SupportsBlockUnitOverride,
        bool SupportsStorageBoot,
        bool DiskDrive1HasMedia,
        Dictionary<int, BlockUnitMedia> Units,
        List<int> UnitOrder)
    {
        public bool HasUnit(int unit)
        {
            return this.Units.ContainsKey(unit);
        }

        public bool HasMedia(int unit)
        {
            bool disk = this.IsDiskIiLike && unit == 1 && this.DiskDrive1HasMedia;
            bool block = this.Units.TryGetValue(unit, out BlockUnitMedia media) && media.HasMedia;
            return disk || block;
        }

        public VolumeKind KindOf(int unit)
            => this.Units.TryGetValue(unit, out BlockUnitMedia media) ? media.Kind : VolumeKind.Network;
    }
}