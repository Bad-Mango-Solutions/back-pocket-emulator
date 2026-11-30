// <copyright file="BlockDeviceRuntimeTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Text;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Core.Interfaces.Debugging;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Storage.Media;
using BadMango.Unit.Components;

using Moq;

/// <summary>
/// Tests for <see cref="BlockDeviceRuntime"/>.
/// </summary>
[TestFixture]
public sealed class BlockDeviceRuntimeTests
{
    /// <summary>
    /// Verifies ProDOS status/read/write success and primary error paths.
    /// </summary>
    [Test]
    public void HandleProdos_CommandsAndErrors_BehaveAsExpected()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 8);
        byte[] readPattern = CreatePattern(0x10);
        media.SetBlock(2, readPattern);
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/unit1.po");
        runtime.AddUnit(CreateDeclaration(unit: 2, removable: true), media: null, imagePath: null);

        SetProdosCommand(cpu, command: 0x00, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        TrapResult statusResult = runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu, statusResult);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(8));
            Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0));
        });

        SetProdosCommand(cpu, command: 0x01, unitByte: 0x70, bufferAddress: 0x0800, block: 2);
        TrapResult readResult = runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu, readResult);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(readPattern));

        byte[] writePattern = CreatePattern(0x80);
        cpu.SetMainSlice(0x0800, writePattern);
        SetProdosCommand(cpu, command: 0x02, unitByte: 0x70, bufferAddress: 0x0800, block: 3);
        TrapResult writeResult = runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu, writeResult);
        Assert.That(media.GetBlock(3), Is.EqualTo(writePattern));

        SetProdosCommand(cpu, command: 0x00, unitByte: 0x71, bufferAddress: 0x0800, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.BadUnit);

        SetProdosCommand(cpu, command: 0x01, unitByte: 0xF0, bufferAddress: 0x0800, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.Offline);

        SetProdosCommand(cpu, command: 0x01, unitByte: 0x70, bufferAddress: 0x0800, block: 8);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.BadBlock);

        var readOnlyRuntime = CreateRuntime();
        readOnlyRuntime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4, isReadOnly: true), "/tmp/readonly.po");
        SetProdosCommand(cpu, command: 0x02, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        readOnlyRuntime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.WriteProtected);
    }

    /// <summary>
    /// Verifies ProDOS STATUS does not write the guest buffer and only reports X/Y.
    /// </summary>
    [Test]
    public void HandleProdos_Status_DoesNotWriteGuestBuffer()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var media = new FakeBlockMedia(blockCount: 6);
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/unit1.po");

        byte[] expected = CreatePattern(0x55);
        cpu.SetMainSlice(0x0800, expected);

        SetProdosCommand(cpu, command: SmartPortCommand.Status, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        runtime.HandleProdos(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(6));
            Assert.That(cpu.Registers.Y.GetByte(), Is.EqualTo(0));
            Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(expected));
        });
    }

    /// <summary>
    /// Verifies reads and writes use the currently selected CPU memory bank for $0800 and $D000 paths.
    /// </summary>
    [Test]
    public void HandleProdos_ReadWrite_UsesCpuBanking()
    {
        var scenarios = new[]
        {
            new BankScenario(0x0800, false, false, false, false),
            new BankScenario(0x0800, true, true, false, false),
            new BankScenario(0xD000, false, false, true, true),
        };

        foreach (BankScenario scenario in scenarios)
        {
            var cpu = new FakeCpu
            {
                AuxiliaryReadEnabled = scenario.AuxRead,
                AuxiliaryWriteEnabled = scenario.AuxWrite,
                LanguageCardReadEnabled = scenario.LanguageRead,
                LanguageCardWriteEnabled = scenario.LanguageWrite,
            };
            var runtime = CreateRuntime();
            var media = new FakeBlockMedia(blockCount: 4);
            runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/bank.po");

            byte[] readPattern = CreatePattern(0x22);
            media.SetBlock(0, readPattern);
            cpu.FillMain(scenario.Address, 512, 0x11);
            cpu.FillAux(scenario.Address, 512, 0x33);
            cpu.FillLanguage(scenario.Address, 512, 0x55);

            SetProdosCommand(cpu, 0x01, 0x70, scenario.Address, 0);
            runtime.HandleProdos(cpu, CreateBus(), CreateContext());
            AssertSuccess(cpu);
            AssertBankedWrite(cpu, scenario, readPattern, 0x11, 0x33, 0x55);

            byte[] writePattern = CreatePattern(0x99);
            cpu.FillMain(scenario.Address, 512, 0x12);
            cpu.FillAux(scenario.Address, 512, 0x34);
            cpu.FillLanguage(scenario.Address, 512, 0x56);
            cpu.SetActiveBankSlice(scenario.Address, writePattern);

            SetProdosCommand(cpu, 0x02, 0x70, scenario.Address, 1);
            runtime.HandleProdos(cpu, CreateBus(), CreateContext());
            AssertSuccess(cpu);
            Assert.That(media.GetBlock(1), Is.EqualTo(writePattern));
            AssertBankUnchanged(cpu, scenario, 0x12, 0x34, 0x56);
        }
    }

    /// <summary>
    /// Verifies replacing mounted media triggers a one-shot disk-switched error.
    /// </summary>
    [Test]
    public void HandleProdos_DiskSwitched_FirstCallFailsSecondSucceeds()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        var firstMedia = new FakeBlockMedia(blockCount: 4);
        var replacementMedia = new FakeBlockMedia(blockCount: 4);
        byte[] replacementData = CreatePattern(0x7A);
        replacementMedia.SetBlock(0, replacementData);

        runtime.AddUnit(CreateDeclaration(unit: 1), firstMedia, "/tmp/first.po");
        runtime.AddUnit(CreateDeclaration(unit: 1), replacementMedia, "/tmp/second.po");

        cpu.FillMain(0x0800, 512, 0xC3);
        SetProdosCommand(cpu, 0x01, 0x70, 0x0800, 0);

        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertFailure(cpu, SmartPortError.DiskSwitched);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.All.EqualTo(0xC3));

        runtime.HandleProdos(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu);
        Assert.That(cpu.GetMainSlice(0x0800, 512), Is.EqualTo(replacementData));
    }

    /// <summary>
    /// Verifies SmartPort inline command parsing rewrites stacked return addresses for standard and extended forms.
    /// </summary>
    [Test]
    public void HandleSmartPort_InlineCall_RewritesStackedReturnAddress()
    {
        var standardCpu = new FakeCpu();
        var standardRuntime = CreateRuntime();
        standardRuntime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/smartport-standard.po");
        PrepareSmartPortStatusCall(standardCpu, command: SmartPortCommand.Status, parameterListAddress: 0x3000, statusCode: 0x00);

        TrapResult standardResult = standardRuntime.HandleSmartPort(standardCpu, CreateBus(), CreateContext());
        AssertSuccess(standardCpu, standardResult);
        Assert.Multiple(() =>
        {
            Assert.That(standardCpu.Read8(0x01FE), Is.EqualTo(0x05));
            Assert.That(standardCpu.Read8(0x01FF), Is.EqualTo(0x20));
            Assert.That(standardCpu.Read8(0x4000), Is.Not.EqualTo(0x00));
        });

        var extendedCpu = new FakeCpu();
        var extendedRuntime = CreateRuntime();
        extendedRuntime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/smartport-extended.po");
        PrepareSmartPortCall(extendedCpu, command: 0x40, parameterListAddress: 0x3000, isExtended: true);

        TrapResult extendedResult = extendedRuntime.HandleSmartPort(extendedCpu, CreateBus(), CreateContext());
        AssertFailure(extendedCpu, SmartPortError.BadCommand);
        Assert.Multiple(() =>
        {
            Assert.That(extendedResult.Handled, Is.True);
            Assert.That(extendedResult.ReturnMethod, Is.EqualTo(TrapReturnMethod.Rts));
            Assert.That(extendedCpu.Read8(0x01FE), Is.EqualTo(0x07));
            Assert.That(extendedCpu.Read8(0x01FF), Is.EqualTo(0x20));
        });
    }

    /// <summary>
    /// Verifies timing is deterministic for instant and approximate modes and observed cycles include RTS.
    /// </summary>
    [Test]
    public void HandleSmartPort_Timing_DeterministicWithRtsOverhead()
    {
        var instant = new BlockTimingOptions(
            mode: BlockTimingMode.Instant,
            statusCycles: 11,
            readCycles: 21,
            writeCycles: 31,
            formatCycles: 41,
            controlCycles: 51,
            initCycles: 61,
            cyclesPerBlock: 7);
        var approximate = new BlockTimingOptions(
            mode: BlockTimingMode.Approximate,
            statusCycles: 11,
            readCycles: 21,
            writeCycles: 31,
            formatCycles: 41,
            controlCycles: 51,
            initCycles: 61,
            cyclesPerBlock: 7);

        ulong instantFirst = RunSmartPortReadAndGetObservedCycles(instant);
        ulong instantSecond = RunSmartPortReadAndGetObservedCycles(instant);
        ulong approximateFirst = RunSmartPortReadAndGetObservedCycles(approximate);
        ulong approximateSecond = RunSmartPortReadAndGetObservedCycles(approximate);

        Assert.Multiple(() =>
        {
            Assert.That(instantFirst, Is.EqualTo(27));
            Assert.That(instantSecond, Is.EqualTo(instantFirst));
            Assert.That(approximateFirst, Is.EqualTo(34));
            Assert.That(approximateSecond, Is.EqualTo(approximateFirst));
        });
    }

    /// <summary>
    /// Verifies approximate FORMAT timing charges one per-command block increment.
    /// </summary>
    [Test]
    public void HandleSmartPort_FormatTiming_ApproximateChargesOncePerCommand()
    {
        var timing = new BlockTimingOptions(mode: BlockTimingMode.Approximate, formatCycles: 41, cyclesPerBlock: 7);
        var cpu = new FakeCpu();
        var runtime = CreateRuntime(timing);
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 12), "/tmp/format-timing.po");

        PrepareSmartPortCall(cpu, command: SmartPortCommand.Format, parameterListAddress: 0x3000);
        cpu.Write8(0x3000, 1);
        cpu.Write8(0x3001, 1);

        TrapResult result = runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu, result);
        Assert.That(result.CyclesConsumed.Value + 6, Is.EqualTo(54));
    }

    /// <summary>
    /// Verifies STATUS code $03 returns hard-disk DIB values for this runtime slice.
    /// </summary>
    [Test]
    public void HandleSmartPort_StatusCode03_ReturnsHardDiskDib()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, kind: VolumeKind.HardDisk), new FakeBlockMedia(blockCount: 32), "/tmp/hd.po");

        PrepareSmartPortCall(cpu, command: 0x00, parameterListAddress: 0x3000);
        cpu.Write8(0x3000, 3);
        cpu.Write8(0x3001, 1);
        cpu.Write8(0x3002, 0x00);
        cpu.Write8(0x3003, 0x40);
        cpu.Write8(0x3004, 0x03);

        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Read8(0x4015), Is.EqualTo(0x02));
            Assert.That(cpu.Read8(0x4016), Is.EqualTo(0xE0));
            Assert.That(cpu.Read8(0x4004), Is.EqualTo(9));
            Assert.That(ReadAscii(cpu, 0x4005, 9), Is.EqualTo("SMARTPORT"));
        });
    }

    /// <summary>
    /// Verifies STATUS code $03 returns DIB data for an empty removable unit.
    /// </summary>
    [Test]
    public void HandleSmartPort_StatusCode03_EmptyRemovableUnit_ReturnsDib()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1, kind: VolumeKind.Floppy35, removable: true), media: null, imagePath: null);

        PrepareSmartPortStatusCall(cpu, command: SmartPortCommand.Status, parameterListAddress: 0x3000, statusCode: 0x03);
        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertSuccess(cpu);
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Read8(0x4000), Is.EqualTo(0xE8));
            Assert.That(cpu.Read8(0x4001), Is.EqualTo(0x00));
            Assert.That(cpu.Read8(0x4002), Is.EqualTo(0x00));
            Assert.That(cpu.Read8(0x4003), Is.EqualTo(0x00));
            Assert.That(cpu.Read8(0x4015), Is.EqualTo(0x01));
            Assert.That(cpu.Read8(0x4016), Is.EqualTo(0xC0));
            Assert.That(ReadAscii(cpu, 0x4005, 7), Is.EqualTo("UNIDISK"));
        });
    }

    /// <summary>
    /// Verifies extended SmartPort commands currently return bad command.
    /// </summary>
    /// <param name="command">The extended command byte to test.</param>
    [TestCase(0x40)]
    [TestCase(0x49)]
    public void HandleSmartPort_ExtendedCommands_ReturnBadCommand(byte command)
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/extended.po");

        PrepareSmartPortCall(cpu, command, parameterListAddress: 0x3000);

        runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertFailure(cpu, SmartPortError.BadCommand);
    }

    /// <summary>
    /// Verifies unsupported extended/unknown commands charge status cycles.
    /// </summary>
    [Test]
    public void HandleSmartPort_UnsupportedCommands_ChargeStatusCycles()
    {
        var timing = new BlockTimingOptions(mode: BlockTimingMode.Instant, statusCycles: 11, readCycles: 21);
        var cpu = new FakeCpu();
        var runtime = CreateRuntime(timing);
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/status-cycles.po");

        PrepareSmartPortCall(cpu, command: 0x41, parameterListAddress: 0x3000, isExtended: true);
        TrapResult result = runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());

        AssertFailure(cpu, SmartPortError.BadCommand);
        Assert.That(result.CyclesConsumed.Value + 6, Is.EqualTo(17));
    }

    /// <summary>
    /// Verifies AddUnit rejects non-block-media kinds.
    /// </summary>
    [Test]
    public void AddUnit_Floppy525_ThrowsArgumentException()
    {
        var runtime = CreateRuntime();
        Assert.That(
            () => runtime.AddUnit(CreateDeclaration(unit: 1, kind: VolumeKind.Floppy525), new FakeBlockMedia(4), "/tmp/floppy525.po"),
            Throws.TypeOf<ArgumentException>());
    }

    /// <summary>
    /// Verifies read path does not map InvalidOperationException to write-protected.
    /// </summary>
    [Test]
    public void HandleProdos_ReadBlockInvalidOperation_Propagates()
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new ThrowingReadMedia(blockCount: 4, exception: new InvalidOperationException("read fault")), "/tmp/throwing-read.po");

        SetProdosCommand(cpu, command: SmartPortCommand.Read, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        Assert.That(
            () => runtime.HandleProdos(cpu, CreateBus(), CreateContext()),
            Throws.TypeOf<InvalidOperationException>());
    }

    /// <summary>
    /// Verifies bus faults from copy-out are not remapped to media errors.
    /// </summary>
    [Test]
    public void HandleProdos_Read_BusCopyFault_Propagates()
    {
        var cpu = new FakeCpu { ThrowOnWriteAddress = 0x0800 };
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/read-bus-fault.po");

        SetProdosCommand(cpu, command: SmartPortCommand.Read, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        Assert.That(
            () => runtime.HandleProdos(cpu, CreateBus(), CreateContext()),
            Throws.TypeOf<InvalidOperationException>());
    }

    /// <summary>
    /// Verifies bus faults from copy-in are not remapped to write-protected.
    /// </summary>
    [Test]
    public void HandleProdos_Write_BusCopyFault_Propagates()
    {
        var cpu = new FakeCpu { ThrowOnReadAddress = 0x0800 };
        var runtime = CreateRuntime();
        runtime.AddUnit(CreateDeclaration(unit: 1), new FakeBlockMedia(blockCount: 4), "/tmp/write-bus-fault.po");

        SetProdosCommand(cpu, command: SmartPortCommand.Write, unitByte: 0x70, bufferAddress: 0x0800, block: 0);
        Assert.That(
            () => runtime.HandleProdos(cpu, CreateBus(), CreateContext()),
            Throws.TypeOf<InvalidOperationException>());
    }

    private static BlockDeviceRuntime CreateRuntime(BlockTimingOptions? timing = null)
        => new(timing ?? new BlockTimingOptions(), Generator.Log().Object);

    private static DriveDeclaration CreateDeclaration(
        int unit,
        VolumeKind kind = VolumeKind.HardDisk,
        bool removable = false,
        bool writeProtect = false)
        => new(
            Unit: unit,
            Kind: kind,
            Backing: VolumeBacking.Image,
            Image: null,
            SaveImage: null,
            Blocks: null,
            Removable: removable,
            WriteProtect: writeProtect);

    private static IMemoryBus CreateBus() => new Mock<IMemoryBus>(MockBehavior.Strict).Object;

    private static IEventContext CreateContext() => new Mock<IEventContext>(MockBehavior.Strict).Object;

    private static string ReadAscii(FakeCpu cpu, ushort address, int length)
    {
        var bytes = new byte[length];
        for (int index = 0; index < length; index++)
        {
            bytes[index] = cpu.Read8((ushort)(address + index));
        }

        return Encoding.ASCII.GetString(bytes);
    }

    private static ulong RunSmartPortReadAndGetObservedCycles(BlockTimingOptions timing)
    {
        var cpu = new FakeCpu();
        var runtime = CreateRuntime(timing);
        var media = new FakeBlockMedia(blockCount: 4);
        media.SetBlock(0, CreatePattern(0x44));
        runtime.AddUnit(CreateDeclaration(unit: 1), media, "/tmp/timing.po");

        PrepareSmartPortCall(cpu, command: 0x01, parameterListAddress: 0x3000);
        cpu.Write8(0x3000, 3);
        cpu.Write8(0x3001, 1);
        cpu.Write8(0x3002, 0x00);
        cpu.Write8(0x3003, 0x40);
        cpu.Write8(0x3004, 0x00);
        cpu.Write8(0x3005, 0x00);
        cpu.Write8(0x3006, 0x00);

        TrapResult result = runtime.HandleSmartPort(cpu, CreateBus(), CreateContext());
        AssertSuccess(cpu, result);
        return result.CyclesConsumed.Value + 6;
    }

    private static void PrepareSmartPortStatusCall(FakeCpu cpu, byte command, ushort parameterListAddress, byte statusCode)
    {
        PrepareSmartPortCall(cpu, command, parameterListAddress);
        cpu.Write8(parameterListAddress, 3);
        cpu.Write8((ushort)(parameterListAddress + 1), 1);
        cpu.Write8((ushort)(parameterListAddress + 2), 0x00);
        cpu.Write8((ushort)(parameterListAddress + 3), 0x40);
        cpu.Write8((ushort)(parameterListAddress + 4), statusCode);
    }

    private static void PrepareSmartPortCall(FakeCpu cpu, byte command, ushort parameterListAddress, bool isExtended = false)
    {
        cpu.Registers.SP.SetByte(0xFD);
        cpu.Write8(0x01FE, 0x02);
        cpu.Write8(0x01FF, 0x20);
        cpu.Write8(0x2003, command);
        cpu.Write8(0x2004, (byte)(parameterListAddress & 0xFF));
        cpu.Write8(0x2005, (byte)((parameterListAddress >> 8) & 0xFF));
        if (isExtended)
        {
            cpu.Write8(0x2006, 0x00);
            cpu.Write8(0x2007, 0x00);
        }
    }

    private static void SetProdosCommand(FakeCpu cpu, byte command, byte unitByte, ushort bufferAddress, ushort block)
    {
        cpu.Write8(0x42, command);
        cpu.Write8(0x43, unitByte);
        cpu.Write8(0x44, (byte)(bufferAddress & 0xFF));
        cpu.Write8(0x45, (byte)((bufferAddress >> 8) & 0xFF));
        cpu.Write8(0x46, (byte)(block & 0xFF));
        cpu.Write8(0x47, (byte)((block >> 8) & 0xFF));
    }

    private static byte[] CreatePattern(byte seed)
    {
        var bytes = new byte[512];
        for (int index = 0; index < bytes.Length; index++)
        {
            bytes[index] = (byte)(seed + index);
        }

        return bytes;
    }

    private static void AssertSuccess(FakeCpu cpu, TrapResult? result = null)
    {
        if (result.HasValue)
        {
            Assert.That(result.Value.Handled, Is.True);
            Assert.That(result.Value.ReturnMethod, Is.EqualTo(TrapReturnMethod.Rts));
        }

        Assert.Multiple(() =>
        {
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(0));
            Assert.That(cpu.Registers.P.IsCarrySet(), Is.False);
        });
    }

    private static void AssertFailure(FakeCpu cpu, byte errorCode)
    {
        Assert.Multiple(() =>
        {
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(errorCode));
            Assert.That(cpu.Registers.P.IsCarrySet(), Is.True);
        });
    }

    private static void AssertBankedWrite(FakeCpu cpu, BankScenario scenario, byte[] expected, byte mainFill, byte auxFill, byte languageFill)
    {
        if (scenario.Address == 0xD000)
        {
            Assert.Multiple(() =>
            {
                Assert.That(cpu.GetLanguageSlice(scenario.Address, 512), Is.EqualTo(expected));
                Assert.That(cpu.GetMainSlice(scenario.Address, 512), Is.All.EqualTo(mainFill));
            });
            return;
        }

        if (scenario.AuxWrite)
        {
            Assert.Multiple(() =>
            {
                Assert.That(cpu.GetAuxSlice(scenario.Address, 512), Is.EqualTo(expected));
                Assert.That(cpu.GetMainSlice(scenario.Address, 512), Is.All.EqualTo(mainFill));
            });
            return;
        }

        Assert.Multiple(() =>
        {
            Assert.That(cpu.GetMainSlice(scenario.Address, 512), Is.EqualTo(expected));
            Assert.That(cpu.GetAuxSlice(scenario.Address, 512), Is.All.EqualTo(auxFill));
            Assert.That(cpu.GetLanguageSlice(scenario.Address, 512), Is.All.EqualTo(languageFill));
        });
    }

    private static void AssertBankUnchanged(FakeCpu cpu, BankScenario scenario, byte mainFill, byte auxFill, byte languageFill)
    {
        if (scenario.Address == 0xD000)
        {
            Assert.That(cpu.GetMainSlice(scenario.Address, 512), Is.All.EqualTo(mainFill));
            return;
        }

        if (scenario.AuxWrite)
        {
            Assert.That(cpu.GetMainSlice(scenario.Address, 512), Is.All.EqualTo(mainFill));
            return;
        }

        Assert.That(cpu.GetAuxSlice(scenario.Address, 512), Is.All.EqualTo(auxFill));
        Assert.That(cpu.GetLanguageSlice(scenario.Address, 512), Is.All.EqualTo(languageFill));
    }

    private readonly record struct BankScenario(ushort Address, bool AuxRead, bool AuxWrite, bool LanguageRead, bool LanguageWrite);

    private sealed class FakeBlockMedia : IBlockMedia
    {
        private readonly byte[][] blocks;

        public FakeBlockMedia(int blockCount, bool isReadOnly = false)
        {
            blocks = new byte[blockCount][];
            for (int index = 0; index < blocks.Length; index++)
            {
                blocks[index] = new byte[512];
            }

            IsReadOnly = isReadOnly;
        }

        public int BlockSize => 512;

        public int BlockCount => blocks.Length;

        public bool IsReadOnly { get; }

        public void ReadBlock(int blockIndex, Span<byte> destination)
        {
            ValidateBlockIndex(blockIndex);
            if (destination.Length != 512)
            {
                throw new ArgumentOutOfRangeException(nameof(destination));
            }

            blocks[blockIndex].AsSpan().CopyTo(destination);
        }

        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
            ValidateBlockIndex(blockIndex);
            if (source.Length != 512)
            {
                throw new ArgumentOutOfRangeException(nameof(source));
            }

            if (IsReadOnly)
            {
                throw new InvalidOperationException("Read only media.");
            }

            source.CopyTo(blocks[blockIndex]);
        }

        public void Flush()
        {
        }

        public void SetBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
            ValidateBlockIndex(blockIndex);
            source.CopyTo(blocks[blockIndex]);
        }

        public byte[] GetBlock(int blockIndex)
        {
            ValidateBlockIndex(blockIndex);
            return blocks[blockIndex].ToArray();
        }

        private void ValidateBlockIndex(int blockIndex)
        {
            if (blockIndex < 0 || blockIndex >= blocks.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(blockIndex));
            }
        }
    }

    private sealed class ThrowingReadMedia : IBlockMedia
    {
        private readonly Exception exception;

        public ThrowingReadMedia(int blockCount, Exception exception)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(blockCount, 1);
            this.exception = exception;
            BlockCount = blockCount;
        }

        public int BlockSize => 512;

        public int BlockCount { get; }

        public bool IsReadOnly => false;

        public void ReadBlock(int blockIndex, Span<byte> destination) => throw exception;

        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
        {
            if (source.Length != 512)
            {
                throw new ArgumentOutOfRangeException(nameof(source));
            }
        }

        public void Flush()
        {
        }
    }

    private sealed class FakeCpu : ICpu
    {
        private readonly byte[] main = new byte[0x10000];
        private readonly byte[] auxiliary = new byte[0x10000];
        private readonly byte[] languageCard = new byte[0x10000];
        private Registers registers = new();
        private ulong cycleCount;

        public bool AuxiliaryReadEnabled { get; set; }

        public bool AuxiliaryWriteEnabled { get; set; }

        public bool LanguageCardReadEnabled { get; set; }

        public bool LanguageCardWriteEnabled { get; set; }

        public ushort? ThrowOnReadAddress { get; set; }

        public ushort? ThrowOnWriteAddress { get; set; }

        public CpuCapabilities Capabilities => CpuCapabilities.Base6502 | CpuCapabilities.Supports65C02Instructions;

        public ref Registers Registers => ref registers;

        public InstructionTrace Trace { get; set; }

        public bool Halted => false;

        public HaltState HaltReason { get; set; }

        public bool IsWaitingForInterrupt => false;

        public bool IsDebuggerAttached => false;

        public bool IsStopRequested => false;

        public Addr? LastRetiredInstruction => null;

        public byte Read8(Addr address)
        {
            int offset = (int)(address & 0xFFFF);
            if (ThrowOnReadAddress.HasValue && offset == ThrowOnReadAddress.Value)
            {
                throw new InvalidOperationException("Simulated read fault.");
            }

            if (offset is >= 0x0200 and <= 0xBFFF && AuxiliaryReadEnabled)
            {
                return auxiliary[offset];
            }

            if (offset is >= 0xD000 and <= 0xFFFF && LanguageCardReadEnabled)
            {
                return languageCard[offset];
            }

            return main[offset];
        }

        public void Write8(Addr address, byte value)
        {
            int offset = (int)(address & 0xFFFF);
            if (ThrowOnWriteAddress.HasValue && offset == ThrowOnWriteAddress.Value)
            {
                throw new InvalidOperationException("Simulated write fault.");
            }

            if (offset is >= 0x0200 and <= 0xBFFF && AuxiliaryWriteEnabled)
            {
                auxiliary[offset] = value;
                return;
            }

            if (offset is >= 0xD000 and <= 0xFFFF && LanguageCardWriteEnabled)
            {
                languageCard[offset] = value;
                return;
            }

            main[offset] = value;
        }

        public byte Peek8(Addr address) => Read8(address);

        public void Poke8(Addr address, byte value) => Write8(address, value);

        public Word Read16(Addr address)
        {
            byte low = Read8(address);
            byte high = Read8((address + 1) & 0xFFFF);
            return (Word)(low | (high << 8));
        }

        public void Write16(Addr address, Word value)
        {
            Write8(address, (byte)(value & 0xFF));
            Write8((address + 1) & 0xFFFF, (byte)((value >> 8) & 0xFF));
        }

        public DWord ReadValue(Addr address, byte sizeInBits)
            => sizeInBits switch
            {
                8 => Read8(address),
                16 => Read16(address),
                _ => throw new NotSupportedException(),
            };

        public void WriteValue(Addr address, DWord value, byte sizeInBits)
        {
            switch (sizeInBits)
            {
                case 8:
                    Write8(address, (byte)value);
                    return;
                case 16:
                    Write16(address, (Word)value);
                    return;
                default:
                    throw new NotSupportedException();
            }
        }

        public Addr PushByte(Addr stackBase = 0)
        {
            byte stackPointer = registers.SP.GetByte();
            registers.SP.SetByte((byte)(stackPointer - 1));
            return (stackBase + stackPointer) & 0xFFFF;
        }

        public Addr PopByte(Addr stackBase = 0)
        {
            byte stackPointer = registers.SP.GetByte();
            stackPointer++;
            registers.SP.SetByte(stackPointer);
            return (stackBase + stackPointer) & 0xFFFF;
        }

        public CpuStepResult Step() => throw new NotSupportedException();

        public void Execute(uint startAddress) => throw new NotSupportedException();

        public void Reset() => throw new NotSupportedException();

        public Registers GetRegisters() => registers;

        public ulong GetCycles() => cycleCount;

        public void SetCycles(ulong cycles) => cycleCount = cycles;

        public void SignalIRQ() => throw new NotSupportedException();

        public void SignalNMI() => throw new NotSupportedException();

        public void AttachDebugger(IDebugStepListener listener) => throw new NotSupportedException();

        public void DetachDebugger() => throw new NotSupportedException();

        public void SetPC(Addr address) => registers.PC.SetAddr(address);

        public Addr GetPC() => registers.PC.GetAddr();

        public void RequestStop() => throw new NotSupportedException();

        public void ClearStopRequest() => throw new NotSupportedException();

        public void FillMain(ushort address, int length, byte value) => main.AsSpan(address, length).Fill(value);

        public void FillAux(ushort address, int length, byte value) => auxiliary.AsSpan(address, length).Fill(value);

        public void FillLanguage(ushort address, int length, byte value) => languageCard.AsSpan(address, length).Fill(value);

        public byte[] GetMainSlice(ushort address, int length) => main.AsSpan(address, length).ToArray();

        public byte[] GetAuxSlice(ushort address, int length) => auxiliary.AsSpan(address, length).ToArray();

        public byte[] GetLanguageSlice(ushort address, int length) => languageCard.AsSpan(address, length).ToArray();

        public void SetMainSlice(ushort address, ReadOnlySpan<byte> source) => source.CopyTo(main.AsSpan(address, source.Length));

        public void SetActiveBankSlice(ushort address, ReadOnlySpan<byte> source)
        {
            if (address is >= 0xD000 && LanguageCardWriteEnabled)
            {
                source.CopyTo(languageCard.AsSpan(address, source.Length));
                return;
            }

            if (address is >= 0x0200 and <= 0xBFFF && AuxiliaryWriteEnabled)
            {
                source.CopyTo(auxiliary.AsSpan(address, source.Length));
                return;
            }

            source.CopyTo(main.AsSpan(address, source.Length));
        }
    }
}