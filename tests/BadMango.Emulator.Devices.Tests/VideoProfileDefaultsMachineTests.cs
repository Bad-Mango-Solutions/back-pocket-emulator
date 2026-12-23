// <copyright file="VideoProfileDefaultsMachineTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Text.Json.Nodes;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

/// <summary>
/// Machine registration of <see cref="VideoProfileDefaults"/> from shipped and mutated profiles.
/// </summary>
[TestFixture]
public sealed class VideoProfileDefaultsMachineTests
{
    private const int BlockSize = 512;
    private const int DefaultRamUnitBlocks = 2048;
    private const long DiskIiSectorImageSize = 35L * 16 * 256;

    private static readonly string[] NtscProfiles =
    [
        "pocket2e.json",
        "pocket2e-a2.json",
        "pocket2e-a2-enh.json",
        "pocket2e-devices.json",
        "pocket2e-a2-enh-disk.json",
        "pocket2e-a2-enh-hd.json",
        "pocket2e-a2-enh-scsi.json",
    ];

    /// <summary>
    /// The seven profiles that set <c>defaultMonitor</c> load with composite and ntsc.
    /// </summary>
    /// <param name="profileFileName">A shipped profile that names the ntsc monitor.</param>
    [TestCaseSource(nameof(NtscProfiles))]
    public void ShippedNtscProfile_RegistersCompositeNtsc(string profileFileName)
    {
        using ShippedMachine fixture = ShippedMachine.Create(profileFileName);
        Assert.That(
            fixture.Machine.GetComponent<VideoProfileDefaults>(),
            Is.EqualTo(new VideoProfileDefaults("composite", "ntsc")));
    }

    /// <summary>
    /// <c>pocket2e-lite</c> has a video device with no config and resolves to the defaults.
    /// </summary>
    [Test]
    public void Pocket2eLite_WithoutVideoConfig_RegistersCompositeNtsc()
    {
        using ShippedMachine fixture = ShippedMachine.Create("pocket2e-lite.json");
        Assert.That(
            fixture.Machine.GetComponent<VideoProfileDefaults>(),
            Is.EqualTo(new VideoProfileDefaults("composite", "ntsc")));
    }

    /// <summary>
    /// A leftover runtime <c>colorMode</c> is ignored and the machine still builds.
    /// </summary>
    [Test]
    public void LeftoverColorMode_IsIgnoredAtRuntime()
    {
        using ShippedMachine fixture = ShippedMachine.CreateMutated(
            "pocket2e-a2.json",
            """{"preset":"enhanced","colorMode":"ntsc"}""");
        Assert.That(
            fixture.Machine.GetComponent<VideoProfileDefaults>(),
            Is.EqualTo(new VideoProfileDefaults("composite", "ntsc")));
    }

    /// <summary>
    /// <c>defaultOutput: rgb</c> with the monitor absent resolves to rgb and rgb when the
    /// profile enables the RGB card.
    /// </summary>
    [Test]
    public void DefaultOutputRgb_WithoutMonitor_RegistersRgbRgb()
    {
        using ShippedMachine fixture = ShippedMachine.CreateMutated(
            "pocket2e-a2.json",
            """{"preset":"enhanced","defaultOutput":"rgb"}""",
            addRgbCard: true);
        Assert.That(
            fixture.Machine.GetComponent<VideoProfileDefaults>(),
            Is.EqualTo(new VideoProfileDefaults("rgb", "rgb")));
        Assert.That(fixture.Machine.GetComponent<IRgbCardDevice>(), Is.Not.Null);
    }

