// <copyright file="MediaFormatFactoryTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Tests;

using System.Buffers.Binary;

/// <summary>
/// <see cref="DiskImageFactory"/> reports a <see cref="MediaFormat"/> for the shapes it already accepts.
/// </summary>
[TestFixture]
public class MediaFormatFactoryTests
{
    /// <summary>35- and 36-track sector images resolve to the Apple 16-sector formats.</summary>
    /// <param name="extension">Container extension.</param>
    /// <param name="tracks">35 or 36.</param>
    /// <param name="expectedName">Registered format name.</param>
    [TestCase(".do", 35, "Apple 140K")]
    [TestCase(".po", 35, "Apple 140K")]
    [TestCase(".dsk", 35, "Apple 140K")]
    [TestCase(".img", 35, "Apple 140K")]
    [TestCase(".do", 36, "Apple 147K")]
    [TestCase(".po", 36, "Apple 147K")]
    [TestCase(".dsk", 36, "Apple 147K")]
    [TestCase(".img", 36, "Apple 147K")]
    public void Open_SectorImage_ReportsGcr62Format(string extension, int tracks, string expectedName)
    {
        var payload = new byte[tracks * 16 * 256];
        WithTemp(extension, payload, path =>
        {
            using DiskImageOpenResult opened = new DiskImageFactory().Open(path);
            var dual = (Image525AndBlockResult)opened;
            Assert.Multiple(() =>
            {
                AssertNamed(opened, expectedName);
                Assert.That(dual.TrackMedia.Geometry, Is.EqualTo(opened.MediaFormat!.ToDiskGeometry(dual.SectorOrder)));
                Assert.That(dual.BlockMedia.BlockCount, Is.EqualTo(opened.MediaFormat.BlockCount));
                Assert.That(opened.Format, Is.Not.EqualTo(DiskImageFormat.Unknown));
            });
        });
    }

    /// <summary>A 34-track <c>.do</c> is still rejected. Accept and reject did not move.</summary>
    [Test]
    public void Open_DoOf34Tracks_IsStillRejected()
    {
        var payload = new byte[34 * 16 * 256];
        WithTemp(".do", payload, path =>
        {
            var error = Assert.Throws<InvalidDataException>(() => new DiskImageFactory().Open(path));
            Assert.That(error!.Message, Does.Contain("143360").And.Contain("147456"));
        });
    }

    /// <summary>A <c>.nib</c> whose track count is a registered 16-sector format reports that format.</summary>
    /// <param name="tracks">Whole tracks of 6656 bytes.</param>
    /// <param name="expectedName">Registered name, or <see langword="null"/> when the track count is not registered.</param>
    [TestCase(35, "Apple 140K")]
    [TestCase(36, "Apple 147K")]
    [TestCase(40, "Apple 160K")]
    [TestCase(10, null)]
    public void Open_Nib_ReportsGcr62WhenTheTrackCountIsRegistered(int tracks, string? expectedName)
    {
        var payload = new byte[tracks * GcrEncoder.StandardTrackLength];
        WithTemp(".nib", payload, path =>
        {
            using DiskImageOpenResult opened = new DiskImageFactory().Open(path);
            Assert.Multiple(() =>
            {
                Assert.That(opened, Is.InstanceOf<Image525Result>());
                Assert.That(opened.Format, Is.EqualTo(DiskImageFormat.NibbleImage));
                AssertNamed(opened, expectedName);
            });
        });
    }

    /// <summary>Headerless block images report the one matching format, a linear volume, or nothing when the length is ambiguous.</summary>
    /// <param name="extension">Container extension.</param>
    /// <param name="blocks">512-byte block count.</param>
    /// <param name="expectedName">Resolved name, or <see langword="null"/> when two formats share the count.</param>
    [TestCase(".po", 800, "Apple 400K")]
    [TestCase(".po", 1600, "Apple 800K")]
    [TestCase(".po", 1440, "PC 720K")]
    [TestCase(".po", 2880, "PC 1.44MB")]
    [TestCase(".po", 360, "PC 180K")]
    [TestCase(".po", 640, "PC 320K")]
    [TestCase(".po", 720, "PC 360K")]
    [TestCase(".po", 2400, "PC 1.2MB")]
    [TestCase(".po", 2048, "Linear(2048)")]
    [TestCase(".po", 320, null)]
    [TestCase(".hdv", 280, "Apple 140K")]
    [TestCase(".hdv", 1024, "Linear(1024)")]
    [TestCase(".dsk", 1600, "Apple 800K")]
    public void Open_BlockImage_ReportsTheUniqueFormat(string extension, int blocks, string? expectedName)
    {
        var payload = new byte[blocks * 512];
        WithTemp(extension, payload, path =>
        {
            using DiskImageOpenResult opened = new DiskImageFactory().Open(path);
            var block = (ImageBlockResult)opened;
            Assert.Multiple(() =>
            {
                Assert.That(block.Media.BlockCount, Is.EqualTo(blocks));
                Assert.That(opened.Format, Is.EqualTo(DiskImageFormat.HdvBlockImage));
                AssertNamed(opened, expectedName);
            });
        });
    }

