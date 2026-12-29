// <copyright file="PocketSerialLineCoordinator.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Modem-side line mapping, policy application, and carrier-loss FIFO discard for PocketSerial.
/// </summary>
internal sealed class PocketSerialLineCoordinator
{
    private readonly PocketSerialDip dip;
    private readonly Acia6551 acia;
    private readonly PocketSerialLinePolicy linePolicy;
    private readonly PocketSerialTraceLog traceLog;
    private readonly PocketSerialReceivePath receivePath;
    private readonly PocketSerialTransmitPath transmitPath;
    private readonly PocketSerialHostMailbox mailbox;
    private readonly string jumper;
    private readonly string cable;
    private readonly Func<ISerialTransport> transport;
    private readonly Func<bool> disposed;
    private readonly Func<Cycle> currentCycle;
    private PocketSerialModemLines modemLines = PocketSerialModemLines.Ready;
    private PocketSerialCardLines cardLines;
    private bool ctsAsserted = true;
    private bool dsrAsserted = true;
    private bool dcdAsserted = true;
    private bool riAsserted;
    private bool commandModeProtection;
    private bool applyingPolicyLines;
    private SerialLineState? postedTransportLines;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialLineCoordinator"/> class.
    /// </summary>
    /// <param name="dip">The card DIP switches.</param>
    /// <param name="acia">The card ACIA.</param>
    /// <param name="linePolicy">The modem-side line policy.</param>
    /// <param name="traceLog">The debug trace log.</param>
    /// <param name="receivePath">The receive path.</param>
    /// <param name="transmitPath">The transmit path.</param>
    /// <param name="mailbox">The host mailbox.</param>
    /// <param name="jumper">The resolved jumper.</param>
    /// <param name="cable">The resolved cable.</param>
    /// <param name="transport">Returns the live transport.</param>
    /// <param name="disposed">Returns whether the card is disposed.</param>
    /// <param name="currentCycle">Returns the current cycle.</param>
    public PocketSerialLineCoordinator(
        PocketSerialDip dip,
        Acia6551 acia,
        PocketSerialLinePolicy linePolicy,
        PocketSerialTraceLog traceLog,
        PocketSerialReceivePath receivePath,
        PocketSerialTransmitPath transmitPath,
        PocketSerialHostMailbox mailbox,
        string jumper,
        string cable,
        Func<ISerialTransport> transport,
        Func<bool> disposed,
        Func<Cycle> currentCycle)
    {
        this.dip = dip;
        this.acia = acia;
        this.linePolicy = linePolicy;
        this.traceLog = traceLog;
        this.receivePath = receivePath;
        this.transmitPath = transmitPath;
        this.mailbox = mailbox;
        this.jumper = jumper;
        this.cable = cable;
        this.transport = transport;
        this.disposed = disposed;
        this.currentCycle = currentCycle;
    }

    /// <summary>
    /// Gets the current modem-side lines.
    /// </summary>
    public PocketSerialModemLines ModemLines => modemLines;

    /// <summary>
    /// Gets the current card-side lines.
    /// </summary>
    public PocketSerialCardLines CardLines => cardLines;

    /// <summary>
    /// Gets a value indicating whether 6551 CTS is asserted.
    /// </summary>
    public bool CtsAsserted => ctsAsserted;

    /// <summary>
    /// Gets a value indicating whether 6551 DSR is asserted.
    /// </summary>
    public bool DsrAsserted => dsrAsserted;

    /// <summary>
    /// Gets a value indicating whether 6551 <c>/DCD</c> is asserted.
    /// </summary>
    public bool DcdAsserted => dcdAsserted;

    /// <summary>
    /// Gets a value indicating whether modem-side RI is asserted.
    /// </summary>
    public bool RiAsserted => riAsserted;

    /// <summary>
    /// Gets a value indicating whether Hayes command-mode protection is enabled.
    /// </summary>
    public bool CommandModeProtection => commandModeProtection;

