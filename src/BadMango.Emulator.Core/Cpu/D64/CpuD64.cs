// <copyright file="CpuD64.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

using BadMango.Emulator.Core.Cpu;

/// <summary>
/// PocketCore D64 processor with native D64 execution state and Milestone 1 firmware memory.
/// </summary>
public sealed partial class CpuD64 : IDisposable
{
    private readonly ulong[] registers = new ulong[16];
    private readonly ConcurrentQueue<Action> postedWork = new();
    private readonly List<D64FirmwareEventContext> nestedEventContexts = [];
    private readonly Queue<int> pendingFirmwareNmis = [];
    private readonly Queue<int> pendingFirmwareTimers = [];
    private readonly Queue<int> pendingFirmwareHostServices = [];
    private readonly Queue<int> pendingFirmwareIrqs = [];
    private readonly List<D64Cpu65C02> cpu65C02States = [];
    private readonly D64OpcodeTableEntry[] d64Table;
    private readonly OpcodeTable cpu65C02OpcodeTable;
    private readonly D64Hypervisor hypervisor;
    private readonly bool ownsHypervisor;
    private D64OpcodeTableEntry[] activeTable;
    private bool disposed;
    private bool failed;
    private bool halted;
    private bool usingEmergencyStack;
    private ulong stepTicks;

