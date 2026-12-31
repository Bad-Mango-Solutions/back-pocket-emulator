// <copyright file="VideoCommandSurfaceTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using System.Buffers.Binary;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Systems;

using Moq;

/// <summary>
/// REPL tests for display-surface window settings and screenshot dials.
/// </summary>
[TestFixture]
public sealed class VideoCommandSurfaceTests
{
    private const ushort LoopAddress = 0x0300;
    private const byte JmpAbsolute = 0x4C;
    private const ushort GraphicsSwitch = 0xC050;
    private const ushort HiResSwitch = 0xC057;
    private const ushort TextPage1 = 0x0400;
    private const ushort TextPage1Last = 0x07FF;

    /// <summary>
    /// Each <c>video surface</c> command forwards only the named setting.
    /// </summary>
    /// <param name="args">The surface command arguments.</param>
    /// <param name="expected">The expected forwarded context.</param>
    [TestCase(new[] { "crt" }, "crt")]
    [TestCase(new[] { "lcd" }, "lcd")]
    [TestCase(new[] { "gaps", "on" }, "gaps")]
    [TestCase(new[] { "soften", "off" }, "soften")]
    [TestCase(new[] { "brightness", "25" }, "brightness")]
    [TestCase(new[] { "contrast", "75" }, "contrast")]
    [TestCase(new[] { "sharpness", "80" }, "sharpness")]
    [TestCase(new[] { "saturation", "20" }, "saturation")]
    [TestCase(new[] { "tint", "-15" }, "tint")]
    [TestCase(new[] { "gamma", "40" }, "gamma")]
    [TestCase(new[] { "temperature", "30" }, "temperature")]
    public void Surface_SetsOnlyTheNamedOption(string[] args, string expected)
    {
        var windowManager = CreateWindowManager();
        using VideoReplMachine fixture = VideoReplMachine.Create();
        var command = new VideoCommand(windowManager.Object);
        string[] commandArgs = ["surface", .. args];
        CommandResult result = command.Execute(CreateContext(fixture.Machine), commandArgs);

        Assert.That(result.Success, Is.True, result.Message);
        windowManager.Verify(
            manager => manager.ShowWindowAsync(
                "Video",
                It.Is<VideoWindowContext>(ctx => MatchesPartial(ctx, expected))),
            Times.Once);
    }

