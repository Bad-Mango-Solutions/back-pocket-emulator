// <copyright file="CpuD64.Partitions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Cpu;

/// <content>
/// Partition storage, guest entry and exit, <c>RETX</c>, <c>INVTC</c> and requested exits.
/// </content>
public sealed partial class CpuD64
{
    private const ulong GuestPrivilegeViolation = ulong.MaxValue;

    private readonly D64Partition?[] partitions = new D64Partition?[D64Constants.MaximumPartitionIndex + 1];
    private D64Partition? activeGuest;
    private D64Partition? currentExitPartition;
    private ulong currentExitStackPointer;
    private ulong lastGuestInstructionPc;
    private byte lastGuestInstructionLength;
    private ID64GuestMemory? activeD64GuestMemory;

    /// <summary>
    /// Gets the active guest partition, or <see langword="null"/> when firmware is running.
    /// </summary>
    internal D64Partition? ActiveGuest => activeGuest;

    /// <summary>
    /// Gets the partition whose exit is being handled, or <see langword="null"/>.
    /// </summary>
    internal D64Partition? CurrentExitPartition => currentExitPartition;

    /// <summary>
    /// Gets the firmware <c>SP</c> saved by the current Exit vector entry.
    /// </summary>
    internal ulong CurrentExitStackPointer => currentExitStackPointer;

    /// <summary>
    /// Attaches a 65C02 guest partition.
    /// </summary>
    /// <param name="index">The partition index, 1–16.</param>
    /// <param name="state">A 65C02 state created by this CPU.</param>
    /// <returns>The attached partition.</returns>
    internal D64Partition AttachCpu65C02Partition(int index, D64Cpu65C02 state)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(state);
        ValidateAttachIndex(index);
        if (!cpu65C02States.Contains(state))
        {
            throw new ArgumentException("The 65C02 state is not tracked by this CpuD64.", nameof(state));
        }

        foreach (D64Partition? existing in partitions)
        {
            if (existing?.Cpu65C02State == state)
            {
                throw new ArgumentException("The 65C02 state is already attached to another partition.", nameof(state));
            }
        }

