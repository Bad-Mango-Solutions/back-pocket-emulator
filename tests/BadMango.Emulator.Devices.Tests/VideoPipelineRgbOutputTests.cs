// <copyright file="VideoPipelineRgbOutputTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Buffers.Binary;
using System.Text.Json.Nodes;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;
using BadMango.Emulator.Systems;

/// <summary>
/// Multiple live outputs and profile registration for the RGB card.
/// </summary>
[TestFixture]
public sealed class VideoPipelineRgbOutputTests
{
    /// <summary>
    /// A profile with the RGB card exposes composite and RGB. One sequence scans once and
    /// generates two signals. A profile without the card has composite only.
    /// </summary>
    [Test]
    public void RgbCardProfile_ExposesCompositeAndRgb_FromOneScan()
    {
        using ShippedRgbMachine withCard = ShippedRgbMachine.Create(addRgbCard: true);
        using ShippedRgbMachine withoutCard = ShippedRgbMachine.Create(addRgbCard: false);
        IMachine rgbMachine = withCard.Machine;
        IMachine compositeMachine = withoutCard.Machine;

        PowerOnParkAndPause(rgbMachine);
        PowerOnParkAndPause(compositeMachine);

        IVideoOutput[] rgbOutputs = [.. rgbMachine.GetComponents<IVideoOutput>()];
        IVideoOutput[] compositeOnly = [.. compositeMachine.GetComponents<IVideoOutput>()];
        Composite560Out composite = rgbMachine.GetComponent<Composite560Out>()!;
        RgbOut rgb = rgbMachine.GetComponent<RgbOut>()!;
        VideoPipelineHub<Pocket2CapturedState> hub = rgbMachine.GetComponent<VideoPipelineHub<Pocket2CapturedState>>()!;

        composite.RequestFrame();
        Assert.That(composite.TryAcquireLatestSignal(out SignalLease<ICompositeSignal> compositeSignal), Is.True);
        Assert.That(rgb.TryAcquireLatestSignal(out SignalLease<IRgbSignal> rgbSignal), Is.True);
        using (compositeSignal)
        using (rgbSignal)
        {
            VideoPipelineStats stats = hub.GetStats();
            Assert.Multiple(() =>
            {
                Assert.That(rgbOutputs.Select(output => output.Name), Is.EquivalentTo(new[] { "composite", "rgb" }));
                Assert.That(compositeOnly, Has.Length.EqualTo(1));
                Assert.That(compositeOnly[0].Name, Is.EqualTo("composite"));
                Assert.That(compositeMachine.GetComponent<RgbOut>(), Is.Null);
                Assert.That(stats.Scans, Is.EqualTo(1));
                Assert.That(stats.SignalsGenerated, Is.EqualTo(2));
                Assert.That(compositeSignal.Signal.Sequence, Is.EqualTo(rgbSignal.Signal.Sequence));
                Assert.That(rgbSignal.Signal, Is.InstanceOf<IRgbSignal>());
                Assert.That(((IRgbSignal)rgbSignal.Signal).Width, Is.EqualTo(560));
                Assert.That(((IRgbSignal)rgbSignal.Signal).Height, Is.EqualTo(192));
            });
        }
    }

