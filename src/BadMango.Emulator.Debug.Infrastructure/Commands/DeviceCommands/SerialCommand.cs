// <copyright file="SerialCommand.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Inspects and drives PocketSerial cards from the debugger.
/// </summary>
/// <remarks>
/// Inspection subcommands use side-effect-free card hooks. Mutating subcommands post to the
/// machine thread. JSON is an <c>emudbg/v1</c> envelope from <see cref="IDebugOutputRenderer"/>.
/// </remarks>
[DeviceDebugCommand]
public sealed class SerialCommand : CommandHandlerBase, ICommandHelp
{
    private readonly IDebugOutputRenderer renderer;

    /// <summary>
    /// Initializes a new instance of the <see cref="SerialCommand"/> class.
    /// </summary>
    public SerialCommand()
        : this(null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SerialCommand"/> class.
    /// </summary>
    /// <param name="renderer">The output renderer. <see langword="null"/> writes text unless <c>--json</c> is passed.</param>
    public SerialCommand(IDebugOutputRenderer? renderer)
        : base("serial", "Inspect and drive PocketSerial cards")
    {
        this.renderer = renderer ?? DebugOutputRenderer.PlainText;
    }

    /// <inheritdoc/>
    public override string Usage =>
        "serial <status|lines|buffers|inject|set-line|pulse|release-lines|trace> [slot] [...] [--json]";

    /// <inheritdoc/>
    public string Synopsis => this.Usage;

    /// <inheritdoc/>
    public string DetailedDescription =>
        "Inspects and drives PocketSerial cards. With no slot, inspection lists every pocketserial " +
        "card; mutating subcommands target the only card, or require a slot when two cards are present. " +
        "status, lines, buffers, and trace show are side-effect-free. inject pushes bytes through the " +
        "receive FIFO and baud pacing. inject bytes must use $ or 0x hex so a leading 1-7 is a slot. " +
        "set-line, pulse, and release-lines force modem-side lines through " +
        "the cable mapping. JSON is an emudbg/v1 envelope.";

    /// <inheritdoc/>
    public IReadOnlyList<CommandOption> Options { get; } =
    [
        new("--json", null, "flag", "Emit an emudbg/v1 JSON envelope.", null),
    ];

    /// <inheritdoc/>
    public IReadOnlyList<string> Examples { get; } =
    [
        "serial status",
        "serial status 2",
        "serial lines 2",
        "serial buffers 2",
        "serial inject 2 $41 $42",
        "serial set-line 2 dcd off",
        "serial pulse 2 ri 20",
        "serial release-lines 2",
        "serial trace 2 on",
        "serial trace 2 show --json",
    ];

    /// <inheritdoc/>
    public string? SideEffects =>
        "inject, set-line, pulse, release-lines, and trace on/off change card state. Inspection is read-only.";

    /// <inheritdoc/>
    public IReadOnlyList<string> SeeAlso { get; } = ["devicemap", "peek", "poke"];

    /// <inheritdoc/>
    public override CommandResult Execute(ICommandContext context, string[] args)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(args);

        if (context is not IDebugContext debugContext)
        {
            return CommandResult.Error("Debug context required for this command.");
        }

        if (debugContext.Machine is not IMachine machine)
        {
            return CommandResult.Error("No machine attached.");
        }

        if (!TrySplitJson(args, out string[] positional, out bool json, out string? parseError))
        {
            return CommandResult.Error(parseError ?? this.Usage);
        }

        if (positional.Length == 0)
        {
            return CommandResult.Error("Usage: " + this.Usage);
        }

        try
        {
            return InvokeOnMachine(machine, () => ExecuteOnMachine(debugContext, machine, positional, json));
        }
        catch (ObjectDisposedException ex)
        {
            return CommandResult.Error(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return CommandResult.Error(ex.Message);
        }
        catch (ArgumentException ex)
        {
            return CommandResult.Error(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return CommandResult.Error(ex.Message);
        }
    }

    private static bool TrySplitJson(string[] args, out string[] positional, out bool json, out string? error)
    {
        json = false;
        error = null;
        var kept = new List<string>(args.Length);
        foreach (string arg in args)
        {
            if (arg.Equals("--json", StringComparison.OrdinalIgnoreCase))
            {
                json = true;
                continue;
            }

            if (arg.StartsWith('-'))
            {
                positional = [];
                error = $"Unknown option: '{arg}'.";
                return false;
            }

            kept.Add(arg);
        }

        positional = [.. kept];
        return true;
    }

    private static T InvokeOnMachine<T>(IMachine machine, Func<T> work)
    {
        if (machine.IsOnMachineThread)
        {
            return work();
        }

        T? result = default;
        ExceptionDispatchInfo? failure = null;
        using var completed = new ManualResetEventSlim(false);
        machine.Post(() =>
        {
            try
            {
                result = work();
            }
            catch (ObjectDisposedException ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            catch (InvalidOperationException ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            catch (ArgumentException ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                completed.Set();
            }
        });

        completed.Wait();
        failure?.Throw();
        if (result is null)
        {
            throw new InvalidOperationException("Serial command did not complete on the machine thread.");
        }

        return result;
    }

    private static bool TryParseSlot(string text, out int slot)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out slot) && slot is >= 1 and <= 7;

    private static bool TryParseHexByte(string text, out byte value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (text.StartsWith('$'))
        {
            return byte.TryParse(text[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return byte.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }

        return false;
    }

    private static bool TryParseLine(string text, out PocketSerialModemLine line)
    {
        if (text.Equals("dsr", StringComparison.OrdinalIgnoreCase))
        {
            line = PocketSerialModemLine.Dsr;
            return true;
        }

        if (text.Equals("dcd", StringComparison.OrdinalIgnoreCase))
        {
            line = PocketSerialModemLine.Dcd;
            return true;
        }

        if (text.Equals("cts", StringComparison.OrdinalIgnoreCase))
        {
            line = PocketSerialModemLine.Cts;
            return true;
        }

        if (text.Equals("ri", StringComparison.OrdinalIgnoreCase))
        {
            line = PocketSerialModemLine.Ri;
            return true;
        }

        line = default;
        return false;
    }

    private static bool TryParseOnOff(string text, out bool asserted)
    {
        if (text.Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            asserted = true;
            return true;
        }

        if (text.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            asserted = false;
            return true;
        }

        asserted = false;
        return false;
    }

    private static List<(int Slot, PocketSerialCard Card)> FindCards(ISlotManager slotManager)
    {
        var cards = new List<(int Slot, PocketSerialCard Card)>();
        for (int slot = 1; slot <= 7; slot++)
        {
            if (slotManager.GetCard(slot) is PocketSerialCard card)
            {
                cards.Add((slot, card));
            }
        }

        return cards;
    }

    private static bool TryResolveTargets(
        ISlotManager slotManager,
        int? slot,
        bool requireSingleWhenUnspecified,
        out List<(int Slot, PocketSerialCard Card)> targets,
        out string? error)
    {
        targets = [];
        error = null;
        List<(int Slot, PocketSerialCard Card)> cards = FindCards(slotManager);
        if (cards.Count == 0)
        {
            error = "No pocketserial card is installed.";
            return false;
        }

        if (slot is int requested)
        {
            ISlotCard? installed = slotManager.GetCard(requested);
            if (installed is not PocketSerialCard card)
            {
                error = installed is null
                    ? $"No card installed in slot {requested}."
                    : $"Card in slot {requested} is not a pocketserial card (found: {installed.DeviceType}).";
                return false;
            }

            targets = [(requested, card)];
            return true;
        }

        if (requireSingleWhenUnspecified && cards.Count > 1)
        {
            error = "Specify a slot; more than one pocketserial card is present.";
            return false;
        }

        targets = cards;
        return true;
    }

    private static SerialCardStatusPayload CaptureStatus(int slot, PocketSerialCard card)
        => new(
            slot,
            card.PeekData(),
            card.PeekStatus(),
            card.Acia.Command,
            card.Acia.Control,
            card.TransmitBaud,
            card.ReceiveBaud,
            card.Acia.DataBits,
            card.Acia.ParityMode.ToString().ToLowerInvariant(),
            card.Acia.StopBits,
            card.IrqPending,
            card.IrqSourceAsserted,
            card.PeekSw1(),
            card.PeekSw2(),
            card.Jumper,
            card.Cable,
            card.FirmwareMode,
            card.Transport.Kind,
            card.ResolvedLinePolicy,
            card.Transport is ISerialHostStatus hostStatus ? hostStatus.HostPath : null,
            card.Transport is ISerialHostStatus connectedStatus ? connectedStatus.HostConnected : null);

    private static SerialCardLinesPayload CaptureLines(int slot, PocketSerialCard card)
    {
        byte status = card.PeekStatus();
        return new SerialCardLinesPayload(
            slot,
            card.ModemDsrAsserted,
            card.ModemDcdAsserted,
            card.ModemCtsAsserted,
            card.RiAsserted,
            card.CardDsrAsserted,
            card.CardDcdAsserted,
            card.CardCtsAsserted,
            card.DsrAsserted,
            card.DcdAsserted,
            card.CtsAsserted,
            card.DtrAsserted,
            card.RtsAsserted,
            card.BreakAsserted,
            (status & Acia6551.StatusDsr) != 0,
            (status & Acia6551.StatusDcd) != 0);
    }

    private static SerialCardBuffersPayload CaptureBuffers(int slot, PocketSerialCard card)
    {
        byte[] fifo = card.SnapshotReceiveFifo();
        return new SerialCardBuffersPayload(
            slot,
            fifo.Length,
            fifo,
            card.TransmitHoldingFull,
            card.TransmitHoldingByte,
            card.TransmitShifterBusy,
            card.TransmitShifterByte,
            card.OverrunCount);
    }

    private static SerialCardTracePayload CaptureTrace(int slot, PocketSerialCard card)
    {
        PocketSerialTraceEntry[] entries = card.SnapshotTrace();
        var payload = new SerialTraceEntryPayload[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            PocketSerialTraceEntry entry = entries[i];
            payload[i] = new SerialTraceEntryPayload(entry.Cycle, entry.AddressOrLine, entry.Direction, entry.Value);
        }

        return new SerialCardTracePayload(slot, card.TraceEnabled, payload);
    }

    private static string FormatStatus(IReadOnlyList<SerialCardStatusPayload> cards)
    {
        var text = new StringBuilder();
        foreach (SerialCardStatusPayload card in cards)
        {
            text.Append(CultureInfo.InvariantCulture, $"PocketSerial slot {card.Slot}");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  Data:     ${card.Data:X2}");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  Status:   ${card.Status:X2}");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  Command:  ${card.Command:X2}");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  Control:  ${card.Control:X2}");
            text.AppendLine();
            text.Append(
                CultureInfo.InvariantCulture,
                $"  Baud:     tx {card.TransmitBaud} rx {card.ReceiveBaud}");
            text.AppendLine();
            text.Append(
                CultureInfo.InvariantCulture,
                $"  Framing:  {card.DataBits}{ParityLetter(card.Parity)}{FormatStopBits(card.StopBits)}");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  IRQ flag: {(card.IrqPending ? "set" : "clear")}");
            text.AppendLine();
            text.Append(
                CultureInfo.InvariantCulture,
                $"  IRQ source: {(card.IrqSourceAsserted ? "asserted" : "released")}");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  SW1:      ${card.Sw1:X2}");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  SW2:      ${card.Sw2:X2}");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  Jumper:   {card.Jumper}");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  Cable:    {card.Cable}");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  Firmware: {card.FirmwareMode}");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  Transport: {card.TransportKind}");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  Policy:   {card.LinePolicy}");
            text.AppendLine();
            if (!string.IsNullOrWhiteSpace(card.HostPath))
            {
                text.Append(CultureInfo.InvariantCulture, $"  Host path: {card.HostPath}");
                text.AppendLine();
            }

            if (card.HostConnected is bool connected)
            {
                text.Append(CultureInfo.InvariantCulture, $"  Host:     {(connected ? "open" : "disconnected")}");
                text.AppendLine();
            }
        }

        return text.ToString();
    }

