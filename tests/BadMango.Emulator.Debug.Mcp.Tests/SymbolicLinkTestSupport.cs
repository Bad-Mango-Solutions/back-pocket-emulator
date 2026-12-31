// <copyright file="SymbolicLinkTestSupport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Mcp.Tests;

/// <summary>
/// Creates symbolic links for tests, or marks the current test inconclusive when the host cannot.
/// </summary>
internal static class SymbolicLinkTestSupport
{
    /// <summary>
    /// Creates a symbolic link, or marks the current test as inconclusive when the host
    /// cannot create symbolic links.
    /// </summary>
    /// <param name="create">Action that creates the symbolic link.</param>
    public static void CreateLinkOrInconclusive(Action create)
    {
        try
        {
            create();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Assert.Inconclusive($"Symbolic links are not available: {ex.Message}");
        }
    }
}