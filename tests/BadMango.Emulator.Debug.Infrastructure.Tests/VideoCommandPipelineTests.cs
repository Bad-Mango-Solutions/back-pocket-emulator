// <copyright file="VideoCommandPipelineTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using System.Buffers.Binary;
using System.IO.Compression;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;
using BadMango.Emulator.Systems;

using Moq;

using Serilog.Core;

/// <summary>
/// REPL tests for the step 8b video pipeline commands.
/// </summary>
[TestFixture]
public sealed class VideoCommandPipelineTests
{
    private const ushort LoopAddress = 0x0300;
    private const byte JmpAbsolute = 0x4C;
    private const ushort TxtClr = 0xC050;
    private const ushort TxtSet = 0xC051;
    private const ushort HiRes = 0xC057;
    private const ushort Page2 = 0xC055;
    private const int SwitchLogCapacity = 4096;
    private const int HeaderBytes = 48;
    private const int SignalGoldenHeaderBytes = 16;
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// <c>video refresh</c> works headless with the window closed, publishes while paused or stopped,
    /// does not itself publish while running, and captures while off.
    /// </summary>
    [Test]
    public void Refresh_HeadlessClosedOffPausedAndRunning()
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        var context = CreateContext(machine);
        var command = new VideoCommand();
        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();

        CommandResult offBefore = command.Execute(context, ["refresh"]);
        ulong offSequence = output.LatestSequence;

        PowerOnAndPark(machine);
        CommandResult paused = command.Execute(context, ["refresh"]);
        ulong pausedSequence = output.LatestSequence;
        CommandResult pausedAgain = command.Execute(context, ["refresh"]);
        ulong pausedAgainSequence = output.LatestSequence;

        _ = Task.Run(() => machine.RunAsync());
        WaitForState(machine, MachineState.Running);
        bool runningHeldSequence = false;
        for (int attempt = 0; attempt < 20 && !runningHeldSequence; attempt++)
        {
            ulong before = output.LatestSequence;
            CommandResult running = command.Execute(context, ["refresh"]);
            ulong after = output.LatestSequence;
            runningHeldSequence = running.Success && after == before;
        }

        machine.Pause();
        machine.PowerOffAsync().GetAwaiter().GetResult();
        ulong beforeOffAfter = output.LatestSequence;
        CommandResult offAfter = command.Execute(context, ["refresh"]);

