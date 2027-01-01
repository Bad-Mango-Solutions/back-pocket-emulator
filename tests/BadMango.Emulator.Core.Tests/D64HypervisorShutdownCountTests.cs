// <copyright file="D64HypervisorShutdownCountTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Attached-partition counts used by hypervisor shutdown logging.
/// </summary>
[TestFixture]
public sealed class D64HypervisorShutdownCountTests
{
    /// <summary>
    /// The count includes every attached partition, regardless of run state.
    /// </summary>
    [Test]
    public void CountAttachedPartitions_IncludesEveryAttachedPartition()
    {
        using var hypervisor = new D64Hypervisor(new D64ManualRootTimebase());
        using var cpu = new CpuD64(new D64FirmwareMemory(), hypervisor);
        Assert.That(hypervisor.CountAttachedPartitions(), Is.EqualTo(0));

        cpu.AttachD64Partition(1, new byte[16]);
        cpu.AttachD64Partition(2, new byte[16]);
        Assert.That(hypervisor.CountAttachedPartitions(), Is.EqualTo(2));
    }

    /// <summary>
    /// Firmware memory reports the allocated 1 MiB region.
    /// </summary>
    [Test]
    public void FirmwareMemory_Size_IsFirmwareRegionSize()
    {
        var memory = new D64FirmwareMemory();
        Assert.That(memory.Size, Is.EqualTo(D64Constants.FirmwareRegionSize));
        Assert.That(D64LogFormat.FormatByteSize(memory.Size), Is.EqualTo("1MiB"));
    }
}