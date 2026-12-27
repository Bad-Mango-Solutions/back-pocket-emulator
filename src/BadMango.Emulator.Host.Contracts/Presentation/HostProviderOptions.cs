// <copyright file="HostProviderOptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts;

/// <summary>
/// Per-subscription frame-provider options. Unused fields for a given monitor are ignored on apply
/// and round-trip as the defaults below when omitted.
/// </summary>
/// <param name="Monitor">The monitor these options belong to.</param>
/// <param name="Decoder">NTSC decoder: <c>0</c> four-dot window, <c>1</c> filtered YIQ. Default <c>1</c>.</param>
/// <param name="ColorKillerLagLines">NTSC color-killer lag. Default <c>0</c>. v1 rejects any other value.</param>
/// <param name="MonochromeTextLines">Whether burst-on text lines stay crisp. Default <see langword="true"/>.</param>
/// <param name="CrispLoRes">Whether NTSC lo-res cells fill from the 4-dot color. Default <see langword="true"/>.</param>
/// <param name="MonochromeMode">Monochrome mode: <c>0</c> raw dots, <c>1</c> shaded. Default <c>0</c>.</param>
/// <param name="HiResDecode">RGB 6-color decode: <c>0</c> selective fill, <c>1</c> pair fill, <c>2</c> isolated bit. Default <c>0</c>.</param>
/// <remarks>
/// <c>Host.Contracts</c> cannot name Devices enums, so these fields use the same numeric values
/// those enums already have. Options never travel inside a <c>BPEVSTR1</c> packet.
/// </remarks>
public sealed record HostProviderOptions(
    HostMonitorChoice Monitor,
    byte Decoder = 1,
    int ColorKillerLagLines = 0,
    bool MonochromeTextLines = true,
    bool CrispLoRes = true,
    byte MonochromeMode = 0,
    byte HiResDecode = 0)
{
    /// <summary>
    /// Builds the default options for <paramref name="monitor"/>.
    /// </summary>
    /// <param name="monitor">The monitor choice.</param>
    /// <returns>Options whose unused fields keep the documented defaults.</returns>
    public static HostProviderOptions DefaultFor(HostMonitorChoice monitor) => new(monitor);
}