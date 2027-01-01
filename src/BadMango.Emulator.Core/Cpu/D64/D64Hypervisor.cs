// <copyright file="D64Hypervisor.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// D64 hypervisor that owns the shared catalog, partition lifecycle, timers and host reports.
/// </summary>
public sealed partial class D64Hypervisor : IDisposable
{
    /// <summary>
    /// Private signal-bus source id dedicated to firmware <c>SetSignal</c>.
    /// </summary>
    public const int FirmwareSignalSourceId = int.MinValue + 3;

    private readonly Dictionary<int, ulong> armedTimers = [];
    private readonly Queue<D64PendingHostNotice> deferredNotices = [];
    private readonly ID64RootTimebase rootTimebase;
    private readonly ID64PartitionFactory? partitionFactory;
    private readonly ID64HostNotificationReceiver notifications;
    private bool anyTimerArmed;
    private CpuD64? cpu;
    private int nextPartitionIndex = D64Constants.MinimumPartitionIndex;
    private bool ready;
    private bool hostFailed;
    private bool hostFailureNotified;
    private bool disposed;
    private ulong recordedFar;
    private ulong recordedFsc;
    private D64PendingHostNotice? lastNotice;

    /// <summary>
    /// Initializes a new instance of the <see cref="D64Hypervisor"/> class.
    /// </summary>
    /// <param name="rootTimebase">The root timebase used by <c>ReadRootTime</c> and timers.</param>
    /// <param name="partitionFactory">The Milestone 1 <c>Create</c> callout, or <see langword="null"/>.</param>
    /// <param name="notificationReceiver">The host notification receiver, or <see langword="null"/>.</param>
    public D64Hypervisor(
        ID64RootTimebase rootTimebase,
        ID64PartitionFactory? partitionFactory = null,
        ID64HostNotificationReceiver? notificationReceiver = null)
    {
        ArgumentNullException.ThrowIfNull(rootTimebase);
        this.rootTimebase = rootTimebase;
        this.partitionFactory = partitionFactory;
        notifications = notificationReceiver ?? D64NullHostNotificationReceiver.Instance;
        Catalog = new D64HostServiceCatalog();
        HypervisorLock = new Lock();
    }

    /// <summary>Gets the shared catalog for services 1–12.</summary>
    public D64HostServiceCatalog Catalog { get; }

    /// <summary>Gets the hypervisor lock.</summary>
    public Lock HypervisorLock { get; }

    /// <summary>Gets a value indicating whether firmware has reported ready.</summary>
    public bool IsReady => ready;

    /// <summary>Gets a value indicating whether the host has failed.</summary>
    public bool IsHostFailed => hostFailed;

    /// <summary>Gets the recorded host-failure <c>FAR</c>.</summary>
    public ulong RecordedFar => recordedFar;

    /// <summary>Gets the recorded host-failure <c>FSC</c>.</summary>
    public ulong RecordedFsc => recordedFsc;

    /// <summary>Gets the notice produced by the last dispatch, if any.</summary>
    internal D64PendingHostNotice? LastNotice => lastNotice;

    /// <summary>
    /// Counts attached partitions in any run state.
    /// </summary>
    /// <returns>The number of attached partitions.</returns>
    public int CountAttachedPartitions()
    {
        lock (HypervisorLock)
        {
            return cpu?.CountAttachedPartitions() ?? 0;
        }
    }

    /// <summary>
    /// Binds this hypervisor to the executing <see cref="CpuD64"/>.
    /// </summary>
    /// <param name="cpuD64">The CPU that owns the partition store and event context.</param>
    public void AttachCpu(CpuD64 cpuD64)
    {
        ArgumentNullException.ThrowIfNull(cpuD64);
        cpu = cpuD64;
        cpuD64.HypervisorLock = HypervisorLock;
    }

    /// <summary>
    /// Looks up a guest catalog operation. Services 10–12 return capability denied.
    /// </summary>
    /// <param name="service">The service id.</param>
    /// <param name="operation">The operation id.</param>
    /// <returns>The lookup result.</returns>
    public D64HvCallError GuestLookup(ushort service, ushort operation) => Catalog.GuestLookup(service, operation);

