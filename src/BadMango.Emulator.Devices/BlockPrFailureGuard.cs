// <copyright file="BlockPrFailureGuard.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Interfaces.Cpu;

using Serilog;

/// <summary>
/// Remembers the last PR#-failure reboot a block card allowed.
/// </summary>
/// <remarks>
/// <para>
/// The slot image at <see cref="BlockFirmwareImage.NonScanFailureOffset"/> spoils the
/// power-up byte and jumps through the RESET vector. The scan that follows enters the
/// card armed and gives up at <c>$FABA</c>, so the scan itself cannot loop. Booted
/// software can still re-enter <c>$Cn00</c> as a non-scan entry and reboot forever.
/// </para>
/// <para>
/// The card calls <see cref="Handle"/> from a slot-firmware call trap at that offset.
/// The first failure in a five-second window returns <see cref="TrapResult.NotHandled"/>
/// so the 6502 sequence runs. A later failure inside the window redirects to
/// <see cref="BlockFirmwareImage.RebootFallbackOffset"/>. Soft RESET keeps the recorded
/// cycle, because the reboot this guard just allowed must still count. Power-on calls
/// <see cref="Clear"/>.
/// </para>
/// </remarks>
internal sealed class BlockPrFailureGuard
{
    /// <summary>Emulated seconds that must elapse before another PR#-failure reboot is allowed.</summary>
    internal const int WindowSeconds = 5;

    /// <summary>Clock used when the machine does not publish a positive CPU rate.</summary>
    internal const ulong DefaultClockHertz = 1_023_000;

    private const ulong RedirectCycles = 3;

    private ulong? lastAllowedRebootCycle;

    /// <summary>
    /// Returns the absolute address of the warm-start stub in <paramref name="slot"/>.
    /// </summary>
    /// <param name="slot">The card slot, 1 through 7.</param>
    /// <returns>The slot page plus <see cref="BlockFirmwareImage.RebootFallbackOffset"/>.</returns>
    internal static Addr FallbackAddress(int slot)
        => (0xC000u + ((uint)slot << 8)) + (uint)BlockFirmwareImage.RebootFallbackOffset;

    /// <summary>
    /// Returns the reboot window in CPU cycles for <paramref name="context"/>.
    /// </summary>
    /// <param name="context">The machine that owns the card, when it is one.</param>
    /// <returns>Five seconds at the machine clock, or at <see cref="DefaultClockHertz"/>.</returns>
    internal static ulong RebootWindowCycles(IEventContext context)
    {
        long clock = context is IMachine direct ? direct.ClockSpeedHz : 0;
        if (clock <= 0 && context.GetComponent<IMachine>() is IMachine registered)
        {
            clock = registered.ClockSpeedHz;
        }

        ulong hertz = clock > 0 ? (ulong)clock : DefaultClockHertz;
        return hertz * WindowSeconds;
    }

    /// <summary>
    /// Drops the recorded reboot. Power-off and power-on call this. Soft RESET does not.
    /// </summary>
    internal void Clear() => lastAllowedRebootCycle = null;

    /// <summary>
    /// Allows the 6502 reboot, or redirects to the warm-start stub when one already ran.
    /// </summary>
    /// <param name="cpu">The CPU whose cycle count times the window.</param>
    /// <param name="context">The machine context used to read the CPU clock.</param>
    /// <param name="slot">The card slot, 1 through 7. The warning names this slot.</param>
    /// <param name="fallback">Absolute address of the warm-start stub in this slot.</param>
    /// <param name="logger">Receives the suppression warning.</param>
    /// <returns>
    /// <see cref="TrapResult.NotHandled"/> when the reboot may run, otherwise a redirect
    /// to <paramref name="fallback"/>.
    /// </returns>
    internal TrapResult Handle(ICpu cpu, IEventContext context, int slot, Addr fallback, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(cpu);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(logger);

        ulong now = cpu.GetCycles();
        if (lastAllowedRebootCycle is ulong previous && now - previous < RebootWindowCycles(context))
        {
            logger.Warning(
                "PR#{Slot}: nothing bootable in slot {SlotNumber}; reboot loop suppressed",
                slot,
                slot);
            return TrapResult.SuccessWithRedirect(new Cycle(RedirectCycles), fallback);
        }

        lastAllowedRebootCycle = now;
        return TrapResult.NotHandled;
    }
}