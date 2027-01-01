// <copyright file="CpuD64.HvCall.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <content>
/// Firmware <c>HVCALL</c> dispatch.
/// </content>
public sealed partial class CpuD64
{
    private static void ExecuteHvCall(CpuD64 cpu, in D64DecodedInstruction instruction) =>
        cpu.DispatchHvCall(in instruction);

    private void DispatchHvCall(in D64DecodedInstruction instruction)
    {
        bool acquired = HypervisorLock is Lock hypervisorLock && !hypervisorLock.IsHeldByCurrentThread;
        if (acquired)
        {
            HypervisorLock!.Enter();
        }

        D64HvCallResult result;
        D64PendingHostNotice? notice;
        try
        {
            result = hypervisor.Dispatch(this);
            notice = hypervisor.LastNotice;
        }
        finally
        {
            if (acquired)
            {
                HypervisorLock!.Exit();
            }
        }

        bool lockHeldByExitHandler = HypervisorLock is Lock heldLock && heldLock.IsHeldByCurrentThread;
        if (result.Terminal && lockHeldByExitHandler)
        {
            HypervisorLock!.Exit();
            lockHeldByExitHandler = false;
        }

        try
        {
            if (notice is not null && lockHeldByExitHandler && !result.Terminal)
            {
                hypervisor.QueueNotice(notice);
            }
            else
            {
                hypervisor.DeliverNotice(notice);
            }
        }
        catch (Exception ex) when (D64ContainableException.IsContainable(ex))
        {
            // Notice receivers must not crash Step(); a failed notice becomes Failed.
            result = result.Terminal ? result : D64HvCallResult.Fail(D64HvCallError.Failed);
        }

        AddTicks(D64Constants.HvCallTicks);
        if (result.Terminal)
        {
            return;
        }

        if (result.Error == D64HvCallError.None)
        {
            SetRegister(0, 0);
            SetRegister(1, result.Result1);
            SetRegister(2, result.Result2);
            SetRegister(3, result.Result3);
            SetRegister(4, result.Result4);
            SetRegister(5, result.Result5);
            SetRegister(6, 0);
            SetRegister(7, 0);
            P = (ushort)((P | D64Constants.ZeroFlag) & ~D64Constants.CarryFlag);
        }
        else
        {
            SetRegister(0, (ulong)result.Error);
            P = (ushort)((P | D64Constants.CarryFlag) & ~D64Constants.ZeroFlag);
        }

        PC = instruction.NextPc;
    }
}