    /// <summary>
    /// Tries to read the earliest armed timer deadline.
    /// </summary>
    /// <param name="deadline">The earliest root-time deadline when a timer is armed.</param>
    /// <returns><see langword="true"/> when at least one timer is armed.</returns>
    public bool TryGetEarliestArmedDeadline(out ulong deadline)
    {
        lock (HypervisorLock)
        {
            if (armedTimers.Count == 0)
            {
                deadline = 0;
                return false;
            }

            deadline = ulong.MaxValue;
            foreach (ulong armedDeadline in armedTimers.Values)
            {
                if (armedDeadline < deadline)
                {
                    deadline = armedDeadline;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Checks armed timers against the current root time and queues firmware timer events.
    /// </summary>
    /// <remarks>
    /// When no timer is armed, this returns after confirming a CPU is attached, without reading the root timebase or taking <see cref="HypervisorLock"/>.
    /// </remarks>
    public void CheckTimers()
    {
        CpuD64 executingCpu = RequireCpu();
        if (!Volatile.Read(ref anyTimerArmed))
        {
            return;
        }

        ulong now = rootTimebase.NowNanoseconds;
        List<int>? fired = null;
        lock (HypervisorLock)
        {
            if (armedTimers.Count == 0)
            {
                return;
            }

            foreach ((int timerId, ulong deadline) in armedTimers)
            {
                if (deadline <= now)
                {
                    fired ??= [];
                    fired.Add(timerId);
                }
            }

            if (fired is null)
            {
                return;
            }

            foreach (int timerId in fired)
            {
                armedTimers.Remove(timerId);
            }

            RefreshArmedTimerFlag();
        }

        foreach (int timerId in fired)
        {
            executingCpu.QueueFirmwareTimer(timerId);
        }
    }

    /// <summary>
    /// Tries to read one partition's lifecycle state.
    /// </summary>
    /// <param name="partitionIndex">The partition index.</param>
    /// <param name="powerState">The power state.</param>
    /// <param name="runState">The run state.</param>
    /// <param name="grants">The grant mask.</param>
    /// <param name="epoch">The partition epoch.</param>
    /// <returns><see langword="true"/> when the partition exists.</returns>
    public bool TryGetPartitionState(
        int partitionIndex,
        out D64PartitionPowerState powerState,
        out D64PartitionRunState runState,
        out ulong grants,
        out ulong epoch)
    {
        D64Partition? partition = cpu?.FindPartition(partitionIndex);
        if (partition is null)
        {
            powerState = D64PartitionPowerState.Off;
            runState = D64PartitionRunState.Destroyed;
            grants = 0;
            epoch = 0;
            return false;
        }

        powerState = partition.PowerState;
        runState = partition.RunState;
        grants = partition.Grants;
        epoch = partition.Epoch;
        return true;
    }

    /// <summary>
    /// Clears readiness, host-failed state, timers and every partition.
    /// </summary>
    public void ResetHost()
    {
        lock (HypervisorLock)
        {
            ResetHostCore();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        ResetHost();
        disposed = true;
    }

    /// <summary>
    /// Dispatches one firmware <c>HVCALL</c>.
    /// </summary>
    /// <param name="cpuD64">The executing CPU.</param>
    /// <returns>The dispatch result.</returns>
    internal D64HvCallResult Dispatch(CpuD64 cpuD64)
    {
        lastNotice = null;
        ushort service = (ushort)cpuD64.GetRegister(0);
        ushort operation = (ushort)cpuD64.GetRegister(1);
        if (!D64HostServiceCatalog.IsDefinedService(service))
        {
            return D64HvCallResult.Fail(D64HvCallError.BadService);
        }

        if (!D64HostServiceCatalog.IsDefinedOperation(service, operation))
        {
            return D64HvCallResult.Fail(D64HvCallError.BadOperation);
        }

        D64HvCallError partitionError = CheckPartition(cpuD64, service, operation, out int partitionIndex, out D64Partition? partition);
        if (partitionError != D64HvCallError.None)
        {
            return D64HvCallResult.Fail(partitionError);
        }

        if (service <= 8)
        {
            ulong required = D64HostServiceCatalog.RequiredGrant(service, operation);
            if (required != 0 && (partition!.Grants & required) == 0)
            {
                return D64HvCallResult.Fail(D64HvCallError.CapabilityDenied);
            }
        }

        return service switch
        {
            9 => QueryCapabilities(partitionIndex, partition),
            10 => DispatchPartitionMemory(cpuD64, operation, partition!),
            11 => DispatchPartitionControl(cpuD64, operation, partitionIndex, partition),
            12 => DispatchHostControl(cpuD64, operation),
            _ => DispatchCatalogBackend(cpuD64, service, operation, partitionIndex),
        };
    }

    /// <summary>
    /// Invokes host notifications produced by the last dispatch, after the hypervisor lock is released.
    /// </summary>
    /// <param name="notice">The pending notice, or <see langword="null"/>.</param>
    internal void DeliverNotice(D64PendingHostNotice? notice)
    {
        if (notice is null)
        {
            return;
        }

        switch (notice.Kind)
        {
            case D64PendingHostNoticeKind.Partition:
                notifications.ReportNotice(notice.PartitionIndex, notice.ExitReason, notice.FaultingPc);
                break;
            case D64PendingHostNoticeKind.Timer:
                notifications.ReportTimerNotice(notice.TimerId, notice.PartitionIndex, notice.NoticeCode);
                break;
            case D64PendingHostNoticeKind.HostFailure:
                notifications.ReportHostFailure(notice.FaultAddress, notice.FaultStatus);
                break;
        }
    }

    /// <summary>
    /// Queues a notice raised while an Exit handler still holds the hypervisor lock.
    /// </summary>
    /// <param name="notice">The notice to deliver after the lock is released.</param>
    internal void QueueNotice(D64PendingHostNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        deferredNotices.Enqueue(notice);
    }

    /// <summary>
    /// Delivers notices queued during an Exit handler, after the hypervisor lock is released.
    /// </summary>
    internal void DeliverDeferredNotices()
    {
        while (deferredNotices.Count > 0)
        {
            D64PendingHostNotice notice = deferredNotices.Dequeue();
            try
            {
                DeliverNotice(notice);
            }
            catch (Exception ex) when (D64ContainableException.IsContainable(ex))
            {
                // A deferred notice failure must not escape IRET or RETX.
            }
        }
    }

    private D64HvCallError CheckPartition(
        CpuD64 cpuD64,
        ushort service,
        ushort operation,
        out int partitionIndex,
        out D64Partition? partition)
    {
        partitionIndex = 0;
        partition = null;
        int register = D64HostServiceCatalog.PartitionRegister(service, operation);
        if (register < 0)
        {
            return D64HvCallError.None;
        }

        ulong raw = cpuD64.GetRegister(register);
        if (raw > int.MaxValue)
        {
            return D64HvCallError.NotFound;
        }

        partitionIndex = (int)raw;
        bool firmwareSelf = service == 9 && operation == 0 && partitionIndex == 0;
        bool timerNoticeHost = service == 12 && operation == 6 && partitionIndex == 0;
        if (partitionIndex == 0)
        {
            return firmwareSelf || timerNoticeHost ? D64HvCallError.None : D64HvCallError.NotFound;
        }

        partition = cpuD64.FindPartition(partitionIndex);
        return partition is null ? D64HvCallError.NotFound : D64HvCallError.None;
    }

    private D64HvCallResult QueryCapabilities(int partitionIndex, D64Partition? partition)
    {
        ulong grants = partitionIndex == 0 ? D64Constants.FirmwareGrantMask : partition!.Grants;
        return D64HvCallResult.Success(D64Constants.CatalogVersion, grants);
    }

    private D64HvCallResult DispatchCatalogBackend(CpuD64 cpuD64, ushort service, ushort operation, int partitionIndex)
    {
        ID64HostServiceBackend? backend = Catalog.FindBackend(service, operation);
        if (backend is null)
        {
            return D64HvCallResult.Fail(D64HvCallError.Failed);
        }

        var call = new D64HostServiceCall(
            service,
            operation,
            partitionIndex,
            cpuD64.GetRegister(2),
            cpuD64.GetRegister(3),
            cpuD64.GetRegister(4),
            cpuD64.GetRegister(5),
            cpuD64.GetRegister(6),
            cpuD64.GetRegister(7));
        try
        {
            D64HvCallError error = backend.Execute(call);
            return error == D64HvCallError.None
                ? D64HvCallResult.Success(call.Result1, call.Result2, call.Result3, call.Result4, call.Result5)
                : D64HvCallResult.Fail(error);
        }
        catch (Exception ex) when (D64ContainableException.IsContainable(ex))
        {
            // Backend failures after validation become Failed so the host process stays up.
            return D64HvCallResult.Fail(D64HvCallError.Failed);
        }
    }

    private CpuD64 RequireCpu() =>
        cpu ?? throw new InvalidOperationException("The hypervisor is not attached to a CpuD64.");

    private void RefreshArmedTimerFlag() =>
        Volatile.Write(ref anyTimerArmed, armedTimers.Count != 0);

    private void ResetHostCore()
    {
        if (cpu is not null)
        {
            cpu.ReleaseAllPartitions();
        }

        armedTimers.Clear();
        RefreshArmedTimerFlag();
        deferredNotices.Clear();
        nextPartitionIndex = D64Constants.MinimumPartitionIndex;
        ready = false;
        hostFailed = false;
        hostFailureNotified = false;
        recordedFar = 0;
        recordedFsc = 0;
        lastNotice = null;
    }
}