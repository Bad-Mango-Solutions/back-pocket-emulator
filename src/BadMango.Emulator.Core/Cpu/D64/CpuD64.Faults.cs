// <copyright file="CpuD64.Faults.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Runtime.CompilerServices;

/// <content>
/// Firmware faults, vector entry, stack access and firmware memory helpers.
/// </content>
public sealed partial class CpuD64
{
    /// <summary>
    /// Computes the root-tick cost of one firmware memory access.
    /// </summary>
    /// <param name="address">The access address.</param>
    /// <param name="width">The access width in bytes.</param>
    /// <returns>The aligned firmware cost plus the unaligned extra when needed.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong MemoryAccessTicks(ulong address, int width) =>
        D64Constants.FirmwareMemoryTicks + (((address & (ulong)(width - 1)) != 0) ? D64Constants.UnalignedExtraTicks : 0);

    /// <summary>
    /// Raises a firmware fault, records <c>FSC</c> and <c>FAR</c>, and enters the Fault vector.
    /// </summary>
    /// <param name="faultStatus">The <c>FSC</c> value.</param>
    /// <param name="faultAddress">The <c>FAR</c> value.</param>
    internal void RaiseFault(ulong faultStatus, ulong faultAddress)
    {
        if (activeD64GuestMemory is not null)
        {
            ExitFromGuestHandlerFault(faultStatus, faultAddress);
            return;
        }

        FSC = faultStatus;
        FAR = faultAddress;
        EnterVector(D64Constants.FaultVectorIndex, partitionIndex: 0, timerId: 0);
    }

    /// <summary>
    /// Enters a firmware vector after validating the stack writes and the vector read.
    /// </summary>
    /// <param name="vectorIndex">The host vector index.</param>
    /// <param name="partitionIndex">The partition index for the event context.</param>
    /// <param name="timerId">The timer id for the event context.</param>
    internal void EnterVector(int vectorIndex, int partitionIndex, int timerId)
    {
        ulong stackedPc = PC;
        ushort stackedP = P;
        if (!TryPrepareVectorEntry(vectorIndex, out ulong vectorAddress, out ulong firstSlot, out ulong secondSlot, out ulong faultAddress))
        {
            _ = faultAddress;
            FailCpu();
            return;
        }

        AddTicks(D64Constants.VectorEntryBaseTicks);
        if (!TryStackPush(stackedP, chargeFaultingAccess: false) || !TryStackPush(stackedPc, chargeFaultingAccess: false))
        {
            FailCpu();
            return;
        }

        TryFinishVectorEntry(vectorIndex, partitionIndex, timerId, vectorAddress);
        _ = firstSlot;
        _ = secondSlot;
    }

    /// <summary>
    /// Reads the vector target and updates firmware registers for a vector entry.
    /// </summary>
    /// <param name="vectorIndex">The host vector index.</param>
    /// <param name="partitionIndex">The partition index for the event context.</param>
    /// <param name="timerId">The timer id for the event context.</param>
    /// <param name="vectorAddress">The vector-table address.</param>
    /// <returns><see langword="true"/> when the vector read succeeds.</returns>
    internal bool TryFinishVectorEntry(int vectorIndex, int partitionIndex, int timerId, ulong vectorAddress)
    {
        if (!Memory.TryRead(vectorAddress, 8, out ulong target, out ulong faultAddress))
        {
            FAR = faultAddress;
            FSC = D64Constants.FirmwareAddressFault;
            FailCpu();
            return false;
        }

        AddTicks(MemoryAccessTicks(vectorAddress, 8));
        P = (ushort)(P | D64Constants.InterruptDisableFlag);
        PC = target;
        SetEventContext(vectorIndex, partitionIndex, timerId);
        return true;
    }

    /// <summary>
    /// Pushes one 8-byte value on <c>R15</c>.
    /// </summary>
    /// <param name="value">The value to store.</param>
    /// <param name="chargeFaultingAccess">Whether a failed push charges the faulting-access cost.</param>
    /// <returns><see langword="true"/> when the push succeeds.</returns>
    internal bool TryStackPush(ulong value, bool chargeFaultingAccess = true)
    {
        ulong newSp = SP - D64Constants.StackSlotSize;
        if (activeD64GuestMemory is null && WouldOverflow(newSp))
        {
            HandleStackOverflow(newSp, chargeFaultingAccess);
            return false;
        }

        if (!TryWriteStack(newSp, value, out ulong faultAddress))
        {
            if (chargeFaultingAccess)
            {
                AddTicks(D64Constants.FaultingMemoryTicks);
            }

            RaiseFault(D64Constants.FirmwareAddressFault, faultAddress);
            return false;
        }

        AddTicks(MemoryAccessTicks(newSp, D64Constants.StackSlotSize));
        SetRegister(15, newSp);
        return true;
    }

    /// <summary>
    /// Pops one 8-byte value from <c>R15</c>.
    /// </summary>
    /// <param name="value">The popped value.</param>
    /// <returns><see langword="true"/> when the pop succeeds.</returns>
    internal bool TryStackPop(out ulong value)
    {
        ulong address = SP;
        if (!TryReadStack(address, out value, out ulong faultAddress))
        {
            AddTicks(D64Constants.FaultingMemoryTicks);
            RaiseFault(D64Constants.FirmwareAddressFault, faultAddress);
            return false;
        }

        AddTicks(MemoryAccessTicks(address, D64Constants.StackSlotSize));
        SetRegister(15, address + D64Constants.StackSlotSize);
        return true;
    }

