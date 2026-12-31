// <copyright file="TrapCheckBenchmark.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Cpu;

using BadMango.Emulator.Benchmarks.Harness;
using BadMango.Emulator.Benchmarks.Workloads;
using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Emulation.Cpu;

using BenchmarkDotNet.Attributes;

/// <summary>
/// Times call-trap misses, call-trap hits, and data-trap misses on a bare 65C02.
/// </summary>
/// <remarks>
/// Programs are synthetic bytes written into RAM. Handlers are created once in
/// setup and increment <see cref="HandlerCalls"/>.
/// </remarks>
[MemoryDiagnoser]
[BenchmarkCategory("Cpu", "Trap")]
public class TrapCheckBenchmark
{
    /// <summary>Call-hit instructions executed by one benchmark invocation.</summary>
    public const int CallHitOperationsPerInvoke = 6000;

    private const int CallHitInstructions = 3;

    private const int CallHitCycles = 15;

    private const Addr CallHitEntry = 0x1000;

    private const Addr CallTrapAddress = 0xF800;

    private const Addr DataReadTrapAddress = 0xA000;

    private const Addr DataWriteTrapAddress = 0x6FF0;

    private BareCpuFixture fixture = null!;

    private Cpu65C02 cpu = null!;

    private MainBus bus = null!;

    private int handlerCalls;

    /// <summary>
    /// Gets the number of trap-handler invocations since the last setup.
    /// </summary>
    public int HandlerCalls => handlerCalls;

    /// <summary>
    /// Gets the bus used by the current case.
    /// </summary>
    public MainBus Bus => bus;

    /// <summary>
    /// Builds the mix-loop call-miss case and checks one loop.
    /// </summary>
    [GlobalSetup(Target = nameof(CallMiss))]
    public void SetupCallMiss()
    {
        StartMix();
        var registry = AttachRegistry();
        TrapHandler handler = OnHandler;
        registry.Register(CallTrapAddress, "CALLMISS", TrapCategory.UserDefined, handler);
        WorkloadLoop.RequireClosed(cpu, MixWorkload.EntryPoint, MixWorkload.InstructionsPerLoop, MixWorkload.CyclesPerLoop);
        RequireHandlerCalls(0);
    }

    /// <summary>
    /// Builds the JSR/trap/JMP call-hit case and checks one loop.
    /// </summary>
    [GlobalSetup(Target = nameof(CallHit))]
    public void SetupCallHit()
    {
        StartBare();
        Span<byte> memory = fixture.Memory;
        memory[0x1000] = 0x20;
        memory[0x1001] = 0x00;
        memory[0x1002] = 0xF8;
        memory[0x1003] = 0x4C;
        memory[0x1004] = 0x00;
        memory[0x1005] = 0x10;
        memory[0xF800] = 0x60;
        cpu.HaltReason = HaltState.None;
        cpu.ClearStopRequest();
        cpu.Registers.SP.SetByte(0xF0);
        cpu.SetPC(CallHitEntry);
        var registry = AttachRegistry();
        TrapHandler handler = OnCallHit;
        registry.Register(CallTrapAddress, "CALLHIT", TrapCategory.UserDefined, handler);
        RequireCallHitLoop();
        RequireHandlerCalls(1);
    }

    /// <summary>
    /// Builds the mix-loop data-miss case and checks one loop.
    /// </summary>
    [GlobalSetup(Target = nameof(DataMiss))]
    public void SetupDataMiss()
    {
        StartMix();
        var registry = AttachRegistry();
        TrapHandler readHandler = OnHandler;
        TrapHandler writeHandler = OnHandler;
        registry.Register(DataReadTrapAddress, TrapOperation.Read, "DATAMISS-R", TrapCategory.UserDefined, readHandler);
        registry.Register(DataWriteTrapAddress, TrapOperation.Write, "DATAMISS-W", TrapCategory.UserDefined, writeHandler);
        bus.AttachTrapDispatch(registry, cpu, cpu.EventContext);
        WorkloadLoop.RequireClosed(cpu, MixWorkload.EntryPoint, MixWorkload.InstructionsPerLoop, MixWorkload.CyclesPerLoop);
        RequireHandlerCalls(0);
    }

    /// <summary>
    /// Steps the mix loop with a call trap that never fires.
    /// </summary>
    [Benchmark(OperationsPerInvoke = MixWorkload.StepsPerMeasurement)]
    public void CallMiss()
    {
        Step(MixWorkload.StepsPerMeasurement);
    }

    /// <summary>
    /// Steps the JSR, handled call trap, and jump loop.
    /// </summary>
    [Benchmark(OperationsPerInvoke = CallHitOperationsPerInvoke)]
    public void CallHit()
    {
        Step(CallHitOperationsPerInvoke);
    }

    /// <summary>
    /// Steps the mix loop with read and write traps that never fire.
    /// </summary>
    [Benchmark(OperationsPerInvoke = MixWorkload.StepsPerMeasurement)]
    public void DataMiss()
    {
        Step(MixWorkload.StepsPerMeasurement);
    }

    private void StartBare()
    {
        fixture = new BareCpuFixture();
        cpu = fixture.Cpu;
        bus = fixture.Bus;
        handlerCalls = 0;
    }

    private void StartMix()
    {
        StartBare();
        MixWorkload.Load(fixture.Memory);
        MixWorkload.Prepare(cpu);
    }

    private TrapRegistry AttachRegistry()
    {
        var registry = new TrapRegistry();
        cpu.TrapRegistry = registry;
        return registry;
    }

    private TrapResult OnHandler(ICpu trappedCpu, IMemoryBus trappedBus, IEventContext context)
    {
        _ = trappedCpu;
        _ = trappedBus;
        _ = context;
        handlerCalls++;
        return TrapResult.NotHandled;
    }

    private TrapResult OnCallHit(ICpu trappedCpu, IMemoryBus trappedBus, IEventContext context)
    {
        _ = trappedCpu;
        _ = trappedBus;
        _ = context;
        handlerCalls++;
        return TrapResult.Success(Cycle.Zero);
    }

    private void RequireCallHitLoop()
    {
        cpu.SetPC(CallHitEntry);
        ulong start = cpu.GetCycles();
        for (int step = 0; step < CallHitInstructions; step++)
        {
            cpu.Step();
        }

        ulong elapsed = cpu.GetCycles() - start;
        Addr pc = cpu.GetPC();
        if (pc != CallHitEntry || elapsed != CallHitCycles || cpu.Halted)
        {
            throw new InvalidOperationException(
                $"Call-hit loop ended at ${pc:X4} after {elapsed} cycles (expected ${CallHitEntry:X4} and {CallHitCycles} cycles). Halted={cpu.Halted}.");
        }
    }

    private void RequireHandlerCalls(int expected)
    {
        if (handlerCalls != expected)
        {
            throw new InvalidOperationException($"Handler calls were {handlerCalls}, expected {expected}.");
        }
    }

    private void Step(int steps)
    {
        Cpu65C02 measured = cpu;
        for (int i = 0; i < steps; i++)
        {
            measured.Step();
        }
    }
}