    /// <summary>
    /// The RGB decoder acquires a true-resolution 560×192 frame while the signal stays 560×192.
    /// </summary>
    [Test]
    public void RgbFrameProvider_AcquiresTrueResolution560By192Frame()
    {
        using ShippedRgbMachine fixture = ShippedRgbMachine.Create(addRgbCard: true);
        IMachine machine = fixture.Machine;
        PowerOnParkAndPause(machine);
        RgbOut rgb = machine.GetComponent<RgbOut>()!;
        rgb.RequestFrame();
        Assert.That(rgb.TryAcquireLatestSignal(out SignalLease<IRgbSignal> signal), Is.True);
        using (signal)
        {
            Assert.That(rgb.TryAcquireLatestFrame(new RgbFrameProvider(), out VideoFrame frame), Is.True);
            using (frame)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(signal.Signal.Width, Is.EqualTo(560));
                    Assert.That(signal.Signal.Height, Is.EqualTo(192));
                    Assert.That(frame.Info.Width, Is.EqualTo(560));
                    Assert.That(frame.Info.Height, Is.EqualTo(192));
                    Assert.That(frame.Info.Stride, Is.EqualTo(560));
                });
            }
        }
    }

    /// <summary>
    /// <c>video screenshot</c> for the RGB monitor writes the doubled 560×384 frame.
    /// </summary>
    [Test]
    public void VideoScreenshot_RgbMonitor_WritesDoubled560By384Frame()
    {
        using ShippedRgbMachine fixture = ShippedRgbMachine.Create(addRgbCard: true);
        IMachine machine = fixture.Machine;
        PowerOnParkAndPause(machine);
        machine.GetComponent<RgbOut>()!.RequestFrame();
        string path = Path.Join(Path.GetTempPath(), "bpe-rgb-shot-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var command = new VideoCommand();
            var context = new DebugContext(new CommandDispatcher(), new StringWriter(), new StringWriter());
            context.AttachMachine(machine);
            CommandResult result = command.Execute(context, ["screenshot", path, "rgb", "rgb"]);
            byte[] written = File.ReadAllBytes(path);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(written.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }), Is.True);
                Assert.That(BinaryPrimitives.ReadInt32BigEndian(written.AsSpan(16, 4)), Is.EqualTo(560));
                Assert.That(BinaryPrimitives.ReadInt32BigEndian(written.AsSpan(20, 4)), Is.EqualTo(384));
            });
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    /// <summary>
    /// An <c>rgb-card</c> entry adds <see cref="RgbOut"/>, and RGB acquire plus generation allocate nothing.
    /// </summary>
    [Test]
    public void RgbCardEntry_AddsRgbOut_AndAcquireAllocatesZeroBytes()
    {
        using ShippedRgbMachine fixture = ShippedRgbMachine.Create(addRgbCard: true);
        IMachine machine = fixture.Machine;
        PowerOnParkAndPause(machine);
        RgbOut rgb = machine.GetComponent<RgbOut>()!;
        VideoDevice video = machine.GetComponent<VideoDevice>()!;
        ulong sequence = 1;
        for (int i = 0; i < 32; i++)
        {
            video.CaptureAndPublishForTest(sequence);
            sequence++;
            Assert.That(rgb.TryAcquireLatestSignal(out SignalLease<IRgbSignal> warm), Is.True);
            warm.Dispose();
        }

        CollectBeforeMeasure();
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool failed = false;
        for (int i = 0; i < 1000; i++)
        {
            video.CaptureAndPublishForTest(sequence);
            sequence++;
            if (!rgb.TryAcquireLatestSignal(out SignalLease<IRgbSignal> lease))
            {
                failed = true;
                break;
            }

            _ = lease.Signal.Sequence;
            lease.Dispose();
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Multiple(() =>
        {
            Assert.That(machine.GetComponent<IRgbCardDevice>(), Is.Not.Null);
            Assert.That(failed, Is.False);
            Assert.That(allocated, Is.Zero);
        });
    }

    private static void PowerOnParkAndPause(IMachine machine)
    {
        machine.PowerOnAsync().GetAwaiter().GetResult();
        Write(machine, 0x0300, 0x4C);
        Write(machine, 0x0301, 0x00);
        Write(machine, 0x0302, 0x03);
        machine.Cpu.SetPC(0x0300);
        machine.Pause();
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

    private static void CollectBeforeMeasure()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private sealed class ShippedRgbMachine : IDisposable
    {
        private readonly string? libraryRoot;
        private readonly string? mutatedPath;

        private ShippedRgbMachine(IMachine machine, string? libraryRoot, string? mutatedPath)
        {
            Machine = machine;
            this.libraryRoot = libraryRoot;
            this.mutatedPath = mutatedPath;
        }

        public IMachine Machine { get; }

        public static ShippedRgbMachine Create(bool addRgbCard)
        {
            string profilesDirectory = Path.Join(LocateRepositoryRoot(), "profiles");
            string profilePath = Path.Join(profilesDirectory, "pocket2e-a2.json");
            string loadPath = addRgbCard ? WriteMutatedProfile(profilePath) : profilePath;
            var loader = new MachineProfileLoader(profilesDirectory);
            MachineProfile profile = loader.LoadProfileFromFile(loadPath);
            string libraryRoot = Path.Join(Path.GetTempPath(), "bpe-rgb-output-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(libraryRoot);
            var resolver = new ProfilePathResolver(libraryRoot, profilePath);
            WriteBlankLibraryRoms(profile, resolver);
            IMachine machine = MachineFactory.CreateMachine(profile, resolver);
            return new ShippedRgbMachine(machine, libraryRoot, addRgbCard ? loadPath : null);
        }

        public void Dispose()
        {
            Machine.Dispose();
            if (libraryRoot is not null && Directory.Exists(libraryRoot))
            {
                Directory.Delete(libraryRoot, recursive: true);
            }

            if (mutatedPath is not null && File.Exists(mutatedPath))
            {
                File.Delete(mutatedPath);
            }
        }

        private static string WriteMutatedProfile(string profilePath)
        {
            JsonNode root = JsonNode.Parse(File.ReadAllText(profilePath))
                ?? throw new InvalidOperationException($"Profile '{profilePath}' is empty.");
            JsonArray motherboard = root["devices"]?["motherboard"]?.AsArray()
                ?? throw new InvalidOperationException($"Profile '{profilePath}' has no motherboard devices.");
            motherboard.Add(new JsonObject
            {
                ["type"] = "rgb-card",
                ["enabled"] = true,
            });
            string mutatedPath = Path.Join(
                Path.GetTempPath(),
                "bpe-rgb-output-profile-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(mutatedPath, root.ToJsonString());
            return mutatedPath;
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

        private static string LocateRepositoryRoot()
        {
            string? directory = AppContext.BaseDirectory;
            while (!string.IsNullOrEmpty(directory))
            {
                if (File.Exists(Path.Join(directory, "BackPocketEmulator.slnx")))
                {
                    return directory;
                }

                directory = Path.GetDirectoryName(directory);
            }

            throw new InvalidOperationException("Could not locate the repository root.");
        }
    }
}