        Assert.Multiple(() =>
        {
            Assert.That(offBefore.Success, Is.True);
            Assert.That(offSequence, Is.GreaterThan(0ul));
            Assert.That(paused.Success, Is.True);
            Assert.That(pausedSequence, Is.GreaterThan(0ul));
            Assert.That(pausedAgain.Success, Is.True);
            Assert.That(pausedAgainSequence, Is.GreaterThan(pausedSequence));
            Assert.That(runningHeldSequence, Is.True);
            Assert.That(offAfter.Success, Is.True);
            Assert.That(output.LatestSequence, Is.GreaterThan(beforeOffAfter));
        });
    }

    /// <summary>
    /// <c>video stats</c> prints every counter in declaration order.
    /// </summary>
    [Test]
    public void Stats_PrintsEveryCounter()
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        PowerOnAndPark(machine);
        machine.GetComponents<IVideoOutput>().Single().RequestFrame();
        var writer = new StringWriter();
        var context = CreateContext(machine, writer);
        var command = new VideoCommand();

        CommandResult result = command.Execute(context, ["stats"]);
        string[] lines = writer.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        VideoPipelineStats stats = machine.GetComponents<IVideoOutput>().Single().GetStats();
        IReadOnlyList<string> expected = VideoPipelineStatsText.Format(stats);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True);
            Assert.That(lines, Is.EqualTo(expected));
            Assert.That(lines, Has.Some.StartsWith("RecorderDroppedFrames:"));
            Assert.That(lines, Has.Some.StartsWith("LatestSequence:"));
        });
    }

    /// <summary>
    /// <c>video screenshot</c> writes a PNG matching the hi-res NTSC frame golden for the same RAM.
    /// </summary>
    [Test]
    public void Screenshot_DefaultOutputAndMonitor_MatchesFrameGolden()
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        PowerOnAndPark(machine);
        FillReferenceVideoMemory(machine, isPage2: false);
        WriteIo(machine, TxtClr);
        WriteIo(machine, HiRes);
        machine.GetComponents<IVideoOutput>().Single().RequestFrame();

        string path = Path.Join(Path.GetTempPath(), "bpe-video-shot-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var command = new VideoCommand();
            CommandResult result = command.Execute(CreateContext(machine), ["screenshot", path]);
            byte[] written = File.ReadAllBytes(path);
            byte[] golden = File.ReadAllBytes(LocateGolden("Frame", "HiRes_p1_altchar0_flash0_ntsc_default.png"));
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True);
                Assert.That(written.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature), Is.True);
                Assert.That(written, Is.EqualTo(golden));
            });
        }
        finally
        {
            TryDelete(path);
        }
    }

    /// <summary>
    /// <c>video screenshot</c> on the default CRT surface writes the doubled 560×384 Pocket2e picture.
    /// </summary>
    [Test]
    public void Screenshot_DefaultCrtSurface_WritesDoubledPocket2eHeight()
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        PowerOnAndPark(machine);
        machine.GetComponents<IVideoOutput>().Single().RequestFrame();

        string path = Path.Join(Path.GetTempPath(), "bpe-video-crt-shot-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var command = new VideoCommand();
            CommandResult result = command.Execute(CreateContext(machine), ["screenshot", path]);
            byte[] written = File.ReadAllBytes(path);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(BinaryPrimitives.ReadInt32BigEndian(written.AsSpan(16, 4)), Is.EqualTo(560));
                Assert.That(BinaryPrimitives.ReadInt32BigEndian(written.AsSpan(20, 4)), Is.EqualTo(384));
            });
        }
        finally
        {
            TryDelete(path);
        }
    }

    /// <summary>
    /// <c>video screenshot</c> on the default CRT surface keeps native height when the source
    /// pixel aspect ratio is 1.
    /// </summary>
    [Test]
    public void Screenshot_SquarePixelSource_CrtKeepsNativeHeight()
    {
        using var output = new SquarePixelRgbOutput();
        var machine = new Mock<IMachine>();
        machine.Setup(m => m.GetComponents<IVideoOutput>()).Returns([output]);
        machine.Setup(m => m.GetComponent<VideoProfileDefaults>())
            .Returns(new VideoProfileDefaults("rgb", "rgb"));

        string path = Path.Join(Path.GetTempPath(), "bpe-video-par1-shot-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var command = new VideoCommand();
            CommandResult result = command.Execute(CreateContext(machine.Object), ["screenshot", path]);
            byte[] written = File.ReadAllBytes(path);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(BinaryPrimitives.ReadInt32BigEndian(written.AsSpan(16, 4)), Is.EqualTo(4));
                Assert.That(BinaryPrimitives.ReadInt32BigEndian(written.AsSpan(20, 4)), Is.EqualTo(2));
            });
        }
        finally
        {
            TryDelete(path);
        }
    }

    /// <summary>
    /// <c>video screenshot</c> with <c>surface=lcd</c> writes the true-resolution 560×192 frame.
    /// </summary>
    [Test]
    public void Screenshot_LcdSurface_WritesTrueResolutionFrame()
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        PowerOnAndPark(machine);
        FillReferenceVideoMemory(machine, isPage2: false);
        WriteIo(machine, TxtClr);
        WriteIo(machine, HiRes);
        machine.GetComponents<IVideoOutput>().Single().RequestFrame();

        string path = Path.Join(Path.GetTempPath(), "bpe-video-lcd-shot-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var command = new VideoCommand();
            CommandResult result = command.Execute(CreateContext(machine), ["screenshot", path, "surface=lcd"]);
            byte[] written = File.ReadAllBytes(path);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(BinaryPrimitives.ReadInt32BigEndian(written.AsSpan(16, 4)), Is.EqualTo(560));
                Assert.That(BinaryPrimitives.ReadInt32BigEndian(written.AsSpan(20, 4)), Is.EqualTo(192));
            });
        }
        finally
        {
            TryDelete(path);
        }
    }

    /// <summary>
    /// <c>video signal</c> writes the version 1 format and a composite payload matching the signal golden.
    /// </summary>
    [Test]
    public void Signal_CompositePayload_MatchesGolden()
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        PowerOnAndPark(machine);
        FillReferenceVideoMemory(machine, isPage2: false);
        WriteIo(machine, TxtClr);
        WriteIo(machine, HiRes);
        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        output.RequestFrame();

        string path = Path.Join(Path.GetTempPath(), "bpe-video-signal-" + Guid.NewGuid().ToString("N"));
        try
        {
            var command = new VideoCommand();
            CommandResult result = command.Execute(CreateContext(machine), ["signal", path]);
            byte[] file = File.ReadAllBytes(path);
            byte[] golden = LoadSignalGolden("HiRes_p1_altchar0_flash0");
            Assert.That(
                ((IVideoSignalSource<ICompositeSignal>)output).TryAcquireLatestSignal(out SignalLease<ICompositeSignal> lease),
                Is.True);
            using (lease)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(result.Success, Is.True);
                    Assert.That(file.AsSpan(0, 8).SequenceEqual("BPEVSIG1"u8), Is.True);
                    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(8, 2)), Is.EqualTo(1));
                    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(10, 2)), Is.EqualTo(1));
                    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(12, 4)), Is.EqualTo(HeaderBytes));
                    Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(16, 8)), Is.EqualTo(lease.Signal.Sequence));
                    Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(24, 8)), Is.EqualTo(lease.Signal.Cycle));
                    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(32, 4)), Is.EqualTo((uint)lease.Signal.DotsPerLine));
                    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(36, 4)), Is.EqualTo((uint)lease.Signal.Lines));
                    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(40, 4)), Is.EqualTo((uint)lease.Signal.StrideWords));
                    Assert.That(
                        BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(44, 4)),
                        Is.EqualTo((uint)(lease.Signal.Lines * ((lease.Signal.StrideWords * 8) + 1))));
                    Assert.That(file.AsSpan(HeaderBytes).SequenceEqual(golden.AsSpan(SignalGoldenHeaderBytes)), Is.True);
                    Assert.That(file.Length, Is.EqualTo(HeaderBytes + (192 * 73)));
                });
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    /// <summary>
    /// <c>video switches</c> prints scanner coordinates, including blanking, and the overflow line.
    /// </summary>
    [Test]
    public void Switches_PrintsBlankingCoordinatesAndOverflow()
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        PowerOnAndPark(machine);
        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        StepUntilCapture(machine, output);
        StepCycles(machine, 10);
        WriteIo(machine, Page2);
        output.RequestFrame();

        var writer = new StringWriter();
        var command = new VideoCommand();
        CommandResult blanking = command.Execute(CreateContext(machine, writer), ["switches"]);
        string blankingText = writer.ToString();

        StepUntilCapture(machine, output);
        int visibleOffset = (ScannerAddress.VBlankLines * ScannerAddress.CyclesPerLine) + (50 * ScannerAddress.CyclesPerLine) + 30;
        StepCycles(machine, visibleOffset);
        WriteIo(machine, TxtClr);
        output.RequestFrame();
        writer = new StringWriter();
        CommandResult visible = command.Execute(CreateContext(machine, writer), ["switches"]);
        string visibleText = writer.ToString();

        for (int i = 0; i < SwitchLogCapacity + 1; i++)
        {
            WriteIo(machine, (i & 1) == 0 ? TxtClr : TxtSet);
        }

        WriteIo(machine, HiRes);
        output.RequestFrame();
        writer = new StringWriter();
        CommandResult overflow = command.Execute(CreateContext(machine, writer), ["switches"]);
        string overflowText = writer.ToString();

        Assert.Multiple(() =>
        {
            Assert.That(blanking.Success, Is.True);
            Assert.That(blankingText, Does.Contain("Page2 on"));
            AssertLineColumnMatchesCycles(blankingText);
            Assert.That(visible.Success, Is.True);
            Assert.That(visibleText, Does.Contain("Text off"));
            AssertLineColumnMatchesCycles(visibleText);
            Assert.That(visibleText, Does.Contain(" line 50 column 30 ").Or.Contain(" line 50 column 31 "));
            Assert.That(overflow.Success, Is.True);
            Assert.That(overflowText, Does.Contain("log overflowed"));
            Assert.That(overflowText, Does.Contain("overflow: first dropped at cycle"));
            AssertLineColumnMatchesCycles(overflowText);
        });
    }

    /// <summary>
    /// Unknown names, incompatible pairs, no frame, and no outputs write no file.
    /// </summary>
    [Test]
    public void Errors_UnknownNamesNoFrameAndNoOutputs_WriteNoFile()
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        var command = new VideoCommand();
        string path = Path.Join(Path.GetTempPath(), "bpe-video-error-" + Guid.NewGuid().ToString("N") + ".png");

        CommandResult noFrame = command.Execute(CreateContext(machine), ["screenshot", path]);
        bool noFrameWrote = File.Exists(path);

        PowerOnAndPark(machine);
        machine.GetComponents<IVideoOutput>().Single().RequestFrame();
        CommandResult unknownOutput = command.Execute(CreateContext(machine), ["screenshot", path, "ntsc"]);
        CommandResult unknownMonitor = command.Execute(CreateContext(machine), ["screenshot", path, "composite", "rgb"]);
        CommandResult unknownSignal = command.Execute(CreateContext(machine), ["signal", path, "rgb"]);
        bool errorWrote = File.Exists(path);

        using VideoReplMachine min = VideoReplMachine.Create("pocket2e-min.json");
        CommandResult noOutputs = command.Execute(CreateContext(min.Machine), ["screenshot", path]);
        CommandResult noMachine = command.Execute(CreateContext(machine: null), ["stats"]);

        Assert.Multiple(() =>
        {
            Assert.That(noFrame.Success, Is.False);
            Assert.That(noFrame.Message, Does.Contain("No video frame"));
            Assert.That(noFrameWrote, Is.False);
            Assert.That(unknownOutput.Success, Is.False);
            Assert.That(unknownOutput.Message, Does.Contain("Unknown video output"));
            Assert.That(unknownOutput.Message, Does.Contain("composite"));
            Assert.That(unknownMonitor.Success, Is.False);
            Assert.That(unknownMonitor.Message, Does.Contain("not compatible"));
            Assert.That(unknownSignal.Success, Is.False);
            Assert.That(errorWrote, Is.False);
            Assert.That(noOutputs.Success, Is.False);
            Assert.That(noOutputs.Message, Does.Contain("No video outputs"));
            Assert.That(noMachine.Success, Is.False);
            Assert.That(noMachine.Message, Does.Contain("No machine"));
        });
    }

    /// <summary>
    /// Each <c>video color</c> value selects the matching monitor id.
    /// </summary>
    /// <param name="color">The REPL color name.</param>
    /// <param name="monitorId">The monitor id passed to the window.</param>
    [TestCase("green", "greenscale")]
    [TestCase("amber", "amberscale")]
    [TestCase("white", "greyscale")]
    [TestCase("color", "ntsc")]
    public void Color_SelectsMatchingMonitor(string color, string monitorId)
    {
        var windowManager = new Mock<IDebugWindowManager>();
        windowManager.Setup(manager => manager.ShowWindowAsync(It.IsAny<string>(), It.IsAny<object?>())).ReturnsAsync(true);
        using VideoReplMachine fixture = VideoReplMachine.Create();
        var command = new VideoCommand(windowManager.Object);
        CommandResult result = command.Execute(CreateContext(fixture.Machine), ["color", color]);
        Assert.That(result.Success, Is.True);
        windowManager.Verify(
            manager => manager.ShowWindowAsync(
                "Video",
                It.Is<VideoWindowContext>(ctx => ctx.ColorMode == monitorId)),
            Times.Once);
    }

    private static DebugContext CreateContext(IMachine? machine, StringWriter? writer = null)
    {
        writer ??= new StringWriter();
        var context = new DebugContext(new CommandDispatcher(), writer, new StringWriter());
        if (machine is not null)
        {
            context.AttachMachine(machine);
        }

        return context;
    }

    private static void PowerOnAndPark(IMachine machine)
    {
        machine.PowerOnAsync().GetAwaiter().GetResult();
        Write(machine, LoopAddress, JmpAbsolute);
        Write(machine, (ushort)(LoopAddress + 1), (byte)(LoopAddress & 0xFF));
        Write(machine, (ushort)(LoopAddress + 2), (byte)(LoopAddress >> 8));
        machine.Cpu.SetPC(LoopAddress);
    }

    private static void WaitForState(IMachine machine, MachineState state)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (machine.State != state)
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail($"Machine did not reach {state}.");
            }

            Thread.Sleep(10);
        }
    }

    private static void StepUntilCapture(IMachine machine, IVideoOutput output)
    {
        ulong start = output.LatestSequence;
        ulong limit = machine.Now.Value + (3 * VideoDevice.CyclesPerFrame);
        while (output.LatestSequence == start)
        {
            if (machine.Now.Value >= limit)
            {
                Assert.Fail("No capture arrived.");
            }

            machine.Cpu.Step();
        }
    }

    private static void StepCycles(IMachine machine, int cycles)
    {
        ulong target = machine.Now.Value + (ulong)cycles;
        while (machine.Now.Value < target)
        {
            machine.Cpu.Step();
        }
    }

    private static void FillReferenceVideoMemory(IMachine machine, bool isPage2)
    {
        for (int address = 0x0400; address <= 0x5FFF; address++)
        {
            int pageOffset = address - 0x0400;
            int basePattern = ((pageOffset * 17) + (isPage2 ? 0x5A : 0x2A) + (address >> 2)) & 0xFF;
            byte mainValue = (byte)basePattern;
            if (address >= 0x0400 && address < 0x0800)
            {
                int row = (address - 0x0400) / 128;
                int col = (address - 0x0400) % 128;
                mainValue = (byte)(((row * 29) + (col * 13) + (isPage2 ? 0x5A : 0x10)) & 0xFF);
            }
            else if (address >= 0x0800 && address < 0x0C00)
            {
                int row = (address - 0x0800) / 128;
                int col = (address - 0x0800) % 128;
                mainValue = (byte)(((row * 19) + (col * 7) + (isPage2 ? 0xA5 : 0x3C)) & 0xFF);
            }
            else if (address >= 0x2000 && address <= 0x3FFF)
            {
                int scanline = (address - 0x2000) >> 6;
                int byteCol = (address - 0x2000) & 0x3F;
                byte hiResPattern = (byte)(((byteCol * 9) ^ (scanline * 13) ^ (isPage2 ? 0xAA : 0x55)) & 0x7F);
                hiResPattern |= (byte)(((byteCol ^ scanline) & 1) == 0 ? 0x80 : 0x00);
                if ((byteCol & 3) == 0)
                {
                    hiResPattern |= 0x03;
                }

                mainValue = hiResPattern;
            }
            else if (address >= 0x4000 && address <= 0x5FFF)
            {
                int scanline = (address - 0x4000) >> 6;
                int byteCol = (address - 0x4000) & 0x3F;
                byte hiResPattern = (byte)(((byteCol * 11) ^ (scanline * 17) ^ (isPage2 ? 0x55 : 0xAA)) & 0x7F);
                hiResPattern |= (byte)(((byteCol + scanline) & 1) == 0 ? 0x00 : 0x80);
                if ((byteCol & 5) == 1)
                {
                    hiResPattern |= 0x40;
                }

                if ((byteCol & 7) == 2)
                {
                    hiResPattern &= unchecked((byte)~0x20);
                }

                mainValue = hiResPattern;
            }

            Write(machine, (ushort)address, mainValue);
        }
    }

    private static void WriteIo(IMachine machine, ushort address) => Write(machine, address, 0);

    private static void Write(IMachine machine, ushort address, byte value)
    {
        var access = new BusAccess(
            Address: address,
            Value: value,
            WidthBits: 8,
            Mode: BusAccessMode.Atomic,
            EmulationFlag: true,
            Intent: AccessIntent.DebugWrite,
            SourceId: 1,
            Cycle: (ulong)machine.Scheduler.Now,
            Flags: AccessFlags.None);
        machine.Bus.Write8(access, value);
    }

    private static void AssertLineColumnMatchesCycles(string text)
    {
        foreach (string line in text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.StartsWith("cycle ", StringComparison.Ordinal) && !line.StartsWith("overflow:", StringComparison.Ordinal))
            {
                continue;
            }

            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int cycleIndex = Array.IndexOf(parts, "cycle");
            int lineIndex = Array.IndexOf(parts, "line");
            int columnIndex = Array.IndexOf(parts, "column");
            if (cycleIndex < 0 || lineIndex < 0 || columnIndex < 0)
            {
                continue;
            }

            uint cycle = uint.Parse(parts[cycleIndex + 1]);
            int scannerLine = int.Parse(parts[lineIndex + 1].TrimEnd(';', ','));
            int column = int.Parse(parts[columnIndex + 1].TrimEnd(';', ','));
            Assert.That(scannerLine, Is.EqualTo(((int)cycle / ScannerAddress.CyclesPerLine) - ScannerAddress.VBlankLines));
            Assert.That(column, Is.EqualTo((int)cycle % ScannerAddress.CyclesPerLine));
        }
    }

    private static string LocateGolden(string kind, string fileName)
    {
        string root = LocateRepositoryRoot();
        string rendering = Path.Join(root, "tests", "BadMango.Emulator.Rendering.Tests", "Goldens", kind, fileName);
        if (File.Exists(rendering))
        {
            return rendering;
        }

        throw new FileNotFoundException($"Golden not found: {rendering}", rendering);
    }

    private static byte[] LoadSignalGolden(string stem)
    {
        string path = Path.Join(
            LocateRepositoryRoot(),
            "tests",
            "BadMango.Emulator.Devices.Tests",
            "Goldens",
            "Signal",
            stem + ".signal.gz");
        using var input = File.OpenRead(path);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var memory = new MemoryStream();
        gzip.CopyTo(memory);
        return memory.ToArray();
    }

    private static string LocateRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Join(dir.FullName, "BackPocketEmulator.slnx"))
                && Directory.Exists(Path.Join(dir.FullName, "profiles")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException($"Could not locate the repository root from {AppContext.BaseDirectory}.");
    }

    private static void TryDelete(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// RGB output that publishes a 4×2 square-pixel frame for screenshot aspect tests.
    /// </summary>
    private sealed class SquarePixelRgbOutput : IVideoSignalSource<IRgbSignal>, IDisposable
    {
        private const int Width = 4;
        private const int Height = 2;
        private readonly VideoLeasePool pool;
        private readonly uint[] pixels = new uint[Width * Height];

        internal SquarePixelRgbOutput()
        {
            pool = new VideoLeasePool(3, pixels.Length, Logger.None);
            Array.Fill(pixels, 0xFF336699u);
        }

        public event Action<ulong>? FrameReady
        {
            add
            {
            }

            remove
            {
            }
        }

        public string Name => "rgb";

        public Type SignalType => typeof(IRgbSignal);

        public ulong LatestSequence => 1;

        public void RequestFrame()
        {
        }

        public VideoPipelineStats GetStats() => default;

        public TResult Accept<TResult>(IVideoOutputVisitor<TResult> visitor)
        {
            ArgumentNullException.ThrowIfNull(visitor);
            return visitor.Visit(this);
        }

        public bool TryAcquireLatestSignal(out SignalLease<IRgbSignal> signal)
        {
            signal = default;
            return false;
        }

        public bool TryAcquireLatestFrame(IFrameProvider<IRgbSignal> provider, out VideoFrame frame)
        {
            ArgumentNullException.ThrowIfNull(provider);
            return pool.TryAcquireFrame(1, 1, Width, Height, Width, pixels, out frame, 0xFF000000, 1, 1);
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// Builds a Pocket2 machine with a video pipeline and blank library ROMs.
    /// </summary>
    private sealed class VideoReplMachine : IDisposable
    {
        private readonly string? libraryRoot;
        private bool disposed;

        private VideoReplMachine(IMachine machine, string? libraryRoot)
        {
            Machine = machine;
            this.libraryRoot = libraryRoot;
        }

        public IMachine Machine { get; }

        public static VideoReplMachine Create(string profileFileName = "pocket2e-a2.json")
        {
            string profilesDirectory = Path.Join(LocateRepositoryRoot(), "profiles");
            string profilePath = Path.Join(profilesDirectory, profileFileName);
            var loader = new MachineProfileLoader(profilesDirectory);
            MachineProfile profile = loader.LoadProfileFromFile(profilePath);
            bool needsLibrary = profile.Memory?.RomImages?.Any(static rom =>
                rom.Source.StartsWith("library://", StringComparison.OrdinalIgnoreCase)) == true;
            string? libraryRoot = needsLibrary
                ? Path.Join(Path.GetTempPath(), "bpe-video-repl-" + Guid.NewGuid().ToString("N"))
                : null;
            if (libraryRoot is not null)
            {
                Directory.CreateDirectory(libraryRoot);
            }

            var resolver = new ProfilePathResolver(libraryRoot, profilePath);
            if (libraryRoot is not null)
            {
                WriteBlankLibraryRoms(profile, resolver);
            }

            IMachine machine = MachineFactory.CreateDebugSystem(profile, resolver).Machine;
            return new VideoReplMachine(machine, libraryRoot);
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            Machine.Dispose();
            if (libraryRoot is not null && Directory.Exists(libraryRoot))
            {
                Directory.Delete(libraryRoot, recursive: true);
            }
        }

        private static void WriteBlankLibraryRoms(MachineProfile profile, ProfilePathResolver resolver)
        {
            if (profile.Memory?.RomImages is null)
            {
                return;
            }

            foreach (RomImageProfile romImage in profile.Memory.RomImages)
            {
                if (ProfilePathResolver.IsEmbeddedResource(romImage.Source)
                    || !romImage.Source.StartsWith("library://", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string resolvedPath = Path.GetFullPath(resolver.Resolve(romImage.Source));
                string? directory = Path.GetDirectoryName(resolvedPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                uint size = HexParser.ParseUInt32(romImage.Size);
                using var stream = new FileStream(resolvedPath, FileMode.Create, FileAccess.Write, FileShare.None);
                stream.SetLength(size);
            }
        }
    }
}