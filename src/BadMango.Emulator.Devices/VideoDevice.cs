// <copyright file="VideoDevice.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;

using Interfaces;
using Serilog;

/// <summary>
/// Video device handling video mode soft switches ($C050-$C057), annunciators ($C058-$C05F),
/// and status reads ($C019-$C01D, $C01F).
/// </summary>
/// <remarks>
/// <para>
/// The Apple IIe video controller supports multiple display modes controlled
/// through soft switches:
/// </para>
/// <list type="bullet">
/// <item><description>$C050: TXTCLR - Graphics mode</description></item>
/// <item><description>$C051: TXTSET - Text mode</description></item>
/// <item><description>$C052: MIXCLR - Full screen</description></item>
/// <item><description>$C053: MIXSET - Mixed mode (4 lines of text)</description></item>
/// <item><description>$C054: LOWSCR - Page 1</description></item>
/// <item><description>$C055: HISCR - Page 2</description></item>
/// <item><description>$C056: LORES - Lo-res mode</description></item>
/// <item><description>$C057: HIRES - Hi-res mode</description></item>
/// <item><description>$C058-$C05F: Annunciator outputs (0-3 off/on)</description></item>
/// </list>
/// <para>
/// Additionally, status read registers are provided at $C019-$C01D and $C01F:
/// </para>
/// <list type="bullet">
/// <item><description>$C019: RDVBL - Vertical blanking status (bit 7 = 0 during VBL)</description></item>
/// <item><description>$C01A: RDTEXT - Text mode status</description></item>
/// <item><description>$C01B: RDMIXED - Mixed mode status</description></item>
/// <item><description>$C01C: RDPAGE2 - Page 2 status</description></item>
/// <item><description>$C01D: RDHIRES - Hi-res mode status</description></item>
/// <item><description>$C01F: RD80COL - 80-column mode status</description></item>
/// </list>
/// <para>
/// Note: ALTCHAR ($C00E/$C00F/$C01E) is handled by <see cref="CharacterDevice"/>.
/// </para>
/// <para>
/// When an <see cref="AuxiliaryMemoryController"/> is present it owns $C054-$C057 and
/// notifies this device through <see cref="IDisplaySwitchReceiver"/>. This device owns
/// those switches when the controller is absent.
/// </para>
/// </remarks>
[DeviceType("video")]
public sealed class VideoDevice :
    IVideoDevice,
    IDisplaySwitchReceiver,
    ISoftSwitchProvider,
    IResetReceiver,
    ICycleStampedDisplaySwitchLog,
    IFloatingBusSource,
    ICaptureSource<Pocket2CapturedState>
{
    /// <summary>
    /// Cycles per video frame for NTSC timing (~60 Hz).
    /// </summary>
    /// <remarks>
    /// At 1.023 MHz CPU clock, one frame yields approximately 60.05 frames per second.
    /// The count is <see cref="ScannerAddress.LinesPerFrame"/> lines times
    /// <see cref="ScannerAddress.CyclesPerLine"/> cycles.
    /// </remarks>
    public const ulong CyclesPerFrame = (ulong)ScannerAddress.LinesPerFrame * ScannerAddress.CyclesPerLine;

    /// <summary>
    /// Duration of vertical blanking in cycles.
    /// </summary>
    /// <remarks>
    /// <see cref="ScannerAddress.VBlankLines"/> lines times <see cref="ScannerAddress.CyclesPerLine"/>.
    /// </remarks>
    public const ulong VBlankDurationCycles = (ulong)ScannerAddress.VBlankLines * ScannerAddress.CyclesPerLine;

    /// <summary>
    /// Capacity of each frame slot's switch-log event array.
    /// </summary>
    internal const int SwitchLogCapacity = 4096;

    /// <summary>
    /// Bits of <see cref="readySwitchLogSlotIndex"/> that store the slot index.
    /// Higher bits are the fresh flag and, later, recorder spare slots.
    /// </summary>
    internal const int SwitchLogSlotIndexMask = 3;

    /// <summary>
    /// Fresh flag stored with the ready slot index. The producer sets it; the consumer clears it.
    /// </summary>
    internal const int SwitchLogSlotFreshBit = 4;

    private const byte StatusBitSet = 0x80;
    private const byte StatusBitClear = 0x00;
    private const ushort TextPage1Base = 0x0400;
    private const ushort TextPage1Last = 0x07FF;
    private const ushort HiResPage1Base = 0x2000;
    private const ushort HiResPage1Last = 0x3FFF;
    private const long SwitchLogOverflowLogIntervalMilliseconds = 5000;
    private const int NoSideEffectsSourceId = 0;

    private readonly DisplaySwitchLogSlot[] switchLogSlots =
    [
        new(SwitchLogCapacity),
        new(SwitchLogCapacity),
        new(SwitchLogCapacity),
    ];

    private readonly DisplaySwitchLogSlot requestedCaptureLogScratch = new(SwitchLogCapacity);

    private readonly bool[] annunciators = new bool[4];
    private readonly Func<long> overflowClock;
    private ILogger logger = Serilog.Core.Logger.None;
    private IMemoryBus? memoryBus;
    private IScheduler? scheduler;
    private ReadOnlyMemory<byte> mainRam = ReadOnlyMemory<byte>.Empty;
    private IExtended80ColumnDevice? extended80ColumnDevice;
    private ICharacterDevice? characterDevice;
    private EventHandle vblankEventHandle;
    private EventHandle vblankEndEventHandle;
    private bool vblankStartScheduled;
    private bool vblankEndScheduled;
    private Core.Cycle vblankStartDue;
    private Core.Cycle vblankEndDue;
    private bool textMode = true;
    private bool mixedMode;
    private bool page2;
    private bool hiresMode;
    private bool col80Mode;
    private bool doubleHiResMode;
    private bool verticalBlanking;
    private long switchLogOverflows;
    private long captureErrors;
    private long subscriberErrors;
    private long switchEvents;
    private long nextOverflowSummaryAt = long.MinValue;
    private long suppressedOverflowsSinceSummary;

    /// <summary>
    /// VBlank-start cycle for the current frame window.
    /// </summary>
    /// <remarks>
    /// Negative until the first real VBlank. Power-on leaves the scanner on the top displayed
    /// line, and <see cref="ScheduleNextVBlank"/> arms that VBlank
    /// <see cref="ScannerAddress.DisplayLines"/> later, so the origin sits
    /// <see cref="VBlankDurationCycles"/> before <see cref="IEventContext.Now"/>.
    /// </remarks>
    private long frameStartCycle;
    private ulong nextCaptureSequence;
    private bool flashOn;
    private int flashCaptureCounter;
    private long capturedGlyphVersion = long.MinValue;
    private long glyphCopyCount;
    private int glyphSourceSlotIndex;
    private int backSwitchLogSlotIndex;
    private int frontSwitchLogSlotIndex = 2;
    private int readySwitchLogSlotIndex = 1;
    private bool frontSlotHeld;
    private DisplaySwitchState currentSwitches = DisplaySwitchState.Default;
    private Action<ulong>[] capturePublishedHandlers = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoDevice"/> class.
    /// </summary>
    public VideoDevice()
        : this(static () => Environment.TickCount64)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoDevice"/> class.
    /// </summary>
    /// <param name="clock">Millisecond clock used to rate-limit switch-log overflow reports.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="clock"/> is <see langword="null"/>.</exception>
    internal VideoDevice(Func<long> clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        overflowClock = clock;
    }

    /// <inheritdoc />
    public event Action<VideoMode>? ModeChanged;

    /// <summary>
    /// Event raised when vertical blanking begins, signaling the video window to refresh.
    /// </summary>
    public event Action? VBlankOccurred;

    /// <summary>
    /// Raised after a VBlank capture slot is published.
    /// </summary>
    /// <remarks>
    /// Handlers are stored in an immutable array so dispatch allocates nothing and does not call
    /// <see cref="Delegate.GetInvocationList"/>. Each handler runs in its own try/catch.
    /// </remarks>
    internal event Action<ulong>? CapturePublished
    {
        add
        {
            if (value is null)
            {
                return;
            }

            Action<ulong>[] snapshot;
            Action<ulong>[] updated;
            do
            {
                snapshot = Volatile.Read(ref capturePublishedHandlers);
                updated = new Action<ulong>[snapshot.Length + 1];
                snapshot.CopyTo(updated, 0);
                updated[^1] = value;
            }
            while (Interlocked.CompareExchange(ref capturePublishedHandlers, updated, snapshot) != snapshot);
        }

        remove
        {
            if (value is null)
            {
                return;
            }

            Action<ulong>[] snapshot;
            Action<ulong>[] updated;
            do
            {
                snapshot = Volatile.Read(ref capturePublishedHandlers);
                int index = Array.IndexOf(snapshot, value);
                if (index < 0)
                {
                    return;
                }

                updated = new Action<ulong>[snapshot.Length - 1];
                if (index > 0)
                {
                    Array.Copy(snapshot, updated, index);
                }

                int tail = snapshot.Length - index - 1;
                if (tail > 0)
                {
                    Array.Copy(snapshot, index + 1, updated, index, tail);
                }
            }
            while (Interlocked.CompareExchange(ref capturePublishedHandlers, updated, snapshot) != snapshot);
        }
    }

    /// <inheritdoc />
    public string Name => "Video Device";

    /// <inheritdoc />
    public string DeviceType => "Video";

    /// <inheritdoc />
    public PeripheralKind Kind => PeripheralKind.Motherboard;

    /// <inheritdoc />
    public VideoMode CurrentMode => ComputeCurrentMode();

    /// <inheritdoc />
    public bool IsTextMode => textMode;

    /// <inheritdoc />
    public bool IsMixedMode => mixedMode;

    /// <inheritdoc />
    public bool IsPage2 => page2;

    /// <inheritdoc />
    public bool IsHiRes => hiresMode;

    /// <inheritdoc />
    public bool Is80Column => col80Mode;

    /// <inheritdoc />
    public bool IsDoubleHiRes => doubleHiResMode;

    /// <inheritdoc />
    ulong ICaptureSource<Pocket2CapturedState>.PublishedSequence { get => nextCaptureSequence; }

    /// <inheritdoc />
    long ICaptureSource<Pocket2CapturedState>.SwitchEvents { get => GetSwitchEvents(); }

    /// <inheritdoc />
    long ICaptureSource<Pocket2CapturedState>.SwitchLogOverflows { get => GetSwitchLogOverflows(); }

    /// <inheritdoc />
    long ICaptureSource<Pocket2CapturedState>.CaptureErrors { get => GetCaptureErrors(); }

    /// <inheritdoc />
    long ICaptureSource<Pocket2CapturedState>.CaptureSubscriberErrors { get => GetSubscriberErrors(); }

    /// <summary>
    /// Gets or sets a value indicating whether vertical blanking is in progress.
    /// </summary>
    /// <remarks>
    /// This is typically updated by the video timing subsystem.
    /// Reading $C019 returns bit 7 = 0 when VBL is active (inverted from other status reads).
    /// </remarks>
    public bool IsVerticalBlanking
    {
        get => verticalBlanking;
        set => verticalBlanking = value;
    }

    /// <inheritdoc />
    public IReadOnlyList<bool> Annunciators => annunciators;

    /// <inheritdoc />
    public string ProviderName => "Video";

    /// <inheritdoc />
    /// <remarks>
    /// <see cref="frameStartCycle"/> is the VBlank-start cycle, so cycle 0 of the frame is the
    /// first blanking line. <see cref="ScannerAddress.Compute"/> treats vertical 0 as the top
    /// displayed line, <see cref="ScannerAddress.DisplayLines"/> later. A cycle before the
    /// recorded origin is folded by <see cref="CyclesPerFrame"/> so the phase stays continuous;
    /// it is not forced onto line 0.
    /// </remarks>
    public byte ReadFloatingBus(ulong cycle)
    {
        int cycleInCurrentFrame = CyclesIntoFrame(cycle);
        int cycleLine = cycleInCurrentFrame / ScannerAddress.CyclesPerLine;
        int horizontal = cycleInCurrentFrame % ScannerAddress.CyclesPerLine;
        int vertical = (cycleLine + ScannerAddress.DisplayLines) % ScannerAddress.LinesPerFrame;
        ushort address = ScannerAddress.Compute(vertical, horizontal, currentSwitches);
        return ReadFloatingBusAddress(address);
    }

    /// <inheritdoc />
    public void Initialize(IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        scheduler = context.Scheduler;
        memoryBus = context.Bus;
        IMainMemoryProvider? mainMemoryProvider = context.GetComponent<IMainMemoryProvider>();
        mainRam = mainMemoryProvider?.MainRam ?? ReadOnlyMemory<byte>.Empty;
        ILogger providedLogger = context.GetComponent<MachineLogger>()?.Logger ?? Serilog.Core.Logger.None;
        logger = providedLogger.ForContext<VideoDevice>();
        long now = scheduler is null ? 0L : (long)(ulong)scheduler.Now;
        frameStartCycle = now - (long)VBlankDurationCycles;

        // Get the Extended 80-Column Device if present, to synchronize PAGE2/HIRES state
        extended80ColumnDevice = context.GetComponent<IExtended80ColumnDevice>();
        characterDevice = context.GetComponent<ICharacterDevice>();
        InitializeSwitchLogSlots(currentSwitches);

        ScheduleNextVBlank();
    }

    /// <inheritdoc />
    public void RegisterHandlers(IOPageDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);

        // Status reads ($C019-$C01D, $C01F) - read-only
        dispatcher.RegisterRead(0x19, ReadVblStatus);       // RDVBL
        dispatcher.RegisterRead(0x1A, ReadTextStatus);      // RDTEXT
        dispatcher.RegisterRead(0x1B, ReadMixedStatus);     // RDMIXED
        dispatcher.RegisterRead(0x1C, ReadPage2Status);     // RDPAGE2
        dispatcher.RegisterRead(0x1D, ReadHiResStatus);     // RDHIRES

        // Note: $C01E (RDALTCHAR) is handled by CharacterDevice
        dispatcher.RegisterRead(0x1F, Read80ColStatus);     // RD80COL

        // Video mode switches
        dispatcher.Register(0x50, SetGraphicsRead, SetGraphicsWrite);   // TXTCLR
        dispatcher.Register(0x51, SetTextRead, SetTextWrite);           // TXTSET
        dispatcher.Register(0x52, ClearMixedRead, ClearMixedWrite);     // MIXCLR
        dispatcher.Register(0x53, SetMixedRead, SetMixedWrite);         // MIXSET
        dispatcher.Register(0x54, ClearPage2Read, ClearPage2Write);     // PAGE1
        dispatcher.Register(0x55, SetPage2Read, SetPage2Write);         // PAGE2
        dispatcher.Register(0x56, ClearHiResRead, ClearHiResWrite);     // LORES
        dispatcher.Register(0x57, SetHiResRead, SetHiResWrite);         // HIRES

        // When AuxiliaryMemoryController is present, MachineBuilder re-registers
        // $C054-$C057 on that controller after every motherboard device. The controller
        // then calls IDisplaySwitchReceiver.SetPage2 and SetHiRes on this device.

        // Annunciators ($C058-$C05F)
        for (byte i = 0; i < 8; i++)
        {
            byte offset = (byte)(0x58 + i);
            byte annIndex = (byte)(i / 2);
            bool setValue = (i & 1) != 0;
            dispatcher.Register(
                offset,
                (o, in ctx) => HandleAnnunciatorRead(annIndex, setValue, in ctx),
                (o, v, in ctx) => HandleAnnunciatorWrite(annIndex, setValue, in ctx));
        }
    }

    /// <inheritdoc />
    public void Reset()
    {
        // Cancel any pending VBlank events
        CancelVBlankEvents();

        ulong cycle = scheduler is null ? 0ul : (ulong)scheduler.Now;

        SetDisplaySwitchState(ref textMode, true, DisplaySwitch.Text, cycle);
        SetDisplaySwitchState(ref mixedMode, false, DisplaySwitch.Mixed, cycle);
        SetDisplaySwitchState(ref page2, false, DisplaySwitch.Page2, cycle);
        SetDisplaySwitchState(ref hiresMode, false, DisplaySwitch.HiRes, cycle);
        col80Mode = false;
        doubleHiResMode = false;
        verticalBlanking = false;
        SetAnnunciatorResetState(cycle);

        // Reschedule VBlank events
        ScheduleNextVBlank();

        OnModeChanged();
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// The video soft switches live in the IOU, which is wired to RESET'. Sather,
    /// <i>Understanding the Apple IIe</i>, Table 7.1 (p. 7-5), "condition after RESET'":
    /// 80STORE, 80COL, ALTCHRSET, PAGE2, HIRES and AN0–AN3 are reset off; TEXT and MIXED are
    /// "NA" (not affected — the IOU only initializes them at power-up). 80STORE and ALTCHRSET are
    /// held by the 80-column and character devices; this device resets PAGE2, HIRES, 80COL and
    /// the annunciators, and leaves TEXT and MIXED as they were.
    /// </para>
    /// <para>
    /// The video timing is not reset by RESET'. The machine flushes the scheduler when RESET is
    /// asserted, which removes the pending VBlank edge, so the next edge is re-armed here at its
    /// original cycle, keeping the frame phase (and <c>RDVBL</c>) intact.
    /// </para>
    /// </remarks>
    public void OnResetAsserted(Core.Cycle cycle)
    {
        bool wasStartScheduled = vblankStartScheduled;
        bool wasEndScheduled = vblankEndScheduled;

        // The flush already dropped these events; forget the handles rather than cancel them.
        vblankStartScheduled = false;
        vblankEndScheduled = false;

        if (scheduler != null)
        {
            if (wasEndScheduled)
            {
                ScheduleVBlankEnd(vblankEndDue);
            }
            else if (wasStartScheduled)
            {
                ScheduleVBlankStart(vblankStartDue);
            }
        }

        ulong resetCycle = (ulong)cycle;
        SetDisplaySwitchState(ref page2, false, DisplaySwitch.Page2, resetCycle);
        SetDisplaySwitchState(ref hiresMode, false, DisplaySwitch.HiRes, resetCycle);
        col80Mode = false;
        SetAnnunciatorResetState(resetCycle);

        OnModeChanged();
    }

    /// <inheritdoc />
    public void OnResetReleased(Core.Cycle cycle)
    {
    }

    /// <summary>
    /// Sets the 80-column mode state (typically controlled by 80-column card).
    /// </summary>
    /// <param name="enabled">Whether 80-column mode is enabled.</param>
    public void Set80ColumnMode(bool enabled)
    {
        if (col80Mode != enabled)
        {
            col80Mode = enabled;
            OnModeChanged();
        }
    }

    /// <summary>
    /// Sets the double hi-res mode state.
    /// </summary>
    /// <param name="enabled">Whether double hi-res mode is enabled.</param>
    public void SetDoubleHiResMode(bool enabled)
    {
        if (doubleHiResMode != enabled)
        {
            doubleHiResMode = enabled;
            OnModeChanged();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<SoftSwitchState> GetSoftSwitchStates()
    {
        return
        [

            // Status reads ($C019-$C01D, $C01F)
            new("RDVBL", 0xC019, !verticalBlanking, "Vertical blanking (inverted: ON when NOT in VBL)"),
            new("RDTEXT", 0xC01A, textMode, "Text mode enabled"),
            new("RDMIXED", 0xC01B, mixedMode, "Mixed mode enabled"),
            new("RDPAGE2", 0xC01C, page2, "Page 2 selected"),
            new("RDHIRES", 0xC01D, hiresMode, "Hi-res mode enabled"),
            new("RD80COL", 0xC01F, col80Mode, "80-column mode enabled"),

            // Mode switches ($C050-$C057)
            new("TXTCLR", 0xC050, !textMode, "Graphics mode (text mode off)"),
            new("TXTSET", 0xC051, textMode, "Text mode"),
            new("MIXCLR", 0xC052, !mixedMode, "Full screen (mixed mode off)"),
            new("MIXSET", 0xC053, mixedMode, "Mixed mode (4 lines text at bottom)"),
            new("LOWSCR", 0xC054, !page2, "Page 1 selected"),
            new("HISCR", 0xC055, page2, "Page 2 selected"),
            new("LORES", 0xC056, !hiresMode, "Lo-res graphics mode"),
            new("HIRES", 0xC057, hiresMode, "Hi-res graphics mode"),

            // Annunciators ($C058-$C05F)
            new("AN0OFF", 0xC058, !annunciators[0], "Annunciator 0 off"),
            new("AN0ON", 0xC059, annunciators[0], "Annunciator 0 on"),
            new("AN1OFF", 0xC05A, !annunciators[1], "Annunciator 1 off"),
            new("AN1ON", 0xC05B, annunciators[1], "Annunciator 1 on"),
            new("AN2OFF", 0xC05C, !annunciators[2], "Annunciator 2 off"),
            new("AN2ON", 0xC05D, annunciators[2], "Annunciator 2 on"),
            new("AN3OFF", 0xC05E, !annunciators[3], "Annunciator 3 off"),
            new("AN3ON", 0xC05F, annunciators[3], "Annunciator 3 on"),

            // Additional mode controls
            new("80COL", 0xC00D, col80Mode, "80-column display mode"),
            new("DHIRES", 0xC05E, doubleHiResMode, "Double hi-res mode"),
        ];
    }

    /// <inheritdoc />
    public void SetPage2(bool selected)
    {
        if (page2 != selected)
        {
            page2 = selected;
            Record(DisplaySwitch.Page2, selected);

            // Notify Extended 80-Column Device for memory banking
            extended80ColumnDevice?.SetPage2(selected);

            OnModeChanged();
        }
    }

    /// <inheritdoc />
    public void SetHiRes(bool enabled)
    {
        if (hiresMode != enabled)
        {
            hiresMode = enabled;
            Record(DisplaySwitch.HiRes, enabled);

            // Notify Extended 80-Column Device for memory banking
            extended80ColumnDevice?.SetHiRes(enabled);

            OnModeChanged();
        }
    }

    /// <inheritdoc />
    public void Record(DisplaySwitch which, bool value)
    {
        ulong cycle = scheduler is null ? 0ul : (ulong)scheduler.Now;
        RecordAt(which, value, cycle);
    }

    /// <inheritdoc />
    public void RecordAt(DisplaySwitch which, bool value, ulong cycle)
    {
        currentSwitches = currentSwitches.With(which, value);

        DisplaySwitchLogSlot slot = GetBackSwitchLogSlot();
        if (slot.Count < slot.Events.Length)
        {
            slot.Events[slot.Count] = new DisplaySwitchEvent(GetCycleInFrame(cycle), which, value);
            slot.Count++;
            Volatile.Write(ref switchEvents, switchEvents + 1);
            return;
        }

        if (slot.LogOverflowed)
        {
            return;
        }

        slot.LogOverflowed = true;
        uint cycleInFrame = GetCycleInFrame(cycle);
        slot.FirstDroppedCycleInFrame = cycleInFrame;
        NoteSwitchLogOverflow(cycleInFrame);
    }

    /// <inheritdoc />
    void ICaptureSource<Pocket2CapturedState>.SubscribeCapturePublished(Action<ulong> handler) =>
        CapturePublished += handler;

    /// <inheritdoc />
    void ICaptureSource<Pocket2CapturedState>.UnsubscribeCapturePublished(Action<ulong> handler) =>
        CapturePublished -= handler;

    /// <inheritdoc />
    void ICaptureSource<Pocket2CapturedState>.CaptureAndPublishRequested() => CaptureAndPublishRequested();

    /// <inheritdoc />
    bool ICaptureSource<Pocket2CapturedState>.TryConsumeFront(out CapturedFrame<Pocket2CapturedState> frame)
    {
        int observed = Volatile.Read(ref readySwitchLogSlotIndex);
        if (frontSlotHeld && (observed & SwitchLogSlotFreshBit) == 0)
        {
            frame = switchLogSlots[frontSwitchLogSlotIndex].CapturedFrame;
            return frame.Sequence != 0;
        }

        int previous = Interlocked.Exchange(ref readySwitchLogSlotIndex, frontSwitchLogSlotIndex);
        frontSwitchLogSlotIndex = previous & SwitchLogSlotIndexMask;
        frontSlotHeld = true;
        DisplaySwitchLogSlot slot = switchLogSlots[frontSwitchLogSlotIndex];
        slot.CapturedFrame.Refresh(
            slot.Sequence,
            slot.Cycle,
            0,
            slot.Count,
            slot.LogOverflowed,
            slot.EndSwitches,
            slot.FirstDroppedCycleInFrame);
        frame = slot.CapturedFrame;
        return frame.Sequence != 0;
    }

    /// <summary>
    /// Gets the back slot the emulator thread writes switch events into.
    /// </summary>
    /// <returns>The mutable back slot for this machine's switch log.</returns>
    internal DisplaySwitchLogSlot GetBackSwitchLogSlot() => switchLogSlots[backSwitchLogSlotIndex];

    /// <summary>
    /// Gets the currently published ready slot. The fresh flag is masked off the index.
    /// </summary>
    /// <returns>The slot published by the latest capture.</returns>
    internal DisplaySwitchLogSlot GetReadySwitchLogSlot() =>
        switchLogSlots[Volatile.Read(ref readySwitchLogSlotIndex) & SwitchLogSlotIndexMask];

    /// <summary>
    /// Gets the raw ready-slot word, including the fresh flag.
    /// </summary>
    /// <returns>The value stored by the latest producer or consumer exchange.</returns>
    internal int GetReadySwitchLogSlotWord() => Volatile.Read(ref readySwitchLogSlotIndex);

    /// <summary>
    /// Gets a value indicating whether the consumer currently owns <see cref="GetFrontSwitchLogSlot"/>.
    /// </summary>
    /// <returns><see langword="true"/> after the first consume, including a consume before any publish.</returns>
    internal bool FrontSlotIsHeld() => frontSlotHeld;

    /// <summary>
    /// Gets the front slot. Meaningful once <see cref="FrontSlotIsHeld"/> is <see langword="true"/>.
    /// </summary>
    /// <returns>The slot the consumer last took.</returns>
    internal DisplaySwitchLogSlot GetFrontSwitchLogSlot() => switchLogSlots[frontSwitchLogSlotIndex];

    /// <summary>
    /// Gets the frame window start cycle used for <see cref="DisplaySwitchEvent.CycleInFrame"/>.
    /// </summary>
    /// <returns>
    /// The current frame window start cycle. Negative when that VBlank is still before cycle 0.
    /// </returns>
    internal long GetFrameStartCycle() => frameStartCycle;

    /// <summary>
    /// Gets the number of frame-window switch-log overflows.
    /// </summary>
    /// <returns>The count of overflowed frame logs.</returns>
    internal long GetSwitchLogOverflows() => Volatile.Read(ref switchLogOverflows);

    /// <summary>
    /// Gets the number of capture errors.
    /// </summary>
    /// <returns>The count of failed capture attempts.</returns>
    internal long GetCaptureErrors() => Volatile.Read(ref captureErrors);

    /// <summary>
    /// Gets the number of capture-subscriber failures.
    /// </summary>
    /// <returns>The count of subscribers that threw after a successful publish.</returns>
    internal long GetSubscriberErrors() => Volatile.Read(ref subscriberErrors);

    /// <summary>
    /// Gets the number of switch events appended to the log.
    /// </summary>
    /// <returns>The number of successfully appended switch events.</returns>
    internal long GetSwitchEvents() => Volatile.Read(ref switchEvents);

    /// <summary>
    /// Gets how many times capture copied the effective glyph table from the character device.
    /// </summary>
    /// <returns>The glyph-copy counter. A capture with an unchanged <c>GlyphVersion</c> does not increment it.</returns>
    internal long GetGlyphCopyCount() => Volatile.Read(ref glyphCopyCount);

    /// <summary>
    /// Gets how many handlers are currently subscribed to capture publication.
    /// </summary>
    /// <returns>The subscriber count. The hub is the subscriber while it is alive.</returns>
    internal int GetCapturePublishedSubscriberCount() => Volatile.Read(ref capturePublishedHandlers).Length;

    /// <summary>
    /// Captures, publishes, and notifies subscribers for tests without scheduler interaction.
    /// </summary>
    /// <param name="captureCycle">The cycle to stamp on the capture.</param>
    internal void CaptureAndPublishForTest(ulong captureCycle)
    {
        NotifyCapturePublished(CaptureAndPublish(captureCycle));
    }

    /// <summary>
    /// Captures and publishes at <see cref="IScheduler.Now"/> without advancing flash.
    /// </summary>
    /// <remarks>
    /// A successful publish raises <see cref="CapturePublished"/> once. A failed capture
    /// counts capture errors, leaves the previous ready slot published, and
    /// raises no notification. The VBlank frame-window origin is left unchanged, and the
    /// current frame's switch history stays on the back slot so later records append to it.
    /// </remarks>
    internal void CaptureAndPublishRequested()
    {
        ulong captureCycle = scheduler is null ? 0UL : (ulong)scheduler.Now;
        ulong publishedSequence = 0;
        try
        {
            publishedSequence = CaptureAndPublishWithoutFlash(captureCycle);
        }
        catch (Exception ex) when (!IsCriticalException(ex))
        {
            Interlocked.Increment(ref captureErrors);
            logger.Error(ex, "Video requested capture failed at cycle {CaptureCycle}.", captureCycle);
        }

        if (publishedSequence != 0)
        {
            NotifyCapturePublished(publishedSequence);
        }
    }

    /// <summary>
    /// Counts one frame-window overflow and logs it at most once every five seconds.
    /// The first report includes the cycle and slot. Later reports are a count summary.
    /// </summary>
    /// <param name="cycleInFrame">The cycle within the frame window where the log filled.</param>
    private void NoteSwitchLogOverflow(uint cycleInFrame)
    {
        long total = Interlocked.Increment(ref switchLogOverflows);
        long now = overflowClock();
        if (nextOverflowSummaryAt == long.MinValue)
        {
            nextOverflowSummaryAt = now + SwitchLogOverflowLogIntervalMilliseconds;
            logger.Error(
                "Display switch log overflowed at cycle {CycleInFrame} in slot {SlotIndex} ({SwitchLogOverflows} total).",
                cycleInFrame,
                backSwitchLogSlotIndex,
                total);
            return;
        }

        suppressedOverflowsSinceSummary++;
        if (now < nextOverflowSummaryAt)
        {
            return;
        }

        logger.Error(
            "Display switch log overflowed {SuppressedCount} more times since the last report ({SwitchLogOverflows} total).",
            suppressedOverflowsSinceSummary,
            total);
        suppressedOverflowsSinceSummary = 0;
        nextOverflowSummaryAt = now + SwitchLogOverflowLogIntervalMilliseconds;
    }

    private byte ReadFloatingBusAddress(ushort address)
    {
        // The scanner reads physical display RAM. A bus read would follow the CPU map and can
        // land in the Language Card or another overlay, so there is no mapped-bus fallback.
        IExtended80ColumnDevice? auxDevice = extended80ColumnDevice;
        if (auxDevice is not null && ReadsAuxiliaryDisplay(address))
        {
            Span<byte> auxRam = auxDevice.AuxiliaryRam;
            return address < auxRam.Length ? auxRam[address] : FloatingBus.DefaultValue;
        }

        return mainRam.Length > address ? mainRam.Span[address] : FloatingBus.DefaultValue;
    }

    /// <summary>
    /// Selects auxiliary display memory when 80STORE and PAGE2 do.
    /// </summary>
    /// <param name="address">The scanner address.</param>
    /// <returns><see langword="true"/> when the fetch comes from auxiliary RAM.</returns>
    /// <remarks>
    /// Sather, <i>Understanding the Apple IIe</i>, chapters 5 and 7: with 80STORE off, PAGE2
    /// selects the display page and the scanner reads main RAM. With 80STORE on, PAGE2 no longer
    /// selects the page (<see cref="ScannerAddress.Compute"/> stays on page 1) and instead
    /// selects auxiliary RAM for text page 1 (<c>$0400</c>–<c>$07FF</c>). HIRES extends that
    /// selection to hi-res page 1 (<c>$2000</c>–<c>$3FFF</c>). HIRES off leaves <c>$2000</c> on
    /// main RAM.
    /// </remarks>
    private bool ReadsAuxiliaryDisplay(ushort address)
    {
        if (!currentSwitches[DisplaySwitch.Store80] || !currentSwitches[DisplaySwitch.Page2])
        {
            return false;
        }

        bool textPage = address is >= TextPage1Base and <= TextPage1Last;
        bool hiresPage = currentSwitches[DisplaySwitch.HiRes] && address is >= HiResPage1Base and <= HiResPage1Last;
        return textPage || hiresPage;
    }

    private byte SetGraphicsRead(byte offset, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetTextModeInternal(false);
        }

        return ReadFloatingBus(context.Cycle);
    }

    private void SetGraphicsWrite(byte offset, byte value, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetTextModeInternal(false);
        }
    }

    private byte SetTextRead(byte offset, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetTextModeInternal(true);
        }

        return ReadFloatingBus(context.Cycle);
    }

    private void SetTextWrite(byte offset, byte value, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetTextModeInternal(true);
        }
    }

    private byte ClearMixedRead(byte offset, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetMixedModeInternal(false);
        }

        return ReadFloatingBus(context.Cycle);
    }

    private void ClearMixedWrite(byte offset, byte value, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetMixedModeInternal(false);
        }
    }

    private byte SetMixedRead(byte offset, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetMixedModeInternal(true);
        }

        return ReadFloatingBus(context.Cycle);
    }

    private void SetMixedWrite(byte offset, byte value, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetMixedModeInternal(true);
        }
    }

    private byte ClearPage2Read(byte offset, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetPage2(false);
        }

        return ReadFloatingBus(context.Cycle);
    }

    private void ClearPage2Write(byte offset, byte value, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetPage2(false);
        }
    }

    private byte SetPage2Read(byte offset, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetPage2(true);
        }

        return ReadFloatingBus(context.Cycle);
    }

    private void SetPage2Write(byte offset, byte value, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetPage2(true);
        }
    }

    private byte ClearHiResRead(byte offset, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetHiRes(false);
        }

        return ReadFloatingBus(context.Cycle);
    }

    private void ClearHiResWrite(byte offset, byte value, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetHiRes(false);
        }
    }

    private byte SetHiResRead(byte offset, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetHiRes(true);
        }

        return ReadFloatingBus(context.Cycle);
    }

    private void SetHiResWrite(byte offset, byte value, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetHiRes(true);
        }
    }

    private byte HandleAnnunciatorRead(byte annIndex, bool setValue, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetAnnunciator(annIndex, setValue);
        }

        return ReadFloatingBus(context.Cycle);
    }

    private void HandleAnnunciatorWrite(byte annIndex, bool setValue, in BusAccess context)
    {
        if (!context.IsSideEffectFree)
        {
            SetAnnunciator(annIndex, setValue);
        }
    }

    /// <summary>
    /// Reads vertical blanking status ($C019).
    /// </summary>
    /// <remarks>
    /// Unlike other status flags, RDVBL returns bit 7 = 0 during vertical blanking
    /// and bit 7 = 1 when NOT in vertical blanking. This is inverted from the
    /// convention used by other status reads.
    /// </remarks>
    private byte ReadVblStatus(byte offset, in BusAccess context)
    {
        // Note: RDVBL is inverted - bit 7 = 0 during VBL, bit 7 = 1 when NOT in VBL
        return verticalBlanking ? StatusBitClear : StatusBitSet;
    }

    /// <summary>
    /// Reads text mode status ($C01A).
    /// </summary>
    private byte ReadTextStatus(byte offset, in BusAccess context)
    {
        return textMode ? StatusBitSet : StatusBitClear;
    }

    /// <summary>
    /// Reads mixed mode status ($C01B).
    /// </summary>
    private byte ReadMixedStatus(byte offset, in BusAccess context)
    {
        return mixedMode ? StatusBitSet : StatusBitClear;
    }

    /// <summary>
    /// Reads page 2 status ($C01C).
    /// </summary>
    private byte ReadPage2Status(byte offset, in BusAccess context)
    {
        return page2 ? StatusBitSet : StatusBitClear;
    }

    /// <summary>
    /// Reads hi-res mode status ($C01D).
    /// </summary>
    private byte ReadHiResStatus(byte offset, in BusAccess context)
    {
        return hiresMode ? StatusBitSet : StatusBitClear;
    }

    /// <summary>
    /// Reads 80-column mode status ($C01F).
    /// </summary>
    private byte Read80ColStatus(byte offset, in BusAccess context)
    {
        return col80Mode ? StatusBitSet : StatusBitClear;
    }

    private void SetTextModeInternal(bool enabled)
    {
        if (textMode != enabled)
        {
            textMode = enabled;
            Record(DisplaySwitch.Text, enabled);
            OnModeChanged();
        }
    }

    private void SetMixedModeInternal(bool enabled)
    {
        if (mixedMode != enabled)
        {
            mixedMode = enabled;
            Record(DisplaySwitch.Mixed, enabled);
            OnModeChanged();
        }
    }

    private void SetAnnunciator(byte annIndex, bool setValue)
    {
        if (annunciators[annIndex] == setValue)
        {
            return;
        }

        annunciators[annIndex] = setValue;
        if (annIndex == 3)
        {
            Record(DisplaySwitch.DoubleHiRes, !setValue);
        }
    }

    private void SetAnnunciatorResetState(ulong cycle)
    {
        for (byte i = 0; i < annunciators.Length; i++)
        {
            if (!annunciators[i])
            {
                continue;
            }

            annunciators[i] = false;
            if (i == 3)
            {
                RecordAt(DisplaySwitch.DoubleHiRes, true, cycle);
            }
        }
    }

    private void SetDisplaySwitchState(ref bool field, bool value, DisplaySwitch which, ulong cycle)
    {
        if (field == value)
        {
            return;
        }

        field = value;
        RecordAt(which, value, cycle);
    }

    private uint GetCycleInFrame(ulong cycle)
    {
        long delta = (long)cycle - frameStartCycle;
        return (uint)delta;
    }

    /// <summary>
    /// Folds <paramref name="cycle"/> into the scanner frame that opened at <see cref="frameStartCycle"/>.
    /// </summary>
    /// <param name="cycle">The cycle to place.</param>
    /// <returns>The cycle offset within the frame, from 0 through <see cref="CyclesPerFrame"/> minus one.</returns>
    /// <remarks>
    /// A cycle earlier than the recorded VBlank start still belongs to the running scanner.
    /// The offset is folded by one frame instead of being reported as line 0.
    /// </remarks>
    private int CyclesIntoFrame(ulong cycle)
    {
        long delta = (long)cycle - frameStartCycle;
        long mod = delta % (long)CyclesPerFrame;
        return (int)(mod < 0 ? mod + (long)CyclesPerFrame : mod);
    }

    private void OnModeChanged()
    {
        ModeChanged?.Invoke(CurrentMode);
    }

    private VideoMode ComputeCurrentMode()
    {
        if (textMode)
        {
            return col80Mode ? VideoMode.Text80 : VideoMode.Text40;
        }

        if (hiresMode)
        {
            if (doubleHiResMode)
            {
                return mixedMode ? VideoMode.DoubleHiResMixed : VideoMode.DoubleHiRes;
            }

            return mixedMode ? VideoMode.HiResMixed : VideoMode.HiRes;
        }

        // Lo-res
        if (col80Mode)
        {
            return mixedMode ? VideoMode.DoubleLoResMixed : VideoMode.DoubleLoRes;
        }

        return mixedMode ? VideoMode.LoResMixed : VideoMode.LoRes;
    }

    /// <summary>
    /// Schedules the next VBlank event.
    /// </summary>
    private void ScheduleNextVBlank()
    {
        if (scheduler == null)
        {
            return;
        }

        // Schedule the start of VBlank
        ScheduleVBlankStart(scheduler.Now + new Core.Cycle(CyclesPerFrame - VBlankDurationCycles));
    }

    private void ScheduleVBlankStart(Core.Cycle due)
    {
        if (scheduler == null)
        {
            return;
        }

        vblankStartDue = due < scheduler.Now ? scheduler.Now : due;
        vblankEventHandle = scheduler.ScheduleAt(
            vblankStartDue,
            ScheduledEventKind.VideoBlank,
            priority: 0,
            OnVBlankStart,
            tag: this);
        vblankStartScheduled = true;
    }

    private void ScheduleVBlankEnd(Core.Cycle due)
    {
        if (scheduler == null)
        {
            return;
        }

        vblankEndDue = due < scheduler.Now ? scheduler.Now : due;
        vblankEndEventHandle = scheduler.ScheduleAt(
            vblankEndDue,
            ScheduledEventKind.VideoBlank,
            priority: 0,
            OnVBlankEnd,
            tag: this);
        vblankEndScheduled = true;
    }

    private void CancelVBlankEvents()
    {
        if (scheduler == null)
        {
            return;
        }

        if (vblankStartScheduled)
        {
            scheduler.Cancel(vblankEventHandle);
            vblankStartScheduled = false;
        }

        if (vblankEndScheduled)
        {
            scheduler.Cancel(vblankEndEventHandle);
            vblankEndScheduled = false;
        }
    }

    private void InitializeSwitchLogSlots(DisplaySwitchState startSwitches)
    {
        backSwitchLogSlotIndex = 0;
        readySwitchLogSlotIndex = 1;
        frontSwitchLogSlotIndex = 2;
        frontSlotHeld = false;
        for (int i = 0; i < switchLogSlots.Length; i++)
        {
            switchLogSlots[i].Reset(startSwitches);
            switchLogSlots[i].CapturedFrame.Refresh(0, 0, 0, 0, false, default, 0);
            switchLogSlots[i].CapturedState.HasAux = false;
            switchLogSlots[i].CapturedState.FlashOn = false;
        }

        capturedGlyphVersion = long.MinValue;
        glyphSourceSlotIndex = 0;
    }

    private ulong CaptureAndPublish(ulong captureCycle)
    {
        DisplaySwitchLogSlot slot = GetBackSwitchLogSlot();
        CaptureMain(slot, captureCycle);
        CaptureAux(slot);
        CaptureGlyphs(slot);
        UpdateFlashStateForCapture(slot);
        return PublishBackSlot(captureCycle, beginNextFrameWindow: true);
    }

    private ulong CaptureAndPublishWithoutFlash(ulong captureCycle)
    {
        DisplaySwitchLogSlot slot = GetBackSwitchLogSlot();
        CaptureMain(slot, captureCycle);
        CaptureAux(slot);
        CaptureGlyphs(slot);
        slot.CapturedState.FlashOn = flashOn;
        return PublishBackSlot(captureCycle, beginNextFrameWindow: false);
    }

    /// <summary>
    /// Raises <see cref="CapturePublished"/> after a successful publish.
    /// A throwing subscriber is logged and counted, and is not a capture error.
    /// Later subscribers still run. Critical exceptions propagate.
    /// </summary>
    /// <param name="sequence">The sequence that was just published.</param>
    private void NotifyCapturePublished(ulong sequence)
    {
        Action<ulong>[] handlers = Volatile.Read(ref capturePublishedHandlers);
        for (int i = 0; i < handlers.Length; i++)
        {
            try
            {
                handlers[i](sequence);
            }
            catch (Exception ex) when (!IsCriticalException(ex))
            {
                Interlocked.Increment(ref subscriberErrors);
                logger.Error(ex, "Video capture subscriber failed for sequence {Sequence}.", sequence);
            }
        }
    }

    private void CaptureMain(DisplaySwitchLogSlot slot, ulong captureCycle)
    {
        Span<byte> destination = slot.CapturedState.MainBuffer;
        if (mainRam.Length >= Pocket2CapturedState.EndAddress)
        {
            mainRam.Span.Slice(Pocket2CapturedState.BaseAddress, Pocket2CapturedState.MemorySize).CopyTo(destination);
            return;
        }

        if (memoryBus is null)
        {
            destination.Clear();
            return;
        }

        for (int i = 0; i < destination.Length; i++)
        {
            var access = new BusAccess(
                Address: (ushort)(Pocket2CapturedState.BaseAddress + i),
                Value: 0,
                WidthBits: 8,
                Mode: BusAccessMode.Atomic,
                EmulationFlag: true,
                Intent: AccessIntent.DmaRead,
                SourceId: NoSideEffectsSourceId,
                Cycle: captureCycle,
                Flags: AccessFlags.NoSideEffects);
            destination[i] = memoryBus.Read8(access);
        }
    }

    private void CaptureAux(DisplaySwitchLogSlot slot)
    {
        if (extended80ColumnDevice is null)
        {
            slot.CapturedState.HasAux = false;
            return;
        }

        slot.CapturedState.HasAux = true;
        Span<byte> destination = slot.CapturedState.AuxBuffer;
        Span<byte> auxRam = extended80ColumnDevice.AuxiliaryRam;
        if (auxRam.Length >= Pocket2CapturedState.EndAddress)
        {
            auxRam.Slice(Pocket2CapturedState.BaseAddress, Pocket2CapturedState.MemorySize).CopyTo(destination);
            return;
        }

        for (int i = 0; i < destination.Length; i++)
        {
            destination[i] = extended80ColumnDevice.ReadAuxRam((ushort)(Pocket2CapturedState.BaseAddress + i));
        }
    }

    private void CaptureGlyphs(DisplaySwitchLogSlot slot)
    {
        if (characterDevice is null)
        {
            return;
        }

        long glyphVersion = characterDevice.GlyphVersion;
        if (glyphVersion != capturedGlyphVersion)
        {
            characterDevice.CopyEffectiveGlyphs(slot.CapturedState.GlyphBuffer);
            capturedGlyphVersion = glyphVersion;
            glyphSourceSlotIndex = backSwitchLogSlotIndex;
            _ = Interlocked.Increment(ref glyphCopyCount);
            return;
        }

        if (glyphSourceSlotIndex != backSwitchLogSlotIndex)
        {
            switchLogSlots[glyphSourceSlotIndex].CapturedState.Glyphs.CopyTo(slot.CapturedState.GlyphBuffer);
        }
    }

    private void UpdateFlashStateForCapture(DisplaySwitchLogSlot slot)
    {
        flashCaptureCounter++;
        if (flashCaptureCounter >= 16)
        {
            flashCaptureCounter = 0;
            flashOn = !flashOn;
        }

        slot.CapturedState.FlashOn = flashOn;
    }

    private ulong PublishBackSlot(ulong captureCycle, bool beginNextFrameWindow)
    {
        int publishedIndex = backSwitchLogSlotIndex;
        DisplaySwitchLogSlot published = switchLogSlots[publishedIndex];
        ulong sequence = nextCaptureSequence + 1;
        nextCaptureSequence = sequence;
        published.Sequence = sequence;
        published.Cycle = captureCycle;
        if (published.LogOverflowed)
        {
            published.EndSwitches = currentSwitches;
        }

        // Copy while the producer still owns the back slot. After the exchange the
        // published slot is ready, and a consumer may take it before this method returns.
        if (!beginNextFrameWindow)
        {
            requestedCaptureLogScratch.CopySwitchLogFrom(published);
        }

        // The consumer owns the front slot. This exchange publishes the back slot and
        // sets the fresh flag. The previous ready slot, fresh flag masked off, becomes
        // the new back buffer. With no consumer, two slots ping-pong and the third stays idle.
        int previousReady = Interlocked.Exchange(
            ref readySwitchLogSlotIndex,
            publishedIndex | SwitchLogSlotFreshBit);
        backSwitchLogSlotIndex = previousReady & SwitchLogSlotIndexMask;
        if (beginNextFrameWindow)
        {
            switchLogSlots[backSwitchLogSlotIndex].Reset(currentSwitches);
            frameStartCycle = (long)captureCycle;
        }
        else
        {
            switchLogSlots[backSwitchLogSlotIndex].CopySwitchLogFrom(requestedCaptureLogScratch);
        }

        return sequence;
    }

    private void ResetBackSlotForNextFrame(ulong captureCycle)
    {
        switchLogSlots[backSwitchLogSlotIndex].Reset(currentSwitches);
        frameStartCycle = (long)captureCycle;
    }

    private bool IsCriticalException(Exception ex) => VideoPipelineExceptions.IsCritical(ex);

    /// <summary>
    /// Called when vertical blanking starts.
    /// </summary>
    /// <param name="context">The event context.</param>
    private void OnVBlankStart(IEventContext context)
    {
        vblankStartScheduled = false;

        // Assert vertical blanking status
        verticalBlanking = true;

        // Schedule the end of VBlank before notifying listeners so that a
        // throwing VBlankOccurred handler cannot leave vertical blanking stuck
        // on and stop the VBlank cadence (no OnVBlankEnd means no next start).
        if (scheduler != null)
        {
            ScheduleVBlankEnd(scheduler.Now + new Core.Cycle(VBlankDurationCycles));
        }

        ulong publishedSequence = 0;
        try
        {
            publishedSequence = CaptureAndPublish((ulong)context.Now);
        }
        catch (Exception ex) when (!IsCriticalException(ex))
        {
            Interlocked.Increment(ref captureErrors);
            ResetBackSlotForNextFrame((ulong)context.Now);
            logger.Error(ex, "Video capture failed at VBlank start.");
        }

        if (publishedSequence != 0)
        {
            NotifyCapturePublished(publishedSequence);
        }

        // Notify listeners (video window should refresh)
        VBlankOccurred?.Invoke();
    }

    /// <summary>
    /// Called when vertical blanking ends.
    /// </summary>
    /// <param name="context">The event context.</param>
    private void OnVBlankEnd(IEventContext context)
    {
        vblankEndScheduled = false;

        // Clear vertical blanking status
        verticalBlanking = false;

        // Schedule the next VBlank
        ScheduleNextVBlank();
    }
}