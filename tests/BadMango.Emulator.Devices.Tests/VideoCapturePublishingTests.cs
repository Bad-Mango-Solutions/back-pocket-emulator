// <copyright file="VideoCapturePublishingTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Diagnostics;
using System.Runtime.CompilerServices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Interfaces.Signaling;

using BadMango.Emulator.Devices.Interfaces;

using Moq;
using Serilog;

/// <summary>
/// Tests VBlank capture publication for the 4b triple-buffer slice.
/// </summary>
[TestFixture]
public sealed class VideoCapturePublishingTests
{
    /// <summary>
    /// Verifies published sequences start at 1 and increment, and start switches carry to the next frame.
    /// </summary>
    [Test]
    public void CapturePublish_SequenceStartsAtOne_AndStartSwitchesCarryForward()
    {
        var fixture = CaptureFixture.Create(withMainProvider: true);
        fixture.Video.Record(DisplaySwitch.Mixed, true);

        fixture.AdvanceToNextVBlankStart();
        DisplaySwitchLogSlot frame1 = fixture.Video.GetReadySwitchLogSlot();

        fixture.Video.Record(DisplaySwitch.Page2, true);
        fixture.AdvanceToNextVBlankStart();
        DisplaySwitchLogSlot frame2 = fixture.Video.GetReadySwitchLogSlot();

        Assert.Multiple(() =>
        {
            Assert.That(frame1.Sequence, Is.EqualTo(1ul));
            Assert.That(frame2.Sequence, Is.EqualTo(2ul));
            Assert.That(frame1.CapturedState.StartSwitches[DisplaySwitch.Mixed], Is.False);
            Assert.That(frame2.CapturedState.StartSwitches[DisplaySwitch.Mixed], Is.True);
            Assert.That(frame2.CapturedState.StartSwitches[DisplaySwitch.Page2], Is.False);
        });
    }

    /// <summary>
    /// Verifies glyph capture copies only when the effective glyph version changes.
    /// </summary>
    [Test]
    public void CapturePublish_GlyphCopy_HappensOnlyOnGlyphVersionChange()
    {
        var character = new CaptureFixture.CountingCharacterDevice(7);
        var fixture = CaptureFixture.Create(withMainProvider: true, characterDevice: character);
        fixture.AdvanceToNextVBlankStart();
        byte glyph0 = fixture.Video.GetReadySwitchLogSlot().CapturedState.Glyphs[0];

        fixture.AdvanceToNextVBlankStart();
        byte glyph1 = fixture.Video.GetReadySwitchLogSlot().CapturedState.Glyphs[0];

        character.GlyphVersion++;
        fixture.AdvanceToNextVBlankStart();
        byte glyph2 = fixture.Video.GetReadySwitchLogSlot().CapturedState.Glyphs[0];

        Assert.Multiple(() =>
        {
            Assert.That(character.CopyCount, Is.EqualTo(2));
            Assert.That(glyph0, Is.EqualTo(1));
            Assert.That(glyph1, Is.EqualTo(1));
            Assert.That(glyph2, Is.EqualTo(2));
        });
    }

    /// <summary>
    /// Verifies captures report no aux bank when no 80-column device is present.
    /// </summary>
    [Test]
    public void CapturePublish_WithoutExtended80Column_HasAuxFalse()
    {
        var fixture = CaptureFixture.Create(withMainProvider: true, extended80ColumnDevice: null);
        fixture.AdvanceToNextVBlankStart();
        Pocket2CapturedState state = fixture.Video.GetReadySwitchLogSlot().CapturedState;
        Assert.Multiple(() =>
        {
            Assert.That(state.HasAux, Is.False);
            Assert.That(state.Aux.Length, Is.Zero);
        });
    }