    private static string FormatLines(IReadOnlyList<SerialCardLinesPayload> cards)
    {
        var text = new StringBuilder();
        foreach (SerialCardLinesPayload card in cards)
        {
            text.Append(CultureInfo.InvariantCulture, $"PocketSerial slot {card.Slot} lines");
            text.AppendLine();
            text.Append(
                CultureInfo.InvariantCulture,
                $"  Modem: DSR={OnOff(card.ModemDsr)} DCD={OnOff(card.ModemDcd)} CTS={OnOff(card.ModemCts)} RI={OnOff(card.ModemRi)}");
            text.AppendLine();
            text.Append(
                CultureInfo.InvariantCulture,
                $"  Card:  DSR={OnOff(card.CardDsr)} DCD={OnOff(card.CardDcd)} CTS={OnOff(card.CardCts)}");
            text.AppendLine();
            text.Append(
                CultureInfo.InvariantCulture,
                $"  6551:  DSR={OnOff(card.AciaDsr)} DCD={OnOff(card.AciaDcd)} CTS={OnOff(card.AciaCts)} DTR={OnOff(card.Dtr)} RTS={OnOff(card.Rts)} BREAK={OnOff(card.Break)}");
            text.AppendLine();
            text.Append(
                CultureInfo.InvariantCulture,
                $"  Status bits: DSR={(card.StatusDsrBit ? 1 : 0)} DCD={(card.StatusDcdBit ? 1 : 0)} (active low)");
            text.AppendLine();
        }

        return text.ToString();
    }

