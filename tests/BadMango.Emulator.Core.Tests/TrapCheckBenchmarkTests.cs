// <copyright file="TrapCheckBenchmarkTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Benchmarks.Cpu;
using BadMango.Emulator.Bus;

/// <summary>
/// Correctness checks for the trap-check benchmarks.
/// </summary>
[TestFixture]
public sealed class TrapCheckBenchmarkTests
{
    /// <summary>
    /// The call-miss loop returns to the mix entry and never calls the handler.
    /// </summary>
    [Test]
    public void CallMiss_RunsTheMixLoopWithoutHandlerCalls()
    {
        var benchmark = new TrapCheckBenchmark();
        benchmark.SetupCallMiss();
        Assert.That(benchmark.HandlerCalls, Is.EqualTo(0), "setup");
        benchmark.CallMiss();
        Assert.That(benchmark.HandlerCalls, Is.EqualTo(0), "after measurement");
    }

    /// <summary>
    /// The call-hit loop returns to <c>$1000</c> and calls the handler once per loop.
    /// </summary>
    [Test]
    public void CallHit_RunsTheTrapLoopAndCallsTheHandler()
    {
        var benchmark = new TrapCheckBenchmark();
        benchmark.SetupCallHit();
        Assert.That(benchmark.HandlerCalls, Is.EqualTo(1), "setup");
        benchmark.CallHit();
        Assert.That(benchmark.HandlerCalls, Is.EqualTo(1 + 2000), "after measurement");
    }

    /// <summary>
    /// The data-miss loop never calls a handler, and direct bus access does.
    /// </summary>
    [Test]
    public void DataMiss_IgnoresTheMixLoopAndFiresOnDirectAccess()
    {
        var benchmark = new TrapCheckBenchmark();
        benchmark.SetupDataMiss();
        Assert.That(benchmark.HandlerCalls, Is.EqualTo(0), "setup");
        benchmark.DataMiss();
        Assert.That(benchmark.HandlerCalls, Is.EqualTo(0), "after measurement");

        _ = benchmark.Bus.Read8(Access(0xA000, AccessIntent.DataRead));
        Assert.That(benchmark.HandlerCalls, Is.EqualTo(1), "read trap");
        benchmark.Bus.Write8(Access(0x6FF0, AccessIntent.DataWrite), 0x5A);
        Assert.That(benchmark.HandlerCalls, Is.EqualTo(2), "write trap");
    }

    private static BusAccess Access(Addr address, AccessIntent intent) =>
        new(
            Address: address,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: intent,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);
}