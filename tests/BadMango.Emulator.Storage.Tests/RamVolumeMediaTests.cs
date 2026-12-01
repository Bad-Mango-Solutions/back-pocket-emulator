// <copyright file="RamVolumeMediaTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Storage.Tests;

using System.Buffers.Binary;
using System.Text;

using BadMango.Emulator.Storage.Formats;

/// <summary>
/// Unit tests for <see cref="RamVolumeMedia"/>.
/// </summary>
[TestFixture]
public sealed class RamVolumeMediaTests
{
    /// <summary>
    /// Verifies flush writes a full headerless block image and replaces prior contents.
    /// </summary>
    [Test]
    public void Flush_WritesSaveImageAndReplacesExistingFile()
    {
        string root = CreateTempRoot();
        try
        {
            string savePath = Path.Join(root, "ram.po");
            File.WriteAllBytes(savePath, Enumerable.Repeat((byte)0x11, 1024).ToArray());
            using var media = new RamVolumeMedia(blockCount: 2, writeProtected: false, savePath);
            byte[] written = Enumerable.Repeat((byte)0x7C, 512).ToArray();
            media.WriteBlock(1, written);
            media.Flush();

            byte[] bytes = File.ReadAllBytes(savePath);
            Assert.Multiple(() =>
            {
                Assert.That(bytes.Length, Is.EqualTo(1024));
                Assert.That(bytes.Take(512), Is.All.EqualTo(0x00));
                Assert.That(bytes.Skip(512), Is.EqualTo(written));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a failed staged write leaves the existing destination file unchanged.
    /// </summary>
    [Test]
    public void Flush_WhenTempWriteFails_LeavesExistingDestinationUnchanged()
    {
        // Making the directory unwritable is how this test forces the staged write to fail.
        // Unix file modes are not available on Windows.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string root = CreateTempRoot();
        string savePath = Path.Join(root, "ram.po");
        byte[] original = Enumerable.Repeat((byte)0x2F, 1024).ToArray();
        try
        {
            File.WriteAllBytes(savePath, original);
            using var media = new RamVolumeMedia(blockCount: 2, writeProtected: false, savePath);
            media.WriteBlock(1, Enumerable.Repeat((byte)0x9A, 512).ToArray());
            UnixFileMode originalMode = File.GetUnixFileMode(root);
            try
            {
                File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                Assert.That(
                    () => media.Flush(),
                    Throws.TypeOf<IOException>().Or.TypeOf<UnauthorizedAccessException>());
            }
            finally
            {
                File.SetUnixFileMode(root, originalMode);
            }

            Assert.That(File.ReadAllBytes(savePath), Is.EqualTo(original));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a headerless volume has no 2IMG metadata and a format-1 load exposes it.
    /// </summary>
    [Test]
    public void Load_TwoImg_ExposesCreatorCommentAndCreatorData()
    {
        string root = CreateTempRoot();
        try
        {
            using var blank = new RamVolumeMedia(1, writeProtected: false, saveImagePath: null);
            Assert.Multiple(() =>
            {
                Assert.That(blank.Creator, Is.Null);
                Assert.That(blank.Comment, Is.Null);
                Assert.That(blank.CreatorData.IsEmpty, Is.True);
            });

            byte[] payload = Enumerable.Repeat((byte)0x64, 512).ToArray();
            byte[] comment = "note"u8.ToArray();
            byte[] creatorData = [0x01, 0x02, 0x03];
            string path = Path.Join(root, "ram.2mg");
            File.WriteAllBytes(path, BuildTwoImg(payload, comment: comment, creatorData: creatorData, dataOffset: 128));
            using RamVolumeMedia media = RamVolumeMedia.Load(path, writeProtected: false, savePath: null);
            string lockedPath = Path.Join(root, "locked.2mg");
            File.WriteAllBytes(lockedPath, BuildTwoImg(payload, flags: 0x80000000));
            using RamVolumeMedia locked = RamVolumeMedia.Load(lockedPath, writeProtected: false, savePath: null);
            Assert.That(locked.IsReadOnly, Is.True);
            var block = new byte[512];
            media.ReadBlock(0, block);
            Assert.Multiple(() =>
            {
                Assert.That(media.BlockCount, Is.EqualTo(1));
                Assert.That(media.Creator, Is.EqualTo("Zing"));
                Assert.That(media.Comment, Is.EqualTo("note"));
                Assert.That(media.CreatorData.ToArray(), Is.EqualTo(creatorData));
                Assert.That(block, Is.All.EqualTo(0x64));
                Assert.That(media.IsReadOnly, Is.False);
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies flushing a loaded 2IMG preserves the header and both optional chunks byte for byte.
    /// </summary>
    [Test]
    public void Flush_TwoImg_PreservesCommentAndCreatorChunksByteForByte()
    {
        string root = CreateTempRoot();
        try
        {
            byte[] payload = new byte[1024];
            Array.Fill<byte>(payload, 0x11, 0, 512);
            byte[] comment = "Hello RAM"u8.ToArray();
            byte[] creatorData = [0xDE, 0xAD, 0xBE, 0xEF];
            byte[] reserved = [0x10, 0x32, 0x54, 0x76, 0x98, 0xBA, 0xDC, 0xFE, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88];
            const uint flags = 0x0000015A;
            byte[] image = BuildTwoImg(payload, flags: flags, comment: comment, creatorData: creatorData, reserved: reserved, gapAfterData: 4);
            image.AsSpan(64 + payload.Length, 4).Fill(0xA5);
            string source = Path.Join(root, "source.2mg");
            string saved = Path.Join(root, "saved.2img");
            File.WriteAllBytes(source, image);

            using (RamVolumeMedia media = RamVolumeMedia.Load(source, writeProtected: false, saved))
            {
                media.WriteBlock(0, Enumerable.Repeat((byte)0x5A, 512).ToArray());
                media.Flush();
            }

            byte[] output = File.ReadAllBytes(saved);
            byte[] expected = (byte[])image.Clone();
            expected.AsSpan(64, 512).Fill(0x5A);
            TwoImgHeader header = TwoImgHeader.Parse(output.AsSpan(0, 64));
            Assert.Multiple(() =>
            {
                Assert.That(output, Is.EqualTo(expected));
                Assert.That(header.Creator, Is.EqualTo("Zing"));
                Assert.That(header.Version, Is.EqualTo(1));
                Assert.That(header.Flags, Is.EqualTo(flags));
                Assert.That(output.AsSpan(0x30, 16).ToArray(), Is.EqualTo(reserved));
                Assert.That(header.CommentLength, Is.EqualTo(comment.Length));
                Assert.That(output.AsSpan(header.CommentOffset, header.CommentLength).ToArray(), Is.EqualTo(comment));
                Assert.That(output.AsSpan(header.CreatorDataOffset, header.CreatorDataLength).ToArray(), Is.EqualTo(creatorData));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a magic-detected 2IMG saved back to the same unusual path stays a 2IMG.
    /// </summary>
    [Test]
    public void Flush_SamePathUnusualExtension_StaysTwoImg()
    {
        string root = CreateTempRoot();
        try
        {
            byte[] payload = Enumerable.Repeat((byte)0x21, 512).ToArray();
            byte[] comment = "keep"u8.ToArray();
            string path = Path.Join(root, "ram.vol");
            File.WriteAllBytes(path, BuildTwoImg(payload, creator: "AbC!", comment: comment));
            using (RamVolumeMedia media = RamVolumeMedia.Load(path, writeProtected: false, path))
            {
                media.WriteBlock(0, Enumerable.Repeat((byte)0x44, 512).ToArray());
                media.Flush();
            }

            byte[] saved = File.ReadAllBytes(path);
            TwoImgHeader header = TwoImgHeader.Parse(saved.AsSpan(0, 64));
            Assert.Multiple(() =>
            {
                Assert.That(saved.AsSpan(0, 4).ToArray(), Is.EqualTo("2IMG"u8.ToArray()));
                Assert.That(header.Creator, Is.EqualTo("AbC!"));
                Assert.That(header.CommentLength, Is.EqualTo(comment.Length));
                Assert.That(saved.AsSpan(header.CommentOffset, header.CommentLength).ToArray(), Is.EqualTo(comment));
                Assert.That(saved.AsSpan(header.DataOffset, 512).ToArray(), Is.All.EqualTo(0x44));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a 2IMG saved to a headerless path writes only the block payload.
    /// </summary>
    [Test]
    public void Flush_TwoImgToHeaderless_WritesPayloadOnly()
    {
        string root = CreateTempRoot();
        try
        {
            byte[] payload = new byte[1024];
            Array.Fill<byte>(payload, 0x77, 512, 512);
            string source = Path.Join(root, "in.2mg");
            string saved = Path.Join(root, "out.po");
            File.WriteAllBytes(source, BuildTwoImg(payload, comment: "gone"u8.ToArray(), creatorData: [0x09]));
            using (RamVolumeMedia media = RamVolumeMedia.Load(source, writeProtected: false, saved))
            {
                media.WriteBlock(0, Enumerable.Repeat((byte)0x18, 512).ToArray());
                media.Flush();
            }

            byte[] output = File.ReadAllBytes(saved);
            Assert.Multiple(() =>
            {
                Assert.That(output, Has.Length.EqualTo(1024));
                Assert.That(output.Take(512), Is.All.EqualTo(0x18));
                Assert.That(output.Skip(512), Is.All.EqualTo(0x77));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies a headerless volume saved to .2mg/.2IMG gets a new BMSL format-1 header.
    /// </summary>
    [Test]
    public void Flush_HeaderlessSource_WritesNewFormat1TwoImg()
    {
        string root = CreateTempRoot();
        try
        {
            AssertNewTwoImg(root, "saved.2mg", writeProtected: false, locked: false);
            AssertNewTwoImg(root, "saved.2IMG", writeProtected: true, locked: true);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Verifies format, version, header length, and chunk-order failures are rejected.
    /// </summary>
    [Test]
    public void Load_TwoImg_RejectsVersionHeaderLengthAndChunkOrder()
    {
        string root = CreateTempRoot();
        try
        {
            byte[] payload = new byte[512];
            AssertLoadFails(root, "version.2mg", BuildTwoImg(payload, version: 0), "version");
            AssertLoadFails(root, "short.2mg", BuildTwoImg(payload, headerLength: 52), "header length");
            AssertLoadFails(root, "format3.2mg", BuildTwoImg(payload, format: 3), "format 3");
            byte[] overlap = BuildTwoImg(payload, comment: "abcd"u8.ToArray());
            BinaryPrimitives.WriteInt32LittleEndian(overlap.AsSpan(0x20), 64);
            AssertLoadFails(root, "overlap.2mg", overlap, "comment");
            byte[] zero = BuildTwoImg(payload);
            BinaryPrimitives.WriteInt32LittleEndian(zero.AsSpan(0x20), 80);
            AssertLoadFails(root, "zero.2mg", zero, "zero offset");
            byte[] order = BuildTwoImg(payload, comment: "abcdefghi"u8.ToArray(), creatorData: [0x01, 0x02]);
            int commentOffset = BinaryPrimitives.ReadInt32LittleEndian(order.AsSpan(0x20));
            BinaryPrimitives.WriteInt32LittleEndian(order.AsSpan(0x28), commentOffset);
            AssertLoadFails(root, "order.2mg", order, "creator-data");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A DiskCopy 4.2 source loads its blocks, and saving the same path keeps the header and tags.</summary>
    [Test]
    public void LoadAndFlush_DiskCopy42_PreservesHeaderAndTags()
    {
        string root = CreateTempRoot();
        try
        {
            string path = Path.Join(root, "ram.dc42");
            var data = new byte[1024];
            data[0] = 0x3C;
            var tags = new byte[24];
            tags[0] = 0xAB;
            tags[12] = 0xCD;
            var file = new byte[DiskCopy42Image.HeaderLength + data.Length + tags.Length];
            DiskCopy42Image.WriteHeader(
                file,
                "RAMVOL",
                (uint)data.Length,
                (uint)tags.Length,
                encoding: 1,
                formatByte: 0x24,
                DiskCopy42Image.Checksum(data),
                DiskCopy42Image.TagChecksum(tags));
            data.CopyTo(file.AsSpan(DiskCopy42Image.HeaderLength));
            tags.CopyTo(file.AsSpan(DiskCopy42Image.HeaderLength + data.Length));
            File.WriteAllBytes(path, file);

            using (var media = RamVolumeMedia.Load(path, writeProtected: false, path))
            {
                var first = new byte[512];
                media.ReadBlock(0, first);
                Assert.That(first[0], Is.EqualTo(0x3C));
                first[0] = 0x44;
                media.WriteBlock(0, first);
                media.Flush();
            }

            byte[] saved = File.ReadAllBytes(path);
            Assert.Multiple(() =>
            {
                Assert.That(saved.AsSpan(0, 0x48).ToArray(), Is.EqualTo(file.AsSpan(0, 0x48).ToArray()));
                Assert.That(saved.AsSpan(0x50, 4).ToArray(), Is.EqualTo(file.AsSpan(0x50, 4).ToArray()));
                Assert.That(saved[DiskCopy42Image.HeaderLength], Is.EqualTo(0x44));
                Assert.That(saved.AsSpan(DiskCopy42Image.HeaderLength + data.Length).ToArray(), Is.EqualTo(tags));
            });
            using var reopened = RamVolumeMedia.Load(path, writeProtected: true, savePath: null);
            var check = new byte[512];
            reopened.ReadBlock(0, check);
            Assert.That(check[0], Is.EqualTo(0x44));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Saving a raw <c>.img</c> back keeps the raw bytes. A new <c>.img</c> save writes DiskCopy 4.2.</summary>
    [Test]
    public void Flush_Img_KeepsOpenedFormatAndCreatesDiskCopy()
    {
        string root = CreateTempRoot();
        try
        {
            string rawPath = Path.Join(root, "raw.img");
            var raw = new byte[1024];
            raw[0] = 0x11;
            File.WriteAllBytes(rawPath, raw);
            using (var media = RamVolumeMedia.Load(rawPath, writeProtected: false, rawPath))
            {
                var block = new byte[512];
                block[0] = 0x22;
                media.WriteBlock(0, block);
                media.Flush();
            }

            byte[] savedRaw = File.ReadAllBytes(rawPath);
            Assert.That(savedRaw.Length, Is.EqualTo(1024));
            Assert.That(savedRaw[0], Is.EqualTo(0x22));
            Assert.That(DiskCopy42Image.TryMatch(savedRaw, savedRaw.Length), Is.False);

            string createdPath = Path.Join(root, "new.img");
            using (var media = new RamVolumeMedia(2, writeProtected: false, createdPath))
            {
                media.Flush();
            }

            byte[] created = File.ReadAllBytes(createdPath);
            Assert.That(DiskCopy42Image.TryMatch(created, created.Length), Is.True);
            using var opened = new DiskImageFactory().Open(createdPath);
            Assert.That(opened.Format, Is.EqualTo(DiskImageFormat.DiskCopy42));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A DiskCopy <c>.img</c> saved back stays DiskCopy 4.2.</summary>
    [Test]
    public void Flush_DiskCopyImg_StaysDiskCopy()
    {
        string root = CreateTempRoot();
        try
        {
            string path = Path.Join(root, "copy.img");
            File.WriteAllBytes(path, DiskCopy42Image.Compose(new byte[1024], "IMG"));
            using (var media = RamVolumeMedia.Load(path, writeProtected: false, path))
            {
                var block = new byte[512];
                block[0] = 0x61;
                media.WriteBlock(0, block);
                media.Flush();
            }

            byte[] saved = File.ReadAllBytes(path);
            Assert.That(DiskCopy42Image.TryMatch(saved, saved.Length), Is.True);
            using var opened = new DiskImageFactory().Open(path);
            var image = (DiskCopy42Image)((ImageBlockResult)opened).Media;
            var first = new byte[512];
            image.ReadBlock(0, first);
            Assert.Multiple(() =>
            {
                Assert.That(image.Name, Is.EqualTo("IMG"));
                Assert.That(first[0], Is.EqualTo(0x61));
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void AssertNewTwoImg(string root, string name, bool writeProtected, bool locked)
    {
        string path = Path.Join(root, name);
        File.WriteAllBytes(path, [0x00]);
        using var media = new RamVolumeMedia(2, writeProtected, path);
        if (writeProtected)
        {
            Assert.That(() => media.WriteBlock(0, new byte[512]), Throws.InvalidOperationException);
        }
        else
        {
            media.WriteBlock(1, Enumerable.Repeat((byte)0x3B, 512).ToArray());
        }

        media.Flush();

        byte[] written = File.ReadAllBytes(path);
        TwoImgHeader header = TwoImgHeader.Parse(written.AsSpan(0, 64));
        Assert.Multiple(() =>
        {
            Assert.That(header.Creator, Is.EqualTo("BMSL"));
            Assert.That(header.Version, Is.EqualTo(1));
            Assert.That(header.Format, Is.EqualTo(1));
            Assert.That(header.HeaderLength, Is.EqualTo(64));
            Assert.That(header.BlockCount, Is.EqualTo(2));
            Assert.That(header.DataOffset, Is.EqualTo(64));
            Assert.That(header.DataLength, Is.EqualTo(1024));
            Assert.That(header.CommentOffset, Is.Zero);
            Assert.That(header.CommentLength, Is.Zero);
            Assert.That(header.CreatorDataOffset, Is.Zero);
            Assert.That(header.CreatorDataLength, Is.Zero);
            Assert.That(header.IsWriteProtected, Is.EqualTo(locked));
            Assert.That(written.AsSpan(0x30, 16).ToArray(), Is.All.EqualTo(0x00));
            Assert.That(written, Has.Length.EqualTo(64 + 1024));
            Assert.That(written.AsSpan(64 + 512, 512).ToArray(), Is.All.EqualTo(writeProtected ? 0x00 : 0x3B));
        });
    }

    private static void AssertLoadFails(string root, string name, byte[] image, string excerpt)
    {
        string path = Path.Join(root, name);
        File.WriteAllBytes(path, image);
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => RamVolumeMedia.Load(path, writeProtected: false, savePath: null))!;
        Assert.That(ex.Message, Does.Contain(excerpt).IgnoreCase);
    }

    private static byte[] BuildTwoImg(
        byte[] payload,
        int format = 1,
        uint? blockCount = null,
        int dataOffset = 64,
        int? dataLength = null,
        ushort version = 1,
        int headerLength = 64,
        uint flags = 0,
        string creator = "Zing",
        byte[]? comment = null,
        byte[]? creatorData = null,
        byte[]? reserved = null,
        int gapAfterData = 0)
    {
        comment ??= [];
        creatorData ??= [];
        int length = dataLength ?? payload.Length;
        uint blocks = blockCount ?? (uint)(payload.Length / 512);
        int payloadEnd = dataOffset + payload.Length;
        int cursor = payloadEnd + Math.Max(gapAfterData, 0);
        int commentOffset = 0;
        int creatorOffset = 0;
        if (comment.Length > 0)
        {
            commentOffset = cursor;
            cursor += comment.Length;
        }

        if (creatorData.Length > 0)
        {
            creatorOffset = cursor;
            cursor += creatorData.Length;
        }

        int size = Math.Max(64, Math.Max(headerLength, cursor));
        if (dataOffset >= 64 && payloadEnd > size)
        {
            size = payloadEnd;
        }

        var image = new byte[size];
        image[0] = (byte)'2';
        image[1] = (byte)'I';
        image[2] = (byte)'M';
        image[3] = (byte)'G';
        Encoding.ASCII.GetBytes(creator).AsSpan(0, Math.Min(4, creator.Length)).CopyTo(image.AsSpan(4));
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(8), (ushort)headerLength);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x0A), version);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x0C), format);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x10), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x14), blocks);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x18), dataOffset);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x1C), length);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x20), commentOffset);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x24), comment.Length);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x28), creatorOffset);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x2C), creatorData.Length);
        if (reserved is { Length: > 0 })
        {
            reserved.AsSpan(0, Math.Min(16, reserved.Length)).CopyTo(image.AsSpan(0x30));
        }

        if (payload.Length > 0 && dataOffset >= 64 && dataOffset + payload.Length <= image.Length)
        {
            payload.CopyTo(image.AsSpan(dataOffset));
        }

        if (comment.Length > 0)
        {
            comment.CopyTo(image.AsSpan(commentOffset));
        }

        if (creatorData.Length > 0)
        {
            creatorData.CopyTo(image.AsSpan(creatorOffset));
        }

        return image;
    }

    private static string CreateTempRoot()
    {
        string root = Path.Join(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(root);
        return root;
    }
}