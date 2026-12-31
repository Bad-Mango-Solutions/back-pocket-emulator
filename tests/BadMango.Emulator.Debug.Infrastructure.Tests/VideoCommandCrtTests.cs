// <copyright file="VideoCommandCrtTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Rendering;
using BadMango.Emulator.Systems;

using Moq;

/// <summary>
/// REPL tests for CRT shader window settings.
/// </summary>
[TestFixture]
public sealed class VideoCommandCrtTests
{
    /// <summary>
    /// Each <c>video crt</c> command forwards only the named setting.
    /// </summary>
    /// <param name="args">The CRT command arguments.</param>
    /// <param name="expected">The expected forwarded context.</param>
    [TestCase(new[] { "preset", "off" }, "off")]
    [TestCase(new[] { "preset", "subtle" }, "subtle")]
    [TestCase(new[] { "preset", "classic" }, "classic")]
    [TestCase(new[] { "preset", "custom" }, "custom")]
    [TestCase(new[] { "glow", "45" }, "glow")]
    [TestCase(new[] { "curvature", "22" }, "curvature")]
    [TestCase(new[] { "mask", "35" }, "mask")]
    [TestCase(new[] { "maskstyle", "shadow" }, "shadow")]
    [TestCase(new[] { "mask-style", "grille" }, "grille")]
    public void Crt_SetsOnlyTheNamedOption(string[] args, string expected)
    {
        var windowManager = CreateWindowManager();
        using VideoReplMachine fixture = VideoReplMachine.Create();
        var command = new VideoCommand(windowManager.Object);
        string[] commandArgs = ["crt", .. args];
        CommandResult result = command.Execute(CreateContext(fixture.Machine), commandArgs);

        Assert.That(result.Success, Is.True, result.Message);
        windowManager.Verify(
            manager => manager.ShowWindowAsync(
                "Video",
                It.Is<VideoWindowContext>(ctx => MatchesPartial(ctx, expected))),
            Times.Once);
    }

    /// <summary>
    /// Integer 0..100 strengths map onto the forwarded percent fields.
    /// </summary>
    /// <param name="value">The CLI strength.</param>
    /// <param name="percent">The expected integer percent.</param>
    [TestCase("0", 0)]
    [TestCase("45", 45)]
    [TestCase("100", 100)]
    public void CrtGlow_MapsIntegerPercent(string value, int percent)
    {
        var windowManager = CreateWindowManager();
        using VideoReplMachine fixture = VideoReplMachine.Create();
        var command = new VideoCommand(windowManager.Object);
        CommandResult result = command.Execute(CreateContext(fixture.Machine), ["crt", "glow", value]);

        Assert.That(result.Success, Is.True, result.Message);
        windowManager.Verify(
            manager => manager.ShowWindowAsync(
                "Video",
                It.Is<VideoWindowContext>(ctx => ctx.CrtGlowPercent == percent && ctx.CrtPreset == null)),
            Times.Once);
        Assert.That(CrtShaderOptions.PercentToStrength(percent), Is.EqualTo(percent / 100f));
    }

    /// <summary>
    /// Non-integer, out-of-range, and unknown CRT values return errors.
    /// </summary>
    [Test]
    public void Crt_InvalidValuesAndHeadless_ReturnErrors()
    {
        var windowManager = CreateWindowManager();
        using VideoReplMachine fixture = VideoReplMachine.Create();
        var withWindow = new VideoCommand(windowManager.Object);
        var headless = new VideoCommand();
        var context = CreateContext(fixture.Machine);

        CommandResult decimalGlow = withWindow.Execute(context, ["crt", "glow", "45.5"]);
        CommandResult negativeGlow = withWindow.Execute(context, ["crt", "glow", "-1"]);
        CommandResult overflowGlow = withWindow.Execute(context, ["crt", "mask", "101"]);
        CommandResult textGlow = withWindow.Execute(context, ["crt", "curvature", "high"]);
        CommandResult badPreset = withWindow.Execute(context, ["crt", "preset", "warm"]);
        CommandResult badStyle = withWindow.Execute(context, ["crt", "maskstyle", "dot"]);
        CommandResult missing = withWindow.Execute(context, ["crt", "glow"]);
        CommandResult headlessClassic = headless.Execute(context, ["crt", "preset", "classic"]);

        Assert.Multiple(() =>
        {
            Assert.That(decimalGlow.Success, Is.False);
            Assert.That(decimalGlow.Message, Does.Contain("integer"));
            Assert.That(negativeGlow.Success, Is.False);
            Assert.That(negativeGlow.Message, Does.Contain("0"));
            Assert.That(overflowGlow.Success, Is.False);
            Assert.That(textGlow.Success, Is.False);
            Assert.That(badPreset.Success, Is.False);
            Assert.That(badStyle.Success, Is.False);
            Assert.That(missing.Success, Is.False);
            Assert.That(headlessClassic.Success, Is.False);
            Assert.That(headlessClassic.Message, Does.Contain("headless"));
            Assert.That(headless.Execute(context, ["crt", "glow", "20"]).Message, Does.Contain("headless"));
        });
        windowManager.Verify(
            manager => manager.ShowWindowAsync(It.IsAny<string>(), It.IsAny<object?>()),
            Times.Never);
    }

