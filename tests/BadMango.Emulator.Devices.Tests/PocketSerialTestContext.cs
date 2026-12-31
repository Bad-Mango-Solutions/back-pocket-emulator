// <copyright file="PocketSerialTestContext.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Collections.Concurrent;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Core.Signaling;

/// <summary>
/// Shared PocketSerial test context with a manual scheduler and a single-thread dispatcher pump.
/// </summary>
internal sealed class PocketSerialTestContext : IEventContext, IMachineDispatcher
{
    private const int PumpRoundLimit = 64;
    private readonly ConcurrentQueue<Action> posted = new();
    private readonly ManualResetEventSlim postedSignal = new(false);
    private readonly ManualScheduler scheduler = new();
    private readonly Dictionary<Type, object> components = [];
    private int machineThreadId = Environment.CurrentManagedThreadId;

    /// <summary>
    /// Gets the thread ids that ran DeferredWork callbacks.
    /// </summary>
    public List<int> ApplyThreadIds => scheduler.ApplyThreadIds;

    /// <summary>
    /// Gets the thread id observed while the dispatcher pump is running.
    /// </summary>
    public int DispatcherThreadId => machineThreadId;

    /// <inheritdoc />
    public Cycle Now => scheduler.Now;

    /// <inheritdoc />
    public IScheduler Scheduler => scheduler;

    /// <inheritdoc />
    public ISignalBus Signals { get; } = new SignalBus();

    /// <summary>
    /// Gets the wait handle signaled when a transport thread posts work.
    /// </summary>
    public WaitHandle PostedWorkWaitHandle => postedSignal.WaitHandle;

    /// <summary>
    /// Gets a value indicating whether dispatcher work is queued.
    /// </summary>
    public bool HasPostedWork => !posted.IsEmpty;

    /// <summary>
    /// Gets a value indicating whether the manual scheduler has a pending event.
    /// </summary>
    public bool HasPendingEvent => scheduler.PeekNextDue() is not null;

    /// <summary>
    /// Gets the card attached to this context, if any.
    /// </summary>
    public PocketSerialCard? AttachedCard { get; private set; }

    /// <inheritdoc />
    public IMemoryBus Bus => throw new NotSupportedException();

    /// <inheritdoc />
    public bool IsOnMachineThread => Environment.CurrentManagedThreadId == machineThreadId;

    /// <summary>
    /// Initializes <paramref name="card"/> with this context and pumps startup posts.
    /// </summary>
    /// <param name="card">The card to attach.</param>
    public void Attach(PocketSerialCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        AttachedCard = card;
        card.Initialize(this);
        Pump();
    }

    /// <summary>
    /// Runs queued dispatcher posts, then dispatches due scheduler events.
    /// </summary>
    public void Pump()
    {
        EnterMachineThread();
        for (int round = 0; round < PumpRoundLimit; round++)
        {
            RunPosted();
            scheduler.DispatchDue();
            if (posted.IsEmpty)
            {
                return;
            }
        }

        Assert.Fail("PocketSerialTestContext.Pump exceeded the posted-work round limit.");
    }

    /// <summary>
    /// Runs queued dispatcher posts without dispatching scheduler events.
    /// </summary>
    public void RunPosted()
    {
        EnterMachineThread();
        while (posted.TryDequeue(out Action? action))
        {
            action();
        }

        postedSignal.Reset();
        if (!posted.IsEmpty)
        {
            postedSignal.Set();
        }
    }

    /// <summary>
    /// Waits until a transport thread posts work, or until <paramref name="timeout"/> elapses.
    /// </summary>
    /// <param name="timeout">The wait ceiling.</param>
    /// <returns><see langword="true"/> when work is queued.</returns>
    public bool WaitForPostedWork(TimeSpan timeout)
    {
        if (!posted.IsEmpty)
        {
            return true;
        }

        try
        {
            return postedSignal.Wait(timeout) || !posted.IsEmpty;
        }
        catch (ObjectDisposedException)
        {
            return !posted.IsEmpty;
        }
    }

