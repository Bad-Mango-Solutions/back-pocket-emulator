// <copyright file="VideoProfileDefaultsParserTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using System.Text.Json;

using BadMango.Emulator.Core.Configuration;

/// <summary>
/// §14.25 profile defaults: parse, default, and validate <c>defaultOutput</c> and <c>defaultMonitor</c>.
/// </summary>
[TestFixture]
public sealed class VideoProfileDefaultsParserTests
{
    /// <summary>
    /// A video device with no config, or with the keys omitted, resolves to composite and ntsc.
    /// </summary>
    [Test]
    public void MissingKeys_ResolveToCompositeNtsc()
    {
        VideoProfileDefaults noConfig = VideoProfileDefaultsParser.Resolve(ProfileWithVideo(config: null));
        VideoProfileDefaults emptyConfig = VideoProfileDefaultsParser.Resolve(ProfileWithVideo("{}"));
        VideoProfileDefaults presetOnly = VideoProfileDefaultsParser.Resolve(
            ProfileWithVideo("""{"preset":"enhanced"}"""));

        Assert.Multiple(() =>
        {
            Assert.That(noConfig, Is.EqualTo(new VideoProfileDefaults("composite", "ntsc")));
            Assert.That(emptyConfig, Is.EqualTo(new VideoProfileDefaults("composite", "ntsc")));
            Assert.That(presetOnly, Is.EqualTo(new VideoProfileDefaults("composite", "ntsc")));
        });
    }

    /// <summary>
    /// Compatible pairs parse, including every composite monitor and rgb with rgb.
    /// </summary>
    /// <param name="config">The video device config object.</param>
    /// <param name="output">The expected default output.</param>
    /// <param name="monitor">The expected default monitor.</param>
    [TestCase("""{"defaultMonitor":"ntsc"}""", "composite", "ntsc")]
    [TestCase("""{"defaultMonitor":"greyscale"}""", "composite", "greyscale")]
    [TestCase("""{"defaultMonitor":"greenscale"}""", "composite", "greenscale")]
    [TestCase("""{"defaultMonitor":"amberscale"}""", "composite", "amberscale")]
    [TestCase("""{"defaultOutput":"composite","defaultMonitor":"ntsc"}""", "composite", "ntsc")]
    public void CompatiblePairs_Parse(string config, string output, string monitor)
    {
        VideoProfileDefaults defaults = VideoProfileDefaultsParser.Resolve(ProfileWithVideo(config));
        Assert.That(defaults, Is.EqualTo(new VideoProfileDefaults(output, monitor)));
    }

    /// <summary>
    /// <c>defaultOutput: rgb</c> resolves when the profile enables the RGB card.
    /// </summary>
    /// <param name="config">The video device config object.</param>
    [TestCase("""{"defaultOutput":"rgb"}""")]
    [TestCase("""{"defaultOutput":"rgb","defaultMonitor":"rgb"}""")]
    public void DefaultOutputRgb_WithRgbCard_ResolvesRgbRgb(string config)
    {
        VideoProfileDefaults defaults = VideoProfileDefaultsParser.Resolve(ProfileWithVideoAndRgbCard(config));
        Assert.That(defaults, Is.EqualTo(new VideoProfileDefaults("rgb", "rgb")));
    }

