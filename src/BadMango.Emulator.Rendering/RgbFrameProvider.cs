// <copyright file="RgbFrameProvider.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// RGB monitor. Copies the signal's finished BGRA and doubles each scanline.
/// </summary>
/// <remarks>
/// The output has already mapped hardware colors with the default selective-fill
/// 6-color hi-res decode. This provider never maps the 16-color table. When
/// <see cref="RgbOptions.HiResDecode"/> is not the default, it recolors 6-color
/// hi-res fetches from the bits the output stored. Other modes on the same line keep
/// the pixels the output already wrote. Text fetches then soften pure black and
/// pure white to the composite text values. Each source scanline is written to two
/// consecutive output rows, including that softening. Padding past the width is left
/// untouched. The source height is not assumed to be 192.
/// </remarks>
public sealed class RgbFrameProvider : IFrameProvider<IRgbSignal>
{
    /// <summary>
    /// How many output rows each RGB scanline becomes.
    /// </summary>
    internal const int ScanlineRepeat = 2;

    private readonly RgbOptions configured;

    /// <summary>
    /// Initializes a new instance of the <see cref="RgbFrameProvider"/> class
    /// with the exact options.
    /// </summary>
    public RgbFrameProvider()
        : this(new RgbOptions())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RgbFrameProvider"/> class.
    /// </summary>
    /// <param name="selection">The RGB options. Non-exact values are rejected.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="selection"/> is not the exact options.</exception>
    public RgbFrameProvider(RgbOptions selection)
    {
        configured = ExactFrameProviderOptions.Require(selection);
    }

    /// <summary>
    /// Gets the stable provider id.
    /// </summary>
    /// <value><c>rgb</c>.</value>
    public string Id => "rgb";

    /// <summary>
    /// Gets the name shown in a monitor menu.
    /// </summary>
    /// <value><c>RGB</c>.</value>
    public string DisplayName => "RGB";

    /// <summary>
    /// Gets the options this instance was constructed with.
    /// </summary>
    /// <value>The exact RGB options unless a caller passed another exact record.</value>
    public FrameProviderOptions Options => configured;

    /// <summary>
    /// Returns a new provider that uses <paramref name="selection"/>.
    /// </summary>
    /// <param name="selection">The RGB options. Non-exact values are rejected.</param>
    /// <returns>A new <see cref="RgbFrameProvider"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="selection"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="selection"/> is not the exact options.</exception>
    public RgbFrameProvider With(RgbOptions selection) => new(selection);

    /// <summary>
    /// Gets the doubled-scanline geometry for <paramref name="signal"/>.
    /// </summary>
    /// <param name="signal">The RGB signal being measured.</param>
    /// <returns>The signal width, doubled height, and the signal stride.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    public VideoFrameGeometry GetOutputGeometry(IRgbSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return new VideoFrameGeometry(signal.Width, checked(signal.Height * ScanlineRepeat), signal.Stride);
    }

    /// <summary>
    /// Copies <paramref name="signal"/> into <paramref name="bgraOutput"/>, doubling each scanline.
    /// </summary>
    /// <param name="signal">The finished BGRA signal. Its pixels are not remapped.</param>
    /// <param name="bgraOutput">The destination pixels.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="bgraOutput"/> is shorter than stride times height.
    /// </exception>
    public void Provide(IRgbSignal signal, Span<uint> bgraOutput)
    {
        VideoFrameGeometry geometry = GetOutputGeometry(signal);
        FrameOutput.RequireDestination(bgraOutput, geometry);
        ReadOnlySpan<uint> source = signal.Pixels.Span;
        int sourceStride = signal.Stride;
        int width = geometry.Width;
        bool recolor = signal is RgbSignal;
        RgbSignal? rgb = recolor ? (RgbSignal)signal : null;
        for (int y = 0; y < signal.Height; y++)
        {
            int firstRow = y * ScanlineRepeat;
            Span<uint> row = FrameOutput.Row(bgraOutput, geometry, firstRow);
            source.Slice(y * sourceStride, width).CopyTo(row);
            if (rgb is not null)
            {
                Video7HiResDecoder.ColorLine(
                    configured.HiResDecode,
                    rgb.HiResBits(y),
                    rgb.HiResPalette(y),
                    row,
                    rgb.SixColorFetches(y));
            }

            SoftenText(signal, y, row, width);
            for (int repeat = 1; repeat < ScanlineRepeat; repeat++)
            {
                row.CopyTo(FrameOutput.Row(bgraOutput, geometry, firstRow + repeat));
            }
        }
    }

    private static void SoftenText(IRgbSignal signal, int y, Span<uint> row, int width)
    {
        ReadOnlySpan<bool> fetches = signal.TextFetches(y);
        if (fetches.IsEmpty || width % fetches.Length != 0)
        {
            return;
        }

        int pixelsPerFetch = width / fetches.Length;
        for (int column = 0; column < fetches.Length; column++)
        {
            if (!fetches[column])
            {
                continue;
            }

            Span<uint> cell = row.Slice(column * pixelsPerFetch, pixelsPerFetch);
            for (int i = 0; i < cell.Length; i++)
            {
                cell[i] = Soften(cell[i]);
            }
        }
    }

    private static uint Soften(uint pixel) =>
        pixel == Video7RgbColors.Black
            ? DisplayColors.Black
            : pixel == Video7RgbColors.White
                ? DisplayColors.WhitePhosphor
                : pixel;
}