    /// <summary>
    /// Advances the manual scheduler by <paramref name="cycles"/>.
    /// </summary>
    /// <param name="cycles">The cycle count to advance.</param>
    public void Advance(ulong cycles)
    {
        EnterMachineThread();
        scheduler.Advance(cycles);
    }

    /// <summary>
    /// Advances one receive frame on <paramref name="card"/>.
    /// </summary>
    /// <param name="card">The card whose receive frame time is used.</param>
    public void AdvanceReceive(PocketSerialCard card)
        => scheduler.Advance((ulong)card.ReceiveCyclesPerFrame);

    /// <summary>
    /// Advances one transmit frame on <paramref name="card"/>.
    /// </summary>
    /// <param name="card">The card whose transmit frame time is used.</param>
    public void AdvanceTransmit(PocketSerialCard card)
        => scheduler.Advance((ulong)card.TransmitCyclesPerFrame);

    /// <summary>
    /// Pumps posted work and advances enough emulated time for live transports to make progress.
    /// </summary>
    /// <param name="card">The card whose baud pacing is used.</param>
    public void PumpLive(PocketSerialCard card)
    {
        Pump();
        if ((card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0)
        {
            return;
        }

        ulong frame = (ulong)Math.Max(card.TransmitCyclesPerFrame, card.ReceiveCyclesPerFrame);
        bool receiveIdle = card.ReceiveFifoCount == 0
            && !card.ReceiveShifterBusy;
        ulong millis = (ulong)Math.Max(
            1,
            Math.Round(card.CpuClockHz * 20.0 / 1000.0, MidpointRounding.AwayFromZero));
        scheduler.Advance(receiveIdle ? Math.Max(frame, millis) : frame);
        Pump();
    }

    /// <summary>
    /// Jumps to the next scheduled event and dispatches it.
    /// </summary>
    /// <returns><see langword="true"/> when an event was dispatched.</returns>
    public bool JumpToNextEventAndDispatch()
    {
        EnterMachineThread();
        return scheduler.JumpToNextEventAndDispatch();
    }

    /// <summary>
    /// Dispatches exactly one scheduled event without running later events due at the same cycle.
    /// </summary>
    /// <returns><see langword="true"/> when an event was dispatched.</returns>
    public bool DispatchOneScheduledEvent()
    {
        EnterMachineThread();
        return scheduler.DispatchOne();
    }

    /// <summary>
    /// Advances the scheduler by <paramref name="milliseconds"/> of emulated time.
    /// </summary>
    /// <param name="card">The card whose CPU clock converts milliseconds to cycles.</param>
    /// <param name="milliseconds">The emulated delay in milliseconds.</param>
    public void AdvanceMilliseconds(PocketSerialCard card, int milliseconds)
    {
        ulong cycles = (ulong)Math.Max(
            1,
            Math.Round(card.CpuClockHz * milliseconds / 1000.0, MidpointRounding.AwayFromZero));
        scheduler.Advance(cycles);
        Pump();
    }

    /// <inheritdoc />
    public T? GetComponent<T>()
        where T : class
        => components.TryGetValue(typeof(T), out object? value) ? (T)value : null;

    /// <inheritdoc />
    public IEnumerable<T> GetComponents<T>()
        where T : class
        => components.Values.OfType<T>();

    /// <inheritdoc />
    public bool HasComponent<T>()
        where T : class
        => components.ContainsKey(typeof(T));

    /// <inheritdoc />
    public void AddComponent<T>(T component)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(component);
        components[typeof(T)] = component;
    }