    /// <summary>
    /// Initializes a new instance of the <see cref="CpuD64"/> class.
    /// </summary>
    /// <param name="memory">The firmware memory instance used by this CPU.</param>
    public CpuD64(D64FirmwareMemory memory)
        : this(memory, sharedHypervisor: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CpuD64"/> class.
    /// </summary>
    /// <param name="memory">The firmware memory instance used by this CPU.</param>
    /// <param name="sharedHypervisor">The hypervisor that owns the catalog and partition lifecycle, or <see langword="null"/> to create one.</param>
    public CpuD64(D64FirmwareMemory memory, D64Hypervisor? sharedHypervisor)
    {
        ArgumentNullException.ThrowIfNull(memory);
        Memory = memory;
        ownsHypervisor = sharedHypervisor is null;
        hypervisor = sharedHypervisor ?? new D64Hypervisor(new D64ManualRootTimebase());
        hypervisor.AttachCpu(this);
        d64Table = CompileD64Table();
        cpu65C02OpcodeTable = Cpu65C02OpcodeTableBuilder.Build();
        activeTable = d64Table;
        InstallHandler(40, ExecuteEnterG);
        InstallHandler(41, ExecuteRetX);
        InstallHandler(42, ExecuteInvtc);
        InstallHandler(43, ExecuteEi);
        InstallHandler(44, ExecuteDi);
        InstallHandler(45, ExecuteIret);
        InstallHandler(46, ExecuteHvCall);
        InstallHandler(47, ExecuteHalt);
        ApplyBootRegisterValues();
    }

    /// <summary>Gets the firmware memory used by this CPU.</summary>
    public D64FirmwareMemory Memory { get; }

    /// <summary>Gets the hypervisor bound to this CPU.</summary>
    public D64Hypervisor Hypervisor => hypervisor;

    /// <summary>Gets the accumulated root-tick count.</summary>
    public ulong RootTicks { get; private set; }

    /// <summary>Gets the program counter.</summary>
    public ulong PC { get; private set; }

    /// <summary>Gets the status register.</summary>
    public ushort P { get; private set; }

    /// <summary>Gets the system register. Privilege occupies bits 1:0.</summary>
    public ushort SR { get; private set; }

    /// <summary>Gets the page-table base register.</summary>
    public ulong PTBR { get; private set; }

    /// <summary>Gets the address-space id.</summary>
    public ushort ASID { get; private set; }

    /// <summary>Gets the vector base register.</summary>
    public ulong VBAR { get; private set; }

    /// <summary>Gets the faulting-address register.</summary>
    public ulong FAR { get; private set; }

    /// <summary>Gets the fault-status register.</summary>
    public ulong FSC { get; private set; }

    /// <summary>Gets the stored execution mode.</summary>
    public byte MODE { get; private set; }

    /// <summary>Gets <c>A</c>, the alias of <c>R0</c>.</summary>
    public ulong A => registers[0];

    /// <summary>Gets <c>X</c>, the alias of <c>R1</c>.</summary>
    public ulong X => registers[1];

    /// <summary>Gets <c>Y</c>, the alias of <c>R2</c>.</summary>
    public ulong Y => registers[2];

    /// <summary>Gets <c>D</c>, the alias of <c>R3</c>.</summary>
    public ulong D => registers[3];

    /// <summary>Gets <c>SP</c>, the alias of <c>R15</c>.</summary>
    public ulong SP => registers[15];

    /// <summary>Gets the running privilege from <c>SR</c> bits 1:0.</summary>
    public PrivilegeLevel Privilege => (PrivilegeLevel)(SR & 0b11);

    /// <summary>Gets a value indicating whether the CPU has failed and stopped stepping.</summary>
    public bool IsFailed => failed;

    /// <summary>Gets a value indicating whether firmware fetch is halted.</summary>
    public bool IsHalted => halted;

    /// <summary>
    /// Gets or sets the hypervisor lock. The host sets this once before execution starts.
    /// </summary>
    internal Lock? HypervisorLock { get; set; }

    /// <summary>
    /// Gets the current firmware event context.
    /// </summary>
    internal D64FirmwareEventContext EventContext { get; set; }

    /// <summary>
    /// Gets the nested firmware event-context stack.
    /// </summary>
    internal IReadOnlyList<D64FirmwareEventContext> NestedEventContexts => nestedEventContexts;

    /// <summary>
    /// Gets the decoding mode used for fetch and dispatch.
    /// </summary>
    internal D64DecodingMode DecodingMode =>
        Privilege == PrivilegeLevel.Hypervisor
            ? D64DecodingMode.D64
            : MODE == D64Constants.ModeD32 ? D64DecodingMode.D32 : D64DecodingMode.D64;

    /// <summary>
    /// Reads one general register.
    /// </summary>
    /// <param name="index">The register index, 0–15.</param>
    /// <returns>The register value.</returns>
    public ulong GetRegister(int index) => registers[index];

    /// <summary>
    /// Executes one native instruction.
    /// </summary>
    /// <returns>The run state and root ticks consumed by this step.</returns>
    /// <exception cref="ObjectDisposedException">Thrown when the CPU has been disposed.</exception>
    public CpuStepResult Step()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (failed)
        {
            return new(CpuRunState.Stopped, Cycle.Zero);
        }

        if (halted)
        {
            return StepHaltedFirmware();
        }

        if (activeGuest is not null)
        {
            return StepActiveGuest();
        }

        stepTicks = 0;
        NativeBoundary();
        hypervisor.CheckTimers();
        if (failed)
        {
            return FinishStep(CpuRunState.Stopped);
        }

        if (!(IsNextInstructionHalt() && HasPendingWakeEvent()) && TryDeliverPendingFirmwareEvent(wakeOnly: false))
        {
            return FinishStep(failed ? CpuRunState.Stopped : CpuRunState.Running);
        }

        if ((PC & 1) != 0)
        {
            RaiseFault(D64Constants.UnalignedPc, PC);
            return FinishStep(failed ? CpuRunState.Stopped : CpuRunState.Running);
        }

        if (!TryDecode(PC, DecodingMode, out D64DecodedInstruction instruction, out ulong decodeFault, out ulong decodeFar))
        {
            if (decodeFault != 0)
            {
                if (decodeFault == D64Constants.FirmwareAddressFault)
                {
                    AddTicks(D64Constants.FaultingMemoryTicks);
                }

                RaiseFault(decodeFault, decodeFar);
            }

            return FinishStep(failed ? CpuRunState.Stopped : CpuRunState.Running);
        }

        instruction.Handler(this, in instruction);
        ReleaseHypervisorLockBeforeGuest();
        return FinishStep(failed ? CpuRunState.Stopped : halted ? CpuRunState.Halted : CpuRunState.Running);
    }

