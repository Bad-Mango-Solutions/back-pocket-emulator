// <copyright file="AmberscaleFrameProvider.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Amber-phosphor composite monitor.
/// </summary>
/// <remarks>
/// In <see cref="MonochromeMode.RawDots"/>, an on dot is <see cref="Phosphor"/> and an off
/// dot is <see cref="Background"/>. Burst is ignored. In <see cref="MonochromeMode.Shaded"/>,
/// color-burst rows take Rec. 601 luminance from the default NTSC picture and interpolate
/// between those colors; burst-off rows stay raw dots. Eight dots expand to eight pixels
/// through a 256-entry table, and each scanline is written once at true resolution.
/// </remarks>
public sealed class AmberscaleFrameProvider : IFrameProvider<ICompositeSignal>
{
    /// <summary>
    /// Amber phosphor. An on dot is drawn in this color.
    /// </summary>
    public const uint Phosphor = 0xFFFFBF00;

    /// <summary>
    /// Off-dot background.
    /// </summary>
    public const uint Background = 0xFF101010;

    private static readonly uint[] Expansion = MonochromeExpansion.CreateTable(Phosphor, Background);

    private static readonly uint[][] ShadeTables = ShadedMonochrome.CreateShadeTables(Phosphor, Background);

    private static readonly (uint[] Quartets, uint[] WindowPhase) ShadedFourDot =
        NtscWindowDecode.CreateShadedFourDotTables(Phosphor, Background);

    private readonly MonochromeOptions configured;

    /// <summary>
    /// Initializes a new instance of the <see cref="AmberscaleFrameProvider"/> class
    /// with the exact options.
    /// </summary>
    public AmberscaleFrameProvider()
        : this(new MonochromeOptions())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AmberscaleFrameProvider"/> class.
    /// </summary>
    /// <param name="selection">The monochrome options. Unimplemented values are rejected.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="selection"/> uses an unimplemented value.</exception>
    public AmberscaleFrameProvider(MonochromeOptions selection)
    {
        configured = ExactFrameProviderOptions.Require(selection);
    }

    /// <summary>
    /// Gets the stable provider id.
    /// </summary>
    /// <value><c>amberscale</c>.</value>
    public string Id => "amberscale";

    /// <summary>
    /// Gets the name shown in a monitor menu.
    /// </summary>
    /// <value><c>Amberscale</c>.</value>
    public string DisplayName => "Amberscale";

    /// <summary>
    /// Gets the options this instance was constructed with.
    /// </summary>
    /// <value>The default monochrome options unless a caller passed another supported record.</value>
    public FrameProviderOptions Options => configured;

    /// <summary>
    /// Returns a new provider that uses <paramref name="selection"/>.
    /// </summary>
    /// <param name="selection">The monochrome options. Unimplemented values are rejected.</param>
    /// <returns>A new <see cref="AmberscaleFrameProvider"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="selection"/> uses an unimplemented value.</exception>
    public AmberscaleFrameProvider With(MonochromeOptions selection) => new(selection);

    /// <summary>
    /// Gets the true-resolution geometry for <paramref name="signal"/>.
    /// </summary>
    /// <param name="signal">The composite signal being measured.</param>
    /// <returns>The width, height, and stride.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    public VideoFrameGeometry GetOutputGeometry(ICompositeSignal signal) =>
        FrameOutput.CompositeGeometry(signal);

    /// <summary>
    /// Writes the amber-phosphor frame for <paramref name="signal"/>.
    /// </summary>
    /// <param name="signal">The composite signal. Burst is ignored in raw-dots mode.</param>
    /// <param name="bgraOutput">The destination pixels.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="bgraOutput"/> is shorter than stride times height.
    /// </exception>
    public void Provide(ICompositeSignal signal, Span<uint> bgraOutput)
    {
        if (configured.Mode == MonochromeMode.Shaded)
        {
            ShadedMonochrome.Provide(
                signal,
                bgraOutput,
                Expansion,
                ShadeTables,
                ShadedFourDot.Quartets,
                ShadedFourDot.WindowPhase,
                Phosphor,
                Background,
                configured.MonochromeTextLines);
            return;
        }

        MonochromeExpansion.Provide(signal, bgraOutput, Expansion);
    }
}