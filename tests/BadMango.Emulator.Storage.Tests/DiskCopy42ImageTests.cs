// <copyright file="DiskCopy42ImageTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Tests;

using BadMango.Emulator.Storage.Formats;

/// <summary>
/// DiskCopy 4.2 detection, checksums, and round-trip saves. Fixtures are built in the test.
/// </summary>
[TestFixture]
public class DiskCopy42ImageTests
{
    /// <summary>Tag size must match the bytes left in the file and fit in an array.</summary>
    [Test]
    public void CheckedTagLength_RejectsAMismatchAndConvertsWhenItFits()
    {
        Assert.That(DiskCopy42Image.CheckedTagLength(24, 24), Is.EqualTo(24));
        var mismatch = Assert.Throws<InvalidDataException>(() => DiskCopy42Image.CheckedTagLength(24, 12));
        var tooBig = Assert.Throws<InvalidDataException>(() => DiskCopy42Image.CheckedTagLength(uint.MaxValue, uint.MaxValue));
        var negative = Assert.Throws<InvalidDataException>(() => DiskCopy42Image.CheckedTagLength(0, -1));
        Assert.Multiple(() =>
        {
            Assert.That(mismatch!.Message, Does.Contain("24").And.Contain("12"));
            Assert.That(tooBig!.Message, Does.Contain(uint.MaxValue.ToString()));
            Assert.That(negative!.Message, Does.Contain("-1"));
        });
    }

    /// <summary>The checksum adds each big-endian word and then rotates right one bit.</summary>
    [Test]
    public void Checksum_AddsWordThenRotatesRight()
    {
        Assert.That(DiskCopy42Image.Checksum([0x00, 0x01]), Is.EqualTo(0x80000000u));
    }

    /// <summary>The tag checksum ignores the first 12 bytes.</summary>
    [Test]
    public void TagChecksum_SkipsFirstTwelveBytes()
    {
        var tags = new byte[14];
        tags[0] = 0xFF;
        tags[13] = 0x01;
        Assert.Multiple(() =>
        {
            Assert.That(DiskCopy42Image.TagChecksum(tags), Is.EqualTo(0x80000000u));
            Assert.That(DiskCopy42Image.TagChecksum(new byte[12]), Is.EqualTo(0u));
            Assert.That(DiskCopy42Image.TagChecksum([]), Is.EqualTo(0u));
        });
    }

