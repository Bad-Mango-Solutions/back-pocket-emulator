// <copyright file="CpuD64LoadStoreDispatchBenchmark.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Cpu;

using BadMango.Emulator.Benchmarks.Gate;
using BadMango.Emulator.Benchmarks.Harness;
using BadMango.Emulator.Benchmarks.Workloads;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Emulation.Cpu;

using BenchmarkDotNet.Attributes;

/// <summary>
/// <see cref="CpuD64"/> 65C02-state variant of <see cref="LoadStoreDispatchBenchmark"/>.
/// </summary>
[MemoryDiagnoser]
[BenchmarkCategory("Cpu", "Dispatch")]
[GateVariant(GateConstants.CpuD64Prefix, typeof(LoadStoreDispatchBenchmark))]
public class CpuD64LoadStoreDispatchBenchmark
{
    private const Addr RunAddress = 0x0800;

    private Cpu65C02 cpu = null!;

    private CpuD64 host = null!;

    /// <summary>
    /// Gets or sets the opcode measured by this invocation.
    /// </summary>
    [ParamsSource(nameof(Opcodes))]
    public DispatchOpcode Opcode { get; set; } = null!;

    /// <summary>
    /// Gets the load and store opcodes covered by the parity tests.
    /// </summary>
    public IEnumerable<DispatchOpcode> Opcodes => LoadStoreWorkload.CreateOpcodes();

    /// <summary>
    /// Builds a bare CPU, wraps it as a <see cref="CpuD64"/> 65C02 state, and fills a straight run of <see cref="Opcode"/>.
    /// </summary>
    [GlobalSetup]
    public void GlobalSetup()
    {
        var fixture = new BareCpuFixture();
        fixture.FillOpcodeRun(
            RunAddress,
            Opcode.Code,
            LoadStoreDispatchBenchmark.OperationsPerInvoke * LoadStoreDispatchBenchmark.MaxInstructionLength);
        host = CpuD64GuestAttach.Wrap(fixture.Cpu);
        cpu = fixture.Cpu;
        cpu.HaltReason = HaltState.None;
        cpu.ClearStopRequest();
        cpu.Registers.A.SetByte(0x42);
        cpu.Registers.X.SetByte(0x00);
        cpu.Registers.Y.SetByte(0x00);
        cpu.Registers.P = ProcessorStatusFlags.R | ProcessorStatusFlags.I;
    }

    /// <summary>
    /// Steps the selected opcode <see cref="LoadStoreDispatchBenchmark.OperationsPerInvoke"/> times.
    /// </summary>
    [Benchmark(OperationsPerInvoke = LoadStoreDispatchBenchmark.OperationsPerInvoke)]
    public void Execute()
    {
        Cpu65C02 cpu = this.cpu;
        cpu.SetPC(RunAddress);
        for (int i = 0; i < LoadStoreDispatchBenchmark.OperationsPerInvoke; i++)
        {
            cpu.Step();
        }
    }
}