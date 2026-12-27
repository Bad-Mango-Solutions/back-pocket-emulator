// <copyright file="VideoSignalFileTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using System.Buffers.Binary;

using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Version 1 <c>video signal</c> encoding, including the RGB stub used until <c>RgbOut</c> exists.
/// </summary>
[TestFixture]
public sealed class VideoSignalFileTests
{
    /// <summary>
    /// Kind 2 writes the header fields and BGRA payload for a stub RGB signal.
    /// </summary>
    [Test]
    public void Encode_RgbStub_WritesKind2HeaderAndPixels()
    {
        uint[] pixels =
        [
            0xFF112233, 0xFF445566, 0x00000000,
            0xFF778899, 0xFFAABBCC, 0x00000000,
        ];
        var signal = new StubRgbSignal(width: 2, height: 2, stride: 3, pixels, sequence: 7, cycle: 99);
        byte[] file = VideoSignalFile.Encode(signal);

        Assert.Multiple(() =>
        {
            Assert.That(file.AsSpan(0, 8).SequenceEqual("BPEVSIG1"u8), Is.True);
            Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(8, 2)), Is.EqualTo(1));
            Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(10, 2)), Is.EqualTo(2));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(12, 4)), Is.EqualTo(48u));
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(16, 8)), Is.EqualTo(7ul));
            Assert.That(BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(24, 8)), Is.EqualTo(99ul));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(32, 4)), Is.EqualTo(2u));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(36, 4)), Is.EqualTo(2u));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(40, 4)), Is.EqualTo(3u));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(44, 4)), Is.EqualTo(24u));
            Assert.That(file.Length, Is.EqualTo(48 + 24));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(48, 4)), Is.EqualTo(0xFF112233));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(52, 4)), Is.EqualTo(0xFF445566));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(56, 4)), Is.EqualTo(0u));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(60, 4)), Is.EqualTo(0xFF778899));
        });
    }

    /// <summary>
    /// <c>BPEVSIG1</c> stays version 1 with a 48-byte header. Missing border and PAR use the documented defaults.
    /// </summary>
    [Test]
    public void Encode_StaysVersion1WithA48ByteHeader()
    {
        uint[] pixels = [0xFF112233, 0xFF445566];
        var signal = new StubRgbSignal(width: 2, height: 1, stride: 2, pixels, sequence: 1, cycle: 2);
        byte[] file = VideoSignalFile.Encode(signal);

        Assert.Multiple(() =>
        {
            Assert.That(VideoSignalFile.HeaderBytes, Is.EqualTo(48));
            Assert.That(VideoSignalFile.FormatVersion, Is.EqualTo(1));
            Assert.That(file.AsSpan(0, 8).SequenceEqual("BPEVSIG1"u8), Is.True);
            Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(8, 2)), Is.EqualTo(1));
            Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(12, 4)), Is.EqualTo(48u));
            Assert.That(signal.BorderColor, Is.EqualTo(0xFF000000u));
            Assert.That(signal.PixelAspectX, Is.EqualTo(1));
            Assert.That(signal.PixelAspectY, Is.EqualTo(2));
        });
    }

    private sealed class StubRgbSignal : IRgbSignal
    {
        private readonly uint[] pixels;

        public StubRgbSignal(int width, int height, int stride, uint[] pixels, ulong sequence, ulong cycle)
        {
            Width = width;
            Height = height;
            Stride = stride;
            this.pixels = pixels;
            Sequence = sequence;
            Cycle = cycle;
        }

        public int Width { get; }

        public int Height { get; }

        public int Stride { get; }

        public ReadOnlyMemory<uint> Pixels => pixels;

        public ulong Sequence { get; }

        public ulong Cycle { get; }

        public uint BorderColor => 0xFF000000;

        public int PixelAspectX => 1;

        public int PixelAspectY => 2;

        public ReadOnlySpan<bool> TextFetches(int y) => [];
    }
}