// <copyright file="CpuD64WorkloadMhzDispatchBenchmark.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Cpu;

using BadMango.Emulator.Benchmarks.Gate;
using BadMango.Emulator.Benchmarks.Harness;
using BadMango.Emulator.Benchmarks.Workloads;
using BadMango.Emulator.Emulation.Cpu;

using BenchmarkDotNet.Attributes;

/// <summary>
/// <see cref="CpuD64"/> 65C02-state variant of <see cref="WorkloadMhzDispatchBenchmark"/>.
/// </summary>
[MemoryDiagnoser]
[BenchmarkCategory("Cpu", "Dispatch")]
[GateVariant(GateConstants.CpuD64Prefix, typeof(WorkloadMhzDispatchBenchmark))]
public class CpuD64WorkloadMhzDispatchBenchmark
{
    private Cpu65C02 mixCpu = null!;
    private Cpu65C02 ramCpu = null!;
    private Cpu65C02 flagsCpu = null!;
    private Cpu65C02 loadStoreCpu = null!;
    private CpuD64 mixHost = null!;
    private CpuD64 ramHost = null!;
    private CpuD64 flagsHost = null!;
    private CpuD64 loadStoreHost = null!;

    /// <summary>
    /// Loads each workload onto its own bare CPU, wraps it as a <see cref="CpuD64"/> 65C02 state, and checks one loop.
    /// </summary>
    [GlobalSetup]
    public void GlobalSetup()
    {
        mixCpu = StartMix();
        ramCpu = StartRam();
        flagsCpu = StartFlagsTransfer();
        loadStoreCpu = StartLoadStore();
    }

    /// <summary>
    /// Steps the general instruction mix.
    /// </summary>
    [Benchmark(OperationsPerInvoke = MixWorkload.StepsPerMeasurement)]
    public void Mix()
    {
        Step(mixCpu, MixWorkload.StepsPerMeasurement);
    }

    /// <summary>
    /// Steps the absolute-jump RAM loop.
    /// </summary>
    [Benchmark(OperationsPerInvoke = RamWorkload.StepsPerMeasurement)]
    public void Ram()
    {
        Step(ramCpu, RamWorkload.StepsPerMeasurement);
    }

    /// <summary>
    /// Steps the flag and transfer loop.
    /// </summary>
    [Benchmark(OperationsPerInvoke = FlagsTransferWorkload.StepsPerMeasurement)]
    public void FlagsTransfer()
    {
        Step(flagsCpu, FlagsTransferWorkload.StepsPerMeasurement);
    }

    /// <summary>
    /// Steps the load and store loop.
    /// </summary>
    [Benchmark(OperationsPerInvoke = LoadStoreWorkload.StepsPerMeasurement)]
    public void LoadStore()
    {
        Step(loadStoreCpu, LoadStoreWorkload.StepsPerMeasurement);
    }

    private Cpu65C02 StartMix()
    {
        var fixture = new BareCpuFixture();
        MixWorkload.Load(fixture.Memory);
        MixWorkload.Prepare(fixture.Cpu);
        WorkloadLoop.RequireClosed(fixture.Cpu, MixWorkload.EntryPoint, MixWorkload.InstructionsPerLoop, MixWorkload.CyclesPerLoop);
        mixHost = CpuD64GuestAttach.Wrap(fixture.Cpu);
        return fixture.Cpu;
    }

    private Cpu65C02 StartRam()
    {
        var fixture = new BareCpuFixture();
        RamWorkload.Load(fixture.Memory);
        RamWorkload.Prepare(fixture.Cpu);
        WorkloadLoop.RequireClosed(fixture.Cpu, RamWorkload.EntryPoint, RamWorkload.InstructionsPerLoop, RamWorkload.CyclesPerLoop);
        ramHost = CpuD64GuestAttach.Wrap(fixture.Cpu);
        return fixture.Cpu;
    }

    private Cpu65C02 StartLoadStore()
    {
        var fixture = new BareCpuFixture();
        LoadStoreWorkload.Load(fixture.Memory);
        LoadStoreWorkload.Prepare(fixture.Cpu);
        WorkloadLoop.RequireClosed(
            fixture.Cpu,
            LoadStoreWorkload.EntryPoint,
            LoadStoreWorkload.InstructionsPerLoop,
            LoadStoreWorkload.CyclesPerLoop);
        loadStoreHost = CpuD64GuestAttach.Wrap(fixture.Cpu);
        return fixture.Cpu;
    }

    private Cpu65C02 StartFlagsTransfer()
    {
        var fixture = new BareCpuFixture();
        FlagsTransferWorkload.Load(fixture.Memory);
        FlagsTransferWorkload.Prepare(fixture.Cpu);
        WorkloadLoop.RequireClosed(
            fixture.Cpu,
            FlagsTransferWorkload.EntryPoint,
            FlagsTransferWorkload.InstructionsPerLoop,
            FlagsTransferWorkload.CyclesPerLoop);
        flagsHost = CpuD64GuestAttach.Wrap(fixture.Cpu);
        return fixture.Cpu;
    }

    private void Step(Cpu65C02 cpu, int steps)
    {
        for (int i = 0; i < steps; i++)
        {
            cpu.Step();
        }
    }
}