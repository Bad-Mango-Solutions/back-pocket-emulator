// <copyright file="VideoCommandMonoTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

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

/// <summary>
/// REPL tests for monochrome window settings and screenshot options.
/// </summary>
[TestFixture]
public sealed class VideoCommandMonoTests
{
    private const ushort LoopAddress = 0x0300;
    private const byte JmpAbsolute = 0x4C;
    private const ushort GraphicsSwitch = 0xC050;
    private const ushort MixedSwitch = 0xC053;
    private const ushort TextPage1 = 0x0400;
    private const ushort TextPage1Last = 0x07FF;
    private const string Placeholder = "PATH";

    /// <summary>
    /// Each <c>video mono</c> command forwards only the named setting.
    /// </summary>
    /// <param name="option">The monochrome option name.</param>
    /// <param name="value">The option value.</param>
    [TestCase("mode", "raw")]
    [TestCase("mode", "shaded")]
    [TestCase("text", "crisp")]
    [TestCase("text", "dots")]
    public void Mono_SetsOnlyTheNamedOption(string option, string value)
    {
        var windowManager = CreateWindowManager();
        using VideoReplMachine fixture = VideoReplMachine.Create();
        var command = new VideoCommand(windowManager.Object);
        CommandResult result = command.Execute(CreateContext(fixture.Machine), ["mono", option, value]);

        Assert.That(result.Success, Is.True);
        windowManager.Verify(
            manager => manager.ShowWindowAsync(
                "Video",
                It.Is<VideoWindowContext>(ctx => MatchesPartial(ctx, option, value))),
            Times.Once);
    }

