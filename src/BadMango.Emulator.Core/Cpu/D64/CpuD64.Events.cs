// <copyright file="CpuD64.Events.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using BadMango.Emulator.Core.Cpu;

/// <content>
/// Firmware event queues, vector delivery, <c>EI</c>, <c>DI</c>, <c>IRET</c> and <c>HALT</c>.
/// </content>
public sealed partial class CpuD64
{
    private const int MinimumFirmwareTimerId = 1;
    private const int MaximumFirmwareTimerId = 16;
    private const int MinimumHostServicePartitionIndex = 0;

    /// <summary>
    /// Queues one pending firmware NMI.
    /// </summary>
    internal void QueueFirmwareNmi() => pendingFirmwareNmis.Enqueue(0);

    /// <summary>
    /// Queues one pending firmware timer event.
    /// </summary>
    /// <param name="timerId">The timer id, 1–16.</param>
    internal void QueueFirmwareTimer(int timerId)
    {
        if (timerId is < MinimumFirmwareTimerId or > MaximumFirmwareTimerId)
        {
            throw new ArgumentOutOfRangeException(nameof(timerId));
        }

        pendingFirmwareTimers.Enqueue(timerId);
    }

    /// <summary>
    /// Queues one pending firmware host-service event.
    /// </summary>
    /// <param name="partitionIndex">The partition index, 0–16.</param>
    internal void QueueFirmwareHostService(int partitionIndex)
    {
        if (partitionIndex is < MinimumHostServicePartitionIndex or > D64Constants.MaximumPartitionIndex)
        {
            throw new ArgumentOutOfRangeException(nameof(partitionIndex));
        }

        pendingFirmwareHostServices.Enqueue(partitionIndex);
    }

    /// <summary>
    /// Queues one pending firmware IRQ.
    /// </summary>
    internal void QueueFirmwareIrq() => pendingFirmwareIrqs.Enqueue(0);

    /// <summary>
    /// Restores the previous firmware event context, or three zeros when none is saved.
    /// </summary>
    internal void RestoreEventContext()
    {
        if (nestedEventContexts.Count == 0)
        {
            EventContext = default;
            return;
        }

        int lastIndex = nestedEventContexts.Count - 1;
        EventContext = nestedEventContexts[lastIndex];
        nestedEventContexts.RemoveAt(lastIndex);
    }

    private static void ExecuteEi(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.SetInterruptDisable(in instruction, interruptDisabled: false);

    private static void ExecuteDi(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.SetInterruptDisable(in instruction, interruptDisabled: true);

    private static void ExecuteIret(CpuD64 cpu, in D64DecodedInstruction instruction)
    {
        _ = instruction;
        cpu.ReturnFromInterrupt();
    }

    private static void ExecuteHalt(CpuD64 cpu, in D64DecodedInstruction instruction)
    {
        cpu.HaltFirmware(in instruction);
    }

    private CpuStepResult StepHaltedFirmware()
    {
        stepTicks = 0;
        NativeBoundary();
        if (failed)
        {
            return FinishStep(CpuRunState.Stopped);
        }

        hypervisor.CheckTimers();
        if (TryDeliverPendingFirmwareEvent(wakeOnly: true))
        {
            halted = false;
            return FinishStep(failed ? CpuRunState.Stopped : CpuRunState.Running);
        }

        return FinishStep(CpuRunState.Halted);
    }

    private bool HasPendingWakeEvent() =>
        pendingFirmwareNmis.Count > 0
        || pendingFirmwareTimers.Count > 0
        || pendingFirmwareHostServices.Count > 0;

    private bool IsNextInstructionHalt()
    {
        if ((PC & 1) != 0 || !TryReadCode(PC, 2, out ulong firstUnitValue, out _))
        {
            return false;
        }

        ushort firstUnit = (ushort)firstUnitValue;
        byte opcode = (byte)(firstUnit >> 10);
        byte form = (byte)((firstUnit >> 8) & 0b11);
        return D64InstructionDefinitions.TryGet(opcode, out D64InstructionDefinition definition)
            && definition.Mnemonic == "HALT"
            && form == 0
            && (firstUnit & 0xFF) == 0;
    }

    private void SetInterruptDisable(in D64DecodedInstruction instruction, bool interruptDisabled)
    {
        P = interruptDisabled
            ? (ushort)(P | D64Constants.InterruptDisableFlag)
            : (ushort)(P & ~D64Constants.InterruptDisableFlag);
        AddTicks(1);
        PC = instruction.NextPc;
    }

    private bool TryDeliverPendingFirmwareEvent(bool wakeOnly)
    {
        if (pendingFirmwareNmis.TryDequeue(out _))
        {
            EnterVector(D64Constants.NmiVectorIndex, partitionIndex: 0, timerId: 0);
            return true;
        }

        if (pendingFirmwareTimers.TryDequeue(out int timerId))
        {
            EnterVector(D64Constants.TimerVectorIndex, partitionIndex: 0, timerId);
            return true;
        }

        if (pendingFirmwareHostServices.TryDequeue(out int partitionIndex))
        {
            EnterVector(D64Constants.HostServiceVectorIndex, partitionIndex, timerId: 0);
            return true;
        }

        if (!wakeOnly
            && (P & D64Constants.InterruptDisableFlag) == 0
            && pendingFirmwareIrqs.TryDequeue(out _))
        {
            EnterVector(D64Constants.IrqVectorIndex, partitionIndex: 0, timerId: 0);
            return true;
        }

        return false;
    }

    private void ReturnFromInterrupt()
    {
        ulong firstSlot = SP;
        ulong secondSlot = SP + D64Constants.StackSlotSize;
        if (!Memory.TryCheckRange(firstSlot, D64Constants.StackSlotSize, write: false, out ulong faultAddress)
            || !Memory.TryCheckRange(secondSlot, D64Constants.StackSlotSize, write: false, out faultAddress))
        {
            AddTicks(D64Constants.FaultingMemoryTicks);
            RaiseFault(D64Constants.FirmwareAddressFault, faultAddress);
            return;
        }

        bool endsExitHandler = currentExitPartition is not null && SP == currentExitStackPointer;
        AddTicks(4);
        if (!TryStackPop(out ulong stackedPc) || !TryStackPop(out ulong stackedP))
        {
            return;
        }

        PC = stackedPc;
        P = (ushort)(stackedP & D64Constants.DefinedStatusMask);
        RestoreEventContext();
        if (endsExitHandler)
        {
            currentExitPartition = null;
            currentExitStackPointer = 0;
            ReleaseHypervisorLockIfHeld();
        }
    }

    private void HaltFirmware(in D64DecodedInstruction instruction)
    {
        PC = instruction.NextPc;
        AddTicks(1);
        halted = true;
        if (TryDeliverPendingFirmwareEvent(wakeOnly: true))
        {
            halted = false;
        }
    }
}