    /// <summary>
    /// <c>defaultOutput: rgb</c> without an enabled RGB card is a validation error.
    /// </summary>
    [Test]
    public void DefaultOutputRgb_WithoutRgbCard_Throws()
    {
        InvalidOperationException? error = Assert.Throws<InvalidOperationException>(
            () => VideoProfileDefaultsParser.Resolve(ProfileWithVideo("""{"defaultOutput":"rgb"}""")));
        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain("defaultOutput"));
            Assert.That(error.Message, Does.Contain("rgb"));
            Assert.That(error.Message, Does.Contain("rgb-card"));
        });
    }

    /// <summary>
    /// A leftover <c>colorMode</c> is ignored at run time, including when the new keys are absent.
    /// </summary>
    [Test]
    public void LeftoverColorMode_IsIgnored()
    {
        VideoProfileDefaults defaults = VideoProfileDefaultsParser.Resolve(
            ProfileWithVideo("""{"preset":"enhanced","colorMode":"ntsc"}"""));
        Assert.That(defaults, Is.EqualTo(new VideoProfileDefaults("composite", "ntsc")));
    }

    /// <summary>
    /// A profile with no enabled video device resolves to no defaults.
    /// </summary>
    [Test]
    public void NoEnabledVideo_ReturnsNull()
    {
        Assert.Multiple(() =>
        {
            Assert.That(VideoProfileDefaultsParser.TryResolve(ProfileWithoutVideo()), Is.Null);
            Assert.That(
                VideoProfileDefaultsParser.TryResolve(ProfileWithVideo("{}", enabled: false)),
                Is.Null);
        });
    }

    /// <summary>
    /// The first enabled video entry wins. A disabled video entry is skipped.
    /// </summary>
    [Test]
    public void FirstEnabledVideo_IsUsed()
    {
        MachineProfile profile = new()
        {
            Name = "two-video",
            Cpu = new CpuProfileSection { Type = "65C02" },
            Memory = new MemoryProfileSection(),
            Devices = new DevicesProfile
            {
                Motherboard =
                [
                    VideoEntry("""{"defaultMonitor":"greyscale"}""", enabled: false),
                    VideoEntry("""{"defaultMonitor":"amberscale"}""", enabled: true),
                    VideoEntry("""{"defaultMonitor":"ntsc"}""", enabled: true),
                ],
            },
        };

        Assert.That(
            VideoProfileDefaultsParser.Resolve(profile),
            Is.EqualTo(new VideoProfileDefaults("composite", "amberscale")));
    }

    /// <summary>
    /// An incompatible pair is a validation error.
    /// </summary>
    /// <param name="config">The video device config object.</param>
    /// <param name="monitor">The incompatible monitor named in the error.</param>
    [TestCase("""{"defaultMonitor":"rgb"}""", "rgb")]
    [TestCase("""{"defaultOutput":"composite","defaultMonitor":"rgb"}""", "rgb")]
    [TestCase("""{"defaultOutput":"rgb","defaultMonitor":"ntsc"}""", "ntsc")]
    [TestCase("""{"defaultOutput":"rgb","defaultMonitor":"greyscale"}""", "greyscale")]
    public void IncompatiblePair_Throws(string config, string monitor)
    {
        bool rgbOutput = config.Contains("defaultOutput", StringComparison.Ordinal)
            && config.Contains("\"rgb\"", StringComparison.Ordinal);
        MachineProfile profile = rgbOutput
            ? ProfileWithVideoAndRgbCard(config)
            : ProfileWithVideo(config);
        InvalidOperationException? error = Assert.Throws<InvalidOperationException>(
            () => VideoProfileDefaultsParser.Resolve(profile));
        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain("defaultMonitor"));
            Assert.That(error.Message, Does.Contain(monitor));
            Assert.That(error.Message, Does.Contain("defaultOutput"));
        });
    }

    /// <summary>
    /// Unknown ids, unknown outputs, and wrong-case values fail and name the key and value.
    /// </summary>
    /// <param name="config">The video device config object.</param>
    /// <param name="key">The key named in the error.</param>
    /// <param name="value">The bad value named in the error.</param>
    [TestCase("""{"defaultMonitor":"sepia"}""", "defaultMonitor", "sepia")]
    [TestCase("""{"defaultMonitor":"NTSC"}""", "defaultMonitor", "NTSC")]
    [TestCase("""{"defaultOutput":"hdmi"}""", "defaultOutput", "hdmi")]
    [TestCase("""{"defaultOutput":"COMPOSITE"}""", "defaultOutput", "COMPOSITE")]
    [TestCase("""{"defaultOutput":"RGB"}""", "defaultOutput", "RGB")]
    public void UnknownOrWrongCase_Throws(string config, string key, string value)
    {
        InvalidOperationException? error = Assert.Throws<InvalidOperationException>(
            () => VideoProfileDefaultsParser.Resolve(ProfileWithVideo(config)));
        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain(key));
            Assert.That(error.Message, Does.Contain(value));
        });
    }

    /// <summary>
    /// A present key whose value is not a string, including null, is a validation error.
    /// </summary>
    /// <param name="config">The video device config object.</param>
    /// <param name="key">The key named in the error.</param>
    [TestCase("""{"defaultMonitor":null}""", "defaultMonitor")]
    [TestCase("""{"defaultMonitor":1}""", "defaultMonitor")]
    [TestCase("""{"defaultMonitor":true}""", "defaultMonitor")]
    [TestCase("""{"defaultOutput":null}""", "defaultOutput")]
    [TestCase("""{"defaultOutput":["composite"]}""", "defaultOutput")]
    [TestCase("""{"defaultOutput":{}}""", "defaultOutput")]
    public void NonStringValue_Throws(string config, string key)
    {
        InvalidOperationException? error = Assert.Throws<InvalidOperationException>(
            () => VideoProfileDefaultsParser.Resolve(ProfileWithVideo(config)));
        Assert.That(error!.Message, Does.Contain(key));
    }

    private static MachineProfile ProfileWithVideo(string? config, bool enabled = true)
    {
        return new MachineProfile
        {
            Name = "video-defaults",
            Cpu = new CpuProfileSection { Type = "65C02" },
            Memory = new MemoryProfileSection(),
            Devices = new DevicesProfile
            {
                Motherboard = [VideoEntry(config, enabled)],
            },
        };
    }

    private static MachineProfile ProfileWithVideoAndRgbCard(string? config)
    {
        return new MachineProfile
        {
            Name = "video-defaults-rgb",
            Cpu = new CpuProfileSection { Type = "65C02" },
            Memory = new MemoryProfileSection(),
            Devices = new DevicesProfile
            {
                Motherboard =
                [
                    VideoEntry(config, enabled: true),
                    new MotherboardDeviceEntry
                    {
                        Type = "rgb-card",
                        Enabled = true,
                    },
                ],
            },
        };
    }

    private static MachineProfile ProfileWithoutVideo()
    {
        return new MachineProfile
        {
            Name = "no-video",
            Cpu = new CpuProfileSection { Type = "65C02" },
            Memory = new MemoryProfileSection(),
            Devices = new DevicesProfile
            {
                Motherboard =
                [
                    new MotherboardDeviceEntry
                    {
                        Type = "keyboard",
                        Enabled = true,
                    },
                ],
            },
        };
    }

    private static MotherboardDeviceEntry VideoEntry(string? config, bool enabled)
    {
        return new MotherboardDeviceEntry
        {
            Type = "video",
            Enabled = enabled,
            Config = CloneConfig(config),
        };
    }

    private static JsonElement? CloneConfig(string? config)
    {
        if (config is null)
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(config);
        return document.RootElement.Clone();
    }
}