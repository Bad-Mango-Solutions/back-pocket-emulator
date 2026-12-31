// <copyright file="CpuD64FlagsTransferDispatchBenchmark.cs" company="Bad Mango Solutions">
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
/// <see cref="CpuD64"/> 65C02-state variant of <see cref="FlagsTransferDispatchBenchmark"/>.
/// </summary>
[MemoryDiagnoser]
[BenchmarkCategory("Cpu", "Dispatch")]
[GateVariant(GateConstants.CpuD64Prefix, typeof(FlagsTransferDispatchBenchmark))]
public class CpuD64FlagsTransferDispatchBenchmark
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
    /// Gets the flag and transfer opcodes covered by the parity tests.
    /// </summary>
    public IEnumerable<DispatchOpcode> Opcodes => FlagsTransferWorkload.CreateOpcodes();

    /// <summary>
    /// Builds a bare CPU, wraps it as a <see cref="CpuD64"/> 65C02 state, and fills a straight run of <see cref="Opcode"/>.
    /// </summary>
    [GlobalSetup]
    public void GlobalSetup()
    {
        var fixture = new BareCpuFixture();
        fixture.FillOpcodeRun(RunAddress, Opcode.Code, FlagsTransferDispatchBenchmark.OperationsPerInvoke);
        host = CpuD64GuestAttach.Wrap(fixture.Cpu);
        cpu = fixture.Cpu;
        cpu.HaltReason = HaltState.None;
        cpu.ClearStopRequest();
        cpu.Registers.A.SetByte(FlagsTransferWorkload.Seed);
        cpu.Registers.X.SetByte(FlagsTransferWorkload.Seed);
        cpu.Registers.Y.SetByte(FlagsTransferWorkload.Seed);
        cpu.Registers.SP.SetByte(FlagsTransferWorkload.Seed);
        cpu.Registers.P = ProcessorStatusFlags.R | ProcessorStatusFlags.I | ProcessorStatusFlags.V;
    }

    /// <summary>
    /// Steps the selected opcode <see cref="FlagsTransferDispatchBenchmark.OperationsPerInvoke"/> times.
    /// </summary>
    [Benchmark(OperationsPerInvoke = FlagsTransferDispatchBenchmark.OperationsPerInvoke)]
    public void Execute()
    {
        Cpu65C02 cpu = this.cpu;
        cpu.SetPC(RunAddress);
        for (int i = 0; i < FlagsTransferDispatchBenchmark.OperationsPerInvoke; i++)
        {
            cpu.Step();
        }
    }
}