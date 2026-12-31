// <copyright file="MainBusAccessBenchmark.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Bus;

using BadMango.Emulator.Benchmarks.Harness;
using BadMango.Emulator.Bus;
using BadMango.Emulator.Core;

using BenchmarkDotNet.Attributes;

/// <summary>
/// Times public <see cref="MainBus.Read8"/> and <see cref="MainBus.Write8"/> on 16-bit and 24-bit buses.
/// </summary>
/// <remarks>
/// The CPU RAM path is the private inline code in <c>CpuBase</c>. These cases measure the
/// public bus methods. Each instance owns its own bus and RAM. Access descriptors live in
/// fields so the address is not a constant.
/// </remarks>
[MemoryDiagnoser]
[BenchmarkCategory("Bus")]
public class MainBusAccessBenchmark
{
    /// <summary>How many reads or writes one invocation performs.</summary>
    public const int OperationsPerInvoke = 2048;

    private const int AccessCount = 256;

    private const Addr SixteenBitBase = 0x4000;

    private const Addr TwentyFourBitBase = 0xFF0000;

    private readonly BusAccess[] reads = new BusAccess[AccessCount];

    private readonly BusAccess[] writes = new BusAccess[AccessCount];

    private BareCpuFixture? fixture;

    private PhysicalMemory? wideMemory;

    private MainBus bus = null!;

    /// <summary>
    /// Gets or sets the address-space width of the bus under test.
    /// </summary>
    [Params(16, 24)]
    public int AddressSpaceBits { get; set; }

    /// <summary>
    /// Gets the bus measured by this instance.
    /// </summary>
    public MainBus Bus => bus;

    /// <summary>
    /// Creates the decomposed 8-bit data access used by this benchmark and its tests.
    /// </summary>
    /// <param name="address">The virtual address.</param>
    /// <param name="intent">The data-read or data-write intent.</param>
    /// <returns>The bus access descriptor.</returns>
    public static BusAccess CreateAccess(Addr address, AccessIntent intent) =>
        new(
            Address: address,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: intent,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None,
            PrivilegeLevel: PrivilegeLevel.User);

    /// <summary>
    /// Builds the bus, maps RAM, initializes the accessed bytes, and prebuilds descriptors.
    /// </summary>
    [GlobalSetup]
    public void GlobalSetup()
    {
        Addr accessBase;
        Span<byte> accessed;
        if (AddressSpaceBits == 16)
        {
            fixture = new BareCpuFixture();
            wideMemory = null;
            bus = fixture.Bus;
            accessBase = SixteenBitBase;
            accessed = fixture.Memory.Slice((int)SixteenBitBase, AccessCount);
        }
        else if (AddressSpaceBits == 24)
        {
            fixture = null;
            bus = new MainBus(24);
            wideMemory = BareCpuFixture.MapRam(bus, TwentyFourBitBase, 0x1000, "wide-ram");
            accessBase = TwentyFourBitBase;
            accessed = wideMemory.AsSpan().Slice(0, AccessCount);
        }
        else
        {
            throw new InvalidOperationException($"Unsupported address-space width {AddressSpaceBits}.");
        }

        for (int i = 0; i < AccessCount; i++)
        {
            accessed[i] = (byte)i;
            reads[i] = CreateAccess(accessBase + (Addr)i, AccessIntent.DataRead);
            writes[i] = CreateAccess(accessBase + (Addr)i, AccessIntent.DataWrite);
        }
    }

    /// <summary>
    /// Reads 2,048 bytes and returns their sum.
    /// </summary>
    /// <returns>The sum of the bytes read.</returns>
    [Benchmark(OperationsPerInvoke = OperationsPerInvoke)]
    public int Read8()
    {
        MainBus measured = bus;
        BusAccess[] descriptors = reads;
        int sum = 0;
        for (int i = 0; i < OperationsPerInvoke; i++)
        {
            sum += measured.Read8(in descriptors[i & 255]);
        }

        return sum;
    }

    /// <summary>
    /// Writes 2,048 bytes through the public bus method.
    /// </summary>
    [Benchmark(OperationsPerInvoke = OperationsPerInvoke)]
    public void Write8()
    {
        MainBus measured = bus;
        BusAccess[] descriptors = writes;
        for (int i = 0; i < OperationsPerInvoke; i++)
        {
            measured.Write8(in descriptors[i & 255], (byte)i);
        }
    }
}