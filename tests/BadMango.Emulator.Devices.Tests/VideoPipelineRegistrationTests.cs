// <copyright file="VideoPipelineRegistrationTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

/// <summary>
/// Machine registration, lifecycle, and headless consumers for the Pocket2 video pipeline.
/// </summary>
[TestFixture]
public sealed class VideoPipelineRegistrationTests
{
    private const int NoConsumerFrames = 120;
    private const ushort TextPage1 = 0x0400;
    private const ushort TextPage1Last = 0x07FF;
    private const ushort LoopAddress = 0x0300;
    private const byte ScreenCodeA = 0xC1;
    private const byte JmpAbsolute = 0x4C;
    private const ushort SetAltGlyph1 = 0xC04B;
    private const int GlyphBytes = 8;

    /// <summary>
    /// A Pocket2 machine with a video device exposes <see cref="Composite560Out"/> and can
    /// acquire a frame through a composite provider with no Avalonia consumer.
    /// </summary>
    [Test]
    public void CreateMachine_Pocket2eA2_ExposesCompositeOutputAndAcquiresFrame()
    {
        using Pocket2eA2Machine fixture = Pocket2eA2Machine.Create();
        IMachine machine = fixture.Machine;
        Composite560Out output = RequireComposite(machine);

        PowerOnAndPark(machine);
        FillTextPage(machine, ScreenCodeA);
        output.RequestFrame();

        IFrameProvider<ICompositeSignal> provider = FrameProviders.For<ICompositeSignal>()[0];
        Assert.That(output.TryAcquireLatestFrame(provider, out VideoFrame frame), Is.True);
        using (frame)
        {
            Assert.Multiple(() =>
            {
                Assert.That(output.Name, Is.EqualTo("composite"));
                Assert.That(frame.Pixels.Length, Is.GreaterThan(0));
                Assert.That(machine.GetComponent<Pocket2VideoScanner>(), Is.Not.Null);
                Assert.That(machine.GetComponent<VideoPipelineHub<Pocket2CapturedState>>(), Is.Not.Null);
                Assert.That(machine.GetComponent<IVideoDebugSwitchLog>(), Is.Not.Null);
                Assert.That(
                    machine.GetComponent<VideoProfileDefaults>(),
                    Is.EqualTo(new VideoProfileDefaults("composite", "ntsc")));
            });
        }
    }

    /// <summary>
    /// <see cref="MachineFactory.CreateDebugSystem(MachineProfile, ProfilePathResolver?)"/> registers the same composite output as
    /// <see cref="MachineFactory.CreateMachine(MachineProfile, ProfilePathResolver?)"/>.
    /// </summary>
    [Test]
    public void CreateDebugSystem_Pocket2eA2_ExposesCompositeOutput()
    {
        using Pocket2eA2Machine fixture = Pocket2eA2Machine.Create(debugSystem: true);
        Assert.That(RequireComposite(fixture.Machine).Name, Is.EqualTo("composite"));
    }

    /// <summary>
    /// Machines without a video device register no pipeline and still build.
    /// </summary>
    /// <param name="profileFileName">A shipped profile that declares no video device.</param>
    [TestCase("pocket2e-min.json")]
    [TestCase("simple-65c02.json")]
    [TestCase("simple-65c02-with-rom.json")]
    public void CreateMachine_ProfileWithoutVideo_RegistersNoPipeline(string profileFileName)
    {
        using ShippedProfileMachine fixture = ShippedProfileMachine.Create(profileFileName);
        IMachine machine = fixture.Machine;
        Assert.Multiple(() =>
        {
            Assert.That(machine.GetComponents<IVideoOutput>(), Is.Empty);
            Assert.That(machine.GetComponent<Pocket2VideoScanner>(), Is.Null);
            Assert.That(machine.GetComponent<VideoPipelineHub<Pocket2CapturedState>>(), Is.Null);
            Assert.That(machine.GetComponent<IVideoDebugSwitchLog>(), Is.Null);
            Assert.That(machine.GetComponent<Composite560Out>(), Is.Null);
            Assert.That(machine.GetComponent<VideoProfileDefaults>(), Is.Null);
        });
    }