    /// <inheritdoc />
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        posted.Enqueue(action);
        postedSignal.Set();
    }

    private void EnterMachineThread()
        => machineThreadId = Environment.CurrentManagedThreadId;

    private sealed class ManualScheduler : IScheduler
    {
        private readonly List<Scheduled> events = [];
        private ulong now;
        private ulong nextId = 1;

        public List<int> ApplyThreadIds { get; } = [];

        public Cycle Now => now;

        public int PendingEventCount => events.Count(evt => !evt.Consumed);

        public EventHandle ScheduleAt(Cycle due, ScheduledEventKind kind, int priority, Action<IEventContext> callback, object? tag = null)
        {
            ArgumentNullException.ThrowIfNull(callback);
            var handle = new EventHandle(nextId++);
            events.Add(new Scheduled(handle, due, kind, priority, callback, tag));
            return handle;
        }

        public EventHandle ScheduleAfter(Cycle delta, ScheduledEventKind kind, int priority, Action<IEventContext> callback, object? tag = null)
            => ScheduleAt(now + delta, kind, priority, callback, tag);

        public bool Cancel(EventHandle handle)
        {
            Scheduled? match = events.FirstOrDefault(evt => evt.Handle == handle && !evt.Consumed);
            if (match is null)
            {
                return false;
            }

            match.Consumed = true;
            return true;
        }

        public void Advance(Cycle delta)
        {
            if (delta == 0)
            {
                return;
            }

            ulong target = now + delta;
            DispatchUntil(target);
            now = target;
        }

        public void DispatchDue() => DispatchUntil(now);

        public Cycle? PeekNextDue()
        {
            Scheduled? next = FindNext(ulong.MaxValue);
            return next is null ? null : next.Due;
        }

        public bool JumpToNextEventAndDispatch()
        {
            Scheduled? next = FindNext(ulong.MaxValue);
            if (next is null)
            {
                return false;
            }

            if (next.Due > now)
            {
                now = next.Due;
            }

            DispatchUntil(now);
            return true;
        }

        public bool DispatchOne()
        {
            Scheduled? next = FindNext(ulong.MaxValue);
            if (next is null)
            {
                return false;
            }

            next.Consumed = true;
            if (next.Due > now)
            {
                now = next.Due;
            }

            if (next.Kind == ScheduledEventKind.DeferredWork)
            {
                ApplyThreadIds.Add(Environment.CurrentManagedThreadId);
            }

            next.Callback(null!);
            return true;
        }

        public void FlushPending(bool keepDeferredWork = true)
        {
            foreach (Scheduled evt in events)
            {
                if (!evt.Consumed && (!keepDeferredWork || evt.Kind != ScheduledEventKind.DeferredWork))
                {
                    evt.Consumed = true;
                }
            }
        }

        public void Reset()
        {
            events.Clear();
            now = 0;
        }

        private void DispatchUntil(ulong target)
        {
            while (FindNext(target) is Scheduled next)
            {
                next.Consumed = true;
                if (next.Due > now)
                {
                    now = next.Due;
                }

                if (next.Kind == ScheduledEventKind.DeferredWork)
                {
                    ApplyThreadIds.Add(Environment.CurrentManagedThreadId);
                }

                next.Callback(null!);
            }
        }

        private Scheduled? FindNext(ulong target)
        {
            Scheduled? next = null;
            foreach (Scheduled evt in events)
            {
                if (evt.Consumed || evt.Due > target)
                {
                    continue;
                }

                if (next is null
                    || evt.Due < next.Due
                    || (evt.Due == next.Due && evt.Priority < next.Priority)
                    || (evt.Due == next.Due && evt.Priority == next.Priority && evt.Handle.Id < next.Handle.Id))
                {
                    next = evt;
                }
            }

            return next;
        }

        private sealed class Scheduled(
            EventHandle handle,
            ulong due,
            ScheduledEventKind kind,
            int priority,
            Action<IEventContext> callback,
            object? tag)
        {
            public EventHandle Handle { get; } = handle;

            public ulong Due { get; } = due;

            public ScheduledEventKind Kind { get; } = kind;

            public int Priority { get; } = priority;

            public Action<IEventContext> Callback { get; } = callback;

            public object? Tag { get; } = tag;

            public bool Consumed { get; set; }
        }
    }
}