    private static string FormatBuffers(IReadOnlyList<SerialCardBuffersPayload> cards)
    {
        var text = new StringBuilder();
        foreach (SerialCardBuffersPayload card in cards)
        {
            text.Append(CultureInfo.InvariantCulture, $"PocketSerial slot {card.Slot} buffers");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  Receive FIFO: {card.ReceiveFifoCount}");
            text.AppendLine();
            text.Append("  ");
            text.Append(FormatHex(card.ReceiveFifo));
            text.AppendLine();
            text.Append(
                CultureInfo.InvariantCulture,
                $"  TX holding: {(card.TransmitHoldingFull ? $"full ${card.TransmitHoldingByte:X2}" : "empty")}");
            text.AppendLine();
            text.Append(
                CultureInfo.InvariantCulture,
                $"  TX shifter: {(card.TransmitShifterBusy ? $"busy ${card.TransmitShifterByte:X2}" : "idle")}");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  Overruns: {card.OverrunCount}");
            text.AppendLine();
        }

        return text.ToString();
    }

    private static string FormatTrace(IReadOnlyList<SerialCardTracePayload> cards)
    {
        var text = new StringBuilder();
        foreach (SerialCardTracePayload card in cards)
        {
            text.Append(
                CultureInfo.InvariantCulture,
                $"PocketSerial slot {card.Slot} trace: {(card.Enabled ? "on" : "off")}");
            text.AppendLine();
            text.Append(CultureInfo.InvariantCulture, $"  Records: {card.Entries.Count}");
            text.AppendLine();
            foreach (SerialTraceEntryPayload entry in card.Entries)
            {
                text.Append(
                    CultureInfo.InvariantCulture,
                    $"  {entry.Cycle} {entry.Direction} {entry.AddressOrLine} ${entry.Value:X2}");
                text.AppendLine();
            }
        }

        return text.ToString();
    }

