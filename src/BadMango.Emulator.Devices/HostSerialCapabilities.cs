// <copyright file="HostSerialCapabilities.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Connection modes the current platform supports for <c>host-serial</c>.
/// </summary>
/// <param name="SupportsExistingPath">
/// <see langword="true"/> when the transport can open an existing device or PTY path.
/// </param>
/// <param name="SupportsCreatedPty">
/// <see langword="true"/> when <c>transport.path</c> <c>auto</c> can create a PTY pair.
/// </param>
/// <remarks>
/// A later port picker uses this query so Linux and macOS can offer both an existing
/// path and a created PTY, while Windows offers only an existing path.
/// </remarks>
public readonly record struct HostSerialCapabilities(
    bool SupportsExistingPath,
    bool SupportsCreatedPty);