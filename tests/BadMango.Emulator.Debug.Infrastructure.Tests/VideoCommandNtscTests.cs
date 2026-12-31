// <copyright file="VideoCommandNtscTests.cs" company="Bad Mango Solutions">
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
/// REPL tests for NTSC window settings and screenshot options.
/// </summary>
[TestFixture]
public sealed class VideoCommandNtscTests
{
    private const ushort LoopAddress = 0x0300;
    private const byte JmpAbsolute = 0x4C;
    private const ushort GraphicsSwitch = 0xC050;
    private const ushort MixedSwitch = 0xC053;
    private const ushort TextPage1 = 0x0400;
    private const ushort TextPage1Last = 0x07FF;
    private const string Placeholder = "PATH";

    /// <summary>
    /// Each <c>video ntsc</c> command forwards only the named setting.
    /// </summary>
    /// <param name="option">The NTSC option name.</param>
    /// <param name="value">The option value.</param>
    [TestCase("decoder", "4dot")]
    [TestCase("decoder", "filtered")]
    [TestCase("text", "color")]
    [TestCase("text", "crisp")]
    [TestCase("lores", "plain")]
    [TestCase("lores", "crisp")]
    public void Ntsc_SetsOnlyTheNamedOption(string option, string value)
    {
        var windowManager = CreateWindowManager();
        using VideoReplMachine fixture = VideoReplMachine.Create();
        var command = new VideoCommand(windowManager.Object);
        CommandResult result = command.Execute(CreateContext(fixture.Machine), ["ntsc", option, value]);

        Assert.That(result.Success, Is.True);
        windowManager.Verify(
            manager => manager.ShowWindowAsync(
                "Video",
                It.Is<VideoWindowContext>(ctx => MatchesPartial(ctx, option, value))),
            Times.Once);
    }

