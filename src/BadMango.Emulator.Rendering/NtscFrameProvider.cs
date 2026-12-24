// <copyright file="NtscFrameProvider.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// NTSC composite monitor. Lines with color burst use the configured decoder;
/// lines without burst are white monochrome.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="NtscDecoder.FourDotWindow"/> is the 4-dot sliding window. For dot <c>x</c> on a
/// burst line, the window is dots <c>x−3</c> through <c>x</c> (dots before 0 are off).
/// The oldest dot is bit 0. That nibble rotates left by <c>(x + 1) mod 4</c> and indexes
/// the 16-color lo-res palette. A solid lo-res, double lo-res, or double hi-res area
/// therefore decodes to its own nibble. Hi-res yields its six colors, and adjacent on
/// dots become white. Edges keep the natural one- to three-dot fringes. The palette
/// copies live in <see cref="NtscWindowDecode"/>.
/// </para>
/// <para>
/// <see cref="NtscDecoder.FilteredYiq"/> is the default. Burst-off lines and, when
/// <see cref="NtscOptions.MonochromeTextLines"/> is set, text lines are white monochrome.
/// Other text lines keep the current 9-dot filtered decode. Lo-res and double lo-res rows
/// match <see cref="NtscDecoder.FourDotWindow"/> with the same options. Hi-res and double
/// hi-res start from the filtered output, keep every white dot, and recolor dots away from
/// white. The tables live in <see cref="NtscYiqDecode"/> and <see cref="NtscHiResDecode"/>.
/// </para>
/// <para>
/// A burst-off line uses the same white phosphor and background as
/// <see cref="GreyscaleFrameProvider"/> for either decoder. When
/// <see cref="NtscOptions.MonochromeTextLines"/> is set, a burst-on line flagged
/// <see cref="ScanlineFlags.Text"/> uses that same white expansion. When
/// <see cref="NtscOptions.CrispLoRes"/> is set, a burst-on line flagged
/// <see cref="ScanlineFlags.LoRes"/> fills each 7-dot cell from the 4-dot color inside
/// that cell. Each scanline is written once at true resolution.
/// </para>
/// </remarks>
public sealed class NtscFrameProvider : IFrameProvider<ICompositeSignal>
{
    private readonly NtscOptions configured;

    /// <summary>
    /// Initializes a new instance of the <see cref="NtscFrameProvider"/> class
    /// with the default options.
    /// </summary>
    public NtscFrameProvider()
        : this(new NtscOptions())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="NtscFrameProvider"/> class.
    /// </summary>
    /// <param name="selection">The NTSC options. Unimplemented values are rejected.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="selection"/> uses an unimplemented value.</exception>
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
    /// <value>The default NTSC options unless a caller passed another supported record.</value>
    public FrameProviderOptions Options => configured;

    /// <summary>
    /// Returns a new provider that uses <paramref name="selection"/>.
    /// </summary>
    /// <param name="selection">The NTSC options. Unimplemented values are rejected.</param>
    /// <returns>A new <see cref="NtscFrameProvider"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="selection"/> uses an unimplemented value.</exception>
    public NtscFrameProvider With(NtscOptions selection) => new(selection);

    /// <summary>
    /// Gets the true-resolution geometry for <paramref name="signal"/>.
    /// </summary>
    /// <param name="signal">The composite signal being measured.</param>
    /// <returns>The width, height, and stride.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    public VideoFrameGeometry GetOutputGeometry(ICompositeSignal signal) =>
        FrameOutput.CompositeGeometry(signal);

    /// <summary>
    /// Writes the NTSC frame for <paramref name="signal"/>.
    /// </summary>
    /// <param name="signal">The composite signal. Burst and the text flag select color or white monochrome per line.</param>
    /// <param name="bgraOutput">The destination pixels.</param>
    /// <remarks>
    /// <see cref="NtscDecoder.FourDotWindow"/> calls <see cref="NtscWindowDecode.Provide"/>.
    /// <see cref="NtscDecoder.FilteredYiq"/> calls <see cref="NtscYiqDecode.Provide"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="bgraOutput"/> is shorter than stride times height.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// Thrown when the configured decoder is not <see cref="NtscDecoder.FourDotWindow"/> or
    /// <see cref="NtscDecoder.FilteredYiq"/>. Construction rejects that value first.
    /// </exception>
    public void Provide(ICompositeSignal signal, Span<uint> bgraOutput)
    {
        switch (configured.Decoder)
        {
            case NtscDecoder.FourDotWindow:
                NtscWindowDecode.Provide(
                    signal,
                    bgraOutput,
                    configured.MonochromeTextLines,
                    configured.CrispLoRes);
                return;
            case NtscDecoder.FilteredYiq:
                NtscYiqDecode.Provide(
                    signal,
                    bgraOutput,
                    configured.MonochromeTextLines,
                    configured.CrispLoRes);
                return;
            default:
                throw new NotSupportedException(
                    "NTSC decoders other than the four-dot window and filtered YIQ are not supported in v1.");
        }
    }
}