    /// <summary>
    /// Invalid surface values and headless mode return errors.
    /// </summary>
    [Test]
    public void Surface_InvalidValuesAndHeadless_ReturnErrors()
    {
        var windowManager = CreateWindowManager();
        using VideoReplMachine fixture = VideoReplMachine.Create();
        var withWindow = new VideoCommand(windowManager.Object);
        var headless = new VideoCommand();
        var context = CreateContext(fixture.Machine);

        Assert.Multiple(() =>
        {
            Assert.That(withWindow.Execute(context, ["surface"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["surface", "plasma"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["surface", "gaps", "maybe"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["surface", "brightness", "101"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["surface", "brightness", "25.5"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["surface", "brightness", "NaN"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["surface", "contrast", "101"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["surface", "sharpness", "101"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["surface", "saturation", "25.5"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["surface", "tint", "101"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["surface", "tint", "-101"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["surface", "gamma", "-1"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["surface", "temperature", "101"]).Success, Is.False);
            Assert.That(withWindow.Execute(context, ["surface", "temperature", "-101"]).Success, Is.False);
            Assert.That(headless.Execute(context, ["surface", "lcd"]).Message, Does.Contain("headless"));
        });
        windowManager.Verify(
            manager => manager.ShowWindowAsync(It.IsAny<string>(), It.IsAny<object?>()),
            Times.Never);
    }

    /// <summary>
    /// Each screenshot picture dial changes the presented pixels.
    /// </summary>
    /// <param name="option">The screenshot dial assignment.</param>
    [TestCase("brightness=25")]
    [TestCase("contrast=25")]
    [TestCase("sharpness=80")]
    [TestCase("saturation=0")]
    [TestCase("color=0")]
    [TestCase("tint=-40")]
    [TestCase("gamma=25")]
    [TestCase("temperature=40")]
    public void Screenshot_SurfaceDial_ChangesPixels(string option)
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        PowerOnAndPark(machine);
        FillHiRes(machine);

        string baseline = Path.Join(Path.GetTempPath(), "bpe-video-surface-base-" + Guid.NewGuid().ToString("N") + ".png");
        string adjusted = Path.Join(Path.GetTempPath(), "bpe-video-surface-adj-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var command = new VideoCommand();
            var context = CreateContext(machine);
            CommandResult first = command.Execute(context, ["screenshot", baseline]);
            CommandResult second = command.Execute(context, ["screenshot", adjusted, option]);

            Assert.Multiple(() =>
            {
                Assert.That(first.Success, Is.True, first.Message);
                Assert.That(second.Success, Is.True, second.Message);
                Assert.That(File.ReadAllBytes(baseline), Is.Not.EqualTo(File.ReadAllBytes(adjusted)));
                Assert.That(BinaryPrimitives.ReadInt32BigEndian(File.ReadAllBytes(adjusted).AsSpan(20, 4)), Is.EqualTo(384));
            });
        }
        finally
        {
            TryDelete(baseline);
            TryDelete(adjusted);
        }
    }

    /// <summary>
    /// Invalid screenshot dials and repeated options fail without writing a usable capture.
    /// </summary>
    [Test]
    public void Screenshot_InvalidDialsAndRepeats_ReturnErrors()
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        PowerOnAndPark(machine);
        FillHiRes(machine);

        string path = Path.Join(Path.GetTempPath(), "bpe-video-surface-bad-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var command = new VideoCommand();
            var context = CreateContext(machine);

            Assert.Multiple(() =>
            {
                Assert.That(command.Execute(context, ["screenshot", path, "brightness=101"]).Success, Is.False);
                Assert.That(command.Execute(context, ["screenshot", path, "brightness=25.5"]).Success, Is.False);
                Assert.That(command.Execute(context, ["screenshot", path, "sharpness=101"]).Success, Is.False);
                Assert.That(command.Execute(context, ["screenshot", path, "saturation=-1"]).Success, Is.False);
                Assert.That(command.Execute(context, ["screenshot", path, "tint=101"]).Success, Is.False);
                Assert.That(command.Execute(context, ["screenshot", path, "tint=-101"]).Success, Is.False);
                Assert.That(command.Execute(context, ["screenshot", path, "gamma=-1"]).Success, Is.False);
                Assert.That(command.Execute(context, ["screenshot", path, "temperature=101"]).Success, Is.False);
                Assert.That(command.Execute(context, ["screenshot", path, "surface=lcd", "surface=crt"]).Success, Is.False);
                Assert.That(command.Execute(context, ["screenshot", path, "sharpness=80", "sharpness=20"]).Success, Is.False);
                Assert.That(command.Execute(context, ["screenshot", path, "tint=-15", "tint=15"]).Success, Is.False);
                Assert.That(command.Execute(context, ["screenshot", path, "color=0", "saturation=0"]).Success, Is.False);
                Assert.That(File.Exists(path), Is.False);
            });
        }
        finally
        {
            TryDelete(path);
        }
    }

    /// <summary>
    /// Direct screenshots ignore picture dials and keep the true-resolution pass-through.
    /// </summary>
    [Test]
    public void Screenshot_DirectSurface_IgnoresPictureDials()
    {
        using VideoReplMachine fixture = VideoReplMachine.Create();
        IMachine machine = fixture.Machine;
        PowerOnAndPark(machine);
        FillHiRes(machine);

        string baseline = Path.Join(Path.GetTempPath(), "bpe-video-surface-direct-" + Guid.NewGuid().ToString("N") + ".png");
        string adjusted = Path.Join(Path.GetTempPath(), "bpe-video-surface-direct-adj-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var command = new VideoCommand();
            var context = CreateContext(machine);
            CommandResult first = command.Execute(context, ["screenshot", baseline, "surface=direct"]);
            CommandResult second = command.Execute(
                context,
                ["screenshot", adjusted, "surface=direct", "brightness=25", "tint=-40", "gamma=25"]);

            Assert.Multiple(() =>
            {
                Assert.That(first.Success, Is.True, first.Message);
                Assert.That(second.Success, Is.True, second.Message);
                Assert.That(File.ReadAllBytes(baseline), Is.EqualTo(File.ReadAllBytes(adjusted)));
                Assert.That(BinaryPrimitives.ReadInt32BigEndian(File.ReadAllBytes(adjusted).AsSpan(20, 4)), Is.EqualTo(192));
            });
        }
        finally
        {
            TryDelete(baseline);
            TryDelete(adjusted);
        }
    }

    /// <summary>
    /// Bare <c>video</c> reports the open window's integer surface dials.
    /// </summary>
    [Test]
    public void VideoStatus_ReportsOpenWindowSurfaceDials()
    {
        var windowManager = CreateWindowManager();
        windowManager.Setup(manager => manager.IsWindowOpen("Video")).Returns(true);
        DisplaySurfaceOptions options = DisplaySurfaceOptions.DefaultCrt with
        {
            Brightness = DisplaySurfaceOptions.PercentToScale(25),
            Contrast = DisplaySurfaceOptions.PercentToScale(75),
            Sharpness = DisplaySurfaceOptions.PercentToScale(80),
            Saturation = DisplaySurfaceOptions.PercentToScale(20),
            Tint = DisplaySurfaceOptions.SignedPercentToUnit(-15),
            Gamma = DisplaySurfaceOptions.PercentToGamma(40),
            ColorTemperature = DisplaySurfaceOptions.SignedPercentToUnit(30),
        };
        windowManager.Setup(manager => manager.TryGetVideoSurfaceOptions(out options)).Returns(true);
        using VideoReplMachine fixture = VideoReplMachine.Create();
        var writer = new StringWriter();
        var command = new VideoCommand(windowManager.Object);
        CommandResult result = command.Execute(CreateContext(fixture.Machine, writer), []);
        string output = writer.ToString();

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(output, Does.Contain("Surface: crt"));
            Assert.That(output, Does.Contain("Surface brightness: 25"));
            Assert.That(output, Does.Contain("Surface contrast: 75"));
            Assert.That(output, Does.Contain("Surface sharpness: 80"));
            Assert.That(output, Does.Contain("Surface saturation: 20"));
            Assert.That(output, Does.Contain("Surface tint: -15"));
            Assert.That(output, Does.Contain("Surface gamma: 40"));
            Assert.That(output, Does.Contain("Surface temperature: 30"));
            Assert.That(output, Does.Not.Contain("0.5"));
        });
    }

    private static bool MatchesPartial(VideoWindowContext context, string expected) =>
        expected switch
        {
            "crt" => context.SurfaceKind == DisplaySurfaceKind.Crt && context.SurfaceScanlineGaps is null,
            "lcd" => context.SurfaceKind == DisplaySurfaceKind.LcdLed && context.SurfaceBrightnessPercent is null,
            "gaps" => context.SurfaceScanlineGaps == true && context.SurfaceKind is null,
            "soften" => context.SurfacePhosphorSoftening == false && context.SurfaceKind is null,
            "brightness" => context.SurfaceBrightnessPercent == 25 && context.SurfaceContrastPercent is null,
            "contrast" => context.SurfaceContrastPercent == 75 && context.SurfaceBrightnessPercent is null,
            "sharpness" => context.SurfaceSharpnessPercent == 80 && context.SurfaceBrightnessPercent is null,
            "saturation" => context.SurfaceSaturationPercent == 20 && context.SurfaceTintPercent is null,
            "tint" => context.SurfaceTintPercent == -15 && context.SurfaceGammaPercent is null,
            "gamma" => context.SurfaceGammaPercent == 40 && context.SurfaceColorTemperaturePercent is null,
            "temperature" => context.SurfaceColorTemperaturePercent == 30 && context.SurfaceGammaPercent is null,
            _ => false,
        };

    private static Mock<IDebugWindowManager> CreateWindowManager()
    {
        var windowManager = new Mock<IDebugWindowManager>();
        windowManager.Setup(manager => manager.ShowWindowAsync(It.IsAny<string>(), It.IsAny<object?>())).ReturnsAsync(true);
        return windowManager;
    }

    private static DebugContext CreateContext(IMachine machine, StringWriter? writer = null)
    {
        writer ??= new StringWriter();
        var context = new DebugContext(new CommandDispatcher(), writer, new StringWriter());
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

    private static void FillHiRes(IMachine machine)
    {
        for (ushort address = TextPage1; address <= TextPage1Last; address++)
        {
            Write(machine, address, (byte)(0x10 + (address & 0x0F)));
        }

        Write(machine, GraphicsSwitch, 0);
        Write(machine, HiResSwitch, 0);
        machine.GetComponents<IVideoOutput>().Single().RequestFrame();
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

        public static VideoReplMachine Create()
        {
            string profilesDirectory = Path.Join(LocateRepositoryRoot(), "profiles");
            string profilePath = Path.Join(profilesDirectory, "pocket2e-a2.json");
            var loader = new MachineProfileLoader(profilesDirectory);
            MachineProfile profile = loader.LoadProfileFromFile(profilePath);
            bool needsLibrary = profile.Memory?.RomImages?.Any(static rom =>
                rom.Source.StartsWith("library://", StringComparison.OrdinalIgnoreCase)) == true;
            string? libraryRoot = needsLibrary
                ? Path.Join(Path.GetTempPath(), "bpe-video-surface-" + Guid.NewGuid().ToString("N"))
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