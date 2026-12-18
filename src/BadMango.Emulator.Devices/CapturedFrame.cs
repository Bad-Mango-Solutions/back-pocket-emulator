// <copyright file="CapturedFrame.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// One captured frame: machine state plus the switch log for that frame window.
/// </summary>
/// <typeparam name="TState">The machine-specific snapshot. A reference type, owned by the slot.</typeparam>
/// <remarks>
/// <para>
/// A sealed class, not a record: it owns the slot's event buffers, and value equality
/// would compare those array references without meaning anything.
/// </para>
/// <para>
/// <see cref="SwitchLog"/> and <see cref="WriteLog"/> are computed on every read from a
/// preallocated array plus a count. No span is stored. The frame, and anything read from
/// it, is valid only while the caller holds the slot.
/// </para>
/// <para>
/// Production capture leaves <see cref="WriteLog"/> empty. No write log is installed in v1.
/// Tests may attach a synthetic log without changing capture.
/// Published sequences start at 1; <see cref="Sequence"/> 0 means none yet.
/// </para>
/// <para>
/// <see cref="EndSwitches"/> and <see cref="FirstDroppedCycleInFrame"/> are meaningful only when
/// <see cref="LogOverflowed"/> is <see langword="true"/>. The scanner then applies
/// <see cref="EndSwitches"/> to every fetch at or after <see cref="FirstDroppedCycleInFrame"/>.
/// </para>
/// </remarks>
public sealed class CapturedFrame<TState>
    where TState : class
{
    private static readonly VideoWriteEvent[] EmptyWrites = [];

    private readonly DisplaySwitchEvent[] switchEvents;
    private int switchCount;
    private ulong sequence;
    private ulong cycle;
    private ulong frameStartCycle;
    private bool logOverflowed;
    private DisplaySwitchState endSwitches;
    private uint firstDroppedCycleInFrame;
    private VideoWriteEvent[] writeEvents = EmptyWrites;
    private int writeCount;
    private bool writeLogOverflowed;

    /// <summary>
    /// Initializes a new instance of the <see cref="CapturedFrame{TState}"/> class.
    /// </summary>
    /// <param name="sequence">The frame sequence. Published frames start at 1; 0 means none yet.</param>
    /// <param name="cycle">The VBlank-start cycle, or the cycle of an explicit frame request.</param>
    /// <param name="frameStartCycle">The cycle the frame window opened on.</param>
    /// <param name="state">The machine-specific snapshot.</param>
    /// <param name="switchEvents">The slot's preallocated switch-log array. Not copied.</param>
    /// <param name="switchCount">How many leading entries of <paramref name="switchEvents"/> are live.</param>
    /// <param name="logOverflowed"><see langword="true"/> when further switch events were dropped.</param>
    /// <param name="endSwitches">
    /// The live switch state at publish. Used only when <paramref name="logOverflowed"/> is
    /// <see langword="true"/>.
    /// </param>
    /// <param name="firstDroppedCycleInFrame">
    /// The <see cref="DisplaySwitchEvent.CycleInFrame"/> of the first dropped switch event.
    /// Used only when <paramref name="logOverflowed"/> is <see langword="true"/>.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="state"/> or <paramref name="switchEvents"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="switchCount"/> is negative or past the end of <paramref name="switchEvents"/>.
    /// </exception>
    public CapturedFrame(
        ulong sequence,
        ulong cycle,
        ulong frameStartCycle,
        TState state,
        DisplaySwitchEvent[] switchEvents,
        int switchCount,
        bool logOverflowed,
        DisplaySwitchState endSwitches = default,
        uint firstDroppedCycleInFrame = 0)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(switchEvents);
        ArgumentOutOfRangeException.ThrowIfNegative(switchCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(switchCount, switchEvents.Length);

        this.sequence = sequence;
        this.cycle = cycle;
        this.frameStartCycle = frameStartCycle;
        State = state;
        this.switchEvents = switchEvents;
        this.switchCount = switchCount;
        this.logOverflowed = logOverflowed;
        this.endSwitches = endSwitches;
        this.firstDroppedCycleInFrame = firstDroppedCycleInFrame;
    }

    /// <summary>
    /// Gets the frame sequence.
    /// </summary>
    /// <value>0 means none yet. Published frames start at 1.</value>
    public ulong Sequence { get => sequence; }

    /// <summary>
    /// Gets the cycle the frame was captured at.
    /// </summary>
    /// <value>The VBlank-start cycle, or the cycle of an explicit frame request.</value>
    public ulong Cycle { get => cycle; }

    /// <summary>
    /// Gets the cycle the frame window opened on.
    /// </summary>
    /// <value>The previous VBlank start. Zero when the slot view was refreshed without one.</value>
    public ulong FrameStartCycle { get => frameStartCycle; }

    /// <summary>
    /// Gets the machine-specific snapshot: memory, glyphs, and the switches at the window start.
    /// </summary>
    /// <value>The captured state.</value>
    public TState State { get; }

    /// <summary>
    /// Gets the switch changes recorded in this frame, computed from the slot array and the live count.
    /// </summary>
    /// <value>The live prefix of the preallocated switch log. A new span on every read.</value>
    public ReadOnlySpan<DisplaySwitchEvent> SwitchLog => switchEvents.AsSpan(0, switchCount);

    /// <summary>
    /// Gets a value indicating whether the switch log dropped events after it filled.
    /// </summary>
    /// <value><see langword="true"/> when the log overflowed.</value>
    public bool LogOverflowed { get => logOverflowed; }

    /// <summary>
    /// Gets the switch state at the end of an overflowed frame.
    /// </summary>
    /// <value>
    /// The live switches when the slot was published. The scanner applies this from
    /// <see cref="FirstDroppedCycleInFrame"/> onward when <see cref="LogOverflowed"/> is set.
    /// </value>
    public DisplaySwitchState EndSwitches { get => endSwitches; }

    /// <summary>
    /// Gets the cycle of the first switch event the log could not store.
    /// </summary>
    /// <value>
    /// Counted from the frame-window start. Meaningful when <see cref="LogOverflowed"/> is set;
    /// otherwise zero.
    /// </value>
    public uint FirstDroppedCycleInFrame { get => firstDroppedCycleInFrame; }

    /// <summary>
    /// Gets the reserved video-write log.
    /// </summary>
    /// <value>
    /// The live prefix of an attached write log, computed on every read. Production capture
    /// leaves this empty.
    /// </value>
    public ReadOnlySpan<VideoWriteEvent> WriteLog => writeEvents.AsSpan(0, writeCount);

    /// <summary>
    /// Gets a value indicating whether the reserved write log overflowed.
    /// </summary>
    /// <value><see langword="false"/> unless a test attached an overflowed synthetic log.</value>
    public bool WriteLogOverflowed => writeLogOverflowed;

    /// <summary>
    /// Updates this view in place from the slot that owns it. The event array and
    /// <see cref="State"/> stay the ones passed to the constructor.
    /// </summary>
    /// <param name="publishedSequence">The frame sequence. Published frames start at 1.</param>
    /// <param name="publishedCycle">The cycle the frame was captured at.</param>
    /// <param name="publishedFrameStartCycle">
    /// The cycle the frame window opened on. The capture slot does not store this; callers pass 0.
    /// </param>
    /// <param name="publishedSwitchCount">How many leading switch-log entries are live.</param>
    /// <param name="publishedLogOverflowed"><see langword="true"/> when further switch events were dropped.</param>
    /// <param name="publishedEndSwitches">The live switch state at publish. Used when the log overflowed.</param>
    /// <param name="publishedFirstDroppedCycle">The cycle of the first dropped switch event.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="publishedSwitchCount"/> is negative or past the end of the switch log.
    /// </exception>
    internal void Refresh(
        ulong publishedSequence,
        ulong publishedCycle,
        ulong publishedFrameStartCycle,
        int publishedSwitchCount,
        bool publishedLogOverflowed,
        DisplaySwitchState publishedEndSwitches,
        uint publishedFirstDroppedCycle)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(publishedSwitchCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(publishedSwitchCount, switchEvents.Length);

        sequence = publishedSequence;
        cycle = publishedCycle;
        frameStartCycle = publishedFrameStartCycle;
        switchCount = publishedSwitchCount;
        logOverflowed = publishedLogOverflowed;
        endSwitches = publishedEndSwitches;
        firstDroppedCycleInFrame = publishedFirstDroppedCycle;
    }

    /// <summary>
    /// Attaches a synthetic write log for tests. Production capture never calls this.
    /// </summary>
    /// <param name="writes">The writes, in <see cref="VideoWriteEvent.CycleInFrame"/> order. Copied.</param>
    /// <param name="overflowed"><see langword="true"/> when the synthetic log dropped later writes.</param>
    internal void AttachWriteLogForTest(ReadOnlySpan<VideoWriteEvent> writes, bool overflowed = false)
    {
        if (writes.IsEmpty)
        {
            writeEvents = EmptyWrites;
            writeCount = 0;
            writeLogOverflowed = overflowed;
            return;
        }

        var copy = new VideoWriteEvent[writes.Length];
        writes.CopyTo(copy);
        writeEvents = copy;
        writeCount = copy.Length;
        writeLogOverflowed = overflowed;
    }
}