    /// <summary>
    /// §14.14: 120 VBlanks with no acquire capture frames and do no scan, signal, or provide work.
    /// </summary>
    [Test]
    public void NoConsumers_Pocket2eA2_CapturesWithoutScanning()
    {
        using Pocket2eA2Machine fixture = Pocket2eA2Machine.Create();
        IMachine machine = fixture.Machine;
        Composite560Out output = RequireComposite(machine);

        PowerOnAndPark(machine);
        StepFrames(machine, output, NoConsumerFrames);

        VideoPipelineStats stats = output.GetStats();
        Assert.Multiple(() =>
        {
            Assert.That(stats.FramesCaptured, Is.EqualTo(NoConsumerFrames));
            Assert.That(stats.Scans, Is.Zero);
            Assert.That(stats.SignalsGenerated, Is.Zero);
            Assert.That(stats.FramesProvided, Is.Zero);
        });
    }

    /// <summary>
    /// §14.15 headless variant: rebuild the machine, reattach the same provider, and dispose the old pipeline.
    /// </summary>
    [Test]
    public void DeviceSwap_HeadlessConsumer_ReattachesAndDisposesOldPipeline()
    {
        using Pocket2eA2Machine first = Pocket2eA2Machine.Create();
        IMachine oldMachine = first.Machine;
        Composite560Out oldOutput = RequireComposite(oldMachine);
        VideoDevice oldVideo = oldMachine.GetComponent<VideoDevice>()!;
        IFrameProvider<ICompositeSignal> provider = FrameProviders.For<ICompositeSignal>()[0];
        var consumer = new HeadlessConsumer(provider);

        PowerOnAndPark(oldMachine);
        FillTextPage(oldMachine, ScreenCodeA);
        consumer.Attach(oldMachine);
        oldOutput.RequestFrame();
        Assert.That(consumer.TryPresent(out VideoFrame firstFrame), Is.True);
        ulong firstSequence = firstFrame.Info.Sequence;
        firstFrame.Dispose();
        Assert.That(oldVideo.GetCapturePublishedSubscriberCount(), Is.EqualTo(1));

        using Pocket2eA2Machine second = Pocket2eA2Machine.Create();
        IMachine newMachine = second.Machine;
        PowerOnAndPark(newMachine);
        FillTextPage(newMachine, ScreenCodeA);
        oldMachine.Dispose();

        consumer.Attach(newMachine);
        Composite560Out newOutput = RequireComposite(newMachine);
        newOutput.RequestFrame();
        Assert.That(consumer.TryPresent(out VideoFrame secondFrame), Is.True);
        using (secondFrame)
        {
            Assert.That(secondFrame.Pixels.Length, Is.GreaterThan(0));
        }

        Assert.Multiple(() =>
        {
            Assert.That(oldOutput.TryAcquireLatestFrame(provider, out _), Is.False);
            Assert.That(oldOutput.TryAcquireLatestSignal(out _), Is.False);
            Assert.That(oldVideo.GetCapturePublishedSubscriberCount(), Is.Zero);
            Assert.That(firstSequence, Is.GreaterThan(0ul));
            Assert.That(newOutput.LatestSequence, Is.GreaterThan(0ul));
        });
    }