    /// <summary>
    /// <c>defaultOutput: rgb</c> without the RGB card fails machine creation.
    /// </summary>
    [Test]
    public void DefaultOutputRgb_WithoutRgbCard_FailsMachineCreation()
    {
        InvalidOperationException? error = Assert.Throws<InvalidOperationException>(
            () => ShippedMachine.CreateMutated(
                "pocket2e-a2.json",
                """{"preset":"enhanced","defaultOutput":"rgb"}"""));
        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain("defaultOutput"));
            Assert.That(error.Message, Does.Contain("rgb-card"));
        });
    }

    /// <summary>
    /// A profile without an <c>rgb-card</c> entry has no RGB card.
    /// </summary>
    [Test]
    public void ProfileWithoutRgbCard_HasNoCard()
    {
        using ShippedMachine fixture = ShippedMachine.Create("pocket2e-a2.json");
        Assert.That(fixture.Machine.GetComponent<IRgbCardDevice>(), Is.Null);
    }

    /// <summary>
    /// An invalid default fails machine creation with <see cref="InvalidOperationException"/>.
    /// </summary>
    /// <param name="config">The replacement video config object.</param>
    /// <param name="key">The key named in the error.</param>
    /// <param name="value">The bad value named in the error.</param>
    /// <param name="addRgbCard">Whether to add an enabled <c>rgb-card</c> entry.</param>
    [TestCase("""{"defaultMonitor":"rgb"}""", "defaultMonitor", "rgb", false)]
    [TestCase("""{"defaultOutput":"rgb","defaultMonitor":"ntsc"}""", "defaultMonitor", "ntsc", true)]
    [TestCase("""{"defaultMonitor":"NTSC"}""", "defaultMonitor", "NTSC", false)]
    [TestCase("""{"defaultOutput":"hdmi"}""", "defaultOutput", "hdmi", false)]
    [TestCase("""{"defaultMonitor":null}""", "defaultMonitor", "null", false)]
    public void InvalidVideoDefaults_FailMachineCreation(string config, string key, string value, bool addRgbCard)
    {
        InvalidOperationException? error = Assert.Throws<InvalidOperationException>(
            () => ShippedMachine.CreateMutated("pocket2e-a2.json", config, addRgbCard));
        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain(key));
            Assert.That(error.Message, Does.Contain(value));
        });
    }

    /// <summary>
    /// Builds a shipped profile with blank library ROMs when the profile needs them.
    /// </summary>
    private sealed class ShippedMachine : IDisposable
    {
        private readonly string? libraryRoot;

        private ShippedMachine(IMachine machine, string? libraryRoot)
        {
            Machine = machine;
            this.libraryRoot = libraryRoot;
        }

        public IMachine Machine { get; }

        public static ShippedMachine Create(string profileFileName) =>
            CreateFromPath(profileFileName, mutatedConfig: null, addRgbCard: false);

        public static ShippedMachine CreateMutated(
            string profileFileName,
            string videoConfigJson,
            bool addRgbCard = false) =>
            CreateFromPath(profileFileName, videoConfigJson, addRgbCard);

        public void Dispose()
        {
            Machine.Dispose();
            if (libraryRoot is not null && Directory.Exists(libraryRoot))
            {
                Directory.Delete(libraryRoot, recursive: true);
            }
        }

        private static ShippedMachine CreateFromPath(
            string profileFileName,
            string? mutatedConfig,
            bool addRgbCard)
        {
            string profilesDirectory = Path.Join(LocateRepositoryRoot(), "profiles");
            string profilePath = Path.Join(profilesDirectory, profileFileName);
            string loadPath = mutatedConfig is null && !addRgbCard
                ? profilePath
                : WriteMutatedProfile(profilePath, mutatedConfig, addRgbCard);
            try
            {
                var loader = new MachineProfileLoader(profilesDirectory);
                MachineProfile profile = loader.LoadProfileFromFile(loadPath);
                bool needsLibrary = profile.Memory?.RomImages?.Any(static rom =>
                    rom.Source.StartsWith("library://", StringComparison.OrdinalIgnoreCase)) == true;
                string? libraryRoot = needsLibrary
                    ? Path.Join(Path.GetTempPath(), "bpe-video-defaults-" + Guid.NewGuid().ToString("N"))
                    : null;
                if (libraryRoot is not null)
                {
                    Directory.CreateDirectory(libraryRoot);
                }

                var resolver = new ProfilePathResolver(libraryRoot, profilePath);
                if (libraryRoot is not null)
                {
                    WriteBlankLibraryRoms(profile, resolver);
                    WriteSyntheticLibraryImages(profile, resolver);
                }

                IMachine? machine = null;
                try
                {
                    machine = MachineFactory.CreateMachine(profile, resolver);
                    return new ShippedMachine(machine, libraryRoot);
                }
                finally
                {
                    if (machine is null && libraryRoot is not null && Directory.Exists(libraryRoot))
                    {
                        Directory.Delete(libraryRoot, recursive: true);
                    }
                }
            }
            finally
            {
                if (mutatedConfig is not null && File.Exists(loadPath))
                {
                    File.Delete(loadPath);
                }
            }
        }

        private static string WriteMutatedProfile(string profilePath, string? videoConfigJson, bool addRgbCard)
        {
            JsonNode root = JsonNode.Parse(File.ReadAllText(profilePath))
                ?? throw new InvalidOperationException($"Profile '{profilePath}' is empty.");
            JsonArray motherboard = root["devices"]?["motherboard"]?.AsArray()
                ?? throw new InvalidOperationException($"Profile '{profilePath}' has no motherboard devices.");
            JsonObject? video = null;
            foreach (JsonNode? entry in motherboard)
            {
                if (entry is JsonObject device
                    && string.Equals(device["type"]?.GetValue<string>(), "video", StringComparison.OrdinalIgnoreCase)
                    && device["enabled"]?.GetValue<bool>() != false)
                {
                    video = device;
                    break;
                }
            }

            if (video is null)
            {
                throw new InvalidOperationException($"Profile '{profilePath}' has no enabled video device.");
            }

            if (videoConfigJson is not null)
            {
                video["config"] = JsonNode.Parse(videoConfigJson);
            }

            if (addRgbCard)
            {
                motherboard.Add(new JsonObject
                {
                    ["type"] = "rgb-card",
                    ["enabled"] = true,
                });
            }

            string mutatedPath = Path.Join(
                Path.GetTempPath(),
                "bpe-video-defaults-profile-" + Guid.NewGuid().ToString("N") + ".json");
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

        private static void WriteSyntheticLibraryImages(MachineProfile profile, ProfilePathResolver resolver)
        {
            foreach (SlotCardProfile card in profile.Devices?.Slots?.Cards ?? [])
            {
                foreach (DriveDeclaration drive in SlotCardDriveParser.Parse(card))
                {
                    if (string.IsNullOrWhiteSpace(drive.Image)
                        || !drive.Image.StartsWith("library://", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string resolvedPath = Path.GetFullPath(resolver.Resolve(drive.Image));
                    string? directory = Path.GetDirectoryName(resolvedPath);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }

                    long length = card.Type.Equals("disk-ii-compatible", StringComparison.OrdinalIgnoreCase)
                        ? DiskIiSectorImageSize
                        : BlockSize * (long)(drive.Blocks ?? DefaultRamUnitBlocks);
                    using var stream = new FileStream(resolvedPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    stream.SetLength(length);
                }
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