    /// <summary>
    /// <c>video</c> with no arguments reports the open window's CRT preset and integer strengths.
    /// </summary>
    [Test]
    public void VideoStatus_ReportsOpenWindowCrtSettings()
    {
        var windowManager = CreateWindowManager();
        windowManager.Setup(manager => manager.IsWindowOpen("Video")).Returns(true);
        CrtShaderOptions classic = CrtShaderOptions.Classic;
        windowManager.Setup(manager => manager.TryGetVideoShaderOptions(out classic)).Returns(true);
        using VideoReplMachine fixture = VideoReplMachine.Create();
        var writer = new StringWriter();
        var command = new VideoCommand(windowManager.Object);
        CommandResult result = command.Execute(CreateContext(fixture.Machine, writer), []);
        string output = writer.ToString();

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(output, Does.Contain("Video window: open"));
            Assert.That(output, Does.Contain("CRT preset: classic"));
            Assert.That(output, Does.Contain("CRT glow: 45"));
            Assert.That(output, Does.Contain("CRT curvature: 22"));
            Assert.That(output, Does.Contain("CRT mask: 35"));
            Assert.That(output, Does.Contain("CRT mask style: grille"));
            Assert.That(output, Does.Not.Contain("0.45"));
        });
    }

    /// <summary>
    /// With no window open, a CRT command still opens one with that setting.
    /// </summary>
    [Test]
    public void Crt_WithNoWindowOpen_OpensWindowWithSetting()
    {
        var windowManager = CreateWindowManager();
        windowManager.Setup(manager => manager.IsWindowOpen("Video")).Returns(false);
        using VideoReplMachine fixture = VideoReplMachine.Create();
        var command = new VideoCommand(windowManager.Object);
        CommandResult result = command.Execute(CreateContext(fixture.Machine), ["crt", "preset", "subtle"]);

        Assert.That(result.Success, Is.True, result.Message);
        windowManager.Verify(
            manager => manager.ShowWindowAsync(
                "Video",
                It.Is<VideoWindowContext>(ctx => ctx.CrtPreset == CrtShaderPreset.Subtle && ctx.CrtGlowPercent == null)),
            Times.Once);
    }

    private static bool MatchesPartial(VideoWindowContext context, string expected) =>
        expected switch
        {
            "off" => context.CrtPreset == CrtShaderPreset.Off && context.CrtGlowPercent is null,
            "subtle" => context.CrtPreset == CrtShaderPreset.Subtle && context.CrtMaskPercent is null,
            "classic" => context.CrtPreset == CrtShaderPreset.Classic && context.CrtMaskStyle is null,
            "custom" => context.CrtPreset == CrtShaderPreset.Custom && context.CrtGlowPercent is null,
            "glow" => context.CrtGlowPercent == 45 && context.CrtPreset is null,
            "curvature" => context.CrtCurvaturePercent == 22 && context.CrtGlowPercent is null,
            "mask" => context.CrtMaskPercent == 35 && context.CrtCurvaturePercent is null,
            "shadow" => context.CrtMaskStyle == CrtMaskStyle.ShadowMask && context.CrtPreset is null,
            "grille" => context.CrtMaskStyle == CrtMaskStyle.ApertureGrille && context.CrtMaskPercent is null,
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
                ? Path.Join(Path.GetTempPath(), "bpe-video-crt-" + Guid.NewGuid().ToString("N"))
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