    /// <summary>
    /// Reads firmware data for a native instruction.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="width">The access width.</param>
    /// <param name="value">The loaded value.</param>
    /// <returns><see langword="true"/> when the read succeeds.</returns>
    internal bool TryReadData(ulong address, int width, out ulong value)
    {
        if (!TryReadDataMemory(address, width, out value, out ulong faultAddress))
        {
            AddTicks(D64Constants.FaultingMemoryTicks);
            RaiseFault(D64Constants.FirmwareAddressFault, faultAddress);
            return false;
        }

        AddTicks(MemoryAccessTicks(address, width));
        return true;
    }

    /// <summary>
    /// Writes firmware data for a native instruction.
    /// </summary>
    /// <param name="address">The starting address.</param>
    /// <param name="width">The access width.</param>
    /// <param name="value">The value to store.</param>
    /// <returns><see langword="true"/> when the write succeeds.</returns>
    internal bool TryWriteData(ulong address, int width, ulong value)
    {
        if (!TryWriteDataMemory(address, width, value, out ulong faultAddress))
        {
            AddTicks(D64Constants.FaultingMemoryTicks);
            RaiseFault(D64Constants.FirmwareAddressFault, faultAddress);
            return false;
        }

        AddTicks(MemoryAccessTicks(address, width));
        return true;
    }

    private bool TryReadCode(ulong address, int width, out ulong value, out ulong faultAddress) =>
        activeD64GuestMemory is null
            ? Memory.TryRead(address, width, out value, out faultAddress)
            : activeD64GuestMemory.TryRead(address, width, out value, out faultAddress);

    private bool TryReadDataMemory(ulong address, int width, out ulong value, out ulong faultAddress) =>
        TryReadCode(address, width, out value, out faultAddress);

    private bool TryWriteDataMemory(ulong address, int width, ulong value, out ulong faultAddress) =>
        activeD64GuestMemory is null
            ? Memory.TryWrite(address, width, value, out faultAddress)
            : activeD64GuestMemory.TryWrite(address, width, value, out faultAddress);

    private bool TryReadStack(ulong address, out ulong value, out ulong faultAddress) =>
        TryReadCode(address, D64Constants.StackSlotSize, out value, out faultAddress);

    private bool TryWriteStack(ulong address, ulong value, out ulong faultAddress) =>
        TryWriteDataMemory(address, D64Constants.StackSlotSize, value, out faultAddress);

    private bool TryPrepareVectorEntry(
        int vectorIndex,
        out ulong vectorAddress,
        out ulong firstSlot,
        out ulong secondSlot,
        out ulong faultAddress)
    {
        vectorAddress = VBAR + ((ulong)vectorIndex * 8);
        firstSlot = SP - D64Constants.StackSlotSize;
        secondSlot = SP - (2 * D64Constants.StackSlotSize);
        faultAddress = vectorAddress;

        if (WouldOverflow(secondSlot) || WouldOverflow(firstSlot))
        {
            if (usingEmergencyStack)
            {
                FSC = D64Constants.StackOverflow;
                FAR = secondSlot;
                return false;
            }

            FSC = D64Constants.StackOverflow;
            FAR = secondSlot;
            SetRegister(15, D64Constants.EmergencyStackTop);
            usingEmergencyStack = true;
            firstSlot = SP - D64Constants.StackSlotSize;
            secondSlot = SP - (2 * D64Constants.StackSlotSize);
            if (WouldOverflow(secondSlot))
            {
                return false;
            }
        }

        if (!Memory.TryCheckRange(firstSlot, D64Constants.StackSlotSize, write: true, out faultAddress))
        {
            return false;
        }

        if (!Memory.TryCheckRange(secondSlot, D64Constants.StackSlotSize, write: true, out faultAddress))
        {
            return false;
        }

        return Memory.TryCheckRange(vectorAddress, 8, write: false, out faultAddress);
    }

    private bool WouldOverflow(ulong newSp)
    {
        ulong bottom = usingEmergencyStack ? D64Constants.EmergencyStackBottom : D64Constants.FirmwareStackBottom;
        return newSp < bottom;
    }

    private void HandleStackOverflow(ulong overflowingSp, bool chargeFaultingAccess)
    {
        if (chargeFaultingAccess)
        {
            AddTicks(D64Constants.FaultingMemoryTicks);
        }

        FSC = D64Constants.StackOverflow;
        FAR = overflowingSp;
        if (usingEmergencyStack)
        {
            FailCpu();
            return;
        }

        SetRegister(15, D64Constants.EmergencyStackTop);
        usingEmergencyStack = true;
        EnterVector(D64Constants.FaultVectorIndex, partitionIndex: 0, timerId: 0);
    }

    private void SetEventContext(int vectorIndex, int partitionIndex, int timerId)
    {
        if (EventContext.VectorIndex != 0 || EventContext.PartitionIndex != 0 || EventContext.TimerId != 0)
        {
            nestedEventContexts.Add(EventContext);
        }

        EventContext = new(vectorIndex, partitionIndex, timerId);
    }

    private void FailCpu()
    {
        failed = true;
    }
}