    /// <summary>A 2MG sector payload under 800K keeps the 5.25" view and names a format only when the track count is registered.</summary>
    /// <param name="formatCode">2MG format byte: 0 is DOS order, 1 is ProDOS order.</param>
    /// <param name="tracks">Whole 16-sector tracks.</param>
    /// <param name="expectedName">Registered name, or <see langword="null"/> for an unregistered track count.</param>
    /// <param name="container">Container identity.</param>
    [TestCase(0, 35, "Apple 140K", DiskImageFormat.TwoImgDos)]
    [TestCase(1, 36, "Apple 147K", DiskImageFormat.TwoImgProDos)]
    [TestCase(0, 40, "Apple 160K", DiskImageFormat.TwoImgDos)]
    [TestCase(1, 100, null, DiskImageFormat.TwoImgProDos)]
    public void Open_TwoImgSector_ReportsGcr62WhenRegistered(int formatCode, int tracks, string? expectedName, DiskImageFormat container)
    {
        var image = Build2Mg(new byte[tracks * 16 * 256], formatCode, flags: 0);
        WithTemp(".2mg", image, path =>
        {
            using DiskImageOpenResult opened = new DiskImageFactory().Open(path);
            var dual = (Image525AndBlockResult)opened;
            Assert.Multiple(() =>
            {
                Assert.That(opened.Format, Is.EqualTo(container));
                Assert.That(dual.TrackMedia.Geometry.TrackCount, Is.EqualTo(tracks));
                AssertNamed(opened, expectedName);
            });
        });
    }

    /// <summary>An 800K-or-larger 2MG ProDOS payload stays a block image and reports that block layout.</summary>
    /// <param name="blocks">Payload block count.</param>
    /// <param name="expectedName">The unique format for that count.</param>
    [TestCase(1600, "Apple 800K")]
    [TestCase(2880, "PC 1.44MB")]
    [TestCase(2048, "Linear(2048)")]
    public void Open_TwoImgProDosBlock_ReportsTheBlockFormat(int blocks, string expectedName)
    {
        var image = Build2Mg(new byte[blocks * 512], format: 1, flags: 0);
        WithTemp(".2mg", image, path =>
        {
            using DiskImageOpenResult opened = new DiskImageFactory().Open(path);
            Assert.Multiple(() =>
            {
                Assert.That(opened, Is.InstanceOf<ImageBlockResult>());
                Assert.That(opened.Format, Is.EqualTo(DiskImageFormat.TwoImgProDos));
                Assert.That(((ImageBlockResult)opened).Media.BlockCount, Is.EqualTo(blocks));
                AssertNamed(opened, expectedName);
            });
        });
    }

    /// <summary>A DOS-ordered 2MG payload at 800K is still rejected.</summary>
    [Test]
    public void Open_TwoImgDosAt800K_IsStillRejected()
    {
        var image = Build2Mg(new byte[1600 * 512], format: 0, flags: 0);
        WithTemp(".2mg", image, path =>
        {
            Assert.That(Assert.Throws<InvalidDataException>(() => new DiskImageFactory().Open(path)), Is.Not.Null);
        });
    }

    /// <summary>A 2MG nibble payload reports a 16-sector format when the track count is registered.</summary>
    /// <param name="tracks">Nibble tracks.</param>
    /// <param name="expectedName">Registered name, or <see langword="null"/>.</param>
    [TestCase(35, "Apple 140K")]
    [TestCase(10, null)]
    public void Open_TwoImgNibble_ReportsGcr62WhenRegistered(int tracks, string? expectedName)
    {
        var image = Build2Mg(new byte[tracks * GcrEncoder.StandardTrackLength], format: 2, flags: 0);
        WithTemp(".2mg", image, path =>
        {
            using DiskImageOpenResult opened = new DiskImageFactory().Open(path);
            Assert.Multiple(() =>
            {
                Assert.That(opened.Format, Is.EqualTo(DiskImageFormat.TwoImgNibble));
                Assert.That(((Image525Result)opened).Media.Geometry.TrackCount, Is.EqualTo(tracks));
                AssertNamed(opened, expectedName);
            });
        });
    }

