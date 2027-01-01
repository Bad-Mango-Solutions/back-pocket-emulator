// <copyright file="D64Hypervisor.Services.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Core.Signaling;

/// <content>
/// Firmware services 10–12.
/// </content>
public sealed partial class D64Hypervisor
{
    private static bool IsAlignedPage(ulong address) => (address & (D64Constants.MappingPageSize - 1)) == 0;

    private static D64HvCallResult TryLifecycle(Action action)
    {
        try
        {
            action();
            return D64HvCallResult.Success();
        }
        catch (Exception ex) when (D64ContainableException.IsContainable(ex))
        {
            // Lifecycle callouts must not escape Step(); a failed callout becomes Failed.
            return D64HvCallResult.Fail(D64HvCallError.Failed);
        }
    }

    private static void ApplyTrapPolicy(D64Partition partition)
    {
        ITrapRegistry? registry = partition.Machine?.GetComponent<ITrapRegistry>();
        if (registry is null)
        {
            return;
        }

        bool enabled = partition.TrapPolicy[2] == 1;
        foreach (TrapCategory category in Enum.GetValues<TrapCategory>())
        {
            registry.SetCategoryEnabled(category, enabled);
        }
    }

    private D64HvCallResult DispatchPartitionMemory(CpuD64 cpuD64, ushort operation, D64Partition partition) =>
        operation switch
        {
            0 => CopyPartitionMemory(cpuD64, partition, read: true),
            1 => CopyPartitionMemory(cpuD64, partition, read: false),
            2 => MapGuestPage(cpuD64, partition),
            3 => UnmapGuestPage(cpuD64, partition),
            4 => ReadGuestState(cpuD64, partition),
            5 => WriteGuestState(cpuD64, partition),
            6 => ReadExitFrame(cpuD64, partition),
            _ => D64HvCallResult.Fail(D64HvCallError.BadOperation),
        };

    private D64HvCallResult DispatchPartitionControl(
        CpuD64 cpuD64,
        ushort operation,
        int partitionIndex,
        D64Partition? partition) =>
        operation switch
        {
            0 => CreatePartition(cpuD64),
            1 => StartPartition(partition!),
            2 => PausePartition(partition!),
            3 => ResetPartition(partition!),
            4 => StopPartition(partition!),
            5 => DestroyPartition(cpuD64, partitionIndex, partition!),
            6 => SetTrapPolicy(cpuD64, partition!),
            7 => SetGrants(cpuD64, partition!),
            8 => SetSignal(cpuD64, partition!),
            9 => ReportPartitionNotice(partition!),
            10 => FaultPartition(partition!),
            11 => PowerOnPartition(partition!),
            12 => PowerOffPartition(partition!, shutDown: false),
            13 => PowerOffPartition(partition!, shutDown: true),
            14 => ResumePartition(partition!),
            _ => D64HvCallResult.Fail(D64HvCallError.BadOperation),
        };

    private D64HvCallResult DispatchHostControl(CpuD64 cpuD64, ushort operation) =>
        operation switch
        {
            0 => ReportReady(),
            1 => D64HvCallResult.Success(rootTimebase.NowNanoseconds),
            2 => ArmTimer(cpuD64),
            3 => CancelTimer(cpuD64),
            4 => ReadEvent(cpuD64),
            5 => D64HvCallResult.Success(D64Constants.CatalogVersion, D64Constants.FirmwareGrantMask),
            6 => ReportTimerNotice(cpuD64),
            7 => ReportHostFailure(cpuD64),
            _ => D64HvCallResult.Fail(D64HvCallError.BadOperation),
        };

