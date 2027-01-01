// <copyright file="Machine.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

using System.Collections.Concurrent;
using System.Diagnostics;

using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Core.Signaling;

using Interfaces;

using Serilog;

/// <summary>
/// Standard implementation of <see cref="IMachine"/> — a running emulator instance with lifecycle management.
/// </summary>
/// <remarks>
/// <para>
/// The machine is a component bucket that holds the CPU, memory bus, devices, and arbitrary
/// components registered during assembly. It provides lifecycle control (Run, Stop, Step, Reset)
/// and event notification when state changes.
/// </para>
/// <para>
/// Machines are created using <see cref="MachineBuilder"/> which handles the complex
/// initialization and wiring of components.
/// </para>
/// <para>
/// <b>Threading.</b> The CPU, scheduler, signal bus, bus mappings and devices are single-threaded
/// and owned by the <em>machine thread</em>: the run loop while the machine is running, or the
/// caller while it is quiescent. At most one run loop exists at a time; starting a loop waits for
/// a previous one that is still winding down. Work from other threads goes through
/// <see cref="Post"/>, which runs it inline when the machine is quiescent and otherwise queues it
/// for the run loop to execute at the next instruction boundary (the CPU sees the request through
/// the same cached attention flag it already checks for interrupts). <see cref="Reset"/>,
/// <see cref="PulseReset"/> and <see cref="Halt"/> are marshalled this way. <see cref="Stop"/>,
/// <see cref="Pause"/> and <see cref="Step"/> wait for the run loop to exit, except when they are
/// called from the machine thread itself (for example from a scheduled callback), where they only
/// request the stop and, for <see cref="Step"/>, defer the step until the current one unwinds.
/// </para>
/// </remarks>
public sealed class Machine : IMachine
{
    /// <summary>
    /// Interval in cycles between yield points for unthrottled async execution.
    /// </summary>
    private const int YieldIntervalCycles = CyclePacer.UnthrottledSliceCycles;

    /// <summary>
    /// The signal-bus source id the machine uses for its own RESET source (<see cref="Reset"/>).
    /// </summary>
    private const int MachineResetSourceId = int.MinValue + 1;

    /// <summary>
    /// Number of CPU cycles a RESET pulse holds the line low before releasing it. The
    /// W65C02S requires RESB to be held low for at least two clock cycles.
    /// </summary>
    private const int ResetHoldCycles = 2;
    private const string SlotChangesRequireOffMessage = "Slot changes require the machine to be off.";

    /// <summary>
    /// The machine whose work the current thread is executing (run loop slice, step, scheduled
    /// callback or posted action), or <see langword="null"/>. Thread-static rather than
    /// <see cref="AsyncLocal{T}"/> so that it is set exactly around synchronous machine work and
    /// cleared across the run loop's awaits (which may resume on another thread), and so it does
    /// not flow into tasks that a callback starts.
    /// </summary>
    [ThreadStatic]
    private static Machine? executingMachine;

    private readonly List<object> components = [];
    private readonly List<IScheduledDevice> scheduledDevices = [];

    /// <summary>
    /// Guards the run-loop lifecycle (<see cref="activeLoopGeneration"/>, state transitions).
    /// </summary>
    private readonly Lock lifecycleSync = new();

    /// <summary>
    /// Work posted from other threads while a run loop is active.
    /// </summary>
    private readonly ConcurrentQueue<Action> pendingRequests = new();

    /// <summary>
    /// Work that must run once the CPU step currently on the stack has unwound (machine thread only).
    /// </summary>
    private readonly Queue<Action> deferredWork = new();

    /// <summary>
    /// The concrete signal bus, when available, used to raise the CPU's boundary attention flag
    /// for posted requests. <see langword="null"/> for other <see cref="ISignalBus"/> implementations,
    /// in which case the run loop drains requests between slices instead.
    /// </summary>
    private readonly SignalBus? concreteSignals;

    /// <summary>
    /// Logger for lifecycle diagnostics, including component failures during <see cref="Dispose"/>.
    /// </summary>
    private readonly ILogger logger;

    private volatile MachineState state = MachineState.Off;
    private PowerOnMemoryPattern powerOnMemoryPattern = PowerOnMemoryPattern.Default;
    private int? powerOnMemorySeed;

    /// <summary>
    /// Signals lifecycle transitions that may release waiters blocked on run-loop ownership.
    /// The result is unused; completion itself is the signal.
    /// </summary>
    private TaskCompletionSource lifecycleChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Generation of the run loop that currently owns the CPU, or 0 when no loop is active.
    /// Written under <see cref="lifecycleSync"/>.
    /// </summary>
    private int activeLoopGeneration;

    /// <summary>
    /// Non-zero while a quiescent caller owns the CPU outside <see cref="lifecycleSync"/>.
    /// Written under <see cref="lifecycleSync"/>. A run loop must not start, and another thread
    /// must not step the CPU, until the owner releases it. The lock itself is not held across
    /// that work, so the owner may wait for another thread.
    /// </summary>
    private int quiescentWork;

    /// <summary>
    /// Last generation handed out (under <see cref="lifecycleSync"/>).
    /// </summary>
    private int lastLoopGeneration;

    /// <summary>
    /// Depth of CPU steps currently on the machine thread's stack (machine thread only). While
    /// non-zero, code running in a scheduled callback or a boundary request must not step the CPU.
    /// </summary>
    private int cpuStepDepth;

    /// <summary>
    /// <see langword="true"/> until the first reset (and again after a hard reset): the next RESET
    /// release performs a power-on CPU reset instead of the warm reset sequence (machine thread only).
    /// </summary>
    private bool powerOnResetPending = true;

    /// <summary>
    /// The scheduled release of a RESET pulse issued while running, if one is pending (machine thread only).
    /// </summary>
    private EventHandle? pendingResetRelease;

    /// <summary>
    /// The release action(s) for <see cref="pendingResetRelease"/> (machine thread only).
    /// </summary>
    private Action? pendingResetReleaseAction;

    private int disposeState;

    /// <summary>
    /// Clock rate captured for the in-progress pacer wait. A mismatch aborts the wait so a
    /// runtime <see cref="ClockSpeedHz"/> change can rebase without sitting on a stale deadline.
    /// </summary>
    private long paceWaitClockHz;