    /// <summary>Each standard DiskCopy size opens from structure, without depending on the extension.</summary>
    /// <param name="blocks">The payload block count.</param>
    [TestCase(800)]
    [TestCase(1440)]
    [TestCase(1600)]
    [TestCase(2880)]
    public void Open_StandardSizes_DoNotRequireTheExtension(int blocks)
    {
        string root = CreateRoot();
        try
        {
            string path = Path.Join(root, "volume.bin");
            byte[] payload = new byte[blocks * 512];
            payload[0] = 0x42;
            File.WriteAllBytes(path, DiskCopy42Image.Compose(payload, "SYNTH"));
            using DiskImageOpenResult open = new DiskImageFactory().Open(path);
            var block = (ImageBlockResult)open;
            var media = (DiskCopy42Image)block.Media;
            var first = new byte[512];
            media.ReadBlock(0, first);
            Assert.Multiple(() =>
            {
                Assert.That(open.Format, Is.EqualTo(DiskImageFormat.DiskCopy42));
                Assert.That(media.BlockCount, Is.EqualTo(blocks));
                Assert.That(media.BlockSize, Is.EqualTo(512));
                Assert.That(media.Name, Is.EqualTo("SYNTH"));
                Assert.That(media.DataSize, Is.EqualTo(payload.Length));
                Assert.That(media.DataChecksum, Is.EqualTo(DiskCopy42Image.Checksum(payload)));
                Assert.That(media.StoredTagChecksum, Is.EqualTo(0u));
                Assert.That(media.Magic, Is.EqualTo((ushort)0x0100));
                Assert.That(first[0], Is.EqualTo(0x42));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A bad data checksum or a bad tag checksum fails the open and names which one failed.</summary>
    [Test]
    public void Open_BadChecksum_IsRejected()
    {
        string root = CreateRoot();
        try
        {
            string dataPath = Path.Join(root, "bad-data.dc42");
            byte[] image = DiskCopy42Image.Compose(new byte[512], "BAD");
            image[DiskCopy42Image.HeaderLength] ^= 0x01;
            File.WriteAllBytes(dataPath, image);
            var data = Assert.Throws<InvalidDataException>(() => new DiskImageFactory().Open(dataPath));
            Assert.That(data!.Message, Does.Contain(dataPath).And.Contain("data checksum"));

            string tagPath = Path.Join(root, "bad-tag.img");
            byte[] tagged = BuildTagged(blocks: 2, name: "TAGS");
            int tagStart = DiskCopy42Image.HeaderLength + (2 * 512);
            tagged[tagStart + 12] ^= 0x01;
            File.WriteAllBytes(tagPath, tagged);
            var tag = Assert.Throws<InvalidDataException>(() => new DiskImageFactory().Open(tagPath));
            Assert.That(tag!.Message, Does.Contain(tagPath).And.Contain("tag checksum"));

            tagged[tagStart + 12] ^= 0x01;
            tagged[tagStart] ^= 0xFF;
            File.WriteAllBytes(tagPath, tagged);
            Assert.DoesNotThrow(() =>
            {
                using DiskImageOpenResult open = new DiskImageFactory().Open(tagPath);
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// A <c>.img</c> is DiskCopy 4.2 when the header validates, a 5.25" sector image at 140K or 147K, and raw otherwise.
    /// </summary>
    [Test]
    public void Open_Img_FollowsHeaderOrSectorLength()
    {
        string root = CreateRoot();
        try
        {
            string diskCopy = Path.Join(root, "copy.img");
            File.WriteAllBytes(diskCopy, DiskCopy42Image.Compose(new byte[512], "IMG"));
            using (DiskImageOpenResult open = new DiskImageFactory().Open(diskCopy))
            {
                Assert.That(open.Format, Is.EqualTo(DiskImageFormat.DiskCopy42));
            }

            string sector = Path.Join(root, "sector.img");
            File.WriteAllBytes(sector, new byte[35 * 16 * 256]);
            using (DiskImageOpenResult open = new DiskImageFactory().Open(sector))
            {
                Assert.That(open, Is.InstanceOf<Image525AndBlockResult>());
                Assert.That(((Image525AndBlockResult)open).TrackMedia.Geometry.TrackCount, Is.EqualTo(35));
            }

            string raw = Path.Join(root, "raw.img");
            File.WriteAllBytes(raw, new byte[2048]);
            using (DiskImageOpenResult open = new DiskImageFactory().Open(raw))
            {
                Assert.That(open.Format, Is.EqualTo(DiskImageFormat.HdvBlockImage));
                Assert.That(((ImageBlockResult)open).Media.BlockCount, Is.EqualTo(4));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A 140K .dsk stays a sector image.</summary>
    [Test]
    public void Open_140KDsk_StaysASectorImage()
    {
        string root = CreateRoot();
        try
        {
            string path = Path.Join(root, "blank.dsk");
            File.WriteAllBytes(path, new byte[35 * 16 * 256]);
            using DiskImageOpenResult open = new DiskImageFactory().Open(path);
            Assert.That(open, Is.InstanceOf<Image525AndBlockResult>());
            Assert.That(open.Format, Is.Not.EqualTo(DiskImageFormat.DiskCopy42));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A .dsk that is actually DiskCopy 4.2 is not taken by the 5.25" path.</summary>
    [Test]
    public void Open_DiskCopyWithDskExtension_IsDiskCopy()
    {
        string root = CreateRoot();
        try
        {
            string path = Path.Join(root, "wrapped.dsk");
            File.WriteAllBytes(path, DiskCopy42Image.Compose(new byte[512], "DSK"));
            using DiskImageOpenResult open = new DiskImageFactory().Open(path);
            Assert.That(open.Format, Is.EqualTo(DiskImageFormat.DiskCopy42));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Saving back preserves the header and tags and rewrites valid checksums.</summary>
    [Test]
    public void Flush_PreservesHeaderAndTags()
    {
        string root = CreateRoot();
        try
        {
            string path = Path.Join(root, "keep.dc42");
            byte[] original = BuildTagged(blocks: 2, name: "KEEP");
            byte encoding = original[0x50];
            byte format = original[0x51];
            File.WriteAllBytes(path, original);
            using (DiskImageOpenResult open = new DiskImageFactory().Open(path))
            {
                var media = (DiskCopy42Image)((ImageBlockResult)open).Media;
                var block = new byte[512];
                block[0] = 0x5A;
                media.WriteBlock(1, block);
                media.Flush();
            }

            byte[] saved = File.ReadAllBytes(path);
            Assert.Multiple(() =>
            {
                Assert.That(saved.AsSpan(0, 0x48).ToArray(), Is.EqualTo(original.AsSpan(0, 0x48).ToArray()));
                Assert.That(saved[0x50], Is.EqualTo(encoding));
                Assert.That(saved[0x51], Is.EqualTo(format));
                Assert.That(saved.AsSpan(0x52, 2).ToArray(), Is.EqualTo(original.AsSpan(0x52, 2).ToArray()));
                Assert.That(saved.AsSpan(DiskCopy42Image.HeaderLength + 1024).ToArray(), Is.EqualTo(original.AsSpan(DiskCopy42Image.HeaderLength + 1024).ToArray()));
                Assert.That(saved[DiskCopy42Image.HeaderLength + 512], Is.EqualTo(0x5A));
            });
            Assert.DoesNotThrow(() =>
            {
                using DiskImageOpenResult reopened = new DiskImageFactory().Open(path);
                Assert.That(((ImageBlockResult)reopened).Media.BlockCount, Is.EqualTo(2));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static byte[] BuildTagged(int blocks, string name)
    {
        var data = new byte[blocks * 512];
        var tags = new byte[blocks * 12];
        tags[0] = 0x11;
        tags[12] = 0x22;
        var file = new byte[DiskCopy42Image.HeaderLength + data.Length + tags.Length];
        DiskCopy42Image.WriteHeader(
            file,
            name,
            (uint)data.Length,
            (uint)tags.Length,
            DiskCopy42Image.EncodingForBlocks(blocks),
            DiskCopy42Image.FormatByteForBlocks(blocks),
            DiskCopy42Image.Checksum(data),
            DiskCopy42Image.TagChecksum(tags));
        data.CopyTo(file.AsSpan(DiskCopy42Image.HeaderLength));
        tags.CopyTo(file.AsSpan(DiskCopy42Image.HeaderLength + data.Length));
        return file;
    }

    private static string CreateRoot()
    {
        string root = Path.Join(Path.GetTempPath(), "bms-dc42-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}