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

    /// <summary>Primary and alternate character sets follow the documented decode and attribute table.</summary>
    [Test]
    public void CharacterSetMapping_FollowsPrimaryAndAlternateTables()
    {
        Assert.Multiple(() =>
        {
            for (int code = 0; code <= 0xFF; code++)
            {
                byte charCode = (byte)code;
                AssertPrimaryMapping(charCode);
                AssertAlternateMapping(charCode);
            }

            Assert.That(TextScreen.DecodeCharacter(0x6F, altCharSet: false), Is.EqualTo('/'));
            Assert.That(TextScreen.DecodeCharacter(0x6F, altCharSet: true), Is.EqualTo('o'));
            Assert.That(TextScreen.DecodeCharacter(0x4C, altCharSet: true), Is.EqualTo('.'));
            Assert.That(TextScreen.DecodeCharacter(0x01, altCharSet: true), Is.EqualTo('A'));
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

    private static void AssertPrimaryMapping(byte charCode)
    {
        char expectedGlyph = PrimaryGlyph(charCode);
        Assert.That(TextScreen.GlyphFor(charCode, altCharSet: false), Is.EqualTo(expectedGlyph));
        Assert.That(TextScreen.DecodeCharacter(charCode, altCharSet: false), Is.EqualTo(PrintableOrDot(expectedGlyph)));
        Assert.That(TextScreen.IsInverse(charCode, altCharSet: false), Is.EqualTo(charCode < 0x40));
        Assert.That(TextScreen.IsFlashing(charCode, altCharSet: false), Is.EqualTo(charCode is >= 0x40 and < 0x80));
    }

    private static void AssertAlternateMapping(byte charCode)
    {
        char expectedGlyph = charCode switch
        {
            >= 0x40 and < 0x60 => (char)(charCode - 0x40),
            >= 0x60 and < 0x80 => (char)charCode,
            _ => PrimaryGlyph(charCode),
        };
        bool expectedInverse = charCode < 0x40 || charCode is >= 0x60 and < 0x80;

        Assert.That(TextScreen.GlyphFor(charCode, altCharSet: true), Is.EqualTo(expectedGlyph));
        Assert.That(TextScreen.DecodeCharacter(charCode, altCharSet: true), Is.EqualTo(PrintableOrDot(expectedGlyph)));
        Assert.That(TextScreen.IsInverse(charCode, altCharSet: true), Is.EqualTo(expectedInverse));
        Assert.That(TextScreen.IsFlashing(charCode, altCharSet: true), Is.False);
    }

    private static char PrimaryGlyph(byte charCode) => (char)(charCode switch
    {
        < 0x20 => charCode + 0x40,
        < 0x40 => charCode,
        < 0x60 => charCode,
        < 0x80 => charCode - 0x40,
        < 0xA0 => charCode - 0x40,
        _ => charCode - 0x80,
    });

    private static char PrintableOrDot(char glyph) => glyph is >= (char)0x20 and <= (char)0x7E ? glyph : '.';
}