    /// <summary>
    /// §14.16: character ROM, ALTGLYPH1 glyph RAM, and a later glyph RAM write each change the next frame's dots.
    /// An unchanged capture does not copy glyphs again.
    /// </summary>
    [Test]
    public void CharsetChanges_AppearInNextFrameDots()
    {
        using Pocket2eA2Machine fixture = Pocket2eA2Machine.Create();
        IMachine machine = fixture.Machine;
        Composite560Out output = RequireComposite(machine);
        VideoDevice video = machine.GetComponent<VideoDevice>()!;
        CharacterDevice character = machine.GetComponent<CharacterDevice>()!;

        PowerOnAndPark(machine);
        FillTextPage(machine, ScreenCodeA);
        output.RequestFrame();
        ulong[] baseline = CopyDots(output);

        byte[] modifiedRom = DefaultCharacterRom.RomData.ToArray();
        int glyphOffset = ScreenCodeA * GlyphBytes;
        modifiedRom[glyphOffset] ^= 0x7F;
        character.LoadCharacterRom(modifiedRom);
        output.RequestFrame();
        ulong[] afterRom = CopyDots(output);
        Assert.That(afterRom, Is.Not.EqualTo(baseline));

        character.WriteGlyphRam(glyphOffset, [(byte)0x55, 0x2A, 0x55, 0x2A, 0x55, 0x2A, 0x55, 0x2A]);
        WriteIo(machine, SetAltGlyph1, 0);
        output.RequestFrame();
        ulong[] afterOverlay = CopyDots(output);
        Assert.That(afterOverlay, Is.Not.EqualTo(afterRom));

        character.WriteGlyphRam(glyphOffset, [(byte)0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x08]);
        output.RequestFrame();
        ulong[] afterRamWrite = CopyDots(output);
        Assert.That(afterRamWrite, Is.Not.EqualTo(afterOverlay));

        long copiesAfterChange = video.GetGlyphCopyCount();
        output.RequestFrame();
        ulong[] unchanged = CopyDots(output);
        Assert.Multiple(() =>
        {
            Assert.That(unchanged, Is.EqualTo(afterRamWrite));
            Assert.That(video.GetGlyphCopyCount(), Is.EqualTo(copiesAfterChange));
        });
    }

    /// <summary>
    /// §14.20: two machines with different RAM produce different frames and independent counters.
    /// Disposing one leaves the other running. Both share the catalog provider instances.
    /// </summary>
    [Test]
    public void TwoMachines_IndependentFramesAndDispose()
    {
        using Pocket2eA2Machine first = Pocket2eA2Machine.Create();
        using Pocket2eA2Machine second = Pocket2eA2Machine.Create();
        IMachine machineA = first.Machine;
        IMachine machineB = second.Machine;
        Composite560Out outputA = RequireComposite(machineA);
        Composite560Out outputB = RequireComposite(machineB);
        IFrameProvider<ICompositeSignal> provider = FrameProviders.For<ICompositeSignal>()[0];
        Assert.That(FrameProviders.For<ICompositeSignal>()[0], Is.SameAs(provider));

        PowerOnAndPark(machineA);
        PowerOnAndPark(machineB);
        FillTextPage(machineA, ScreenCodeA);
        FillTextPage(machineB, 0xC2);
        outputA.RequestFrame();
        outputB.RequestFrame();
        outputA.RequestFrame();

        Assert.That(outputA.TryAcquireLatestFrame(provider, out VideoFrame frameA), Is.True);
        Assert.That(outputB.TryAcquireLatestFrame(provider, out VideoFrame frameB), Is.True);
        uint[] pixelsA = frameA.Pixels.ToArray();
        uint[] pixelsB = frameB.Pixels.ToArray();
        ulong sequenceA = frameA.Info.Sequence;
        ulong sequenceB = frameB.Info.Sequence;
        frameA.Dispose();
        frameB.Dispose();

        VideoPipelineStats statsA = outputA.GetStats();
        VideoPipelineStats statsB = outputB.GetStats();
        machineA.Dispose();

        outputB.RequestFrame();
        Assert.That(outputB.TryAcquireLatestFrame(provider, out VideoFrame afterDispose), Is.True);
        using (afterDispose)
        {
            Assert.Multiple(() =>
            {
                Assert.That(pixelsA, Is.Not.EqualTo(pixelsB));
                Assert.That(sequenceA, Is.EqualTo(2ul));
                Assert.That(sequenceB, Is.EqualTo(1ul));
                Assert.That(statsA.LatestSequence, Is.EqualTo(2ul));
                Assert.That(statsB.LatestSequence, Is.EqualTo(1ul));
                Assert.That(statsA.FramesProvided, Is.EqualTo(1));
                Assert.That(statsB.FramesProvided, Is.EqualTo(1));
                Assert.That(afterDispose.Pixels.Length, Is.GreaterThan(0));
                Assert.That(outputB.GetStats().LatestSequence, Is.GreaterThan(sequenceB));
            });
        }
    }

