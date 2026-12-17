// <copyright file="NtscFrameProvider.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// NTSC composite monitor. Lines with color burst are decoded with a four-dot window;
/// lines without burst are white monochrome.
/// </summary>
/// <remarks>
/// <para>
/// For dot <c>x</c> on a burst line, the window is dots <c>x−3</c> through <c>x</c>
/// (dots before 0 are off). The oldest dot is bit 0. That nibble rotates left by
/// <c>(x + 1) mod 4</c> and indexes the 16-color Apple II palette. A solid lo-res,
/// double lo-res, or double hi-res area therefore decodes to its own nibble. Hi-res
/// yields its six colors, and adjacent on dots become white. Edges keep the natural
/// one- to three-dot fringes. The palette copies live in <see cref="NtscWindowDecode"/>.
/// </para>
/// <para>
/// A burst-off line uses the same white phosphor and background as
/// <see cref="GreyscaleFrameProvider"/>. Each scanline is written twice.
/// </para>
/// </remarks>
public sealed class NtscFrameProvider : IFrameProvider<ICompositeSignal>
{
    private readonly NtscOptions configured;

    /// <summary>
    /// Initializes a new instance of the <see cref="NtscFrameProvider"/> class
    /// with the exact options.
    /// </summary>
    public NtscFrameProvider()
        : this(new NtscOptions())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="NtscFrameProvider"/> class.
    /// </summary>
    /// <param name="selection">The NTSC options. Non-exact values are rejected.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="selection"/> is not the exact options.</exception>
    public NtscFrameProvider(NtscOptions selection)
    {
        configured = ExactFrameProviderOptions.Require(selection);
    }

    /// <summary>
    /// Gets the stable provider id.
    /// </summary>
    /// <value><c>ntsc</c>.</value>
    public string Id => "ntsc";

    /// <summary>
    /// Gets the name shown in a monitor menu.
    /// </summary>
    /// <value><c>NTSC</c>.</value>
    public string DisplayName => "NTSC";

    /// <summary>
    /// Gets the options this instance was constructed with.
    /// </summary>
    /// <value>The exact NTSC options unless a caller passed another exact record.</value>
    public FrameProviderOptions Options => configured;

    /// <summary>
    /// Returns a new provider that uses <paramref name="selection"/>.
    /// </summary>
    /// <param name="selection">The NTSC options. Non-exact values are rejected.</param>
    /// <returns>A new <see cref="NtscFrameProvider"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="selection"/> is not the exact options.</exception>
    public NtscFrameProvider With(NtscOptions selection) => new(selection);

    /// <summary>
    /// Gets the doubled-scanline geometry for <paramref name="signal"/>.
    /// </summary>
    /// <param name="signal">The composite signal being measured.</param>
    /// <returns>The width, doubled height, and stride.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    public VideoFrameGeometry GetOutputGeometry(ICompositeSignal signal) =>
        FrameOutput.CompositeGeometry(signal);

    /// <summary>
    /// Writes the NTSC frame for <paramref name="signal"/>.
    /// </summary>
    /// <param name="signal">The composite signal. Burst selects color or white monochrome per line.</param>
    /// <param name="bgraOutput">The destination pixels.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="bgraOutput"/> is shorter than stride times height.
    /// </exception>
    public void Provide(ICompositeSignal signal, Span<uint> bgraOutput) =>
        NtscWindowDecode.Provide(signal, bgraOutput);
}