    private static string FormatHex(IReadOnlyList<byte> bytes)
    {
        if (bytes.Count == 0)
        {
            return "(empty)";
        }

        var text = new StringBuilder(bytes.Count * 3);
        for (int i = 0; i < bytes.Count; i++)
        {
            if (i > 0)
            {
                text.Append(' ');
            }

            text.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
        }

        return text.ToString();
    }

    private static string OnOff(bool asserted) => asserted ? "on" : "off";

    private static string ParityLetter(string parity)
        => parity switch
        {
            "odd" => "O",
            "even" => "E",
            "mark" => "M",
            "space" => "S",
            _ => "N",
        };

    private static string FormatStopBits(double stopBits)
        => stopBits.ToString("0.#", CultureInfo.InvariantCulture);

    private static bool TryTakeOptionalSlot(string[] args, int start, out int? slot, out int next)
    {
        slot = null;
        next = start;
        if (start < args.Length && TryParseSlot(args[start], out int parsed))
        {
            slot = parsed;
            next = start + 1;
        }

        return true;
    }

    private CommandResult ExecuteOnMachine(
        IDebugContext debugContext,
        IMachine machine,
        string[] args,
        bool json)
    {
        ISlotManager? slotManager = machine.GetComponent<ISlotManager>();
        if (slotManager is null)
        {
            return CommandResult.Error("No slot manager available.");
        }

        string subcommand = args[0].ToLowerInvariant();
        return subcommand switch
        {
            "status" => ExecuteStatus(debugContext, slotManager, args, json),
            "lines" => ExecuteLines(debugContext, slotManager, args, json),
            "buffers" => ExecuteBuffers(debugContext, slotManager, args, json),
            "inject" => ExecuteInject(debugContext, slotManager, args, json),
            "set-line" => ExecuteSetLine(debugContext, slotManager, args, json),
            "pulse" => ExecutePulse(debugContext, slotManager, args, json),
            "release-lines" => ExecuteReleaseLines(debugContext, slotManager, args, json),
            "trace" => ExecuteTrace(debugContext, slotManager, args, json),
            _ => CommandResult.Error($"Unknown subcommand: '{args[0]}'. Usage: {this.Usage}"),
        };
    }