    /// <summary>
    /// Initializes a new instance of the <see cref="Machine"/> class.
    /// </summary>
    /// <param name="cpu">The CPU instance.</param>
    /// <param name="bus">The memory bus.</param>
    /// <param name="scheduler">The event scheduler.</param>
    /// <param name="signals">The signal bus.</param>
    /// <param name="devices">The device registry.</param>
    /// <param name="logger">
    /// Serilog logger for lifecycle diagnostics. When <see langword="null"/>, a sink-less logger is used
    /// so disposal still has somewhere to report component failures without touching the static
    /// <c>Log.Logger</c> facade.
    /// </param>
    /// <exception cref="ArgumentNullException">Thrown when any required parameter is <see langword="null"/>.</exception>
    internal Machine(
        ICpu cpu,
        IMemoryBus bus,
        IScheduler scheduler,
        ISignalBus signals,
        IDeviceRegistry devices,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(cpu, nameof(cpu));
        ArgumentNullException.ThrowIfNull(bus, nameof(bus));
        ArgumentNullException.ThrowIfNull(scheduler, nameof(scheduler));
        ArgumentNullException.ThrowIfNull(signals, nameof(signals));
        ArgumentNullException.ThrowIfNull(devices, nameof(devices));

        Cpu = cpu;
        Bus = bus;
        Scheduler = scheduler;
        Signals = signals;
        Devices = devices;
        this.logger = logger?.ForContext<Machine>() ?? Serilog.Core.Logger.None;
        Signals.SignalChanged += OnSignalChanged;

        concreteSignals = signals as SignalBus;
        concreteSignals?.SetServiceHandler(OnServiceRequested);

        if (scheduler is Scheduler concreteScheduler)
        {
            concreteScheduler.OwnerThreadCheck = IsOwnerThread;
        }
    }

    /// <inheritdoc />
    public event Action<MachineState>? StateChanged;

    /// <summary>
    /// Outcome of one synchronous run-loop slice.
    /// </summary>
    private enum SliceOutcome
    {
        /// <summary>The loop must exit (stop requested, state changed, or the CPU halted).</summary>
        Exit,

        /// <summary>The slice consumed its cycle budget; yield (and throttle) before the next one.</summary>
        Yield,

        /// <summary>The CPU is in WAI with no scheduled events; yield and poll again.</summary>
        Idle,
    }

    /// <inheritdoc />
    public ICpu Cpu { get; }

    /// <inheritdoc />
    public IMemoryBus Bus { get; }

    /// <inheritdoc />
    public IScheduler Scheduler { get; }

    /// <inheritdoc />
    public ISignalBus Signals { get; }

    /// <inheritdoc />
    public IDeviceRegistry Devices { get; }

    /// <inheritdoc />
    public Cycle Now
    {
        get => Scheduler.Now;
    }

    /// <inheritdoc />
    public MachineState State => state;

