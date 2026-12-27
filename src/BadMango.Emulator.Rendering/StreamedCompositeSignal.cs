// <copyright file="StreamedCompositeSignal.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Runtime.InteropServices;

using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Host.Contracts;

/// <summary>
/// Owned composite signal reconstructed from a <c>BPEVSTR1</c> kind 1 packet or a host record.
/// </summary>
public sealed class StreamedCompositeSignal : ICompositeSignal
{
    private readonly ulong[] dots;
    private readonly ScanlineFlags[] lineFlags;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamedCompositeSignal"/> class.
    /// </summary>
    /// <param name="signal">The host composite signal. Planes are copied.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="signal"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">Thrown when the host is not little-endian.</exception>
    public StreamedCompositeSignal(HostCompositeSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        if (!BitConverter.IsLittleEndian)
        {
            throw new NotSupportedException("A streamed composite signal requires a little-endian host.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(signal.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(signal.Height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(signal.StrideWords);
        int dotsBytes = checked(signal.Height * signal.StrideWords * 8);
        if (signal.Dots.Length != dotsBytes)
        {
            throw new ArgumentException("Composite dots length must equal height times stride words times 8.", nameof(signal));
        }

        if (signal.LineFlags.Length < signal.Height)
        {
            throw new ArgumentException("Line flags are shorter than the height.", nameof(signal));
        }

        Sequence = signal.Sequence;
        Cycle = signal.Cycle;
        DotsPerLine = signal.Width;
        Lines = signal.Height;
        StrideWords = signal.StrideWords;
        BorderColor = signal.BorderColor;
        PixelAspectX = signal.PixelAspectX;
        PixelAspectY = signal.PixelAspectY;
        dots = MemoryMarshal.Cast<byte, ulong>(signal.Dots.Span).ToArray();
        lineFlags = new ScanlineFlags[signal.Height];
        for (int y = 0; y < signal.Height; y++)
        {
            lineFlags[y] = (ScanlineFlags)signal.LineFlags.Span[y];
        }
    }

    /// <inheritdoc />
    public int DotsPerLine { get; }

    /// <inheritdoc />
    public int Lines { get; }

    /// <inheritdoc />
    public int StrideWords { get; }

    /// <inheritdoc />
    public ReadOnlyMemory<ulong> Dots => dots;

    /// <inheritdoc />
    public ReadOnlyMemory<ScanlineFlags> LineFlags => lineFlags;

    /// <inheritdoc />
    public ulong Sequence { get; }

    /// <inheritdoc />
    public ulong Cycle { get; }

    /// <inheritdoc />
    public uint BorderColor { get; }

    /// <inheritdoc />
    public int PixelAspectX { get; }

    /// <inheritdoc />
    public int PixelAspectY { get; }
}