    private CommandResult ExecuteStatus(IDebugContext debugContext, ISlotManager slotManager, string[] args, bool json)
    {
        if (!TryParseOptionalSlotOnly(args, out int? slot, out string? error)
            || !TryResolveTargets(slotManager, slot, requireSingleWhenUnspecified: false, out var targets, out error))
        {
            return CommandResult.Error(error ?? "Usage: serial status [slot]");
        }

        var payloadCards = new SerialCardStatusPayload[targets.Count];
        for (int i = 0; i < targets.Count; i++)
        {
            payloadCards[i] = CaptureStatus(targets[i].Slot, targets[i].Card);
        }

        var payload = new SerialCommandPayload("status", Status: payloadCards);
        this.renderer.WriteSerial(debugContext.Output, payload, FormatStatus(payloadCards), json || this.renderer.JsonOutput);
        return CommandResult.Ok();
    }

    private CommandResult ExecuteLines(IDebugContext debugContext, ISlotManager slotManager, string[] args, bool json)
    {
        if (!TryParseOptionalSlotOnly(args, out int? slot, out string? error)
            || !TryResolveTargets(slotManager, slot, requireSingleWhenUnspecified: false, out var targets, out error))
        {
            return CommandResult.Error(error ?? "Usage: serial lines [slot]");
        }

        var payloadCards = new SerialCardLinesPayload[targets.Count];
        for (int i = 0; i < targets.Count; i++)
        {
            payloadCards[i] = CaptureLines(targets[i].Slot, targets[i].Card);
        }

        var payload = new SerialCommandPayload("lines", Lines: payloadCards);
        this.renderer.WriteSerial(debugContext.Output, payload, FormatLines(payloadCards), json || this.renderer.JsonOutput);
        return CommandResult.Ok();
    }

