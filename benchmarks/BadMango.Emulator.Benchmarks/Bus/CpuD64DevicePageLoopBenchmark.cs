// <copyright file="CpuD64DevicePageLoopBenchmark.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Bus;

using BadMango.Emulator.Benchmarks.Gate;
using BadMango.Emulator.Benchmarks.Harness;
using BadMango.Emulator.Benchmarks.Workloads;
using BadMango.Emulator.Emulation.Cpu;

using BenchmarkDotNet.Attributes;

/// <summary>
/// <see cref="CpuD64"/> 65C02-state variant of <see cref="DevicePageLoopBenchmark"/>.
/// </summary>
[MemoryDiagnoser]
[BenchmarkCategory("Bus", "DevicePage")]
[GateVariant(GateConstants.CpuD64Prefix, typeof(DevicePageLoopBenchmark))]
public class CpuD64DevicePageLoopBenchmark
{
    private DevicePageFixture fixture = null!;

    private Cpu65C02 cpu = null!;

    private CpuD64 host = null!;

    /// <summary>
    /// Builds the machine, wraps its CPU as a <see cref="CpuD64"/> 65C02 state, loads the loop, and checks one iteration.
    /// </summary>
    [GlobalSetup]
    public void GlobalSetup()
    {
        fixture = new DevicePageFixture();
        host = CpuD64GuestAttach.Wrap(fixture.Cpu);
        DevicePageWorkload.Load(fixture);
        DevicePageWorkload.Prepare(fixture.Cpu);
        WorkloadLoop.RequireClosed(
            fixture.Cpu,
            DevicePageWorkload.EntryPoint,
            DevicePageWorkload.InstructionsPerLoop,
            DevicePageWorkload.CyclesPerLoop);
        cpu = fixture.Cpu;
    }

    /// <summary>
    /// Steps the device-page loop.
    /// </summary>
    [Benchmark(OperationsPerInvoke = DevicePageWorkload.StepsPerMeasurement)]
    public void Loop()
    {
        for (int i = 0; i < DevicePageWorkload.StepsPerMeasurement; i++)
        {
            cpu.Step();
        }
    }
}