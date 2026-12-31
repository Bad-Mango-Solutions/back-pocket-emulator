// <copyright file="Pocket2eVideoMachine.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using System.Text.Json.Nodes;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Systems;

/// <summary>
/// Builds a Pocket2 machine with a video pipeline and blank library ROMs.
/// </summary>
internal sealed class Pocket2eVideoMachine : IDisposable
{
    private readonly string? libraryRoot;
    private readonly string? mutatedPath;
    private bool disposed;

    private Pocket2eVideoMachine(IMachine machine, string? libraryRoot, string? mutatedPath)
    {
        Machine = machine;
        this.libraryRoot = libraryRoot;
        this.mutatedPath = mutatedPath;
    }

    /// <summary>
    /// Gets the constructed machine.
    /// </summary>
    public IMachine Machine { get; }

    /// <summary>
    /// Powers the machine on without blocking the Avalonia UI synchronization context.
    /// </summary>
    /// <param name="machine">The machine to power on.</param>
    public static void PowerOn(IMachine machine)
    {
        Task.Run(() => machine.PowerOnAsync()).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Powers the machine off without blocking the Avalonia UI synchronization context.
    /// </summary>
    /// <param name="machine">The machine to power off.</param>
    public static void PowerOff(IMachine machine)
    {
        Task.Run(() => machine.PowerOffAsync()).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Builds <c>pocket2e-a2</c> with blank library ROMs.
    /// </summary>
    /// <returns>The fixture that owns the machine.</returns>
    public static Pocket2eVideoMachine Create() => Create("pocket2e-a2.json");

    /// <summary>
    /// Builds a shipped profile with blank library ROMs when the profile needs them.
    /// </summary>
    /// <param name="profileFileName">The profile file name under <c>profiles/</c>.</param>
    /// <returns>The fixture that owns the machine.</returns>
    public static Pocket2eVideoMachine Create(string profileFileName) =>
        CreateFromPath(Path.Join(LocateRepositoryRoot(), "profiles", profileFileName), mutatedPath: null);

    /// <summary>
    /// Builds <c>pocket2e-a2</c> with an enabled RGB card and blank library ROMs.
    /// </summary>
    /// <returns>The fixture that owns the machine.</returns>
    public static Pocket2eVideoMachine CreateWithRgbCard()
    {
        string profilesDirectory = Path.Join(LocateRepositoryRoot(), "profiles");
        string profilePath = Path.Join(profilesDirectory, "pocket2e-a2.json");
        string mutatedPath = WriteRgbCardProfile(profilePath);
        return CreateFromPath(mutatedPath, mutatedPath);
    }

    /// <inheritdoc />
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

        if (mutatedPath is not null && File.Exists(mutatedPath))
        {
            File.Delete(mutatedPath);
        }
    }

    private static Pocket2eVideoMachine CreateFromPath(string profilePath, string? mutatedPath)
    {
        string profilesDirectory = Path.Join(LocateRepositoryRoot(), "profiles");
        var loader = new MachineProfileLoader(profilesDirectory);
        MachineProfile profile = loader.LoadProfileFromFile(profilePath);
        bool needsLibrary = profile.Memory?.RomImages?.Any(static rom =>
            rom.Source.StartsWith("library://", StringComparison.OrdinalIgnoreCase)) == true;
        string? libraryRoot = needsLibrary
            ? Path.Join(Path.GetTempPath(), "bpe-video-window-" + Guid.NewGuid().ToString("N"))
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
        return new Pocket2eVideoMachine(machine, libraryRoot, mutatedPath);
    }

    private static string WriteRgbCardProfile(string profilePath)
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
            "bpe-video-window-rgb-" + Guid.NewGuid().ToString("N") + ".json");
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