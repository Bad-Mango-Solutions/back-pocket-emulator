// <copyright file="TextScreenTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Tests;

using BadMango.Emulator.Rendering;

/// <summary>
/// Locks the shared Apple II text-page map and glyph decode used by the renderer and the debug session.
/// </summary>
[TestFixture]
public sealed class TextScreenTests
{
    /// <summary>Page 1 row addresses follow the hardware text map.</summary>
    [Test]
    public void Page1RowAddress_MatchesHardwareMap()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TextScreen.Page1RowAddress(0), Is.EqualTo(0x0400));
            Assert.That(TextScreen.Page1RowAddress(1), Is.EqualTo(0x0480));
            Assert.That(TextScreen.Page1RowAddress(8), Is.EqualTo(0x0428));
            Assert.That(TextScreen.Page1RowAddress(16), Is.EqualTo(0x0450));
        });
    }

    /// <summary>40-column page 2, inverse, and flashing codes decode to their glyphs.</summary>
    [Test]
    public void ReadLines_40ColumnPage2_DecodesInverseAndFlashing()
    {
        byte[] ram = new byte[0x10000];
        ram[0x0800] = 0x01;
        ram[0x0801] = 0x41;
        ram[0x0802] = 0xC3;

        string[] lines = TextScreen.ReadLines(
            address => ram[address],
            readAux: null,
            is80Column: false,
            isPage2: true,
            altCharSet: false);
        Assert.Multiple(() =>
        {
            Assert.That(lines[0], Has.Length.EqualTo(TextScreen.Columns40));
            Assert.That(lines, Has.Length.EqualTo(TextScreen.Rows));
            Assert.That(lines[0][..3], Is.EqualTo("AAC"));
            Assert.That(TextScreen.IsInverse(0x01, altCharSet: false), Is.True);
            Assert.That(TextScreen.IsFlashing(0x41, altCharSet: false), Is.True);
            Assert.That(TextScreen.DecodeCharacter(0xC1, altCharSet: false), Is.EqualTo('A'));
        });
    }

    /// <summary>80-column text interleaves auxiliary even columns with main odd columns and ignores page 2.</summary>
    [Test]
    public void ReadLines_80Column_InterleavesAuxAndMainOnPage1()
    {
        byte[] main = new byte[0x10000];
        byte[] aux = new byte[0x10000];
        main[0x0400] = 0xC2;
        aux[0x0400] = 0xC1;
        main[0x0800] = 0xD8;
        aux[0x0800] = 0xD8;

        string[] lines = TextScreen.ReadLines(
            address => main[address],
            address => aux[address],
            is80Column: true,
            isPage2: true,
            altCharSet: false);

        Assert.Multiple(() =>
        {
            Assert.That(lines[0], Has.Length.EqualTo(TextScreen.Columns80));
            Assert.That(lines[0][..2], Is.EqualTo("AB"));
        });
    }

    /// <summary>Representative codes follow the documented primary and alternate decode table.</summary>
    /// <param name="charCode">The video character code.</param>
    /// <param name="altCharSet">Whether the alternate character set is selected.</param>
    /// <param name="expectedGlyph">The expected <see cref="TextScreen.GlyphFor"/> result, as an integer.</param>
    /// <param name="expectedDecoded">The expected <see cref="TextScreen.DecodeCharacter"/> result, as an integer.</param>
    /// <param name="expectedInverse">The expected <see cref="TextScreen.IsInverse"/> result.</param>
    /// <param name="expectedFlashing">The expected <see cref="TextScreen.IsFlashing"/> result.</param>
    [TestCase(0x01, false, 0x41, 0x41, true, false)]
    [TestCase(0x2D, false, 0x2D, 0x2D, true, false)]
    [TestCase(0x4C, false, 0x4C, 0x4C, false, true)]
    [TestCase(0x6F, false, 0x2F, 0x2F, false, true)]
    [TestCase(0x7F, false, 0x3F, 0x3F, false, true)]
    [TestCase(0x81, false, 0x41, 0x41, false, false)]
    [TestCase(0xC1, false, 0x41, 0x41, false, false)]
    [TestCase(0x01, true, 0x41, 0x41, true, false)]
    [TestCase(0x2D, true, 0x2D, 0x2D, true, false)]
    [TestCase(0x4C, true, 0x0C, 0x2E, false, false)]
    [TestCase(0x6F, true, 0x6F, 0x6F, true, false)]
    [TestCase(0x7F, true, 0x7F, 0x2E, true, false)]
    [TestCase(0x81, true, 0x41, 0x41, false, false)]
    [TestCase(0xC1, true, 0x41, 0x41, false, false)]
    public void CharacterSetMapping_RepresentativeCodes_MatchExpectedValues(
        byte charCode,
        bool altCharSet,
        int expectedGlyph,
        int expectedDecoded,
        bool expectedInverse,
        bool expectedFlashing)
    {
        Assert.Multiple(() =>
        {
            Assert.That(TextScreen.GlyphFor(charCode, altCharSet), Is.EqualTo((char)expectedGlyph));
            Assert.That(TextScreen.DecodeCharacter(charCode, altCharSet), Is.EqualTo((char)expectedDecoded));
            Assert.That(TextScreen.IsInverse(charCode, altCharSet), Is.EqualTo(expectedInverse));
            Assert.That(TextScreen.IsFlashing(charCode, altCharSet), Is.EqualTo(expectedFlashing));
        });
    }

    /// <summary>40-column text decodes MouseText and inverse lowercase when the alternate set is selected.</summary>
    [Test]
    public void ReadLines_40ColumnAltCharSet_DecodesMouseTextAndInverseLowercase()
    {
        byte[] ram = new byte[0x10000];
        ram[0x0400] = 0x01;
        ram[0x0401] = 0x4C;
        ram[0x0402] = 0x6F;
        ram[0x0403] = 0xC1;

        string[] lines = TextScreen.ReadLines(
            address => ram[address],
            readAux: null,
            is80Column: false,
            isPage2: false,
            altCharSet: true);

        Assert.Multiple(() =>
        {
            Assert.That(lines[0], Has.Length.EqualTo(TextScreen.Columns40));
            Assert.That(lines[0][..4], Is.EqualTo("A.oA"));
        });
    }

    /// <summary>80-column text decodes the alternate set after interleaving auxiliary and main memory.</summary>
    [Test]
    public void ReadLines_80ColumnAltCharSet_DecodesMouseTextAndInverseLowercase()
    {
        byte[] main = new byte[0x10000];
        byte[] aux = new byte[0x10000];
        aux[0x0400] = 0x6F;
        main[0x0400] = 0x4C;
        aux[0x0401] = 0x01;
        main[0x0401] = 0x72;

        string[] lines = TextScreen.ReadLines(
            address => main[address],
            address => aux[address],
            is80Column: true,
            isPage2: true,
            altCharSet: true);

        Assert.Multiple(() =>
        {
            Assert.That(lines[0], Has.Length.EqualTo(TextScreen.Columns80));
            Assert.That(lines[0][..4], Is.EqualTo("o.Ar"));
        });
    }
}