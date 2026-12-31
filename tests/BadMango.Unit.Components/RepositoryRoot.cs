// <copyright file="RepositoryRoot.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Unit.Components;

/// <summary>
/// Locates the repository root from the test output directory.
/// </summary>
public static class RepositoryRoot
{
    /// <summary>
    /// Walks parents of <see cref="AppContext.BaseDirectory"/> until the solution file and profiles directory are found.
    /// </summary>
    /// <returns>The absolute repository root path.</returns>
    /// <exception cref="DirectoryNotFoundException">Thrown when the repository root cannot be located.</exception>
    public static string Locate()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Join(directory.FullName, "BackPocketEmulator.slnx"))
                && Directory.Exists(Path.Join(directory.FullName, "profiles")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate the repository root from {AppContext.BaseDirectory}.");
    }
}