    /// <summary>
    /// Restores the firmware boot register values and loads <c>PC</c> from vector 0.
    /// </summary>
    /// <exception cref="ObjectDisposedException">Thrown when the CPU has been disposed.</exception>
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        CleanupTransientState();
        ApplyBootRegisterValues();
        RootTicks = 0;
        stepTicks = 0;
        stepTicks += D64Constants.ResetBaseTicks;
        if (!Memory.TryRead(VBAR, 8, out ulong resetPc, out ulong faultAddress))
        {
            FAR = faultAddress;
            FSC = D64Constants.FirmwareAddressFault;
            failed = true;
            RootTicks += stepTicks;
            return;
        }

        stepTicks += MemoryAccessTicks(VBAR, 8);
        PC = resetPc;
        RootTicks += stepTicks;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        CleanupTransientState();
        if (ownsHypervisor)
        {
            hypervisor.Dispose();
        }

        disposed = true;
    }

    /// <summary>
    /// Queues firmware work to run at the next native boundary.
    /// </summary>
    /// <param name="work">The callback to run on the owning thread.</param>
    internal void Post(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        postedWork.Enqueue(work);
    }

    /// <summary>
    /// Captures a side-effect-free snapshot of architectural state.
    /// </summary>
    /// <returns>The snapshot.</returns>
    internal D64CpuSnapshot CaptureSnapshot()
    {
        var copy = new ulong[16];
        Array.Copy(registers, copy, 16);
        return new(MODE, Privilege, copy, PC, P, SR, PTBR, ASID, VBAR, FAR, FSC);
    }

    /// <summary>
    /// Installs a handler for one opcode. Later stories use this to replace the unimplemented-instruction fault.
    /// </summary>
    /// <param name="opcode">The opcode number.</param>
    /// <param name="handler">The handler to install.</param>
    internal void InstallHandler(byte opcode, D64OpcodeDispatch handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        d64Table[opcode].Handler = handler;
    }

    /// <summary>
    /// Delivers posted work at a native instruction boundary.
    /// </summary>
    internal void NativeBoundary()
    {
        while (postedWork.TryDequeue(out Action? work))
        {
            work();
        }
    }

    /// <summary>
    /// Clears transient firmware state on reset and disposal.
    /// </summary>
    internal void CleanupTransientState()
    {
        postedWork.Clear();
        hypervisor.ResetHost();

        nestedEventContexts.Clear();
        pendingFirmwareNmis.Clear();
        pendingFirmwareTimers.Clear();
        pendingFirmwareHostServices.Clear();
        pendingFirmwareIrqs.Clear();
        cpu65C02States.Clear();
        EventContext = default;
        failed = false;
        halted = false;
        usingEmergencyStack = false;
        activeTable = d64Table;
    }

    /// <summary>
    /// Writes one general register.
    /// </summary>
    /// <param name="index">The register index, 0–15.</param>
    /// <param name="value">The value to store.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetRegister(int index, ulong value) => registers[index] = value;

    /// <summary>
    /// Sets the program counter. Tests use this to re-enter a planted <c>HVCALL</c>.
    /// </summary>
    /// <param name="pc">The new program counter.</param>
    internal void SetPc(ulong pc) => PC = pc;

    /// <summary>
    /// Adds root ticks to the current step.
    /// </summary>
    /// <param name="ticks">The tick count to add.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void AddTicks(ulong ticks) => stepTicks += ticks;

    private CpuStepResult FinishStep(CpuRunState state)
    {
        RootTicks += stepTicks;
        return new(state, stepTicks);
    }

    private void ApplyBootRegisterValues()
    {
        Array.Clear(registers);
        registers[15] = D64Constants.FirmwareStackTop;
        PC = 0;
        P = D64Constants.InterruptDisableFlag;
        SR = (ushort)PrivilegeLevel.Hypervisor;
        PTBR = 0;
        ASID = 0;
        VBAR = 0;
        FAR = 0;
        FSC = 0;
        MODE = D64Constants.ModeD64;
        activeTable = d64Table;
    }
}