    private D64HvCallResult CopyPartitionMemory(CpuD64 cpuD64, D64Partition partition, bool read)
    {
        ulong guestAddress = cpuD64.GetRegister(3);
        ulong firmwareAddress = cpuD64.GetRegister(4);
        ulong length = cpuD64.GetRegister(5);
        if (length == 0)
        {
            return D64HvCallResult.Success();
        }

        if (!D64RecordValidation.IsGuestRange(guestAddress, length)
            || (read
                ? !D64RecordValidation.IsFirmwareDestinationRange(firmwareAddress, length)
                : !D64RecordValidation.IsFirmwareSourceRange(firmwareAddress, length))
            || !partition.Mapping.IsRangeAccessible(guestAddress, length, write: !read))
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        var buffer = new byte[(int)length];
        if (read)
        {
            for (int offset = 0; offset < buffer.Length; offset++)
            {
                if (!partition.Mapping.TryReadByte(guestAddress + (ulong)offset, out buffer[offset]))
                {
                    return D64HvCallResult.Fail(D64HvCallError.BadArgument);
                }
            }

            return cpuD64.Memory.TryCopyIn(firmwareAddress, buffer)
                ? D64HvCallResult.Success()
                : D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        if (!cpuD64.Memory.TryCopyOut(firmwareAddress, buffer))
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        var original = new byte[buffer.Length];
        for (int offset = 0; offset < original.Length; offset++)
        {
            if (!partition.Mapping.TryPeekByte(guestAddress + (ulong)offset, out original[offset]))
            {
                return D64HvCallResult.Fail(D64HvCallError.BadArgument);
            }
        }

        for (int offset = 0; offset < buffer.Length; offset++)
        {
            if (!partition.Mapping.TryWriteByte(guestAddress + (ulong)offset, buffer[offset]))
            {
                for (int restore = 0; restore < offset; restore++)
                {
                    partition.Mapping.TryPokeByte(guestAddress + (ulong)restore, original[restore]);
                }

                return D64HvCallResult.Fail(D64HvCallError.BadArgument);
            }
        }

        return D64HvCallResult.Success();
    }

    private D64HvCallResult MapGuestPage(CpuD64 cpuD64, D64Partition partition)
    {
        ulong guestPage = cpuD64.GetRegister(3);
        ulong hostPage = cpuD64.GetRegister(4);
        ulong permissions = cpuD64.GetRegister(5);
        if (!IsAlignedPage(guestPage) || !IsAlignedPage(hostPage) || (permissions & ~0xFUL) != 0)
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        if (!partition.Mapping.TryMap(guestPage, hostPage, (uint)permissions))
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        partition.TranslationInvalidation?.Invoke();
        return D64HvCallResult.Success();
    }

    private D64HvCallResult UnmapGuestPage(CpuD64 cpuD64, D64Partition partition)
    {
        ulong guestPage = cpuD64.GetRegister(3);
        if (!IsAlignedPage(guestPage) || guestPage / D64Constants.MappingPageSize >= (ulong)partition.Mapping.GuestPageCount)
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        if (!partition.Mapping.IsPageMapped(guestPage))
        {
            return D64HvCallResult.Fail(D64HvCallError.NotFound);
        }

        partition.Mapping.TryUnmap(guestPage);
        partition.TranslationInvalidation?.Invoke();
        return D64HvCallResult.Success();
    }

    private D64HvCallResult ReadGuestState(CpuD64 cpuD64, D64Partition partition)
    {
        ulong destination = cpuD64.GetRegister(3);
        if (!D64RecordValidation.IsFirmwareDestinationRange(destination, D64Constants.GuestStateRecordSize))
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        return cpuD64.Memory.TryCopyIn(destination, partition.GuestState)
            ? D64HvCallResult.Success()
            : D64HvCallResult.Fail(D64HvCallError.BadArgument);
    }

    private D64HvCallResult WriteGuestState(CpuD64 cpuD64, D64Partition partition)
    {
        ulong source = cpuD64.GetRegister(3);
        if (!D64RecordValidation.IsFirmwareSourceRange(source, D64Constants.GuestStateRecordSize))
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        var record = new byte[D64Constants.GuestStateRecordSize];
        if (!cpuD64.Memory.TryCopyOut(source, record) || !D64RecordValidation.IsValidGuestState(record))
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        record.CopyTo(partition.GuestState, 0);
        return D64HvCallResult.Success();
    }

    private D64HvCallResult ReadExitFrame(CpuD64 cpuD64, D64Partition partition)
    {
        if (!partition.HasExit)
        {
            return D64HvCallResult.Fail(D64HvCallError.NotFound);
        }

        ulong destination = cpuD64.GetRegister(3);
        if (!D64RecordValidation.IsFirmwareDestinationRange(destination, D64Constants.ExitFrameRecordSize))
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        return cpuD64.Memory.TryCopyIn(destination, partition.ExitFrame)
            ? D64HvCallResult.Success()
            : D64HvCallResult.Fail(D64HvCallError.BadArgument);
    }

    private D64HvCallResult CreatePartition(CpuD64 cpuD64)
    {
        ulong recordAddress = cpuD64.GetRegister(2);
        if (!D64RecordValidation.IsFirmwareSourceRange(recordAddress, D64Constants.CreateRecordSize))
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        var record = new byte[D64Constants.CreateRecordSize];
        if (!cpuD64.Memory.TryCopyOut(recordAddress, record)
            || !D64CreateRecord.TryRead(record, out byte guestMode, out bool startPaused, out ulong profileAddress, out ushort profileLength)
            || !D64RecordValidation.IsFirmwareSourceRange(profileAddress, profileLength))
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        var profileBytes = new byte[profileLength];
        if (!cpuD64.Memory.TryCopyOut(profileAddress, profileBytes)
            || !D64CreateRecord.TryDecodeProfileName(profileBytes, out string profileName))
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        if (nextPartitionIndex > D64Constants.MaximumPartitionIndex || partitionFactory is null)
        {
            return D64HvCallResult.Fail(D64HvCallError.Failed);
        }

        ID64CreatedPartition? created;
        try
        {
            created = partitionFactory.Create(profileName, guestMode);
        }
        catch (Exception ex) when (D64ContainableException.IsContainable(ex))
        {
            return D64HvCallResult.Fail(D64HvCallError.Failed);
        }

        if (created is null)
        {
            return D64HvCallResult.Fail(D64HvCallError.Failed);
        }

        int index = nextPartitionIndex;
        try
        {
            cpuD64.AttachCreatedPartition(index, guestMode, created, startPaused);
        }
        catch (Exception ex) when (D64ContainableException.IsContainable(ex))
        {
            created.Dispose();
            return D64HvCallResult.Fail(D64HvCallError.Failed);
        }

        nextPartitionIndex++;
        return D64HvCallResult.Success((ulong)index);
    }

    private D64HvCallResult StartPartition(D64Partition partition)
    {
        if (hostFailed)
        {
            return D64HvCallResult.Fail(D64HvCallError.Busy);
        }

        if (partition.RunState == D64PartitionRunState.Created && partition.PowerState == D64PartitionPowerState.Off)
        {
            return TryLifecycle(() => ApplyPowerOn(partition, startPaused: false));
        }

        if (partition.RunState == D64PartitionRunState.Paused)
        {
            partition.RunState = D64PartitionRunState.Running;
            return D64HvCallResult.Success();
        }

        if (partition.RunState == D64PartitionRunState.Stopped)
        {
            return TryLifecycle(() =>
            {
                WarmReset(partition);
                partition.RunState = D64PartitionRunState.Running;
            });
        }

        return D64HvCallResult.Fail(D64HvCallError.Busy);
    }

    private D64HvCallResult PausePartition(D64Partition partition)
    {
        if (partition.RunState != D64PartitionRunState.Running)
        {
            return D64HvCallResult.Fail(D64HvCallError.Busy);
        }

        return TryLifecycle(() =>
        {
            partition.Machine?.Pause();
            partition.RunState = D64PartitionRunState.Paused;
        });
    }

    private D64HvCallResult ResetPartition(D64Partition partition)
    {
        if (partition.PowerState != D64PartitionPowerState.On)
        {
            return D64HvCallResult.Fail(D64HvCallError.Busy);
        }

        if (partition.RunState is D64PartitionRunState.Running or D64PartitionRunState.Paused)
        {
            return TryLifecycle(() =>
            {
                WarmReset(partition);
                partition.Epoch++;
            });
        }

        if (partition.RunState is D64PartitionRunState.Stopped or D64PartitionRunState.Faulted)
        {
            return TryLifecycle(() =>
            {
                WarmReset(partition);
                partition.HasFaultRecord = false;
                partition.RunState = D64PartitionRunState.Stopped;
                partition.Epoch++;
            });
        }

        return D64HvCallResult.Fail(D64HvCallError.Busy);
    }

    private D64HvCallResult StopPartition(D64Partition partition)
    {
        if (partition.RunState is not (D64PartitionRunState.Running or D64PartitionRunState.Paused))
        {
            return D64HvCallResult.Fail(D64HvCallError.Busy);
        }

        partition.RunState = D64PartitionRunState.Stopped;
        return D64HvCallResult.Success();
    }

    private D64HvCallResult DestroyPartition(CpuD64 cpuD64, int partitionIndex, D64Partition partition)
    {
        if (partition.RunState is not (D64PartitionRunState.Created or D64PartitionRunState.Stopped or D64PartitionRunState.Faulted))
        {
            return D64HvCallResult.Fail(D64HvCallError.Busy);
        }

        return TryLifecycle(() =>
        {
            partition.ReleaseMachine();
            cpuD64.DetachPartition(partitionIndex);
        });
    }

    private D64HvCallResult SetTrapPolicy(CpuD64 cpuD64, D64Partition partition)
    {
        ulong source = cpuD64.GetRegister(3);
        ulong length = cpuD64.GetRegister(4);
        if (length != D64Constants.TrapPolicyRecordSize
            || !D64RecordValidation.IsFirmwareSourceRange(source, length))
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        var record = new byte[D64Constants.TrapPolicyRecordSize];
        if (!cpuD64.Memory.TryCopyOut(source, record) || !D64RecordValidation.IsValidTrapPolicy(record))
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        record.CopyTo(partition.TrapPolicy, 0);
        ApplyTrapPolicy(partition);
        return D64HvCallResult.Success();
    }

    private D64HvCallResult SetGrants(CpuD64 cpuD64, D64Partition partition)
    {
        ulong mask = cpuD64.GetRegister(3);
        if ((mask & ~D64Constants.FirmwareGrantMask) != 0)
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        partition.Grants = mask;
        return D64HvCallResult.Success();
    }

    private D64HvCallResult SetSignal(CpuD64 cpuD64, D64Partition partition)
    {
        ulong signal = cpuD64.GetRegister(3);
        ulong value = cpuD64.GetRegister(4);
        if (signal > 2 || value > 1)
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        ISignalBus? signals = partition.Machine?.Signals ?? partition.Cpu65C02State?.Cpu.EventContext.Signals;
        if (signals is null)
        {
            return D64HvCallResult.Fail(D64HvCallError.Failed);
        }

        SignalLine line = signal switch
        {
            0 => SignalLine.IRQ,
            1 => SignalLine.NMI,
            _ => SignalLine.Reset,
        };
        ulong cycle = partition.Machine?.Now ?? 0;
        void Apply()
        {
            if (value == 1)
            {
                signals.Assert(line, FirmwareSignalSourceId, cycle);
            }
            else
            {
                signals.Deassert(line, FirmwareSignalSourceId, cycle);
            }
        }

        return TryLifecycle(() =>
        {
            if (partition.Machine is IMachine machine)
            {
                machine.Post(Apply);
            }
            else
            {
                Apply();
            }
        });
    }

    private D64HvCallResult ReportPartitionNotice(D64Partition partition)
    {
        lastNotice = new D64PendingHostNotice
        {
            Kind = D64PendingHostNoticeKind.Partition,
            PartitionIndex = partition.Index,
            ExitReason = partition.HasExit ? (ushort)D64ExitFrameRecord.ReadReason(partition.ExitFrame) : null,
            FaultingPc = partition.HasExit ? D64ExitFrameRecord.ReadFaultingPc(partition.ExitFrame) : null,
        };
        return D64HvCallResult.Success();
    }

    private D64HvCallResult FaultPartition(D64Partition partition)
    {
        if (partition.RunState is not (D64PartitionRunState.Running or D64PartitionRunState.Paused or D64PartitionRunState.Stopped))
        {
            return D64HvCallResult.Fail(D64HvCallError.Busy);
        }

        if (!partition.HasExit)
        {
            return D64HvCallResult.Fail(D64HvCallError.NotFound);
        }

        partition.ExitFrame.CopyTo(partition.FaultRecord, 0);
        partition.HasFaultRecord = true;
        partition.PowerState = D64PartitionPowerState.On;
        partition.RunState = D64PartitionRunState.Faulted;
        return D64HvCallResult.Success();
    }

    private D64HvCallResult PowerOnPartition(D64Partition partition)
    {
        if (hostFailed)
        {
            return D64HvCallResult.Fail(D64HvCallError.Busy);
        }

        if (partition.PowerState != D64PartitionPowerState.Off || partition.RunState != D64PartitionRunState.Created)
        {
            return D64HvCallResult.Fail(D64HvCallError.Busy);
        }

        return TryLifecycle(() => ApplyPowerOn(partition, partition.StartPaused));
    }

    private D64HvCallResult PowerOffPartition(D64Partition partition, bool shutDown)
    {
        if (partition.PowerState != D64PartitionPowerState.On
            || partition.RunState is not (D64PartitionRunState.Running or D64PartitionRunState.Paused or D64PartitionRunState.Stopped or D64PartitionRunState.Faulted))
        {
            return D64HvCallResult.Fail(D64HvCallError.Busy);
        }

        D64PartitionPowerState previousPower = partition.PowerState;
        D64PartitionRunState previousRun = partition.RunState;
        ulong previousEpoch = partition.Epoch;
        D64HvCallResult result = TryLifecycle(() =>
        {
            if (shutDown)
            {
                partition.PowerState = D64PartitionPowerState.ShuttingDown;
            }

            ApplyPowerOff(partition);
            partition.PowerState = D64PartitionPowerState.Off;
            partition.RunState = D64PartitionRunState.Created;
            partition.Epoch++;
        });
        if (result.Error != D64HvCallError.None)
        {
            partition.PowerState = previousPower;
            partition.RunState = previousRun;
            partition.Epoch = previousEpoch;
        }

        return result;
    }

    private D64HvCallResult ResumePartition(D64Partition partition)
    {
        if (hostFailed)
        {
            return D64HvCallResult.Fail(D64HvCallError.Busy);
        }

        if (partition.RunState == D64PartitionRunState.Paused)
        {
            partition.RunState = D64PartitionRunState.Running;
            return D64HvCallResult.Success();
        }

        if (partition.RunState == D64PartitionRunState.Stopped)
        {
            return TryLifecycle(() =>
            {
                WarmReset(partition);
                partition.RunState = D64PartitionRunState.Running;
            });
        }

        return D64HvCallResult.Fail(D64HvCallError.Busy);
    }

    private D64HvCallResult ReportReady()
    {
        ready = true;
        return D64HvCallResult.Success();
    }

    private D64HvCallResult ArmTimer(CpuD64 cpuD64)
    {
        ulong timerId = cpuD64.GetRegister(2);
        ulong deadline = cpuD64.GetRegister(3);
        if (timerId is < D64Constants.MinimumTimerId or > D64Constants.MaximumTimerId)
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        armedTimers[(int)timerId] = deadline;
        RefreshArmedTimerFlag();
        return D64HvCallResult.Success();
    }

    private D64HvCallResult CancelTimer(CpuD64 cpuD64)
    {
        ulong timerId = cpuD64.GetRegister(2);
        if (timerId == 0 || timerId > D64Constants.MaximumTimerId)
        {
            return D64HvCallResult.Fail(timerId == 0 ? D64HvCallError.BadArgument : D64HvCallError.NotFound);
        }

        if (!armedTimers.Remove((int)timerId))
        {
            return D64HvCallResult.Fail(D64HvCallError.NotFound);
        }

        RefreshArmedTimerFlag();
        return D64HvCallResult.Success();
    }

    private D64HvCallResult ReadEvent(CpuD64 cpuD64)
    {
        D64FirmwareEventContext context = cpuD64.EventContext;
        return D64HvCallResult.Success((ulong)context.VectorIndex, (ulong)context.PartitionIndex, (ulong)context.TimerId);
    }

    private D64HvCallResult ReportTimerNotice(CpuD64 cpuD64)
    {
        ulong timerId = cpuD64.GetRegister(2);
        ulong noticeCode = cpuD64.GetRegister(4);
        if (timerId is < D64Constants.MinimumTimerId or > D64Constants.MaximumTimerId
            || noticeCode != D64Constants.TimerNoticeCode)
        {
            return D64HvCallResult.Fail(D64HvCallError.BadArgument);
        }

        lastNotice = new D64PendingHostNotice
        {
            Kind = D64PendingHostNoticeKind.Timer,
            TimerId = (int)timerId,
            PartitionIndex = (int)cpuD64.GetRegister(3),
            NoticeCode = noticeCode,
        };
        return D64HvCallResult.Success();
    }

    private D64HvCallResult ReportHostFailure(CpuD64 cpuD64)
    {
        recordedFar = cpuD64.GetRegister(2);
        recordedFsc = cpuD64.GetRegister(3);
        hostFailed = true;
        cpuD64.MarkHostFailed(recordedFar, recordedFsc);
        try
        {
            PauseRunningPartitions();
        }
        catch (Exception ex) when (D64ContainableException.IsContainable(ex))
        {
            // Host failure still stops stepping even if a partition pause throws.
        }

        if (!hostFailureNotified)
        {
            hostFailureNotified = true;
            lastNotice = new D64PendingHostNotice
            {
                Kind = D64PendingHostNoticeKind.HostFailure,
                FaultAddress = recordedFar,
                FaultStatus = recordedFsc,
            };
        }

        return new D64HvCallResult(D64HvCallError.None, Terminal: true);
    }

    private void ApplyPowerOn(D64Partition partition, bool startPaused)
    {
        if (partition.Machine is IMachine machine && machine.State == MachineState.Off)
        {
            machine.PowerOnAsync().GetAwaiter().GetResult();
        }

        partition.PowerState = D64PartitionPowerState.On;
        partition.RunState = startPaused ? D64PartitionRunState.Paused : D64PartitionRunState.Running;
    }

    private void ApplyPowerOff(D64Partition partition)
    {
        if (partition.Machine is IMachine machine && machine.State != MachineState.Off)
        {
            machine.PowerOffAsync().GetAwaiter().GetResult();
        }
    }

    private void WarmReset(D64Partition partition)
    {
        if (partition.Machine is IMachine machine && machine.State != MachineState.Off)
        {
            machine.Reset(hardReset: false);
            return;
        }

        partition.Cpu65C02State?.Cpu.Reset();
    }

    private void PauseRunningPartitions()
    {
        CpuD64 executingCpu = RequireCpu();
        for (int index = D64Constants.MinimumPartitionIndex; index <= D64Constants.MaximumPartitionIndex; index++)
        {
            D64Partition? partition = executingCpu.FindPartition(index);
            if (partition?.RunState == D64PartitionRunState.Running)
            {
                partition.RunState = D64PartitionRunState.Paused;
                try
                {
                    partition.Machine?.Pause();
                }
                catch (Exception ex) when (D64ContainableException.IsContainable(ex))
                {
                    // Continue pausing the remaining running partitions.
                }
            }
        }
    }
}