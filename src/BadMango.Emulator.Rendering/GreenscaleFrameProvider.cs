// <copyright file="GreenscaleFrameProvider.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Green-phosphor composite monitor.
/// </summary>
/// <remarks>
/// An on dot is <see cref="Phosphor"/> and an off dot is <see cref="Background"/>. Burst is
/// ignored. Lo-res and hi-res show as their dot patterns. Eight dots expand to eight pixels
/// through a 256-entry table, and each scanline is written twice.
/// </remarks>
public sealed class GreenscaleFrameProvider : IFrameProvider<ICompositeSignal>
{
    /// <summary>
    /// Green phosphor. An on dot is drawn in this color.
    /// </summary>
    public const uint Phosphor = 0xFF33FF33;

    /// <summary>
    /// Off-dot background.
    /// </summary>
    public const uint Background = 0xFF101010;

    private static readonly uint[] Expansion = MonochromeExpansion.CreateTable(Phosphor, Background);

    private readonly MonochromeOptions configured;

    /// <summary>
    /// Initializes a new instance of the <see cref="GreenscaleFrameProvider"/> class
    /// with the exact options.
    /// </summary>
    public GreenscaleFrameProvider()
        : this(new MonochromeOptions())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GreenscaleFrameProvider"/> class.
    /// </summary>
    /// <param name="selection">The monochrome options. Non-exact values are rejected.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="selection"/> is not the exact options.</exception>
    public GreenscaleFrameProvider(MonochromeOptions selection)
    {
        configured = ExactFrameProviderOptions.Require(selection);
    }

    /// <summary>
    /// Gets the stable provider id.
    /// </summary>
    /// <value><c>greenscale</c>.</value>
    public string Id => "greenscale";

    /// <summary>
    /// Gets the name shown in a monitor menu.
    /// </summary>
    /// <value><c>Greenscale</c>.</value>
    public string DisplayName => "Greenscale";

    /// <summary>
    /// Gets the options this instance was constructed with.
    /// </summary>
    /// <value>The exact monochrome options unless a caller passed another exact record.</value>
    public FrameProviderOptions Options => configured;

    /// <summary>
    /// Returns a new provider that uses <paramref name="selection"/>.
    /// </summary>
    /// <param name="selection">The monochrome options. Non-exact values are rejected.</param>
    /// <returns>A new <see cref="GreenscaleFrameProvider"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="selection"/> is not the exact options.</exception>
    public GreenscaleFrameProvider With(MonochromeOptions selection) => new(selection);

    /// <summary>
    /// Gets the doubled-scanline geometry for <paramref name="signal"/>.
    /// </summary>
    /// <param name="signal">The composite signal being measured.</param>
    /// <returns>The width, doubled height, and stride.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    public VideoFrameGeometry GetOutputGeometry(ICompositeSignal signal) =>
        FrameOutput.CompositeGeometry(signal);

    /// <summary>
    /// Writes the green-phosphor frame for <paramref name="signal"/>.
    /// </summary>
    /// <param name="signal">The composite signal. Burst is ignored.</param>
    /// <param name="bgraOutput">The destination pixels.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="bgraOutput"/> is shorter than stride times height.
    /// </exception>
    public void Provide(ICompositeSignal signal, Span<uint> bgraOutput) =>
        MonochromeExpansion.Provide(signal, bgraOutput, Expansion);
}