    private CommandResult ExecuteBuffers(IDebugContext debugContext, ISlotManager slotManager, string[] args, bool json)
    {
        if (!TryParseOptionalSlotOnly(args, out int? slot, out string? error)
            || !TryResolveTargets(slotManager, slot, requireSingleWhenUnspecified: false, out var targets, out error))
        {
            return CommandResult.Error(error ?? "Usage: serial buffers [slot]");
        }

        var payloadCards = new SerialCardBuffersPayload[targets.Count];
        for (int i = 0; i < targets.Count; i++)
        {
            payloadCards[i] = CaptureBuffers(targets[i].Slot, targets[i].Card);
        }

        var payload = new SerialCommandPayload("buffers", Buffers: payloadCards);
        this.renderer.WriteSerial(debugContext.Output, payload, FormatBuffers(payloadCards), json || this.renderer.JsonOutput);
        return CommandResult.Ok();
    }

    private CommandResult ExecuteInject(IDebugContext debugContext, ISlotManager slotManager, string[] args, bool json)
    {
        int? slot = null;
        int index = 1;
        if (args.Length > 2 && TryParseSlot(args[1], out int parsedSlot))
        {
            slot = parsedSlot;
            index = 2;
        }

        if (index >= args.Length)
        {
            return CommandResult.Error("Usage: serial inject [slot] <bytes>");
        }

        var bytes = new List<byte>();
        for (int i = index; i < args.Length; i++)
        {
            if (!TryParseHexByte(args[i], out byte value))
            {
                return CommandResult.Error($"Invalid byte: '{args[i]}'. Use $HH or 0xHH.");
            }

            bytes.Add(value);
        }

        if (!TryResolveTargets(slotManager, slot, requireSingleWhenUnspecified: true, out var targets, out string? error))
        {
            return CommandResult.Error(error ?? "Usage: serial inject [slot] <bytes>");
        }

        PocketSerialCard card = targets[0].Card;
        int accepted = 0;
        foreach (byte value in bytes)
        {
            if (!card.EnqueueReceivedByte(value))
            {
                break;
            }

            accepted++;
        }

        var receipt = new SerialInjectPayload(targets[0].Slot, accepted, bytes.Count - accepted, bytes);
        var payload = new SerialCommandPayload("inject", Inject: receipt);
        string text = string.Format(
            CultureInfo.InvariantCulture,
            "Injected {0} byte(s) into slot {1} receive FIFO ({2} rejected).{3}",
            receipt.Accepted,
            receipt.Slot,
            receipt.Rejected,
            Environment.NewLine);
        this.renderer.WriteSerial(debugContext.Output, payload, text, json || this.renderer.JsonOutput);
        return CommandResult.Ok();
    }

    private CommandResult ExecuteSetLine(IDebugContext debugContext, ISlotManager slotManager, string[] args, bool json)
    {
        TryTakeOptionalSlot(args, 1, out int? slot, out int index);
        if (index + 2 != args.Length
            || !TryParseLine(args[index], out PocketSerialModemLine line)
            || !TryParseOnOff(args[index + 1], out bool asserted))
        {
            return CommandResult.Error("Usage: serial set-line [slot] dsr|dcd|cts|ri on|off");
        }

        if (!TryResolveTargets(slotManager, slot, requireSingleWhenUnspecified: true, out var targets, out string? error))
        {
            return CommandResult.Error(error ?? "Usage: serial set-line [slot] dsr|dcd|cts|ri on|off");
        }

        targets[0].Card.OverrideModemLine(line, asserted);
        SerialCardLinesPayload lines = CaptureLines(targets[0].Slot, targets[0].Card);
        var receipt = new SerialLineActionPayload(
            targets[0].Slot,
            "set-line",
            args[index].ToLowerInvariant(),
            asserted,
            null,
            lines);
        var payload = new SerialCommandPayload("set-line", LineAction: receipt);
        string text = FormatLines([lines]);
        this.renderer.WriteSerial(debugContext.Output, payload, text, json || this.renderer.JsonOutput);
        return CommandResult.Ok();
    }

