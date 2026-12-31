// <copyright file="MainBusAccessBenchmarkTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Benchmarks.Bus;
using BadMango.Emulator.Bus;

/// <summary>
/// Correctness checks for the direct <see cref="MainBus"/> access benchmarks.
/// </summary>
[TestFixture]
public sealed class MainBusAccessBenchmarkTests
{
    /// <summary>
    /// Each address-space width reads the initialized bytes and writes the expected pattern.
    /// </summary>
    /// <param name="addressSpaceBits">The bus width under test.</param>
    [TestCase(16)]
    [TestCase(24)]
    public void ReadAndWrite_CoverTheFullAccessedRange(int addressSpaceBits)
    {
        var benchmark = new MainBusAccessBenchmark { AddressSpaceBits = addressSpaceBits };
        benchmark.GlobalSetup();

        Addr accessBase = addressSpaceBits == 16 ? 0x4000u : 0xFF0000u;
        int expectedSum = 0;
        for (int i = 0; i < 256; i++)
        {
            expectedSum += i;
        }

        expectedSum *= MainBusAccessBenchmark.OperationsPerInvoke / 256;
        Assert.That(benchmark.Read8(), Is.EqualTo(expectedSum), "read sum");

        for (int i = 0; i < 256; i++)
        {
            byte value = benchmark.Bus.Read8(MainBusAccessBenchmark.CreateAccess(accessBase + (Addr)i, AccessIntent.DataRead));
            Assert.That(value, Is.EqualTo((byte)i), $"initialized ${accessBase + (Addr)i:X}");
        }

        for (int i = 0; i < 256; i++)
        {
            benchmark.Bus.Write8(
                MainBusAccessBenchmark.CreateAccess(accessBase + (Addr)i, AccessIntent.DataWrite),
                (byte)(i ^ 0xFF));
        }

        for (int i = 0; i < 256; i++)
        {
            byte value = benchmark.Bus.Read8(MainBusAccessBenchmark.CreateAccess(accessBase + (Addr)i, AccessIntent.DataRead));
            Assert.That(value, Is.EqualTo((byte)(i ^ 0xFF)), $"filled ${accessBase + (Addr)i:X}");
        }

        benchmark.Write8();
        for (int i = 0; i < 256; i++)
        {
            byte value = benchmark.Bus.Read8(MainBusAccessBenchmark.CreateAccess(accessBase + (Addr)i, AccessIntent.DataRead));
            Assert.That(value, Is.EqualTo((byte)i), $"written ${accessBase + (Addr)i:X}");
        }
    }
}