        var partition = new D64Partition(index, D64Constants.Mode65C02, state, memory: null);
        partitions[index] = partition;
        return partition;
    }

    /// <summary>
    /// Attaches a D64 guest partition with identity-mapped memory.
    /// </summary>
    /// <param name="index">The partition index, 1–16.</param>
    /// <param name="guestMemory">The identity-mapped guest memory.</param>
    /// <returns>The attached partition.</returns>
    internal D64Partition AttachD64Partition(int index, byte[] guestMemory)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(guestMemory);
        ValidateAttachIndex(index);
        var partition = new D64Partition(index, D64Constants.ModeD64, cpu65C02State: null, new D64IdentityGuestMemory(guestMemory));
        partitions[index] = partition;
        return partition;
    }

    /// <summary>
    /// Detaches one partition.
    /// </summary>
    /// <param name="index">The partition index.</param>
    /// <returns><see langword="true"/> when a partition was detached.</returns>
    internal bool DetachPartition(int index)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        D64Partition? partition = FindPartition(index);
        if (partition is null)
        {
            return false;
        }

        if (activeGuest == partition || currentExitPartition == partition)
        {
            throw new InvalidOperationException("Cannot detach the active guest or a partition whose exit is being handled.");
        }

        partition.ClearRequestedExit();
        partition.ReleaseMachine();
        partitions[index] = null;
        return true;
    }

    /// <summary>
    /// Attaches a partition built by the Milestone 1 <c>Create</c> callout.
    /// </summary>
    /// <param name="index">The partition index.</param>
    /// <param name="guestMode">The create-record guest <c>MODE</c>.</param>
    /// <param name="created">The created partition.</param>
    /// <param name="startPaused">Whether power-on leaves the partition paused.</param>
    internal void AttachCreatedPartition(int index, byte guestMode, ID64CreatedPartition created, bool startPaused)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(created);
        ValidateAttachIndex(index);
        IMachine machine = created.Machine;
        D64Partition partition;
        if (machine.Cpu is Cpu65C02 cpu65C02)
        {
            D64Cpu65C02 state = WrapCpu65C02(cpu65C02);
            byte attachedMode = guestMode == D64Constants.Mode65C02 ? guestMode : D64Constants.Mode65C02;
            partition = new D64Partition(index, attachedMode, state, memory: null);
        }
        else
        {
            throw new InvalidOperationException("Create currently attaches a 65C02 machine.");
        }

        partition.Identity = created.Identity;
        partition.Machine = machine;
        partition.CreatedPartition = created;
        partition.StartPaused = startPaused;
        partition.Grants = 0;
        partition.PowerState = D64PartitionPowerState.Off;
        partition.RunState = D64PartitionRunState.Created;
        partitions[index] = partition;
    }

    /// <summary>
    /// Releases every attached partition and its machine.
    /// </summary>
    internal void ReleaseAllPartitions()
    {
        for (int index = D64Constants.MinimumPartitionIndex; index <= D64Constants.MaximumPartitionIndex; index++)
        {
            D64Partition? partition = partitions[index];
            if (partition is null)
            {
                continue;
            }

            partition.ClearRequestedExit();
            try
            {
                partition.ReleaseMachine();
            }
            catch (Exception ex) when (D64ContainableException.IsContainable(ex))
            {
                // Reset and dispose still drop remaining partitions after a release failure.
            }

            partitions[index] = null;
        }

        activeGuest = null;
        activeD64GuestMemory = null;
        currentExitPartition = null;
        currentExitStackPointer = 0;
        lastGuestInstructionPc = 0;
        lastGuestInstructionLength = 0;
    }

    /// <summary>
    /// Records a host firmware failure on this CPU.
    /// </summary>
    /// <param name="faultAddress">The <c>FAR</c> value.</param>
    /// <param name="faultStatus">The <c>FSC</c> value.</param>
    internal void MarkHostFailed(ulong faultAddress, ulong faultStatus)
    {
        FAR = faultAddress;
        FSC = faultStatus;
        failed = true;
        halted = false;
    }

    /// <summary>
    /// Counts attached partitions in any run state.
    /// </summary>
    /// <returns>The number of attached partitions.</returns>
    internal int CountAttachedPartitions()
    {
        int count = 0;
        for (int index = D64Constants.MinimumPartitionIndex; index <= D64Constants.MaximumPartitionIndex; index++)
        {
            if (partitions[index] is not null)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Finds an attached partition.
    /// </summary>
    /// <param name="index">The partition index.</param>
    /// <returns>The partition, or <see langword="null"/>.</returns>
    internal D64Partition? FindPartition(int index) =>
        index is >= D64Constants.MinimumPartitionIndex and <= D64Constants.MaximumPartitionIndex
            ? partitions[index]
            : null;

    /// <summary>
    /// Sets the translation-invalidation callback for one partition.
    /// </summary>
    /// <param name="index">The partition index.</param>
    /// <param name="callback">The callback, or <see langword="null"/> to clear it.</param>
    internal void SetTranslationInvalidation(int index, Action? callback)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        D64Partition partition = RequireAttachedPartition(index);
        partition.TranslationInvalidation = callback;
    }

    /// <summary>
    /// Records a requested exit for delivery at the partition's next guest instruction boundary.
    /// </summary>
    /// <param name="index">The partition index.</param>
    /// <param name="reason">The exit reason.</param>
    /// <param name="attemptedOperation">The attempted-operation value.</param>
    internal void RequestExit(int index, D64ExitReason reason, ulong attemptedOperation)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        D64Partition? partition = FindPartition(index);
        if (partition is null)
        {
            throw new ArgumentException("The partition is not attached.", nameof(index));
        }

        if (!partition.TryRecordRequestedExit(new D64PendingRequestedExit(reason, attemptedOperation)))
        {
            throw new InvalidOperationException("A requested exit is already pending for this partition.");
        }
    }

    /// <summary>
    /// Copies a partition guest-state record.
    /// </summary>
    /// <param name="index">The partition index.</param>
    /// <param name="destination">The 728-byte destination.</param>
    internal void CopyGuestStateRecord(int index, Span<byte> destination)
    {
        D64Partition partition = RequireAttachedPartition(index);
        RequireRecordLength(destination.Length, D64Constants.GuestStateRecordSize, nameof(destination));
        partition.GuestState.CopyTo(destination);
    }

    /// <summary>
    /// Replaces a partition guest-state record.
    /// </summary>
    /// <param name="index">The partition index.</param>
    /// <param name="source">The 728-byte source.</param>
    internal void WriteGuestStateRecord(int index, ReadOnlySpan<byte> source)
    {
        D64Partition partition = RequireAttachedPartition(index);
        RequireRecordLength(source.Length, D64Constants.GuestStateRecordSize, nameof(source));
        source.CopyTo(partition.GuestState);
    }

    /// <summary>
    /// Copies a partition exit-frame record.
    /// </summary>
    /// <param name="index">The partition index.</param>
    /// <param name="destination">The 780-byte destination.</param>
    internal void CopyExitFrameRecord(int index, Span<byte> destination)
    {
        D64Partition partition = RequireAttachedPartition(index);
        RequireRecordLength(destination.Length, D64Constants.ExitFrameRecordSize, nameof(destination));
        partition.ExitFrame.CopyTo(destination);
    }

    /// <summary>
    /// Copies a partition fault record stored by service 11 <c>Fault</c>.
    /// </summary>
    /// <param name="index">The partition index.</param>
    /// <param name="destination">The 780-byte destination.</param>
    internal void CopyFaultRecord(int index, Span<byte> destination)
    {
        D64Partition partition = RequireAttachedPartition(index);
        RequireRecordLength(destination.Length, D64Constants.ExitFrameRecordSize, nameof(destination));
        partition.FaultRecord.CopyTo(destination);
    }

    /// <summary>
    /// Gets a value indicating whether the partition has saved an exit frame.
    /// </summary>
    /// <param name="index">The partition index.</param>
    /// <returns><see langword="true"/> when an exit has happened.</returns>
    internal bool HasExitFrame(int index) => RequireAttachedPartition(index).HasExit;

    /// <summary>
    /// Copies a partition trap-policy record.
    /// </summary>
    /// <param name="index">The partition index.</param>
    /// <param name="destination">The 1,032-byte destination.</param>
    internal void CopyTrapPolicyRecord(int index, Span<byte> destination)
    {
        D64Partition partition = RequireAttachedPartition(index);
        D64TrapPolicyRecord.Copy(partition.TrapPolicy, destination);
    }

    /// <summary>
    /// Replaces a partition trap-policy record.
    /// </summary>
    /// <param name="index">The partition index.</param>
    /// <param name="source">The 1,032-byte source.</param>
    internal void WriteTrapPolicyRecord(int index, ReadOnlySpan<byte> source)
    {
        D64Partition partition = RequireAttachedPartition(index);
        D64TrapPolicyRecord.Copy(source, partition.TrapPolicy);
    }

    /// <summary>
    /// Steps the active guest partition.
    /// </summary>
    /// <param name="index">The active partition index.</param>
    /// <returns><see langword="false"/> when the call ended with the guest exited.</returns>
    internal bool StepPartition(int index)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (activeGuest is null || activeGuest.Index != index)
        {
            throw new InvalidOperationException("The supplied partition is not the active guest.");
        }

        StepActiveGuest();
        return activeGuest is not null;
    }

    /// <summary>
    /// Computes the 65C02 following <c>PC</c> from the opcode length, wrapped to 16 bits.
    /// </summary>
    /// <param name="state">The 65C02 guest state.</param>
    /// <param name="faultingPc">The faulting instruction address.</param>
    /// <returns>The following instruction <c>PC</c>.</returns>
    internal ushort ComputeCpu65C02FollowingPc(D64Cpu65C02 state, ushort faultingPc)
    {
        var access = new BusAccess(
            Address: faultingPc,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DebugRead,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.NoSideEffects);
        BusResult<byte> result = state.Cpu.EventContext.Bus.TryRead8(in access);
        byte opcode = result.Ok ? result.Value : (byte)0;
        int length = cpu65C02OpcodeTable.GetMetadata(opcode).TotalLength;
        return (ushort)(faultingPc + length);
    }

    private static void ExecuteEnterG(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.EnterGuest(in instruction);

    private static void ExecuteRetX(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.ResumeFromExit(in instruction);

    private static void ExecuteInvtc(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.InvalidateTranslations(in instruction);

    private static void RequireRecordLength(int length, int expected, string paramName)
    {
        if (length != expected)
        {
            throw new ArgumentException($"Record length must be {expected} bytes.", paramName);
        }
    }

    private void ValidateAttachIndex(int index)
    {
        if (index is < D64Constants.MinimumPartitionIndex or > D64Constants.MaximumPartitionIndex)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        if (partitions[index] is not null)
        {
            throw new ArgumentException("The partition index is already attached.", nameof(index));
        }
    }

    private D64Partition RequireAttachedPartition(int index)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return FindPartition(index) ?? throw new ArgumentException("The partition is not attached.", nameof(index));
    }

    private void RaiseRetxFault(ulong faultingPc)
    {
        FSC = D64Constants.NoExitFrame;
        FAR = faultingPc;
        ulong vectorAddress = VBAR + ((ulong)D64Constants.FaultVectorIndex * 8);
        AddTicks(D64Constants.VectorEntryBaseTicks);
        TryFinishVectorEntry(D64Constants.FaultVectorIndex, partitionIndex: 0, timerId: 0, vectorAddress);
    }

    private void EnterGuest(in D64DecodedInstruction instruction)
    {
        ulong partitionValue = GetRegister(instruction.Rs);
        ulong enterPc = instruction.FaultingPc;
        if (partitionValue == 0 || partitionValue > (ulong)D64Constants.MaximumPartitionIndex)
        {
            RaiseFault(D64Constants.BadPartition, enterPc);
            return;
        }

        D64Partition? partition = FindPartition((int)partitionValue);
        if (partition is null)
        {
            RaiseFault(D64Constants.BadPartition, enterPc);
            return;
        }

        byte recordMode = D64GuestStateRecord.ReadMode(partition.GuestState);
        byte recordPrivilege = D64GuestStateRecord.ReadPrivilege(partition.GuestState);
        if (MODE != recordMode
            || MODE != partition.GuestMode
            || MODE is D64Constants.ModeD32 or 3 or D64Constants.ModeWdc65832
            || recordPrivilege is not (D64Constants.GuestPrivilegeUser or D64Constants.GuestPrivilegeKernel))
        {
            RaiseFault(D64Constants.BadPartition, enterPc);
            return;
        }

        partition.SavedFirmware = CaptureSnapshot();
        partition.FirmwareContinuation = instruction.NextPc;
        LoadGuestState(partition);
        ActivateGuest(partition);
        AddTicks(8);
    }

    private void ResumeFromExit(in D64DecodedInstruction instruction)
    {
        if (currentExitPartition is null || SP != currentExitStackPointer)
        {
            RaiseRetxFault(instruction.FaultingPc);
            return;
        }

        D64Partition partition = currentExitPartition;
        if (!TryStackPop(out _) || !TryStackPop(out ulong stackedP))
        {
            return;
        }

        P = (ushort)(stackedP & D64Constants.DefinedStatusMask);
        RestoreEventContext();
        partition.FirmwareContinuation = instruction.NextPc;
        currentExitPartition = null;
        currentExitStackPointer = 0;
        partition.SavedFirmware = CaptureSnapshot();
        LoadGuestState(partition);
        ActivateGuest(partition);
        AddTicks(8);
        ReleaseHypervisorLockIfHeld();
        hypervisor.DeliverDeferredNotices();
    }

    private void InvalidateTranslations(in D64DecodedInstruction instruction)
    {
        ulong partitionValue = GetRegister(instruction.Rs);
        if (partitionValue == 0)
        {
            for (int index = D64Constants.MinimumPartitionIndex; index <= D64Constants.MaximumPartitionIndex; index++)
            {
                partitions[index]?.TranslationInvalidation?.Invoke();
            }
        }
        else
        {
            if (partitionValue > (ulong)D64Constants.MaximumPartitionIndex)
            {
                RaiseFault(D64Constants.BadPartition, instruction.FaultingPc);
                return;
            }

            D64Partition? partition = FindPartition((int)partitionValue);
            if (partition is null)
            {
                RaiseFault(D64Constants.BadPartition, instruction.FaultingPc);
                return;
            }

            partition.TranslationInvalidation?.Invoke();
        }

        AddTicks(4);
        PC = instruction.NextPc;
    }

    private CpuStepResult StepActiveGuest()
    {
        stepTicks = 0;
        NativeBoundary();
        if (failed)
        {
            return FinishStep(CpuRunState.Stopped);
        }

        StepActiveGuestCore();
        return FinishStep(failed ? CpuRunState.Stopped : CpuRunState.Running);
    }

    private void StepActiveGuestCore()
    {
        D64Partition partition = activeGuest!;
        D64PendingRequestedExit? requested = partition.TakeRequestedExit();
        if (requested is not null)
        {
            ulong nextPc = ReadNextGuestPc(partition);
            ExitGuest(
                partition,
                requested.Reason,
                nextPc,
                nextPc,
                nextPc,
                requested.AttemptedOperation,
                ReadGuestInterruptMask(partition));
            return;
        }

        if (partition.IsCpu65C02)
        {
            StepCpu65C02Guest(partition);
            return;
        }

        StepD64Guest(partition);
    }

    private void StepCpu65C02Guest(D64Partition partition)
    {
        D64Cpu65C02 state = partition.Cpu65C02State!;
        ushort entryPc = state.Cpu.Registers.PC.GetWord();
        lastGuestInstructionPc = entryPc;
        if (state.Cpu.Halted && state.Cpu.HaltReason == HaltState.Stp)
        {
            ExitGuestHalt(partition, entryPc);
            return;
        }

        CpuStepResult result = state.Cpu.Step();
        AddTicks(result.CyclesConsumed.Value);
        if (result.State == CpuRunState.Stopped)
        {
            ExitGuestHalt(partition, entryPc);
        }
    }

    private void ExitGuestHalt(D64Partition partition, ushort faultingPc)
    {
        ushort followingPc = ComputeCpu65C02FollowingPc(partition.Cpu65C02State!, faultingPc);
        ExitGuest(
            partition,
            D64ExitReason.GuestHalt,
            faultingPc,
            faultingPc,
            followingPc,
            attemptedOperation: 0,
            (ushort)(byte)partition.Cpu65C02State!.Cpu.Registers.P);
    }

    private void StepD64Guest(D64Partition partition)
    {
        lastGuestInstructionPc = PC;
        if ((PC & 1) != 0)
        {
            AddTicks(2);
            partition.GuestRootTicks += stepTicks;
            ExitGuest(
                partition,
                D64ExitReason.PartitionFault,
                PC,
                PC,
                PC,
                attemptedOperation: 0,
                P);
            return;
        }

        if (!TryDecode(PC, DecodingMode, out D64DecodedInstruction instruction, out ulong decodeFault, out ulong decodeFar))
        {
            ExitFromGuestDecodeFailure(partition, decodeFault, decodeFar);
            return;
        }

        lastGuestInstructionLength = instruction.Length;
        instruction.Handler(this, in instruction);
        if (activeGuest is not null)
        {
            partition.GuestRootTicks += stepTicks;
        }
    }

    private void ExitFromGuestDecodeFailure(D64Partition partition, ulong decodeFault, ulong decodeFar)
    {
        ulong faultingPc = PC;
        byte length = EstimateGuestInstructionLength(faultingPc);
        ulong followingPc = faultingPc + length;
        ulong attempted = ReadAttemptedOperationD64(faultingPc);
        if (decodeFault == D64Constants.FirmwareAddressFault)
        {
            AddTicks(D64Constants.FaultingMemoryTicks);
            partition.GuestRootTicks += stepTicks;
            ExitGuest(partition, D64ExitReason.MmuFault, decodeFar, faultingPc, followingPc, attemptedOperation: 0, P);
            return;
        }

        AddTicks(2);
        partition.GuestRootTicks += stepTicks;
        D64ExitReason reason = decodeFault == GuestPrivilegeViolation
            ? D64ExitReason.PrivilegeViolation
            : D64ExitReason.PartitionFault;
        ExitGuest(partition, reason, faultingPc, faultingPc, followingPc, attempted, P);
    }

    private void ExitFromGuestHandlerFault(ulong faultStatus, ulong faultAddress)
    {
        D64Partition partition = activeGuest!;
        ulong faultingPc = lastGuestInstructionPc;
        ulong followingPc = faultingPc + lastGuestInstructionLength;
        if (faultStatus == D64Constants.FirmwareAddressFault)
        {
            partition.GuestRootTicks += stepTicks;
            ExitGuest(partition, D64ExitReason.MmuFault, faultAddress, faultingPc, followingPc, attemptedOperation: 0, P);
            return;
        }

        AddTicks(2);
        partition.GuestRootTicks += stepTicks;
        ExitGuest(
            partition,
            D64ExitReason.PartitionFault,
            faultingPc,
            faultingPc,
            followingPc,
            ReadAttemptedOperationD64(faultingPc),
            P);
    }

    private void ExitGuest(
        D64Partition partition,
        D64ExitReason reason,
        ulong faultingAddress,
        ulong faultingPc,
        ulong followingPc,
        ulong attemptedOperation,
        ushort interruptMask)
    {
        EnterHypervisorLockIfNeeded();
        SaveGuestState(partition, faultingPc);
        byte guestMode = partition.GuestMode;
        byte guestPrivilege = D64GuestStateRecord.ReadPrivilege(partition.GuestState);

        ulong cycleStamp = partition.IsCpu65C02
            ? partition.Cpu65C02State!.Cpu.GetCycles()
            : partition.GuestRootTicks;
        D64ExitFrameRecord.Write(
            partition.ExitFrame,
            reason,
            partition.Index,
            guestMode,
            guestPrivilege,
            faultingAddress,
            faultingPc,
            followingPc,
            cycleStamp,
            attemptedOperation,
            interruptMask,
            partition.GuestState);
        partition.HasExit = true;
        RestoreFirmware(partition);
        activeGuest = null;
        activeD64GuestMemory = null;
        currentExitPartition = partition;
        PC = partition.FirmwareContinuation;
        EnterVector(D64Constants.ExitVectorIndex, partition.Index, timerId: 0);
        currentExitStackPointer = SP;
    }

    private void SaveGuestState(D64Partition partition, ulong faultingPc)
    {
        if (partition.IsCpu65C02)
        {
            partition.Cpu65C02State!.CopyToGuestState(partition.GuestState);
            D64GuestStateRecord.WritePc(partition.GuestState, faultingPc);
            return;
        }

        D64GuestStateRecord.WriteD64Registers(partition.GuestState, this, faultingPc);
    }

    private void LoadGuestState(D64Partition partition)
    {
        if (partition.IsCpu65C02)
        {
            partition.Cpu65C02State!.CopyFromGuestState(partition.GuestState);
            MODE = D64Constants.Mode65C02;
            return;
        }

        for (int index = 0; index < 15; index++)
        {
            SetRegister(index, D64GuestStateRecord.ReadRegister(partition.GuestState, index));
        }

        SetRegister(15, D64GuestStateRecord.ReadRegister(partition.GuestState, 15));
        PC = D64GuestStateRecord.ReadPc(partition.GuestState);
        P = D64GuestStateRecord.ReadPD64(partition.GuestState);
        PTBR = D64GuestStateRecord.ReadPtbr(partition.GuestState);
        ASID = D64GuestStateRecord.ReadAsid(partition.GuestState);
        VBAR = D64GuestStateRecord.ReadVbar(partition.GuestState);
        FAR = D64GuestStateRecord.ReadFar(partition.GuestState);
        FSC = D64GuestStateRecord.ReadFsc(partition.GuestState);
        byte privilege = D64GuestStateRecord.ReadPrivilege(partition.GuestState);
        SR = (ushort)((SR & ~0b11) | privilege);
        MODE = D64Constants.ModeD64;
    }

    private void RestoreFirmware(D64Partition partition)
    {
        D64CpuSnapshot saved = partition.SavedFirmware ?? CaptureSnapshot();
        for (int index = 0; index < 16; index++)
        {
            SetRegister(index, saved.Registers[index]);
        }

        PC = saved.Pc;
        P = saved.P;
        SR = (ushort)PrivilegeLevel.Hypervisor;
        PTBR = saved.Ptbr;
        ASID = saved.Asid;
        VBAR = saved.Vbar;
        FAR = saved.Far;
        FSC = saved.Fsc;
        MODE = D64Constants.ModeD64;
        activeTable = d64Table;
    }

    private void ActivateGuest(D64Partition partition)
    {
        activeGuest = partition;
        activeD64GuestMemory = partition.GuestMemory;
        lastGuestInstructionLength = 2;
    }

    private ulong ReadNextGuestPc(D64Partition partition) =>
        partition.IsCpu65C02
            ? partition.Cpu65C02State!.Cpu.Registers.PC.GetWord()
            : PC;

    private ushort ReadGuestInterruptMask(D64Partition partition) =>
        partition.IsCpu65C02
            ? (ushort)(byte)partition.Cpu65C02State!.Cpu.Registers.P
            : P;

    private byte EstimateGuestInstructionLength(ulong faultingPc)
    {
        if (activeD64GuestMemory is null
            || !activeD64GuestMemory.TryRead(faultingPc, 2, out ulong firstUnitValue, out _))
        {
            return 2;
        }

        ushort firstUnit = (ushort)firstUnitValue;
        byte opcode = (byte)(firstUnit >> 10);
        byte form = (byte)((firstUnit >> 8) & 0b11);
        if (!D64InstructionDefinitions.TryGet(opcode, out D64InstructionDefinition definition)
            || !definition.TryGetForm(form, out D64FormDefinition formDefinition))
        {
            return 2;
        }

        return (byte)formDefinition.GetLength(D64DecodingMode.D64);
    }

    private ulong ReadAttemptedOperationD64(ulong faultingPc)
    {
        ulong value = 0;
        if (activeD64GuestMemory is null)
        {
            return 0;
        }

        for (int offset = 0; offset < 8; offset++)
        {
            if (!activeD64GuestMemory.TryRead(faultingPc + (ulong)offset, 1, out ulong unit, out _))
            {
                break;
            }

            value |= unit << (8 * offset);
        }

        return value;
    }

    private void ClearPartitions()
    {
        for (int index = D64Constants.MinimumPartitionIndex; index <= D64Constants.MaximumPartitionIndex; index++)
        {
            partitions[index]?.ClearRequestedExit();
            partitions[index] = null;
        }

        activeGuest = null;
        activeD64GuestMemory = null;
        currentExitPartition = null;
        currentExitStackPointer = 0;
        lastGuestInstructionPc = 0;
        lastGuestInstructionLength = 0;
    }

    private void EnterHypervisorLockIfNeeded()
    {
        if (HypervisorLock is Lock hypervisorLock && !hypervisorLock.IsHeldByCurrentThread)
        {
            hypervisorLock.Enter();
        }
    }

    private void ReleaseHypervisorLockIfHeld()
    {
        if (HypervisorLock is Lock hypervisorLock && hypervisorLock.IsHeldByCurrentThread)
        {
            hypervisorLock.Exit();
        }
    }

    private void ReleaseHypervisorLockBeforeGuest()
    {
        if (activeGuest is not null)
        {
            ReleaseHypervisorLockIfHeld();
        }
    }
}