    private CommandResult ExecutePulse(IDebugContext debugContext, ISlotManager slotManager, string[] args, bool json)
    {
        TryTakeOptionalSlot(args, 1, out int? slot, out int index);
        if (index >= args.Length || !TryParseLine(args[index], out PocketSerialModemLine line))
        {
            return CommandResult.Error("Usage: serial pulse [slot] dsr|dcd|cts|ri [ms]");
        }

        int milliseconds = 0;
        if (index + 1 < args.Length
            && (index + 2 != args.Length
                || !int.TryParse(args[index + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out milliseconds)))
        {
            return CommandResult.Error("Usage: serial pulse [slot] dsr|dcd|cts|ri [ms]");
        }

        if (!TryResolveTargets(slotManager, slot, requireSingleWhenUnspecified: true, out var targets, out string? error))
        {
            return CommandResult.Error(error ?? "Usage: serial pulse [slot] dsr|dcd|cts|ri [ms]");
        }

        targets[0].Card.PulseModemLine(line, milliseconds);
        SerialCardLinesPayload lines = CaptureLines(targets[0].Slot, targets[0].Card);
        var receipt = new SerialLineActionPayload(
            targets[0].Slot,
            "pulse",
            args[index].ToLowerInvariant(),
            null,
            milliseconds > 0 ? milliseconds : null,
            lines);
        var payload = new SerialCommandPayload("pulse", LineAction: receipt);
        this.renderer.WriteSerial(debugContext.Output, payload, FormatLines([lines]), json || this.renderer.JsonOutput);
        return CommandResult.Ok();
    }

    private CommandResult ExecuteReleaseLines(IDebugContext debugContext, ISlotManager slotManager, string[] args, bool json)
    {
        if (!TryParseOptionalSlotOnly(args, out int? slot, out string? error)
            || !TryResolveTargets(slotManager, slot, requireSingleWhenUnspecified: true, out var targets, out error))
        {
            return CommandResult.Error(error ?? "Usage: serial release-lines [slot]");
        }

        targets[0].Card.ReleaseLineOverrides();
        SerialCardLinesPayload lines = CaptureLines(targets[0].Slot, targets[0].Card);
        var receipt = new SerialLineActionPayload(targets[0].Slot, "release-lines", null, null, null, lines);
        var payload = new SerialCommandPayload("release-lines", LineAction: receipt);
        this.renderer.WriteSerial(debugContext.Output, payload, FormatLines([lines]), json || this.renderer.JsonOutput);
        return CommandResult.Ok();
    }

    private CommandResult ExecuteTrace(IDebugContext debugContext, ISlotManager slotManager, string[] args, bool json)
    {
        TryTakeOptionalSlot(args, 1, out int? slot, out int index);
        string action = index < args.Length ? args[index].ToLowerInvariant() : "show";
        if (action is not ("on" or "off" or "show") || index + 1 < args.Length)
        {
            return CommandResult.Error("Usage: serial trace [slot] [on|off|show]");
        }

        bool mutate = action is "on" or "off";
        if (!TryResolveTargets(slotManager, slot, requireSingleWhenUnspecified: mutate, out var targets, out string? error))
        {
            return CommandResult.Error(error ?? "Usage: serial trace [slot] [on|off|show]");
        }

        if (mutate)
        {
            foreach ((int _, PocketSerialCard card) in targets)
            {
                card.SetTraceEnabled(action == "on");
            }
        }

        var payloadCards = new SerialCardTracePayload[targets.Count];
        for (int i = 0; i < targets.Count; i++)
        {
            payloadCards[i] = CaptureTrace(targets[i].Slot, targets[i].Card);
        }

        var payload = new SerialCommandPayload("trace", Trace: payloadCards);
        this.renderer.WriteSerial(debugContext.Output, payload, FormatTrace(payloadCards), json || this.renderer.JsonOutput);
        return CommandResult.Ok();
    }

    private bool TryParseOptionalSlotOnly(string[] args, out int? slot, out string? error)
    {
        slot = null;
        error = null;
        if (args.Length == 1)
        {
            return true;
        }

        if (args.Length == 2 && TryParseSlot(args[1], out int parsed))
        {
            slot = parsed;
            return true;
        }

        error = "Usage: " + this.Usage;
        return false;
    }
}