    /// <summary>
    /// Invalid monochrome values and headless mode return errors.
    /// </summary>
    [Test]
    public void Mono_InvalidValuesAndHeadless_ReturnErrors()
    {
        var windowManager = CreateWindowManager();
        using VideoReplMachine fixture = VideoReplMachine.Create();
        var withWindow = new VideoCommand(windowManager.Object);
        var headless = new VideoCommand();
        var context = CreateContext(fixture.Machine);

        Assert.Multiple(() =>
        {
            Assert.That(withWindow.Execute(context, ["mono", "mode", "smooth"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["mono", "text", "color"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["mono", "mode"]).Success, Is.False);
            Assert.That(headless.Execute(context, ["mono", "mode", "shaded"]).Message, Does.Contain("headless"));
        });
        windowManager.Verify(
            manager => manager.ShowWindowAsync(It.IsAny<string>(), It.IsAny<object?>()),
            Times.Never);
    }

    /// <summary>
    /// Each monochrome screenshot option combination matches the configured provider.
    /// </summary>
    /// <param name="monitor">The phosphor monitor id.</param>
    /// <param name="mode">The mode argument.</param>
    /// <param name="monotext">The monotext argument.</param>
    [TestCase("greyscale", "raw", "crisp")]
    [TestCase("greyscale", "shaded", "crisp")]
    [TestCase("greenscale", "shaded", "dots")]
    [TestCase("amberscale", "shaded", "crisp")]
    public void Screenshot_MonoOptionCombinations_MatchProvider(string monitor, string mode, string monotext)
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        PowerOnAndPark(machine);
        FillMixedLoRes(machine);

        string path = Path.Join(Path.GetTempPath(), "bpe-mono-shot-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var command = new VideoCommand();
            CommandResult result = command.Execute(
                CreateContext(machine),
                ["screenshot", path, "composite", monitor, $"mode={mode}", $"monotext={monotext}"]);
            byte[] written = File.ReadAllBytes(path);
            byte[] expected = EncodeProviderPng(
                machine,
                monitor,
                new MonochromeOptions
                {
                    Mode = mode == "shaded" ? MonochromeMode.Shaded : MonochromeMode.RawDots,
                    MonochromeTextLines = monotext == "crisp",
                });
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True);
                Assert.That(written, Is.EqualTo(expected));
            });
        }
        finally
        {
            TryDelete(path);
        }
    }

    /// <summary>
    /// Unknown, repeated, misplaced, and non-monochrome screenshot options write no file.
    /// </summary>
    [Test]
    public void Screenshot_InvalidMonoOptions_WriteNoFile()
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        PowerOnAndPark(machine);
        FillMixedLoRes(machine);
        var command = new VideoCommand();
        var context = CreateContext(machine);

        string[][] cases =
        [
            ["screenshot", Placeholder, "mode=smooth"],
            ["screenshot", Placeholder, "mode="],
            ["screenshot", Placeholder, "mode=raw", "mode=shaded"],
            ["screenshot", Placeholder, "composite", "mode=shaded", "greyscale"],
            ["screenshot", Placeholder, "composite", "ntsc", "mode=shaded"],
            ["screenshot", Placeholder, "composite", "greyscale", "monotext=color"],
            ["screenshot", Placeholder, "composite", "greyscale", "text=crisp"],
        ];

        Assert.Multiple(() =>
        {
            foreach (string[] args in cases)
            {
                string path = Path.Join(Path.GetTempPath(), "bpe-mono-error-" + Guid.NewGuid().ToString("N") + ".png");
                args[1] = path;
                CommandResult result = command.Execute(context, args);
                Assert.That(result.Success, Is.False, string.Join(' ', args));
                Assert.That(File.Exists(path), Is.False, string.Join(' ', args));
                TryDelete(path);
            }
        });
    }

    private static bool MatchesPartial(VideoWindowContext context, string option, string value) =>
        option switch
        {
            "mode" => context.MonochromeMode == (value == "shaded" ? MonochromeMode.Shaded : MonochromeMode.RawDots)
                && context.MonochromeTextLines is null,
            "text" => context.MonochromeTextLines == (value == "crisp")
                && context.MonochromeMode is null,
            _ => false,
        };

    private static Mock<IDebugWindowManager> CreateWindowManager()
    {
        var windowManager = new Mock<IDebugWindowManager>();
        windowManager.Setup(manager => manager.ShowWindowAsync(It.IsAny<string>(), It.IsAny<object?>())).ReturnsAsync(true);
        return windowManager;
    }

    private static DebugContext CreateContext(IMachine machine)
    {
        var context = new DebugContext(new CommandDispatcher(), new StringWriter(), new StringWriter());
        context.AttachMachine(machine);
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

    private static void FillMixedLoRes(IMachine machine)
    {
        for (ushort address = TextPage1; address <= TextPage1Last; address++)
        {
            Write(machine, address, (byte)(0x10 + (address & 0x0F)));
        }

        Write(machine, GraphicsSwitch, 0);
        Write(machine, MixedSwitch, 0);
        machine.GetComponents<IVideoOutput>().Single().RequestFrame();
    }

    private static byte[] EncodeProviderPng(IMachine machine, string monitor, MonochromeOptions options)
    {
        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        var composite = (IVideoSignalSource<ICompositeSignal>)output;
        IFrameProvider<ICompositeSignal> provider = monitor switch
        {
            "greenscale" => new GreenscaleFrameProvider(options),
            "amberscale" => new AmberscaleFrameProvider(options),
            _ => new GreyscaleFrameProvider(options),
        };
        Assert.That(composite.TryAcquireLatestFrame(provider, out VideoFrame frame), Is.True);
        using (frame)
        {
            var geometry = new VideoFrameGeometry(frame.Info.Width, frame.Info.Height, frame.Info.Stride);
            uint[] presented = DisplaySurfaces.Apply(
                new CrtDisplaySurface(),
                frame.Pixels.Span,
                geometry,
                DisplayFrameHints.None,
                out VideoFrameGeometry presentedGeometry);
            return PngWriter.Encode(presented, presentedGeometry.Width, presentedGeometry.Height, presentedGeometry.Stride);
        }
    }

    private static void Write(IMachine machine, ushort address, byte value)
    {
        var access = new BusAccess(
            Address: address,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Atomic,
            EmulationFlag: true,
            Intent: AccessIntent.DebugWrite,
            SourceId: 1,
            Cycle: (ulong)machine.Scheduler.Now,
            Flags: AccessFlags.None);
        machine.Bus.Write8(access, value);
    }

    private static void TryDelete(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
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
                ? Path.Join(Path.GetTempPath(), "bpe-video-mono-" + Guid.NewGuid().ToString("N"))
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