    /// <summary>
    /// Sets command-mode protection.
    /// </summary>
    /// <param name="enabled">Whether protection is enabled.</param>
    public void SetCommandModeProtection(bool enabled) => commandModeProtection = enabled;

    /// <summary>
    /// Maps modem-side lines through the cable and jumper onto the 6551.
    /// </summary>
    public void ApplyMappedLines()
    {
        cardLines = PocketSerialCable.MapToCard(cable, in modemLines);
        PocketSerialAciaLines aciaLines = PocketSerialJumper.MapToAcia(
            jumper,
            in cardLines,
            dip.UsesSecondaryCtsForDcd);
        ctsAsserted = aciaLines.Cts;
        dsrAsserted = aciaLines.Dsr;
        dcdAsserted = aciaLines.Dcd;
        riAsserted = modemLines.Ri;
        traceLog.RecordLineTransitions(modemLines, cardLines, currentCycle());
        acia.SetLineInputs(ctsAsserted, dsrAsserted, dcdAsserted);
        receivePath.TryStartFrame();
        transmitPath.TrySchedule();
    }

    /// <summary>
    /// Sets modem-side lines from the public card API.
    /// </summary>
    /// <param name="dsr">Whether modem-side DSR is asserted.</param>
    /// <param name="dcd">Whether modem-side DCD is asserted.</param>
    /// <param name="cts">Whether modem-side CTS is asserted.</param>
    /// <param name="ri">Whether modem-side RI is asserted.</param>
    /// <param name="scts">Whether secondary CTS is asserted.</param>
    /// <param name="farEndDtr">Far-end DTR stand-in.</param>
    /// <param name="farEndRts">Far-end RTS stand-in.</param>
    public void SetModemLines(
        bool dsr,
        bool dcd,
        bool cts,
        bool ri,
        bool? scts,
        bool? farEndDtr,
        bool? farEndRts)
    {
        bool previousDcd = modemLines.Dcd;
        modemLines = new PocketSerialModemLines(
            Dsr: dsr,
            Dcd: dcd,
            Cts: cts,
            Ri: ri,
            Scts: scts ?? modemLines.Scts,
            FarEndDtr: farEndDtr ?? modemLines.FarEndDtr,
            FarEndRts: farEndRts ?? modemLines.FarEndRts);
        DiscardFifoOnCarrierLoss(previousDcd, modemLines.Dcd);
        ApplyMappedLines();
        mailbox.PublishIfChanged();
    }

    /// <summary>
    /// Sets 6551 line inputs directly.
    /// </summary>
    /// <param name="cts">Whether CTS is asserted.</param>
    /// <param name="dsr">Whether DSR is asserted.</param>
    /// <param name="dcd">Whether <c>/DCD</c> is asserted.</param>
    public void SetLineInputs(bool cts, bool dsr, bool dcd)
    {
        ctsAsserted = cts;
        dsrAsserted = dsr;
        dcdAsserted = dcd;
        acia.SetLineInputs(ctsAsserted, dsrAsserted, dcdAsserted);
        receivePath.TryStartFrame();
        transmitPath.TrySchedule();
    }

    /// <summary>
    /// Applies a posted modem-side line state.
    /// </summary>
    /// <param name="lines">The posted lines.</param>
    public void ApplyModemSideLines(SerialLineState lines)
    {
        postedTransportLines = lines;
        bool previousDcd = modemLines.Dcd;
        PocketSerialPolicyLines merged = linePolicy.MergeOverrides(
            new PocketSerialPolicyLines(lines.Dsr, lines.Dcd, lines.Cts, lines.Ri));
        modemLines = new PocketSerialModemLines(
            Dsr: merged.Dsr,
            Dcd: merged.Dcd,
            Cts: merged.Cts,
            Ri: merged.Ri,
            Scts: modemLines.Scts,
            FarEndDtr: lines.FarEndDtr,
            FarEndRts: lines.FarEndRts);
        DiscardFifoOnCarrierLoss(previousDcd, modemLines.Dcd);
        ApplyMappedLines();
        mailbox.PublishIfChanged();
    }