    /// <summary>
    /// §14.21 Machine.Dispose part: disposing the machine disposes the hub and outputs.
    /// A lease taken before disposal stays readable until it is disposed.
    /// </summary>
    [Test]
    public void MachineDispose_DisposesHubAndOutputs_KeepsOutstandingLease()
    {
        Pocket2eA2Machine fixture = Pocket2eA2Machine.Create();
        IMachine machine = fixture.Machine;
        Composite560Out output = RequireComposite(machine);
        VideoPipelineHub<Pocket2CapturedState> hub = machine.GetComponent<VideoPipelineHub<Pocket2CapturedState>>()!;
        IFrameProvider<ICompositeSignal> provider = FrameProviders.For<ICompositeSignal>()[0];

        PowerOnAndPark(machine);
        FillTextPage(machine, ScreenCodeA);
        output.RequestFrame();
        Assert.That(output.TryAcquireLatestFrame(provider, out VideoFrame held), Is.True);
        ReadOnlyMemory<uint> pixels = held.Pixels;
        uint firstPixel = pixels.Span[0];

        machine.Dispose();
        fixture.DisposeLibraryOnly();

        ulong sequenceBeforeRequest = output.LatestSequence;
        output.RequestFrame();
        Assert.Multiple(() =>
        {
            Assert.That(held.Pixels.Span[0], Is.EqualTo(firstPixel));
            Assert.That(output.TryAcquireLatestFrame(provider, out _), Is.False);
            Assert.That(output.TryAcquireLatestSignal(out _), Is.False);
            Assert.That(output.LatestSequence, Is.EqualTo(sequenceBeforeRequest));
            Assert.That(hub.GetStats().LatestSequence, Is.EqualTo(sequenceBeforeRequest));
        });

        held.Dispose();
        Assert.That(() => _ = held.Pixels, Throws.TypeOf<ObjectDisposedException>());
    }

