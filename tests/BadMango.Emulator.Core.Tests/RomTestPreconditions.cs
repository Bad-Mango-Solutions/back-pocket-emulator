// <copyright file="RomTestPreconditions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

/// <summary>
/// Shared preconditions for tests that need user-supplied ROM images or disk files.
/// </summary>
internal static class RomTestPreconditions
{
    /// <summary>
    /// The Apple ROM images the <c>pocket2e-a2-enh</c> profile loads. They are not
    /// redistributable, so they are not in the repository; supply them under <c>roms/</c>.
    /// </summary>
    private static readonly string[] RequiredRomFiles =
    [
        "a2-enh-system.rom",
        "a2-enh-monitor.rom",
        "a2-enh-expansion.rom",
        "a2-diskii-p6.rom",
    ];

    /// <summary>
    /// Gets the repository root that holds <c>profiles/</c>, <c>roms/</c> and <c>disks/</c>.
    /// </summary>
    public static string RepositoryRoot { get; } = LocateRepositoryRoot();

    /// <summary>
    /// Marks the current test as inconclusive when the user-supplied Apple ROM images are not
    /// present under <c>roms/</c> (for example in CI, where the ROMs are not available).
    /// </summary>
    public static void RequireRoms()
    {
        var missing = RequiredRomFiles
            .Where(name => !File.Exists(Path.Join(RepositoryRoot, "roms", name)))
            .ToArray();
        if (missing.Length > 0)
        {
            Assert.Inconclusive($"Apple ROMs not present (missing roms/{string.Join(", roms/", missing)}); supply them locally to run this test.");
        }
    }

    /// <summary>
    /// Marks the current test as inconclusive when a user-supplied file is not present
    /// under the repository root.
    /// </summary>
    /// <param name="relativePath">Path of the required file, relative to the repository root.</param>
    public static void RequireFile(string relativePath)
    {
        if (!File.Exists(Path.Join(RepositoryRoot, relativePath)))
        {
            string missingPath = relativePath.Replace('\\', '/');
            Assert.Inconclusive($"Disk image not present (missing {missingPath}); supply it locally to run this test.");
        }
    }

    private static string LocateRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Join(dir.FullName, "BackPocketEmulator.slnx")) &&
                Directory.Exists(Path.Join(dir.FullName, "profiles")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException($"Could not locate the repository root from {AppContext.BaseDirectory}.");
    }
}