// <copyright file="PngWriterTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

/// <summary>
/// Checks the PNG writer against an independent file, the PNG CRC, and a pixel round trip.
/// </summary>
[TestFixture]
public sealed class PngWriterTests
{
    /// <summary>
    /// A 2×2 RGBA PNG produced by Python's zlib, not by <see cref="PngWriter"/>.
    /// </summary>
    private const string IndependentPng = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAF0lEQVR42mP4z8DwHwgbGID0fwEBgf8APGsGq9CqdnwAAAAASUVORK5CYII=";

    private static readonly byte[] Signature =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
    ];

    private static readonly byte[] IendChunk =
    [
        0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
    ];

    /// <summary>
    /// The PNG CRC of the ASCII string 123456789 is the ISO-HDLC check value.
    /// </summary>
    [Test]
    public void Crc32_MatchesThePngCheckValue()
    {
        Assert.That(PngDecoder.Crc32("123456789"u8), Is.EqualTo(0xCBF43926u));
    }

    /// <summary>
    /// An independently encoded PNG decodes to its pixels, which proves the decoder's CRC and inflater.
    /// </summary>
    [Test]
    public void IndependentPng_DecodesToItsPixels()
    {
        PngDecoder.DecodedPng decoded = PngDecoder.Decode(Convert.FromBase64String(IndependentPng));
        uint[] expected = [0xFFFF0000u, 0x8000FF00u, 0xFF0000FFu, 0xFF101010u];
        Assert.Multiple(() =>
        {
            Assert.That(decoded.Width, Is.EqualTo(2));
            Assert.That(decoded.Height, Is.EqualTo(2));
            Assert.That(decoded.BitDepth, Is.EqualTo(8));
            Assert.That(decoded.ColorType, Is.EqualTo(6));
            Assert.That(decoded.Pixels, Is.EqualTo(expected));
        });
    }

    /// <summary>
    /// Writer output has the PNG signature, an 8-bit RGBA header, a valid IEND CRC, and decodes to the same pixels.
    /// A corrupted CRC is rejected.
    /// </summary>
    [Test]
    public void Encode_RoundTripsPixels_AndHasAValidSignatureHeaderAndCrcs()
    {
        uint[] pixels =
        [
            GreyscaleFrameProvider.Phosphor,
            GreenscaleFrameProvider.Phosphor,
            AmberscaleFrameProvider.Phosphor,
            GreyscaleFrameProvider.Background,
            0x80ABCDEFu,
            0x00000000u,
            0xFFFFFFFFu,
            0xFF010203u,
        ];
        byte[] encoded = PngWriter.Encode(pixels, 4, 2);
        PngDecoder.DecodedPng decoded = PngDecoder.Decode(encoded);
        byte[] corrupted = encoded.ToArray();
        corrupted[^1] ^= 0xFF;

        Assert.Multiple(() =>
        {
            Assert.That(encoded.AsSpan(0, Signature.Length).ToArray(), Is.EqualTo(Signature));
            Assert.That(encoded[12], Is.EqualTo((byte)'I'));
            Assert.That(encoded[13], Is.EqualTo((byte)'H'));
            Assert.That(encoded[14], Is.EqualTo((byte)'D'));
            Assert.That(encoded[15], Is.EqualTo((byte)'R'));
            Assert.That(encoded[24], Is.EqualTo((byte)8));
            Assert.That(encoded[25], Is.EqualTo((byte)6));
            Assert.That(encoded.AsSpan(^IendChunk.Length).ToArray(), Is.EqualTo(IendChunk));
            Assert.That(decoded.Width, Is.EqualTo(4));
            Assert.That(decoded.Height, Is.EqualTo(2));
            Assert.That(decoded.Pixels, Is.EqualTo(pixels));
            Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(corrupted));
        });
    }

    /// <summary>
    /// Pixels past the width are not stored in the PNG.
    /// </summary>
    [Test]
    public void Encode_SkipsStridePadding()
    {
        uint[] pixels = [0xFFFF0000u, 0xFF00FF00u, 0xDEADBEEFu, 0xDEADBEEFu];
        byte[] encoded = PngWriter.Encode(pixels, 2, 1, 4);
        PngDecoder.DecodedPng decoded = PngDecoder.Decode(encoded);
        Assert.Multiple(() =>
        {
            Assert.That(decoded.Width, Is.EqualTo(2));
            Assert.That(decoded.Height, Is.EqualTo(1));
            Assert.That(decoded.Pixels, Is.EqualTo(new uint[] { 0xFFFF0000u, 0xFF00FF00u }));
        });
    }

    /// <summary>
    /// A pixel buffer shorter than stride times height is rejected.
    /// </summary>
    [Test]
    public void Encode_ShortBuffer_ThrowsArgumentException()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => PngWriter.Encode([0xFFFFFFFFu], 2, 1))!;
        Assert.That(ex.ParamName, Is.EqualTo("pixels"));
    }
}