    /// <summary>DiskCopy 4.2 uses its encoding byte when that byte agrees with the block count.</summary>
    /// <param name="blocks">Standard DiskCopy block count.</param>
    /// <param name="expectedName">The format that encoding selects.</param>
    [TestCase(800, "Apple 400K")]
    [TestCase(1600, "Apple 800K")]
    [TestCase(1440, "PC 720K")]
    [TestCase(2880, "PC 1.44MB")]
    public void Open_DiskCopy_ReportsTheEncodingFormat(int blocks, string expectedName)
    {
        var image = DiskCopy42Image.Compose(new byte[blocks * 512], "BLANK");
        WithTemp(".dc42", image, path =>
        {
            using DiskImageOpenResult opened = new DiskImageFactory().Open(path);
            var block = (ImageBlockResult)opened;
            Assert.Multiple(() =>
            {
                Assert.That(opened.Format, Is.EqualTo(DiskImageFormat.DiskCopy42));
                Assert.That(block.Media.BlockCount, Is.EqualTo(blocks));
                AssertNamed(opened, expectedName);
            });
        });
    }

    /// <summary>A DiskCopy image whose encoding byte does not match its length falls through to the block-count rule.</summary>
    [Test]
    public void Open_DiskCopyOfFourBlocks_IsLinear()
    {
        var image = DiskCopy42Image.Compose(new byte[4 * 512], "TINY");
        WithTemp(".image", image, path =>
        {
            using DiskImageOpenResult opened = new DiskImageFactory().Open(path);
            Assert.Multiple(() =>
            {
                Assert.That(opened.Format, Is.EqualTo(DiskImageFormat.DiskCopy42));
                AssertNamed(opened, "Linear(4)");
            });
        });
    }

    /// <summary>DiskCopy recognition still stops at <see cref="BlockVolumeLimits.MaxBlocks"/>.</summary>
    [Test]
    public void DiskCopyTryMatch_RejectsBlockCountsAboveTheCap()
    {
        uint atCap = BlockVolumeLimits.MaxBlocks * 512u;
        uint overCap = (BlockVolumeLimits.MaxBlocks + 1) * 512u;
        Assert.Multiple(() =>
        {
            Assert.That(DiskCopy42Image.TryMatch(DiskCopyHeader(atCap), DiskCopy42Image.HeaderLength + atCap), Is.True);
            Assert.That(DiskCopy42Image.TryMatch(DiskCopyHeader(overCap), DiskCopy42Image.HeaderLength + overCap), Is.False);
        });
    }

    private static void AssertNamed(DiskImageOpenResult opened, string? expectedName)
    {
        if (expectedName is null)
        {
            Assert.That(opened.MediaFormat, Is.Null);
            return;
        }

        Assert.That(opened.MediaFormat, Is.Not.Null);
        Assert.That(opened.MediaFormat!.Name, Is.EqualTo(expectedName));
        if (!expectedName.StartsWith("Linear(", StringComparison.Ordinal))
        {
            Assert.That(opened.MediaFormat, Is.SameAs(MediaFormats.ByName(expectedName)));
        }
    }

    private static byte[] Build2Mg(byte[] payload, int format, uint flags)
    {
        var image = new byte[64 + payload.Length];
        var span = image.AsSpan();
        span[0] = (byte)'2';
        span[1] = (byte)'I';
        span[2] = (byte)'M';
        span[3] = (byte)'G';
        span[4] = (byte)'B';
        span[5] = (byte)'M';
        span[6] = (byte)'S';
        span[7] = (byte)'L';
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(8, 2), 64);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(0x0C, 4), format);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(0x10, 4), flags);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(0x18, 4), 64);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(0x1C, 4), payload.Length);
        payload.CopyTo(image.AsSpan(64));
        return image;
    }

    private static byte[] DiskCopyHeader(uint dataBytes)
    {
        var header = new byte[DiskCopy42Image.HeaderLength];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x40, 4), dataBytes);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(0x52, 2), 0x0100);
        return header;
    }

    private static void WithTemp(string extension, byte[] bytes, Action<string> body)
    {
        string path = Path.Join(Path.GetTempPath(), $"bms-mediaformat-{Guid.NewGuid():N}{extension}");
        try
        {
            File.WriteAllBytes(path, bytes);
            body(path);
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TestContext.Out.WriteLine($"Temp image cleanup failed for {path}: {ex.Message}");
            }
        }
    }
}