    /// <summary>
    /// <see cref="VideoPipelineBuilderExtensions"/> rejects a null builder or profile.
    /// </summary>
    [Test]
    public void WithVideoPipeline_NullArguments_Throw()
    {
        MachineBuilder builder = new();
        MachineProfile profile = new()
        {
            Name = "null-check",
            Cpu = new CpuProfileSection { Type = "65C02" },
            Memory = new MemoryProfileSection(),
        };
        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentNullException>(() => ((MachineBuilder)null!).WithVideoPipeline(profile));
            Assert.Throws<ArgumentNullException>(() => builder.WithVideoPipeline(null!));
        });
    }

    private static Composite560Out RequireComposite(IMachine machine)
    {
        IVideoOutput[] outputs = [.. machine.GetComponents<IVideoOutput>()];
        Assert.That(outputs, Has.Length.EqualTo(1));
        Assert.That(outputs[0], Is.InstanceOf<Composite560Out>());
        return (Composite560Out)outputs[0];
    }

    private static void PowerOnAndPark(IMachine machine)
    {
        machine.PowerOnAsync().GetAwaiter().GetResult();
        Write(machine, LoopAddress, JmpAbsolute);
        Write(machine, (ushort)(LoopAddress + 1), (byte)(LoopAddress & 0xFF));
        Write(machine, (ushort)(LoopAddress + 2), (byte)(LoopAddress >> 8));
        machine.Cpu.SetPC(LoopAddress);
    }

    private static void FillTextPage(IMachine machine, byte value)
    {
        for (ushort address = TextPage1; address <= TextPage1Last; address++)
        {
            Write(machine, address, value);
        }
    }

    private static void StepFrames(IMachine machine, Composite560Out output, int frames)
    {
        ulong limit = machine.Now.Value + (((ulong)frames + 2) * VideoDevice.CyclesPerFrame);
        while (output.GetStats().FramesCaptured < frames)
        {
            if (machine.Now.Value >= limit)
            {
                Assert.Fail($"Captured {output.GetStats().FramesCaptured} frames before cycle {limit}.");
            }

            machine.Cpu.Step();
        }
    }

    private static ulong[] CopyDots(Composite560Out output)
    {
        Assert.That(output.TryAcquireLatestSignal(out SignalLease<ICompositeSignal> signal), Is.True);
        using (signal)
        {
            return [.. signal.Signal.Dots.Span];
        }
    }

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

    private static void WriteIo(IMachine machine, ushort address, byte value) => Write(machine, address, value);

    private static void DeleteLibrary(string libraryRoot)
    {
        if (Directory.Exists(libraryRoot))
        {
            Directory.Delete(libraryRoot, recursive: true);
        }
    }

    /// <summary>
    /// Headless stand-in for the debug window: holds one provider and reattaches to a machine output.
    /// </summary>
    private sealed class HeadlessConsumer
    {
        private readonly IFrameProvider<ICompositeSignal> provider;
        private IVideoSignalSource<ICompositeSignal>? output;

        public HeadlessConsumer(IFrameProvider<ICompositeSignal> provider)
        {
            this.provider = provider;
        }

        public void Attach(IMachine machine)
        {
            output = RequireComposite(machine);
        }

        public bool TryPresent(out VideoFrame frame)
        {
            if (output is null)
            {
                frame = default;
                return false;
            }

            return output.TryAcquireLatestFrame(provider, out frame);
        }
    }

    /// <summary>
    /// Builds a <c>pocket2e-a2</c> machine with blank library ROMs in a temporary directory.
    /// </summary>
    private sealed class Pocket2eA2Machine : IDisposable
    {
        private readonly string libraryRoot;
        private bool disposed;

        internal Pocket2eA2Machine(IMachine machine, string libraryRoot)
        {
            Machine = machine;
            this.libraryRoot = libraryRoot;
        }

        public IMachine Machine { get; }

        public static Pocket2eA2Machine Create(bool debugSystem = false)
        {
            return ShippedProfileMachine.CreatePocket2eA2(debugSystem);
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            Machine.Dispose();
            DeleteLibrary(libraryRoot);
        }

        public void DisposeLibraryOnly()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            DeleteLibrary(libraryRoot);
        }
    }

    /// <summary>
    /// Builds a shipped profile with blank library ROMs when the profile needs them.
    /// </summary>
    private sealed class ShippedProfileMachine : IDisposable
    {
        private readonly string? libraryRoot;

        private ShippedProfileMachine(IMachine machine, string? libraryRoot)
        {
            Machine = machine;
            this.libraryRoot = libraryRoot;
        }

        public IMachine Machine { get; }

        public static Pocket2eA2Machine CreatePocket2eA2(bool debugSystem)
        {
            ShippedProfileMachine built = Create("pocket2e-a2.json", debugSystem);
            return new Pocket2eA2Machine(built.Machine, built.libraryRoot!);
        }

        public static ShippedProfileMachine Create(string profileFileName, bool debugSystem = false)
        {
            string profilesDirectory = Path.Join(LocateRepositoryRoot(), "profiles");
            string profilePath = Path.Join(profilesDirectory, profileFileName);
            var loader = new MachineProfileLoader(profilesDirectory);
            MachineProfile profile = loader.LoadProfileFromFile(profilePath);
            bool needsLibrary = profile.Memory?.RomImages?.Any(static rom =>
                rom.Source.StartsWith("library://", StringComparison.OrdinalIgnoreCase)) == true;
            string? libraryRoot = needsLibrary
                ? Path.Join(Path.GetTempPath(), "bpe-video-pipeline-" + Guid.NewGuid().ToString("N"))
                : null;
            if (libraryRoot is not null)
            {
                Directory.CreateDirectory(libraryRoot);
            }

            var resolver = new ProfilePathResolver(libraryRoot, profilePath);
            if (libraryRoot is not null)
            {
                WriteBlankLibraryRoms(profile, resolver, libraryRoot);
            }

            IMachine machine = debugSystem
                ? MachineFactory.CreateDebugSystem(profile, resolver).Machine
                : MachineFactory.CreateMachine(profile, resolver);
            return new ShippedProfileMachine(machine, libraryRoot);
        }

        public void Dispose()
        {
            Machine.Dispose();
            if (libraryRoot is not null)
            {
                DeleteLibrary(libraryRoot);
            }
        }

        private static void WriteBlankLibraryRoms(
            MachineProfile profile,
            ProfilePathResolver resolver,
            string libraryRoot)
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
    }
}