    /// <summary>
    /// Verifies physical main RAM is used when available and bus fallback is only used when unavailable.
    /// </summary>
    [Test]
    public void CapturePublish_MainRam_UsesPhysicalThenBusFallback()
    {
        int busReadsWithPhysical = 0;
        var withPhysical = CaptureFixture.Create(
            withMainProvider: true,
            busRead: access =>
            {
                busReadsWithPhysical++;
                return 0xEE;
            });
        withPhysical.MainRam[0x0400] = 0x11;
        withPhysical.MainRam[0x5FFF] = 0x22;
        withPhysical.AdvanceToNextVBlankStart();
        Pocket2CapturedState physicalState = withPhysical.Video.GetReadySwitchLogSlot().CapturedState;

        bool invalidFallbackAccess = false;
        int busReadsWithoutPhysical = 0;
        var withoutPhysical = CaptureFixture.Create(
            withMainProvider: true,
            mainRamLength: 0,
            busRead: access =>
            {
                busReadsWithoutPhysical++;
                if (!access.IsSideEffectFree || access.Intent != AccessIntent.DmaRead)
                {
                    invalidFallbackAccess = true;
                }

                return (byte)(access.Address & 0xFF);
            });
        withoutPhysical.AdvanceToNextVBlankStart();
        Pocket2CapturedState fallbackState = withoutPhysical.Video.GetReadySwitchLogSlot().CapturedState;

        Assert.Multiple(() =>
        {
            Assert.That(busReadsWithPhysical, Is.Zero);
            Assert.That(physicalState.Main[0], Is.EqualTo(0x11));
            Assert.That(physicalState.Main[^1], Is.EqualTo(0x22));
            Assert.That(busReadsWithoutPhysical, Is.EqualTo(0x5C00));
            Assert.That(invalidFallbackAccess, Is.False);
            Assert.That(fallbackState.Main[0], Is.EqualTo(0x00));
            Assert.That(fallbackState.Main[1], Is.EqualTo(0x01));
        });
    }

    /// <summary>
    /// Verifies capture failures keep the previous ready slot published, increment CaptureErrors, and skip publish notification.
    /// </summary>
    [Test]
    public void CapturePublish_Failure_KeepsPreviousReady_IncrementsCaptureErrors_AndSkipsNotification()
    {
        var character = new CaptureFixture.CountingCharacterDevice(1) { ThrowOnCopy = true };
        var fixture = CaptureFixture.Create(withMainProvider: true, characterDevice: character);
        int notifications = 0;
        fixture.Video.CapturePublished += _ => notifications++;
        DisplaySwitchLogSlot before = fixture.Video.GetReadySwitchLogSlot();

        fixture.AdvanceToNextVBlankStart();
        DisplaySwitchLogSlot after = fixture.Video.GetReadySwitchLogSlot();

        Assert.Multiple(() =>
        {
            Assert.That(ReferenceEquals(before, after), Is.True);
            Assert.That(fixture.Video.GetCaptureErrors(), Is.EqualTo(1));
            Assert.That(notifications, Is.Zero);
        });
    }

    /// <summary>
    /// Verifies FlashOn toggles every 16 successful captures.
    /// </summary>
    [Test]
    public void CapturePublish_FlashOn_TogglesEverySixteenCaptures()
    {
        var fixture = CaptureFixture.Create(withMainProvider: true);
        var flashStates = new bool[32];
        for (int i = 0; i < flashStates.Length; i++)
        {
            fixture.AdvanceToNextVBlankStart();
            flashStates[i] = fixture.Video.GetReadySwitchLogSlot().CapturedState.FlashOn;
        }

        Assert.Multiple(() =>
        {
            Assert.That(flashStates.Take(15).All(static value => !value), Is.True);
            Assert.That(flashStates[15], Is.True);
            Assert.That(flashStates.Skip(16).Take(15).All(static value => value), Is.True);
            Assert.That(flashStates[31], Is.False);
        });
    }

    /// <summary>
    /// Verifies capture, publish, and notification allocate zero bytes after warm-up.
    /// </summary>
    [Test]
    public void CapturePublish_AllocatesZeroBytes_For1000IterationsAfterWarmup()
    {
        var fixture = CaptureFixture.Create(withMainProvider: true);
        fixture.Video.CapturePublished += static _ => { };
        for (int i = 0; i < 16; i++)
        {
            fixture.Video.CaptureAndPublishForTest((ulong)i);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            fixture.Video.CaptureAndPublishForTest((ulong)(i + 16));
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.Zero);
    }

    /// <summary>
    /// Measures capture and publish cost and enforces the 2 µs capture budget in the perf category.
    /// </summary>
    [Test]
    [Category("Perf")]
    [Explicit("Non-CI perf probe for VBlank capture/publish cost.")]
    public void CapturePublish_PerFrameCost_IsAtMostTwoMicroseconds()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") != "0")
        {
            RunOptimizedProbe();
            return;
        }