    /// <summary>
    /// Invalid NTSC values and headless mode return errors.
    /// </summary>
    [Test]
    public void Ntsc_InvalidValuesAndHeadless_ReturnErrors()
    {
        var windowManager = CreateWindowManager();
        using VideoReplMachine fixture = VideoReplMachine.Create();
        var withWindow = new VideoCommand(windowManager.Object);
        var headless = new VideoCommand();
        var context = CreateContext(fixture.Machine);

        Assert.Multiple(() =>
        {
            Assert.That(withWindow.Execute(context, ["ntsc", "decoder", "fast"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["ntsc", "text", "white"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["ntsc", "lores", "soft"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["ntsc", "decoder"]).Success, Is.False);
            Assert.That(headless.Execute(context, ["ntsc", "decoder", "4dot"]).Message, Does.Contain("headless"));
            Assert.That(headless.Execute(context, ["color", "color"]).Message, Does.Contain("headless"));
        });
        windowManager.Verify(
            manager => manager.ShowWindowAsync(It.IsAny<string>(), It.IsAny<object?>()),
            Times.Never);
    }

    /// <summary>
    /// With no window open, an NTSC command still opens one with that setting.
    /// </summary>
    [Test]
    public void Ntsc_WithNoWindowOpen_OpensWindowWithSetting()
    {
        var windowManager = CreateWindowManager();
        windowManager.Setup(manager => manager.IsWindowOpen("Video")).Returns(false);
        using VideoReplMachine fixture = VideoReplMachine.Create();
        var command = new VideoCommand(windowManager.Object);
        CommandResult result = command.Execute(CreateContext(fixture.Machine), ["ntsc", "text", "color"]);

        Assert.That(result.Success, Is.True);
        windowManager.Verify(
            manager => manager.ShowWindowAsync(
                "Video",
                It.Is<VideoWindowContext>(ctx => ctx.NtscMonochromeTextLines == false && ctx.NtscDecoder == null && ctx.NtscCrispLoRes == null)),
            Times.Once);
    }

    /// <summary>
    /// Each of the eight screenshot option combinations matches the configured provider.
    /// </summary>
    /// <param name="decoder">The decoder argument.</param>
    /// <param name="text">The text argument.</param>
    /// <param name="lores">The lo-res argument.</param>
    [TestCase("filtered", "crisp", "crisp")]
    [TestCase("filtered", "crisp", "plain")]
    [TestCase("filtered", "color", "crisp")]
    [TestCase("filtered", "color", "plain")]
    [TestCase("4dot", "crisp", "crisp")]
    [TestCase("4dot", "crisp", "plain")]
    [TestCase("4dot", "color", "crisp")]
    [TestCase("4dot", "color", "plain")]
    public void Screenshot_NtscOptionCombinations_MatchProvider(string decoder, string text, string lores)
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        PowerOnAndPark(machine);
        FillMixedLoRes(machine);

        string path = Path.Join(Path.GetTempPath(), "bpe-ntsc-shot-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var command = new VideoCommand();
            CommandResult result = command.Execute(
                CreateContext(machine),
                ["screenshot", path, "composite", "ntsc", $"lores={lores}", $"decoder={decoder}", $"text={text}"]);
            byte[] written = File.ReadAllBytes(path);
            byte[] expected = EncodeProviderPng(
                machine,
                new NtscOptions
                {
                    Decoder = decoder == "4dot" ? NtscDecoder.FourDotWindow : NtscDecoder.FilteredYiq,
                    MonochromeTextLines = text == "crisp",
                    CrispLoRes = lores == "crisp",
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
    /// A screenshot with no NTSC options matches the default provider picture.
    /// </summary>
    [Test]
    public void Screenshot_WithoutNtscOptions_MatchesDefaultProvider()
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        PowerOnAndPark(machine);
        FillMixedLoRes(machine);

        string path = Path.Join(Path.GetTempPath(), "bpe-ntsc-default-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var command = new VideoCommand();
            CommandResult result = command.Execute(CreateContext(machine), ["screenshot", path]);
            Assert.That(result.Success, Is.True);
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(EncodeProviderPng(machine, new NtscOptions())));
        }
        finally
        {
            TryDelete(path);
        }
    }

    /// <summary>
    /// Unknown, repeated, malformed, misplaced, and non-NTSC screenshot options write no file.
    /// </summary>
    [Test]
    public void Screenshot_InvalidNtscOptions_WriteNoFile()
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        PowerOnAndPark(machine);
        FillMixedLoRes(machine);
        var command = new VideoCommand();
        var context = CreateContext(machine);

        string[][] cases =
        [
            ["screenshot", Placeholder, "decoder=fast"],
            ["screenshot", Placeholder, "decoder="],
            ["screenshot", Placeholder, "decoder=4dot", "decoder=filtered"],
            ["screenshot", Placeholder, "hue=1"],
            ["screenshot", Placeholder, "composite", "decoder=4dot", "ntsc"],
            ["screenshot", Placeholder, "composite", "greenscale", "decoder=4dot"],
            ["screenshot", Placeholder, "text=bright"],
            ["screenshot", Placeholder, "lores=soft"],
        ];

        Assert.Multiple(() =>
        {
            foreach (string[] args in cases)
            {
                string path = Path.Join(Path.GetTempPath(), "bpe-ntsc-error-" + Guid.NewGuid().ToString("N") + ".png");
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
            "decoder" => context.NtscDecoder == (value == "4dot" ? NtscDecoder.FourDotWindow : NtscDecoder.FilteredYiq)
                && context.NtscMonochromeTextLines is null
                && context.NtscCrispLoRes is null,
            "text" => context.NtscMonochromeTextLines == (value == "crisp")
                && context.NtscDecoder is null
                && context.NtscCrispLoRes is null,
            "lores" => context.NtscCrispLoRes == (value == "crisp")
                && context.NtscDecoder is null
                && context.NtscMonochromeTextLines is null,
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

    private static byte[] EncodeProviderPng(IMachine machine, NtscOptions options)
    {
        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        var composite = (IVideoSignalSource<ICompositeSignal>)output;
        Assert.That(composite.TryAcquireLatestFrame(new NtscFrameProvider(options), out VideoFrame frame), Is.True);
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
                ? Path.Join(Path.GetTempPath(), "bpe-video-ntsc-" + Guid.NewGuid().ToString("N"))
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