    /// <inheritdoc />
    public PowerOnMemoryPattern PowerOnMemoryPattern
    {
        get => powerOnMemoryPattern;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            powerOnMemoryPattern = value;
        }
    }

    /// <inheritdoc />
    public int? PowerOnMemorySeed
    {
        get => powerOnMemorySeed;
        set => powerOnMemorySeed = value;
    }

    /// <inheritdoc />
    public long ClockSpeedHz { get; set; }

    /// <inheritdoc />
    public bool IsOnMachineThread => executingMachine == this;

    /// <inheritdoc />
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action, nameof(action));

        if (executingMachine == this)
        {
            action();
            return;
        }

        while (true)
        {
            Task waitTask;
            lock (lifecycleSync)
            {
                if (activeLoopGeneration != 0)
                {
                    pendingRequests.Enqueue(action);
                    concreteSignals?.RequestService();
                    return;
                }

                if (quiescentWork == 0)
                {
                    // Claim ownership under the lock, then run outside it. Holding the lock
                    // across the action deadlocks when the action waits for another thread
                    // that itself needs lifecycleSync (a CPU step that blocks, a flush that
                    // posts back, a reset that joins the run loop).
                    quiescentWork = 1;
                    break;
                }

                waitTask = lifecycleChanged.Task;
            }

            waitTask.Wait();
        }

        try
        {
            RunAsMachine(action);
        }
        finally
        {
            ReleaseQuiescentWork();
        }
    }

    /// <inheritdoc />
    public void Reset(bool hardReset = false)
    {
        ThrowIfOff();
        PulseResetCore(
            () => Signals.Assert(SignalLine.Reset, MachineResetSourceId, Scheduler.Now),
            () => Signals.Deassert(SignalLine.Reset, MachineResetSourceId, Scheduler.Now),
            hardReset);
    }

    /// <inheritdoc />
    public void PulseReset(Action assertLine, Action releaseLine, bool hardReset = false)
    {
        ArgumentNullException.ThrowIfNull(assertLine, nameof(assertLine));
        ArgumentNullException.ThrowIfNull(releaseLine, nameof(releaseLine));
        PulseResetCore(assertLine, releaseLine, hardReset);
    }

    /// <inheritdoc />
    public void Run()
    {
        ThrowIfDisposed();
        ThrowIfOff();
        if (!TryBeginRunLoop(requirePaused: false, out int generation))
        {
            return;
        }

        try
        {
            try
            {
                while (RunSlice(YieldIntervalCycles, out _) != SliceOutcome.Exit)
                {
                    // Run() is synchronous: no yielding or throttling between slices.
                }
            }
            catch (Exception)
            {
                TransitionFromRunning(MachineState.Stopped);
                throw;
            }

            // If we exited the loop, transition to stopped
            TransitionFromRunning(MachineState.Stopped);
        }
        finally
        {
            EndRunLoop(generation);
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        StopRunLoop();
    }

    /// <inheritdoc />
    public CpuStepResult Step()
    {
        ThrowIfDisposed();
        ThrowIfOff();
        if (executingMachine == this && cpuStepDepth > 0)
        {
            // Called from inside a CPU step (a scheduled callback or a request serviced at an
            // instruction boundary). The CPU cannot be stepped re-entrantly, and waiting for the
            // run loop here would deadlock, so pause the loop and step once this step unwinds.
            TryLeaveRunning(MachineState.Paused, out _);
            deferredWork.Enqueue(() =>
            {
                StepCpu();
                SetState(MachineState.Paused);
            });
            return new(CpuRunState.Running, Cycle.Zero);
        }

        CpuStepResult result = default;
        bool raisePaused = false;
        bool stepped = false;
        while (true)
        {
            Task waitTask;
            lock (lifecycleSync)
            {
                if (state == MachineState.Off)
                {
                    throw new InvalidOperationException("Machine is off. Use 'power --on' (or 'boot') first.");
                }

                // Another thread owns the CPU for quiescent work (power on/off, posted reset).
                // Wait outside this lock; stepping here would race that work.
                if (quiescentWork != 0 && executingMachine != this)
                {
                    waitTask = lifecycleChanged.Task;
                }
                else if (activeLoopGeneration != 0 && executingMachine != this)
                {
                    // If running, pause first and wait for the run loop to let go of the CPU. A Resume
                    // that slips in while this thread waits is paused again: the step wins.
                    if (state == MachineState.Running)
                    {
                        state = MachineState.Paused;
                        raisePaused = true;
                    }

                    Cpu.RequestStop();
                    waitTask = lifecycleChanged.Task;
                }
                else
                {
                    // CPU.Step() advances the scheduler internally — each code path
                    // in Cpu65C02.Step() calls Scheduler.Advance(cycles) before returning.
                    // Do NOT advance the scheduler again here to avoid double-advancement.
                    result = StepCpu();

                    // Transition to paused after stepping
                    if (state != MachineState.Paused)
                    {
                        state = MachineState.Paused;
                        raisePaused = true;
                    }

                    stepped = true;
                    waitTask = Task.CompletedTask;
                }
            }

            if (stepped)
            {
                break;
            }

            waitTask.Wait();
        }

        if (raisePaused)
        {
            StateChanged?.Invoke(MachineState.Paused);
        }

        return result;
    }

    /// <inheritdoc />
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ThrowIfOff();
        if (!TryBeginRunLoop(requirePaused: false, out int generation))
        {
            return;
        }

        await ExecuteLoopAsync(generation, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Pause()
    {
        if (state == MachineState.Off)
        {
            return;
        }

        if (!TryLeaveRunning(MachineState.Paused, out int generation))
        {
            return;
        }

        WaitForRunLoopToExit(generation);
    }

    /// <inheritdoc />
    public async Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ThrowIfOff();

        if (!TryBeginRunLoop(requirePaused: true, out int generation))
        {
            return;
        }

        await ExecuteLoopAsync(generation, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task BootAsync(CancellationToken cancellationToken = default)
    {
        if (state == MachineState.Off)
        {
            await PowerOnCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            Reset();
        }

        await RunAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task PowerOnAsync(CancellationToken cancellationToken = default)
    {
        await PowerOnCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task PowerOffAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (executingMachine == this)
        {
            throw new InvalidOperationException("Machine cannot be powered off from the machine thread.");
        }

        // Stop the loop and wait for it before any power-off work. The wait runs outside
        // lifecycleSync (see StopRunLoop). Ownership is then claimed so a new loop cannot
        // start, and the flush/reset/pattern body runs without holding the lock.
        AcquireQuiescentOwnership(cancellationToken);
        try
        {
            PowerOnMemoryPattern pattern = CreatePowerOnPattern(logDerivedSeed: true);
            RunAsMachine(() =>
            {
                FlushStorage();
                PowerOnResetDevices([]);
                Scheduler.FlushPending(keepDeferredWork: false);
                ApplyPowerOnPattern(pattern);
                SetState(MachineState.Off);
            });
        }
        finally
        {
            ReleaseQuiescentWork();
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void InsertSlotCard(int slot, ISlotCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        ThrowIfDisposed();
        ThrowIfNotOffForSlotChanges();

        if (GetComponent<ISlotManager>() is not ISlotManager slotManager)
        {
            throw new InvalidOperationException("No slot manager available on this machine.");
        }

        slotManager.Install(slot, card);
        scheduledDevices.Add(card);
        try
        {
            card.Initialize(this);
            RegisterSlotCardInDeviceRegistry(slot, card);
        }
        finally
        {
            FlushOffStateSchedulerQueue();
        }
    }

    /// <inheritdoc />
    public void RemoveSlotCard(int slot)
    {
        ThrowIfDisposed();
        ThrowIfNotOffForSlotChanges();

        if (GetComponent<ISlotManager>() is not ISlotManager slotManager)
        {
            throw new InvalidOperationException("No slot manager available on this machine.");
        }

        var card = slotManager.GetCard(slot);
        if (card is null)
        {
            return;
        }

        FlushStorageForCard(card);

        slotManager.Remove(slot);
        scheduledDevices.Remove(card);

        // Unregister before disposal so a throwing Dispose cannot leave a stale registry entry
        // or stale slot traps.
        GetComponent<IDriveControllerRegistry>()?.Remove(card);
        UnregisterSlotCardFromDeviceRegistry(slot, card);
        GetComponent<ITrapRegistry>()?.UnregisterSlotTraps(slot);
        try
        {
            DisposeSlotCard(card);
        }
        finally
        {
            FlushOffStateSchedulerQueue();
        }
    }

    /// <inheritdoc />
    public void Halt()
    {
        if (state == MachineState.Off)
        {
            return;
        }

        // Force CPU into halted state (equivalent to STP). the halt reason is CPU state, so it
        // is applied on the machine thread (immediately when quiescent, otherwise at the next
        // instruction boundary or when the loop exits).
        Post(() => Cpu.HaltReason = HaltState.Stp);
        StopRunLoop();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposeState, 1) != 0)
        {
            return;
        }

        Stop();
        Signals.SignalChanged -= OnSignalChanged;
        FlushStorageForDispose();

        foreach (var disposable in components.OfType<IDisposable>().Reverse())
        {
            try
            {
                disposable.Dispose();
            }
            catch (Exception ex) when (ex is not (
                OutOfMemoryException
                or AccessViolationException
                or InvalidProgramException
                or BadImageFormatException))
            {
                logger.Warning(
                    ex,
                    "Disposable component {ComponentType} threw {ExceptionType} during machine disposal.",
                    disposable.GetType().FullName,
                    ex.GetType().Name);
            }
        }

        DisposeInstalledSlotCards();
    }

    /// <inheritdoc />
    public T? GetComponent<T>()
        where T : class
    {
        return components.OfType<T>().FirstOrDefault();
    }

    /// <inheritdoc />
    public IEnumerable<T> GetComponents<T>()
        where T : class
    {
        return components.OfType<T>();
    }

    /// <inheritdoc />
    public bool HasComponent<T>()
        where T : class
    {
        return components.OfType<T>().Any();
    }

    /// <inheritdoc />
    public void AddComponent<T>(T component)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(component, nameof(component));
        components.Add(component);
    }

    /// <summary>
    /// Adds a scheduled device to the machine for initialization.
    /// </summary>
    /// <param name="device">The device to add.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="device"/> is <see langword="null"/>.</exception>
    internal void AddScheduledDevice(IScheduledDevice device)
    {
        ArgumentNullException.ThrowIfNull(device, nameof(device));
        scheduledDevices.Add(device);
    }

    /// <summary>
    /// Initializes all scheduled devices with this machine as the event context.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is called once by the builder after all components are assembled.
    /// Devices use this to store references to system services and schedule
    /// their initial events.
    /// </para>
    /// <para>
    /// For subsequent power-on (hard) resets, <see cref="PowerOnResetDevices"/> calls each
    /// device's <see cref="IPeripheral.Reset"/> method instead, returning it to power-on
    /// state and rescheduling events without repeating one-time initialization (ROM
    /// registration, swap group lookup, etc.).
    /// </para>
    /// </remarks>
    internal void InitializeDevices()
    {
        foreach (var device in scheduledDevices)
        {
            device.Initialize(this);
        }
    }

    /// <summary>
    /// Returns every scheduled device and installed slot card to its power-on state, each exactly once.
    /// </summary>
    /// <param name="cardsAlreadyReset">
    /// Slot cards that already received their power-on <see cref="IPeripheral.Reset"/> as their
    /// RESET-signal response from the slot manager, and must not be reset a second time.
    /// </param>
    /// <remarks>
    /// <para>
    /// Called by a hard reset while the RESET line is held, after the scheduler flush, so devices
    /// reschedule their periodic events (e.g., VideoDevice reschedules VBLANK).
    /// </para>
    /// <para>
    /// This is distinct from <see cref="InitializeDevices"/>, which performs
    /// one-time setup during machine construction and should not be called again.
    /// </para>
    /// </remarks>
    private void PowerOnResetDevices(IReadOnlyCollection<ISlotCard> cardsAlreadyReset)
    {
        var done = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var card in cardsAlreadyReset)
        {
            done.Add(card);
        }

        foreach (var device in scheduledDevices)
        {
            if (device is IPeripheral peripheral && done.Add(peripheral))
            {
                peripheral.Reset();
            }
        }

        if (GetComponent<ISlotManager>() is { } slotManager)
        {
            foreach (var card in slotManager.Slots.Values)
            {
                if (done.Add(card))
                {
                    card.Reset();
                }
            }
        }

        // Components that are not peripherals (KeyboardInput) still have host-side state to drop.
        foreach (var component in components)
        {
            if (component is IPowerOnReset powerOn && done.Add(component))
            {
                powerOn.PowerOnReset();
            }
        }
    }

    private async Task PowerOnCoreAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PowerOnMemoryPattern pattern = CreatePowerOnPattern(logDerivedSeed: true);
        await Task.Yield();

        Post(() =>
        {
            ApplyPowerOnPattern(pattern);
            PowerOnResetDevices([]);
            powerOnResetPending = true;
            ExecuteResetPulse(
                () => Signals.Assert(SignalLine.Reset, MachineResetSourceId, Scheduler.Now),
                () => Signals.Deassert(SignalLine.Reset, MachineResetSourceId, Scheduler.Now),
                false);
        });
        SetState(MachineState.Stopped);
    }

    /// <summary>
    /// Builds the pattern applied at power-on and power-off.
    /// </summary>
    /// <param name="logDerivedSeed">
    /// When <see langword="true"/> and <see cref="PowerOnMemorySeed"/> is <see langword="null"/>,
    /// logs the host-clock seed so the run can be reproduced.
    /// </param>
    /// <returns>The pattern, including the seed that will actually be applied.</returns>
    private PowerOnMemoryPattern CreatePowerOnPattern(bool logDerivedSeed)
    {
        if (powerOnMemorySeed is { } fixedSeed)
        {
            return new PowerOnMemoryPattern(powerOnMemoryPattern.Kind, fixedSeed);
        }

        int seed = unchecked((int)Environment.TickCount64);
        if (logDerivedSeed)
        {
            logger.Information(
                "Power-on memory seed {Seed} for pattern {Pattern}.",
                seed,
                powerOnMemoryPattern.Kind);
        }

        return new PowerOnMemoryPattern(powerOnMemoryPattern.Kind, seed);
    }

    private void ApplyPowerOnPattern(PowerOnMemoryPattern? pattern = null)
    {
        PowerOnMemoryPattern selected = pattern ?? CreatePowerOnPattern(logDerivedSeed: true);
        bool anyRegistered = false;
        foreach (var memory in components.OfType<IHardResetMemory>())
        {
            memory.ApplyPowerOnPattern(selected);
            anyRegistered = true;
        }

        // Minimal machines have no registered RAM component. The bus clear is the only
        // backing store those machines expose, for every pattern kind.
        if (!anyRegistered)
        {
            Bus.Clear();
        }
    }

    /// <summary>
    /// Flushes every mounted drive. Failures propagate as thrown by the controller
    /// (<see cref="IOException"/>, <see cref="UnauthorizedAccessException"/>), not wrapped.
    /// Media stays mounted.
    /// </summary>
    private void FlushStorage()
    {
        foreach (var storage in EnumerateFlushableStorage())
        {
            for (int drive = 0; drive < storage.DriveCount; drive++)
            {
                storage.Flush(drive);
            }
        }
    }

    private void FlushStorageForDispose()
    {
        foreach (var storage in EnumerateFlushableStorage())
        {
            for (int driveIndex = 0; driveIndex < storage.DriveCount; driveIndex++)
            {
                try
                {
                    storage.Flush(driveIndex);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
                {
                    logger.Warning(
                        ex,
                        "Failed to flush controller {ControllerType} drive {DriveIndex} during machine disposal.",
                        storage.GetType().FullName,
                        driveIndex);
                }
            }
        }
    }

    private IEnumerable<IFlushableStorage> EnumerateFlushableStorage()
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var storage in components.OfType<IFlushableStorage>())
        {
            if (seen.Add(storage))
            {
                yield return storage;
            }
        }

        if (GetComponent<ISlotManager>() is { } slotManager)
        {
            foreach (var card in slotManager.Slots.Values)
            {
                if (card is IFlushableStorage storage && seen.Add(card))
                {
                    yield return storage;
                }
            }
        }
    }

    private void ClearHardResetMemory()
    {
        bool anyRegistered = false;
        foreach (var memory in components.OfType<IHardResetMemory>())
        {
            memory.ClearForHardReset();
            anyRegistered = true;
        }

        // Fallback for minimal machines that do not yet expose direct RAM components.
        if (!anyRegistered)
        {
            Bus.Clear();
        }
    }

    /// <summary>
    /// Marshals a RESET pulse (assert, hold, release) onto the machine thread.
    /// </summary>
    /// <param name="assertLine">Drives the RESET line low through some source.</param>
    /// <param name="releaseLine">Releases that source.</param>
    /// <param name="hardReset">Whether to also perform a power-on (hard) reset while the line is held.</param>
    private void PulseResetCore(Action assertLine, Action releaseLine, bool hardReset)
    {
        Post(() => ExecuteResetPulse(assertLine, releaseLine, hardReset));
    }

    /// <summary>
    /// Performs a RESET pulse on the machine thread.
    /// </summary>
    /// <param name="assertLine">Drives the RESET line low through some source.</param>
    /// <param name="releaseLine">Releases that source.</param>
    /// <param name="hardReset">Whether to also perform a power-on (hard) reset while the line is held.</param>
    /// <remarks>
    /// <para>
    /// Reset works like the real button: it never changes the run state. When the machine is
    /// running (this executes inside the run loop), the line is held for
    /// <see cref="ResetHoldCycles"/> CPU cycles by a scheduled release and the CPU then runs its
    /// reset sequence and continues into the ROM reset handler. When the machine is stopped or
    /// paused, the hold window and the reset sequence are stepped here and execution stops with
    /// PC at the reset vector.
    /// </para>
    /// </remarks>
    private void ExecuteResetPulse(Action assertLine, Action releaseLine, bool hardReset)
    {
        bool lineWasHeld = Signals.IsAsserted(SignalLine.Reset);
        assertLine();

        if (hardReset)
        {
            // Cards the slot manager power-on reset as their RESET response (only when the
            // line transitioned just now) must not be reset again.
            IReadOnlyCollection<ISlotCard> cardsAlreadyReset = !lineWasHeld && Signals.IsAsserted(SignalLine.Reset)
                ? GetSlotCardsResetBySignal()
                : [];
            ClearHardResetMemory();
            PowerOnResetDevices(cardsAlreadyReset);
            powerOnResetPending = true;
        }

        if (cpuStepDepth > 0 && activeLoopGeneration != 0 && state == MachineState.Running)
        {
            // Inside the running loop: let the CPU hold through the window, then release.
            ScheduleResetRelease(releaseLine);
            return;
        }

        if (cpuStepDepth > 0)
        {
            // Inside a step that is not part of a running loop (e.g., a callback during Step()
            // or while the loop winds down): finish the pulse once that step has unwound.
            deferredWork.Enqueue(() => CompleteResetPulse(releaseLine));
            return;
        }

        CompleteResetPulse(releaseLine);
    }

    /// <summary>
    /// Steps the hold window, releases the line and steps the reset sequence (machine thread, no CPU step on the stack).
    /// </summary>
    /// <param name="releaseLine">Releases the source that is holding the line.</param>
    private void CompleteResetPulse(Action releaseLine)
    {
        cpuStepDepth++;
        try
        {
            for (int i = 0; i < ResetHoldCycles; i++)
            {
                Cpu.Step();
            }

            bool powerOn = powerOnResetPending;
            releaseLine();

            // Advance exactly the reset release sequence and stop there. A power-on reset
            // (first reset or --hard) already initialized the CPU when the line released.
            if (!powerOn && !Signals.IsAsserted(SignalLine.Reset))
            {
                Cpu.Step();
            }
        }
        finally
        {
            cpuStepDepth--;
        }
    }

    private void ScheduleResetRelease(Action releaseLine)
    {
        // A second pulse during the hold window extends the hold and releases every source together.
        if (pendingResetRelease is { } previous)
        {
            Scheduler.Cancel(previous);
        }

        pendingResetReleaseAction += releaseLine;
        pendingResetRelease = Scheduler.ScheduleAfter(
            ResetHoldCycles,
            ScheduledEventKind.DeviceTimer,
            priority: int.MinValue,
            _ => FirePendingResetRelease(),
            tag: "reset-release");
    }

    private void FirePendingResetRelease()
    {
        var release = pendingResetReleaseAction;
        pendingResetRelease = null;
        pendingResetReleaseAction = null;
        release?.Invoke();
    }

    /// <summary>
    /// Completes a RESET pulse whose scheduled release has not fired when the run loop exits,
    /// so a reset is never left half-done (line held, PC not at the vector) once stopped.
    /// </summary>
    private void FinishPendingResetRelease()
    {
        if (pendingResetRelease is not { } handle)
        {
            return;
        }

        Scheduler.Cancel(handle);
        var release = pendingResetReleaseAction;
        pendingResetRelease = null;
        pendingResetReleaseAction = null;
        if (release is not null)
        {
            CompleteResetPulse(release);
        }
    }

    private List<ISlotCard> GetSlotCardsResetBySignal()
    {
        var cards = new List<ISlotCard>();
        if (GetComponent<ISlotManager>() is IResetReceiver and ISlotManager slotManager)
        {
            foreach (var card in slotManager.Slots.Values)
            {
                if (card is not IResetReceiver)
                {
                    cards.Add(card);
                }
            }
        }

        return cards;
    }

    private void OnSignalChanged(SignalLine line, bool asserted, int deviceId, Cycle cycle)
    {
        if (line != SignalLine.Reset)
        {
            return;
        }

        Debug.Assert(IsOwnerThread(), "RESET line changed off the machine thread while the machine is running.");

        if (asserted)
        {
            // Flush outstanding device work first; receivers then reset and reschedule.
            Scheduler.FlushPending();
            NotifyResetReceivers(asserted: true, cycle);
        }
        else
        {
            // Receivers (MMU, language card, slots) restore their post-reset state before
            // the CPU fetches the vector at its next instruction boundary.
            NotifyResetReceivers(asserted: false, cycle);

            if (powerOnResetPending)
            {
                // First reset after power-on (or a hard reset): initialize the CPU to its
                // power-on register state and load PC from the vector through the post-reset
                // banking. This replaces the warm reset sequence.
                powerOnResetPending = false;
                Cpu.Reset();
            }
        }
    }

    /// <summary>
    /// Executes the main run loop asynchronously with cycle-accurate throttling.
    /// </summary>
    /// <param name="generation">The generation token of this loop (from <see cref="TryBeginRunLoop"/>).</param>
    /// <param name="cancellationToken">Token to cancel execution.</param>
    /// <returns>A task that completes when the loop exits.</returns>
    /// <remarks>
    /// <para>
    /// When <see cref="ClockSpeedHz"/> is set to a positive value, the loop paces
    /// CPU execution so that emulated cycles match wall-clock time at the configured
    /// clock rate. For example, at 1,020,484 Hz (stock Pocket2e speed), the loop ensures
    /// that 1,020,484 emulated cycles elapse per second of real time.
    /// </para>
    /// <para>
    /// Throttling uses <see cref="CyclePacer"/>: about 1 ms guest-time slices, a pacing
    /// window that rebases when <see cref="ClockSpeedHz"/> changes, and a hybrid waiter
    /// that coarse-sleeps only when the remainder exceeds OS timer granularity and then
    /// finishes with a high-resolution yield/spin tail. Unthrottled execution
    /// (<see cref="ClockSpeedHz"/> of 0) skips waiting and yields every
    /// <see cref="YieldIntervalCycles"/> cycles.
    /// </para>
    /// <para>
    /// Instructions run in synchronous slices (<see cref="RunSlice"/>) that mark the thread as
    /// the machine thread; the marker is cleared across each await because the continuation
    /// may resume on a different thread pool thread. Cancellation is observed between slices.
    /// </para>
    /// </remarks>
    private async Task ExecuteLoopAsync(int generation, CancellationToken cancellationToken)
    {
        try
        {
            var pacer = new CyclePacer();
            Func<bool> shouldContinue = ContinuePaceWait;

            while (!cancellationToken.IsCancellationRequested)
            {
                long clockSpeed = ClockSpeedHz;
                int sliceBudget = CyclePacer.ComputeSliceCycleBudget(clockSpeed);
                var outcome = RunSlice(sliceBudget, out long sliceCycles);
                if (outcome == SliceOutcome.Exit)
                {
                    break;
                }

                if (outcome == SliceOutcome.Idle)
                {
                    // No events pending - yield to allow external interrupt injection
                    await Task.Yield();
                    continue;
                }

                clockSpeed = ClockSpeedHz;
                paceWaitClockHz = clockSpeed;
                await pacer.PaceAsync(sliceCycles, clockSpeed, shouldContinue, cancellationToken)
                    .ConfigureAwait(false);

                // Always hand off asynchronously so ResumeAsync/RunAsync return to the caller
                // even when the pacer wait itself completed by spinning on this thread.
                await Task.Yield();
            }

            // If we exited the loop, transition to appropriate state
            TransitionFromRunning(cancellationToken.IsCancellationRequested ? MachineState.Paused : MachineState.Stopped);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Task.Delay honors the token; treat cancellation as a pause rather than
            // leaving the machine stuck in Running if the exception escaped the loop.
            TransitionFromRunning(MachineState.Paused);
        }
        catch (Exception)
        {
            // An exception from Cpu.Step or a scheduled device callback (e.g. VBlank)
            // used to unwind the loop while state stayed Running. Leave the machine
            // Stopped (there is no Faulted state) and rethrow so BootCommand /
            // ResumeCommand still surface "Run error:" / "Resume error:".
            TransitionFromRunning(MachineState.Stopped);
            throw;
        }
        finally
        {
            EndRunLoop(generation);
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> while the run loop should keep waiting in the pacer.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the machine is still running, the CPU has not been asked to stop,
    /// and <see cref="ClockSpeedHz"/> still matches the rate this wait was started with.
    /// </returns>
    private bool ContinuePaceWait()
    {
        return state == MachineState.Running
            && !Cpu.IsStopRequested
            && ClockSpeedHz == paceWaitClockHz;
    }

    /// <summary>
    /// Runs instructions on the calling thread until the slice budget is used, the CPU idles in
    /// WAI with nothing scheduled, or the loop must exit.
    /// </summary>
    /// <param name="cycleBudget">The maximum instruction cycles to consume in this slice.</param>
    /// <param name="cycles">The cycles consumed by instructions in this slice.</param>
    /// <returns>Why the slice ended.</returns>
    private SliceOutcome RunSlice(int cycleBudget, out long cycles)
    {
        cycles = 0;
        var previous = executingMachine;
        executingMachine = this;
        cpuStepDepth++;
        try
        {
            // A CPU that services requests at instruction boundaries (through
            // SignalBus.ServiceRequests) picks them up within one instruction; slice
            // boundaries are the fallback for CPUs or signal buses that do not.
            if (!pendingRequests.IsEmpty)
            {
                DrainRequests();
            }

            // Execute in a loop until stopped
            while (state == MachineState.Running && !Cpu.IsStopRequested)
            {
                var result = Cpu.Step();

                // Handle WAI state specially - use scheduler to advance time efficiently
                if (result.State == CpuRunState.WaitingForInterrupt)
                {
                    // When CPU is waiting for interrupt, jump to next scheduled event
                    // This allows devices (video refresh, timers, etc.) to fire and potentially
                    // trigger interrupts that will wake the CPU from WAI state
                    if (!Scheduler.JumpToNextEventAndDispatch())
                    {
                        // No events pending - need to wait for external interrupt
                        return SliceOutcome.Idle;
                    }

                    // After dispatching event, loop will call Step() again
                    // If an interrupt was signaled, Step() will process it and clear WAI state
                    continue;
                }

                // Check for halt conditions (STP instruction or true halt)
                if (result.State == CpuRunState.Stopped || result.State == CpuRunState.Halted)
                {
                    return SliceOutcome.Exit;
                }

                cycles += (long)result.CyclesConsumed.Value;
                if (cycles >= cycleBudget)
                {
                    return SliceOutcome.Yield;
                }
            }

            return SliceOutcome.Exit;
        }
        finally
        {
            cpuStepDepth--;
            executingMachine = previous;
        }
    }

    /// <summary>
    /// Steps the CPU once on the calling thread as the machine thread, then runs work deferred
    /// by callbacks during that step.
    /// </summary>
    /// <returns>The step result.</returns>
    private CpuStepResult StepCpu()
    {
        var previous = executingMachine;
        executingMachine = this;
        try
        {
            CpuStepResult result;
            cpuStepDepth++;
            try
            {
                result = Cpu.Step();
            }
            finally
            {
                cpuStepDepth--;
            }

            if (cpuStepDepth == 0)
            {
                DrainDeferredWork();
            }

            return result;
        }
        finally
        {
            executingMachine = previous;
        }
    }

    /// <summary>
    /// Invoked by the CPU at an instruction boundary when a service request is pending.
    /// </summary>
    private void OnServiceRequested()
    {
        if (pendingRequests.IsEmpty)
        {
            return;
        }

        if (executingMachine != this || state != MachineState.Running)
        {
            // Either the CPU is being stepped outside the machine's control, or the run loop is
            // winding down (Stop/Pause requested). Leave the requests for the loop exit, which
            // runs them with no CPU step on the stack.
            concreteSignals?.RequestService();
            return;
        }

        DrainRequests();
    }

    private void DrainRequests()
    {
        while (pendingRequests.TryDequeue(out var request))
        {
            try
            {
                request();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                // Eject and mount posts are host requests. Cpu.Step and scheduled device
                // callbacks do not use this queue. Fatal exceptions are outside the filter
                // and still stop the run loop.
                logger.Warning(
                    ex,
                    "Posted host request failed and was ignored so the run loop can continue.");
            }
        }
    }

    private void DrainDeferredWork()
    {
        while (deferredWork.TryDequeue(out var work))
        {
            work();
        }
    }

    private void NotifyResetReceivers(bool asserted, Cycle cycle)
    {
        foreach (var receiver in CollectResetReceivers())
        {
            if (asserted)
            {
                receiver.OnResetAsserted(cycle);
            }
            else
            {
                receiver.OnResetReleased(cycle);
            }
        }
    }

    /// <summary>
    /// Collects the RESET receivers in delivery order, each exactly once.
    /// </summary>
    /// <returns>The receivers: the memory bus, then components, then scheduled devices.</returns>
    /// <remarks>
    /// <para>
    /// The memory bus is notified first when it implements <see cref="IResetReceiver"/>, even
    /// though it is not stored in the component bucket. Components follow, then scheduled devices.
    /// </para>
    /// <para>
    /// Slot cards installed in a slot manager that is itself a receiver are excluded: on the
    /// IIe the line reaches each card through slot pin 31, so the slot manager delivers RESET
    /// to its cards (including cards added with <c>WithCard</c>, which are not scheduled
    /// devices). Profile-built cards are also scheduled devices, and would otherwise be
    /// notified twice.
    /// </para>
    /// </remarks>
    private List<IResetReceiver> CollectResetReceivers()
    {
        HashSet<ISlotCard>? cardsViaSlots = null;
        if (GetComponent<ISlotManager>() is IResetReceiver and ISlotManager slotManager)
        {
            cardsViaSlots = new HashSet<ISlotCard>(slotManager.Slots.Values, ReferenceEqualityComparer.Instance);
        }

        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var receivers = new List<IResetReceiver>();

        // The MMU is not in the component bucket. Reset still clears its fault registers.
        if (Bus is IResetReceiver busReceiver && seen.Add(Bus))
        {
            receivers.Add(busReceiver);
        }

        foreach (var candidate in components.Concat<object>(scheduledDevices))
        {
            if (candidate is IResetReceiver receiver
                && !(candidate is ISlotCard card && cardsViaSlots is not null && cardsViaSlots.Contains(card))
                && seen.Add(candidate))
            {
                receivers.Add(receiver);
            }
        }

        return receivers;
    }

    /// <summary>
    /// Claims the CPU for a new run loop.
    /// </summary>
    /// <param name="requirePaused">
    /// <see langword="true"/> for resume (only from <see cref="MachineState.Paused"/>);
    /// <see langword="false"/> for run (from any state other than <see cref="MachineState.Running"/>).
    /// </param>
    /// <param name="generation">The new loop's generation token.</param>
    /// <returns><see langword="true"/> if a loop may start; <see langword="false"/> if the call is a no-op.</returns>
    /// <remarks>
    /// Waits for a previous loop that has been asked to stop but has not exited yet, so two loops
    /// never drive one CPU. Refuses to start a loop from the machine thread itself (a scheduled
    /// callback or posted action), which would nest the run loop inside a CPU step.
    /// </remarks>
    private bool TryBeginRunLoop(bool requirePaused, out int generation)
    {
        generation = 0;
        if (executingMachine == this)
        {
            return false;
        }

        bool raiseRunning = false;
        while (true)
        {
            Task waitTask;
            lock (lifecycleSync)
            {
                if (state == MachineState.Off)
                {
                    throw new InvalidOperationException("Machine is off. Use 'power --on' (or 'boot') first.");
                }

                bool allowed = requirePaused ? state == MachineState.Paused : state != MachineState.Running;
                if (!allowed)
                {
                    return false;
                }

                if (activeLoopGeneration == 0 && quiescentWork == 0)
                {
                    generation = ++lastLoopGeneration;
                    activeLoopGeneration = generation;
                    Cpu.ClearStopRequest();
                    if (state != MachineState.Running)
                    {
                        state = MachineState.Running;
                        raiseRunning = true;
                    }

                    break;
                }

                // A previous loop is winding down, or a quiescent owner holds the CPU.
                waitTask = lifecycleChanged.Task;
            }

            waitTask.Wait();
        }

        if (raiseRunning)
        {
            StateChanged?.Invoke(MachineState.Running);
        }

        return true;
    }

    /// <summary>
    /// Releases the CPU at the end of a run loop.
    /// </summary>
    /// <param name="generation">The generation of the loop that is exiting.</param>
    /// <remarks>
    /// Before releasing, completes a RESET pulse still in its hold window and runs requests that
    /// were posted while the loop was winding down, with no CPU step on the stack. A stale loop
    /// (generation mismatch) never clears another loop's ownership. The previous lifecycle signal
    /// is completed even when that wind-down work throws, so a waiter that already observed it
    /// is not left blocked after the signal has been swapped out.
    /// </remarks>
    private void EndRunLoop(int generation)
    {
        TaskCompletionSource? signal = null;
        try
        {
            lock (lifecycleSync)
            {
                if (activeLoopGeneration != generation)
                {
                    return;
                }

                try
                {
                    RunAsMachine(() =>
                    {
                        FinishPendingResetRelease();
                        DrainRequests();
                        DrainDeferredWork();
                    });
                }
                finally
                {
                    activeLoopGeneration = 0;
                    signal = lifecycleChanged;
                    lifecycleChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
        }
        finally
        {
            signal?.TrySetResult();
        }
    }

    /// <summary>
    /// Waits until the run loop with the given generation has exited.
    /// </summary>
    /// <param name="generation">The loop to wait for (0 when none was active).</param>
    /// <remarks>
    /// Only that loop is waited for: if another thread resumes the machine meanwhile, the new
    /// loop is that thread's, and waiting for it would block until someone else stops it.
    /// </remarks>
    private void WaitForRunLoopToExit(int generation)
    {
        // Never wait for the loop from inside it (e.g., Stop() from a scheduled callback):
        // the stop request is enough, and the loop exits after the current instruction.
        if (generation == 0 || executingMachine == this)
        {
            return;
        }

        while (true)
        {
            Task waitTask;
            lock (lifecycleSync)
            {
                if (activeLoopGeneration != generation)
                {
                    return;
                }

                waitTask = lifecycleChanged.Task;
            }

            waitTask.Wait();
        }
    }

    /// <summary>
    /// Throws when this machine has already been disposed.
    /// </summary>
    /// <exception cref="ObjectDisposedException">Thrown when <see cref="Dispose"/> has already run.</exception>
    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref disposeState) != 0)
        {
            throw new ObjectDisposedException(nameof(Machine));
        }
    }

    /// <summary>
    /// Moves the machine to <see cref="MachineState.Stopped"/>, requests the CPU to stop, and
    /// waits for the active run loop (if any) to exit.
    /// </summary>
    private void ThrowIfOff()
    {
        if (state == MachineState.Off)
        {
            throw new InvalidOperationException(
                "Machine is off. Use 'power --on' (or 'boot') first.");
        }
    }

    private void ThrowIfNotOffForSlotChanges()
    {
        if (state != MachineState.Off)
        {
            throw new InvalidOperationException(SlotChangesRequireOffMessage);
        }
    }

    /// <summary>
    /// Drops every pending scheduler event, including deferred work.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An off machine keeps an empty scheduler queue, the same rule startup and power-off
    /// enforce with <see cref="IScheduler.FlushPending"/>. Slot-card initialization and disposal
    /// may schedule periodic or deferred work while the machine is still off.
    /// </para>
    /// <para>
    /// Those events are discarded here rather than left queued. Power-on calls
    /// <see cref="IPeripheral.Reset"/>, which re-arms periodic device work. Work that was
    /// queued only for the insert or remove does not survive.
    /// </para>
    /// </remarks>
    private void FlushOffStateSchedulerQueue()
    {
        RunAsMachine(() => Scheduler.FlushPending(keepDeferredWork: false));
    }

    private void RegisterSlotCardInDeviceRegistry(int slot, ISlotCard card)
    {
        int id = Devices.GenerateId();
        Devices.Register(id, card.DeviceType, card.Name, CreateSlotCardWiringPath(slot, card.DeviceType));
    }

    private void UnregisterSlotCardFromDeviceRegistry(int slot, ISlotCard card)
    {
        string wiringPath = CreateSlotCardWiringPath(slot, card.DeviceType);
        foreach (var device in Devices.GetAll())
        {
            if (string.Equals(device.WiringPath, wiringPath, StringComparison.Ordinal))
            {
                Devices.Unregister(device.Id);
                break;
            }
        }
    }

    private void FlushStorageForCard(ISlotCard card)
    {
        if (card is not IFlushableStorage flushable)
        {
            return;
        }

        try
        {
            for (int driveIndex = 0; driveIndex < flushable.DriveCount; driveIndex++)
            {
                flushable.Flush(driveIndex);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Warning(
                ex,
                "Failed to flush slot card {DeviceType} in slot {SlotNumber} before removal.",
                card.DeviceType,
                card.SlotNumber);
            throw;
        }
    }

    private void DisposeInstalledSlotCards()
    {
        if (GetComponent<ISlotManager>() is not ISlotManager slotManager)
        {
            return;
        }

        HashSet<object> disposedComponents = new(components, ReferenceEqualityComparer.Instance);
        foreach (ISlotCard card in slotManager.Slots.Values.ToArray())
        {
            if (disposedComponents.Contains(card) || card is not IDisposable disposable)
            {
                continue;
            }

            try
            {
                disposable.Dispose();
            }
            catch (Exception ex) when (ex is not (
                OutOfMemoryException
                or AccessViolationException
                or InvalidProgramException
                or BadImageFormatException))
            {
                logger.Warning(
                    ex,
                    "Disposable slot card {DeviceType} in slot {SlotNumber} threw {ExceptionType} during machine disposal.",
                    card.DeviceType,
                    card.SlotNumber,
                    ex.GetType().Name);
            }
        }
    }

    private void DisposeSlotCard(ISlotCard card)
    {
        if (card is not IDisposable disposable)
        {
            return;
        }

        try
        {
            disposable.Dispose();
        }
        catch (Exception ex) when (ex is not (
            OutOfMemoryException
            or AccessViolationException
            or InvalidProgramException
            or BadImageFormatException))
        {
            logger.Warning(
                ex,
                "Failed to dispose slot card {DeviceType} in slot {SlotNumber} during removal.",
                card.DeviceType,
                card.SlotNumber);
            throw;
        }
    }

    private string CreateSlotCardWiringPath(int slot, string cardType)
    {
        return $"Slot/{slot}/{cardType}";
    }

    private void StopRunLoop()
    {
        int generation;
        bool changed;
        lock (lifecycleSync)
        {
            if (state == MachineState.Off && activeLoopGeneration == 0)
            {
                return;
            }

            if (state == MachineState.Stopped && activeLoopGeneration == 0)
            {
                return;
            }

            changed = state != MachineState.Stopped;
            state = MachineState.Stopped;

            // Under the lock, so a concurrent Run/Resume (which clears the stop request under
            // the same lock) cannot have its fresh loop stopped by this request.
            Cpu.RequestStop();
            generation = activeLoopGeneration;
        }

        if (changed)
        {
            StateChanged?.Invoke(MachineState.Stopped);
        }

        WaitForRunLoopToExit(generation);
    }

    /// <summary>
    /// Atomically moves the machine out of <see cref="MachineState.Running"/> and requests the
    /// CPU to stop.
    /// </summary>
    /// <param name="newState">The state to enter.</param>
    /// <param name="generation">The run loop that was active, to wait for.</param>
    /// <returns><see langword="true"/> if the machine was running.</returns>
    private bool TryLeaveRunning(MachineState newState, out int generation)
    {
        lock (lifecycleSync)
        {
            generation = activeLoopGeneration;
            if (state != MachineState.Running)
            {
                return false;
            }

            state = newState;
            Cpu.RequestStop();
        }

        StateChanged?.Invoke(newState);
        return true;
    }

    /// <summary>
    /// Stops any run loop, then claims quiescent ownership so the caller can mutate the CPU
    /// without holding <see cref="lifecycleSync"/>.
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait for a loop that must be stopped again.</param>
    private void AcquireQuiescentOwnership(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StopRunLoop();

            Task? waitTask = null;
            lock (lifecycleSync)
            {
                if (activeLoopGeneration != 0)
                {
                    // A loop started in the gap after StopRunLoop returned. Stop it again.
                    continue;
                }

                if (quiescentWork == 0)
                {
                    quiescentWork = 1;
                    return;
                }

                waitTask = lifecycleChanged.Task;
            }

            waitTask.Wait(cancellationToken);
        }
    }

    /// <summary>
    /// Drops a claim taken by <see cref="AcquireQuiescentOwnership"/> or <see cref="Post"/>
    /// and wakes threads waiting to run or step.
    /// </summary>
    private void ReleaseQuiescentWork()
    {
        TaskCompletionSource signal;
        lock (lifecycleSync)
        {
            quiescentWork = 0;
            signal = lifecycleChanged;
            lifecycleChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        signal.TrySetResult();
    }

    private void RunAsMachine(Action action)
    {
        var previous = executingMachine;
        executingMachine = this;
        try
        {
            action();
        }
        finally
        {
            executingMachine = previous;
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> when the calling thread may mutate machine state: it is the
    /// machine thread, or no run loop is active (the machine is quiescent).
    /// </summary>
    /// <returns>Whether the caller owns the machine's single-threaded components.</returns>
    private bool IsOwnerThread()
    {
        return executingMachine == this || Volatile.Read(ref activeLoopGeneration) == 0;
    }

    /// <summary>
    /// Atomically moves the machine out of <see cref="MachineState.Running"/>.
    /// </summary>
    /// <param name="newState">The state to enter.</param>
    /// <returns><see langword="true"/> if the machine was running and the state changed.</returns>
    private bool TransitionFromRunning(MachineState newState)
    {
        lock (lifecycleSync)
        {
            if (state != MachineState.Running)
            {
                return false;
            }

            state = newState;
        }

        StateChanged?.Invoke(newState);
        return true;
    }

    private void SetState(MachineState newState)
    {
        bool changed;
        lock (lifecycleSync)
        {
            changed = state != newState;
            state = newState;
        }

        if (changed)
        {
            StateChanged?.Invoke(newState);
        }
    }
}