        var fixture = CaptureFixture.Create(withMainProvider: true);
        fixture.Video.CapturePublished += static _ => { };
        const int measuredFrames = 33;

        long warmupStart = Stopwatch.GetTimestamp();
        long warmupTicks = Stopwatch.Frequency / 4;
        while (Stopwatch.GetTimestamp() - warmupStart < warmupTicks)
        {
            fixture.AdvanceToNextVBlankStart();
        }

        var samples = new double[measuredFrames];
        for (int i = 0; i < measuredFrames; i++)
        {
            samples[i] = TimeSingleCaptureMicroseconds(fixture);
        }

        Array.Sort(samples);
        double median = samples[measuredFrames / 2];
        string report =
            $"Capture+publish cost: {median:F3} µs/frame (median of {measuredFrames} optimized frames; min {samples[0]:F3}, max {samples[^1]:F3})";
        Console.WriteLine(report);
        TestContext.Out.WriteLine(report);
        Assert.That(median, Is.LessThanOrEqualTo(2d));
    }

    private static void RunOptimizedProbe()
    {
        string assemblyPath = typeof(VideoCapturePublishingTests).Assembly.Location;
        const string filter =
            "FullyQualifiedName=BadMango.Emulator.Devices.Tests.VideoCapturePublishingTests.CapturePublish_PerFrameCost_IsAtMostTwoMicroseconds";
        var start = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("test");
        start.ArgumentList.Add(assemblyPath);
        start.ArgumentList.Add("--filter");
        start.ArgumentList.Add(filter);
        start.ArgumentList.Add("--nologo");
        start.ArgumentList.Add("--logger");
        start.ArgumentList.Add("console;verbosity=detailed");
        start.Environment["DOTNET_TieredCompilation"] = "0";

        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException("Failed to start the optimized capture probe.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("Optimized capture probe did not finish within 60 seconds.");
        }

        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        TestContext.Out.WriteLine(stdout);
        if (stderr.Length > 0)
        {
            TestContext.Out.WriteLine(stderr);
        }

        Assert.That(process.ExitCode, Is.Zero, stdout + stderr);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static double TimeSingleCaptureMicroseconds(CaptureFixture fixture)
    {
        long start = Stopwatch.GetTimestamp();
        fixture.AdvanceToNextVBlankStart();
        long elapsed = Stopwatch.GetTimestamp() - start;
        return elapsed * 1_000_000d / Stopwatch.Frequency;
    }

    private sealed class CaptureFixture
    {
        private bool firstCapture = true;

        private CaptureFixture(Scheduler scheduler, VideoDevice video, byte[] mainRam)
        {
            Scheduler = scheduler;
            Video = video;
            MainRam = mainRam;
        }

        public Scheduler Scheduler { get; }

        public VideoDevice Video { get; }

        public byte[] MainRam { get; }

        public static CaptureFixture Create(
            bool withMainProvider,
            IExtended80ColumnDevice? extended80ColumnDevice = null,
            ICharacterDevice? characterDevice = null,
            Func<BusAccess, byte>? busRead = null,
            ILogger? logger = null,
            int mainRamLength = 0x10000)
        {
            var scheduler = new Scheduler();
            var signals = new Mock<ISignalBus>(MockBehavior.Strict);
            var bus = new Mock<IMemoryBus>(MockBehavior.Loose);
            bus.SetupGet(value => value.PageShift).Returns(12);
            bus.SetupGet(value => value.PageMask).Returns((Addr)0x0FFF);
            bus.SetupGet(value => value.PageCount).Returns(16);
            bus.SetupGet(value => value.FaultRing).Returns((IBusFaultRing?)null);
            bus.SetupGet(value => value.MappingTrace).Returns(Mock.Of<IMappingTraceRing>());
            bus.SetupProperty(value => value.FaultRecordingEnabled, false);
            bus.SetupProperty(value => value.MappingTraceEnabled, false);
            bus.SetupGet(value => value.HasMappingTraceRange).Returns(false);
            bus.SetupGet(value => value.MappingTraceRangeStart).Returns(0u);
            bus.SetupGet(value => value.MappingTraceRangeEnd).Returns(0u);
            bus.SetupGet(value => value.FaultStatus).Returns(FaultKind.None);
            bus.SetupGet(value => value.FaultAddress).Returns((Addr)0);
            bus.Setup(value => value.ClearFaultStatus());
            bus.Setup(value => value.SetMappingTraceRange(It.IsAny<uint>(), It.IsAny<uint>()));
            bus.Setup(value => value.ClearMappingTraceRange());
            bus.Setup(value => value.Read8(in It.Ref<BusAccess>.IsAny))
                .Returns((BusAccess access) => busRead is null ? (byte)0 : busRead(access));
            bus.Setup(value => value.Write8(in It.Ref<BusAccess>.IsAny, It.IsAny<byte>()));

            var context = new EventContext(scheduler, signals.Object, bus.Object);
            scheduler.SetEventContext(context);

            var mainRam = new byte[0x10000];
            if (withMainProvider)
            {
                var provider = new Mock<IMainMemoryProvider>(MockBehavior.Strict);
                provider.SetupGet(value => value.MainRam).Returns(mainRam.AsMemory(0, mainRamLength));
                provider.Setup(value => value.ReadMainRam(It.IsAny<ushort>())).Returns((ushort address) => mainRam[address]);
                context.AddComponent(provider.Object);
            }

            var video = new VideoDevice();
            context.AddComponent(new MachineLogger((logger ?? Serilog.Core.Logger.None).ForContext<CaptureFixture>()));
            context.AddComponent(video);
            if (extended80ColumnDevice is not null)
            {
                context.AddComponent(extended80ColumnDevice);
            }

            if (characterDevice is not null)
            {
                context.AddComponent(characterDevice);
            }

            video.Initialize(context);
            return new CaptureFixture(scheduler, video, mainRam);
        }

        public void AdvanceToNextVBlankStart()
        {
            ulong amount = firstCapture
                ? VideoDevice.CyclesPerFrame - VideoDevice.VBlankDurationCycles
                : VideoDevice.CyclesPerFrame;
            firstCapture = false;
            Scheduler.Advance(new Cycle(amount));
        }

        internal sealed class CountingCharacterDevice : ICharacterDevice
        {
            private readonly byte[] glyph = new byte[0x1000];

            public CountingCharacterDevice(long glyphVersion)
            {
                GlyphVersion = glyphVersion;
            }

            public event Action? CharacterRomChanged;

            public string Name => "Counting Character";

            public string DeviceType => "Character";

            public PeripheralKind Kind => PeripheralKind.Motherboard;

            public bool IsCharacterRomLoaded => true;

            public bool IsAltCharSet => false;

            public bool IsAltGlyph1Enabled => false;

            public bool IsAltGlyph2Enabled => false;

            public bool IsNoFlash1Enabled => false;

            public bool IsNoFlash2Enabled => true;

            public bool IsGlyphReadEnabled => false;

            public bool IsGlyphWriteEnabled => false;

            public long GlyphVersion { get; set; }

            public int CopyCount { get; private set; }

            public bool ThrowOnCopy { get; set; }

            public void Initialize(IEventContext context)
            {
            }

            public void RegisterHandlers(IOPageDispatcher dispatcher)
            {
            }

            public void Reset()
            {
            }

            public void CopyEffectiveGlyphs(Span<byte> destination)
            {
                if (ThrowOnCopy)
                {
                    throw new InvalidOperationException("boom");
                }

                CopyCount++;
                glyph[0] = (byte)CopyCount;
                glyph.CopyTo(destination);
            }

            public void LoadCharacterRom(byte[] romData)
            {
            }

            public void GetScanlineRow(ReadOnlySpan<byte> characterCodes, int scanline, bool useAltCharSet, bool flashState, Span<byte> outputBuffer)
            {
                outputBuffer.Clear();
            }

            public byte GetCharacterScanlineWithEffects(byte charCode, int scanline, bool useAltCharSet, bool flashState) => 0;

            public void OnVBlank()
            {
                CharacterRomChanged?.Invoke();
            }

            public byte GetCharacterScanline(byte charCode, int scanline, bool useAltCharSet) => 0;

            public Memory<byte> GetCharacterBitmap(byte charCode, bool useAltCharSet) => Memory<byte>.Empty;

            public Memory<byte> GetCharacterRomData() => Memory<byte>.Empty;
        }
    }
}