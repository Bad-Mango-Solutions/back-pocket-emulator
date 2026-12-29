// <copyright file="HostSerialSupport.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Platform capability query for the optional <c>host-serial</c> transport.
/// </summary>
public static class HostSerialSupport
{
    /// <summary>
    /// The <c>transport.path</c> value that creates a new PTY pair.
    /// </summary>
    public const string AutoPath = "auto";

    /// <summary>
    /// Returns the connection modes the current process platform supports.
    /// </summary>
    /// <returns>
    /// Existing-path support on every desktop platform the transport can run on, and
    /// created-PTY support on Linux and macOS.
    /// </returns>
    public static HostSerialCapabilities Query()
        => Query(OperatingSystem.IsLinux(), OperatingSystem.IsMacOS(), OperatingSystem.IsWindows());

    /// <summary>
    /// Returns the connection modes for the named platform flags.
    /// </summary>
    /// <param name="linux">Whether the process is running on Linux.</param>
    /// <param name="macOS">Whether the process is running on macOS.</param>
    /// <param name="windows">Whether the process is running on Windows.</param>
    /// <returns>The supported <c>host-serial</c> connection modes.</returns>
    public static HostSerialCapabilities Query(bool linux, bool macOS, bool windows)
    {
        bool posix = linux || macOS;
        bool existing = posix || windows;
        return new HostSerialCapabilities(existing, posix);
    }
}