    /// <summary>
    /// Updates far-end DTR and RTS without replacing policy lines.
    /// </summary>
    /// <param name="farEndDtr">Whether far-end DTR is asserted.</param>
    /// <param name="farEndRts">Whether far-end RTS is asserted.</param>
    public void ApplyFarEnd(bool farEndDtr, bool farEndRts)
    {
        modemLines = modemLines with { FarEndDtr = farEndDtr, FarEndRts = farEndRts };
        ApplyMappedLines();
    }

    /// <summary>
    /// Applies the active line-state policy.
    /// </summary>
    public void ApplyPolicyLines()
    {
        if (disposed() || applyingPolicyLines)
        {
            return;
        }

        applyingPolicyLines = true;
        try
        {
            if (string.Equals(transport().Kind, "host-serial", StringComparison.OrdinalIgnoreCase)
                && postedTransportLines is { } hardwareLines)
            {
                ApplyModemSideLines(hardwareLines);
                return;
            }

            PocketSerialPolicyLines policyLines = linePolicy.EffectiveLines;
            bool previousDcd = modemLines.Dcd;
            modemLines = modemLines with
            {
                Dsr = policyLines.Dsr,
                Dcd = policyLines.Dcd,
                Cts = policyLines.Cts,
                Ri = policyLines.Ri,
            };
            DiscardFifoOnCarrierLoss(previousDcd, modemLines.Dcd);
            ApplyMappedLines();
            RestorePostedHostSerialLines();
            mailbox.PublishIfChanged();
        }
        finally
        {
            applyingPolicyLines = false;
        }
    }

    /// <summary>
    /// Restores the last posted host-serial lines.
    /// </summary>
    public void RestorePostedHostSerialLines()
    {
        if (!string.Equals(transport().Kind, "host-serial", StringComparison.OrdinalIgnoreCase)
            || postedTransportLines is not { } lines)
        {
            return;
        }

        ApplyModemSideLines(lines);
    }

    /// <summary>
    /// Applies a session event to the line policy.
    /// </summary>
    /// <param name="sessionEvent">The session event.</param>
    public void ApplySessionEvent(PocketSerialSessionEvent sessionEvent)
    {
        switch (sessionEvent)
        {
            case PocketSerialSessionEvent.Arrival:
                linePolicy.NotifyInboundArrival();
                break;
            case PocketSerialSessionEvent.SessionUp:
                linePolicy.NotifySessionUp();
                break;
            default:
                linePolicy.NotifyRemoteDisconnect();
                break;
        }
    }

    /// <summary>
    /// Clears posted lines and command-mode protection for power-on reset.
    /// </summary>
    public void PowerOnReset()
    {
        commandModeProtection = false;
        postedTransportLines = null;
    }

    /// <summary>
    /// Applies idle transport lines after hardware reset.
    /// </summary>
    public void HardwareResetLines()
    {
        ApplyMappedLines();
        ISerialTransport current = transport();
        if (string.Equals(current.Kind, "host-serial", StringComparison.OrdinalIgnoreCase))
        {
            linePolicy.ResetToIdle(clearOverrides: false);
            current.ApplyIdleLines();
        }
        else
        {
            current.ApplyIdleLines();
            linePolicy.ResetToIdle(clearOverrides: false);
        }

        RestorePostedHostSerialLines();
    }

    private void DiscardFifoOnCarrierLoss(bool previousDcd, bool currentDcd)
    {
        if (!previousDcd
            || currentDcd
            || commandModeProtection
            || !linePolicy.DiscardsFifoOnCarrierLoss)
        {
            return;
        }

        receivePath.DiscardFifo();
    }
}