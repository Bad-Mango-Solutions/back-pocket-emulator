// <copyright file="DiskCommandsTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;
using BadMango.Emulator.Storage.FileSystems;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;
using BadMango.Emulator.Storage.Tests.FileSystems;

/// <summary>
/// Unit tests for <see cref="DiskCommand"/>, <see cref="DiskCreateCommand"/>, and
/// <see cref="DiskInfoCommand"/>.
/// </summary>
[TestFixture]
public sealed class DiskCommandsTests
{
    private string tempRoot = null!;
    private List<string> tempFiles = null!;
    private DebugContext debugContext = null!;
    private StringWriter outputWriter = null!;
    private StringWriter errorWriter = null!;

    /// <summary>Sets up per-test fixtures.</summary>
    [SetUp]
    public void SetUp()
    {
        this.tempRoot = Path.Combine(Path.GetTempPath(), $"bms-disk-{Guid.NewGuid():N}");
        Directory.CreateDirectory(this.tempRoot);
        this.tempFiles = [];

        this.outputWriter = new StringWriter();
        this.errorWriter = new StringWriter();

        var dispatcher = new CommandDispatcher();
        this.debugContext = new DebugContext(dispatcher, this.outputWriter, this.errorWriter);
        this.debugContext.AttachDiskImageFactory(new DiskImageFactory());
    }

    /// <summary>Cleans up per-test temp files.</summary>
    [TearDown]
    public void TearDown()
    {
        this.outputWriter.Dispose();
        this.errorWriter.Dispose();
        this.debugContext.Dispose();
        try
        {
            if (Directory.Exists(this.tempRoot))
            {
                Directory.Delete(this.tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort.
        }

        foreach (var f in this.tempFiles)
        {
            try
            {
                if (File.Exists(f))
                {
                    File.Delete(f);
                }
            }
            catch (IOException)
            {
                // Best effort.
            }
        }
    }

    /// <summary>Top-level <c>disk</c> command name and aliases.</summary>
    [Test]
    public void DiskCommand_Metadata_IsCorrect()
    {
        var cmd = new DiskCommand();
        Assert.Multiple(() =>
        {
            Assert.That(cmd.Name, Is.EqualTo("disk"));
            Assert.That(cmd.Description, Does.Contain("disk image"));
        });
    }

    /// <summary>Top-level <c>disk</c> with no args returns an error suggesting subcommands.</summary>
    [Test]
    public void DiskCommand_NoArgs_ReturnsError()
    {
        var cmd = new DiskCommand();
        var result = cmd.Execute(this.debugContext, []);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("create").And.Contain("info").And.Contain("boot"));
        });
    }

    /// <summary>An unknown subcommand is rejected with a clear error.</summary>
    [Test]
    public void DiskCommand_UnknownSubcommand_ReturnsError()
    {
        var cmd = new DiskCommand();
        var result = cmd.Execute(this.debugContext, ["wibble"]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("wibble"));
        });
    }

    /// <summary>The two subcommand classes carry the auto-registration attribute.</summary>
    [Test]
    public void DiskSubcommands_AreMarkedForAutoRegistration()
    {
        Assert.Multiple(() =>
        {
            Assert.That(typeof(DiskCommand).GetCustomAttributes(typeof(BadMango.Emulator.Devices.DeviceDebugCommandAttribute), inherit: false), Is.Not.Empty);
            Assert.That(typeof(DiskCreateCommand).GetCustomAttributes(typeof(BadMango.Emulator.Devices.DeviceDebugCommandAttribute), inherit: false), Is.Not.Empty);
            Assert.That(typeof(DiskInfoCommand).GetCustomAttributes(typeof(BadMango.Emulator.Devices.DeviceDebugCommandAttribute), inherit: false), Is.Not.Empty);
        });
    }

    /// <summary><c>disk-create</c> advertises every supported flag through its <c>Options</c> list so <c>help</c> works.</summary>
    [Test]
    public void DiskCreate_OptionsListAdvertisesAllFlags()
    {
        var names = new DiskCreateCommand().Options.Select(o => o.Name).ToList();
        Assert.That(names, Is.EquivalentTo(new[] { "--size", "--format", "--bootable", "--volume-name", "--volume-number", "--only-uppercase" }));
    }

    /// <summary><c>disk-create</c> writes via a temp file + rename, leaving no leftover staging file on success.</summary>
    [Test]
    public void DiskCreate_DoesNotLeaveStagingFile()
    {
        var path = this.TempPath(".dsk");
        var c = new DiskCreateCommand().Execute(this.debugContext, [path, "--format", "dos33"]);
        Assert.That(c.Success, Is.True, c.Message);

        var leftover = Directory.GetFiles(this.tempRoot, "*.tmp", SearchOption.TopDirectoryOnly);
        Assert.That(leftover, Is.Empty, "Atomic write should not leave any *.tmp staging file behind.");
    }

    /// <summary><c>disk create</c> with no arguments is rejected with usage.</summary>
    [Test]
    public void DiskCreate_NoArgs_ReturnsError()
    {
        var cmd = new DiskCreateCommand();
        var result = cmd.Execute(this.debugContext, []);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("Path required"));
        });
    }

    /// <summary><c>disk create</c> rejects an unsupported file extension.</summary>
    [Test]
    public void DiskCreate_UnsupportedExtension_ReturnsError()
    {
        var path = this.TempPath(".woz");
        var cmd = new DiskCreateCommand();
        var result = cmd.Execute(this.debugContext, [path]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain(".woz"));
        });
    }

    /// <summary><c>disk create</c> refuses to overwrite an existing file.</summary>
    [Test]
    public void DiskCreate_RefusesToOverwrite()
    {
        var path = this.TempPath(".dsk");
        File.WriteAllBytes(path, [0]);
        var cmd = new DiskCreateCommand();
        var result = cmd.Execute(this.debugContext, [path]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("Refusing to overwrite"));
        });
    }

    /// <summary><c>disk create</c> with bad option value reports a clear error.</summary>
    [Test]
    public void DiskCreate_BadVolumeNumber_ReturnsError()
    {
        var path = this.TempPath(".dsk");
        var cmd = new DiskCreateCommand();
        var result = cmd.Execute(this.debugContext, [path, "--format", "dos33", "--volume-number", "999"]);
        Assert.That(result.Success, Is.False);
    }

    /// <summary><c>disk create</c> rejects --format prodos on a .do (DOS-ordered) container.</summary>
    [Test]
    public void DiskCreate_ProDosOnDoExtension_ReturnsError()
    {
        var path = this.TempPath(".do");
        var cmd = new DiskCreateCommand();
        var result = cmd.Execute(this.debugContext, [path, "--format", "prodos"]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("prodos"));
        });
    }

    /// <summary><c>disk create</c> default raw .dsk is opened back as a 5.25" sector image.</summary>
    [Test]
    public void DiskCreate_RawDsk_RoundTripsThroughFactory()
    {
        var path = this.TempPath(".dsk");
        var cmd = new DiskCreateCommand();
        var result = cmd.Execute(this.debugContext, [path]);
        Assert.That(result.Success, Is.True, result.Message);

        Assert.That(new FileInfo(path).Length, Is.EqualTo(35 * 16 * 256));

        var open = new DiskImageFactory().Open(path, forceReadOnly: true);
        Assert.That(open, Is.InstanceOf<Image525AndBlockResult>());
    }

    /// <summary>DOS 3.3 format produces a valid VTOC that the order sniffer recognises as DOS.</summary>
    [Test]
    public void DiskCreate_Dos33Dsk_ProducesValidVtoc()
    {
        var path = this.TempPath(".dsk");
        var cmd = new DiskCreateCommand();
        var result = cmd.Execute(this.debugContext, [path, "--format", "dos33", "--volume-number", "200"]);
        Assert.That(result.Success, Is.True, result.Message);

        var open = (Image525AndBlockResult)new DiskImageFactory().Open(path, forceReadOnly: true);
        Assert.Multiple(() =>
        {
            Assert.That(open.Format, Is.EqualTo(DiskImageFormat.Dos33SectorImage));
            Assert.That(open.SectorOrder, Is.EqualTo(SectorOrder.Dos33));
            Assert.That(open.WasOrderSniffed, Is.True, "DOS 3.3 VTOC must be detectable by the .dsk sniffer.");
        });

        // Validate VTOC fields directly: DOS-logical sector 0 of track 17 is at file offset 17*16*256.
        var bytes = File.ReadAllBytes(path);
        var vtocOffset = 17 * 16 * 256;
        Assert.Multiple(() =>
        {
            Assert.That(bytes[vtocOffset + 0x01], Is.EqualTo(0x11));
            Assert.That(bytes[vtocOffset + 0x03], Is.EqualTo(0x03));
            Assert.That(bytes[vtocOffset + 0x06], Is.EqualTo(200));
            Assert.That(bytes[vtocOffset + 0x35], Is.EqualTo(0x10));
        });
    }

    /// <summary>ProDOS format on .po produces a valid root directory at block 2.</summary>
    [Test]
    public void DiskCreate_ProDosPo_ProducesValidRootDirectory()
    {
        var path = this.TempPath(".po");
        var cmd = new DiskCreateCommand();
        var result = cmd.Execute(this.debugContext, [path, "--format", "prodos", "--volume-name", "TESTVOL"]);
        Assert.That(result.Success, Is.True, result.Message);

        var open = (Image525AndBlockResult)new DiskImageFactory().Open(path, forceReadOnly: true);
        Assert.Multiple(() =>
        {
            Assert.That(open.Format, Is.EqualTo(DiskImageFormat.ProDosSectorImage));
            Assert.That(open.SectorOrder, Is.EqualTo(SectorOrder.ProDos));
        });

        // Read block 2 via the BlockMedia view and validate the volume header.
        var keyBlock = new byte[512];
        open.BlockMedia.ReadBlock(2, keyBlock);
        Assert.Multiple(() =>
        {
            Assert.That(keyBlock[0], Is.EqualTo(0));
            Assert.That(keyBlock[1], Is.EqualTo(0));
            Assert.That(keyBlock[4] & 0xF0, Is.EqualTo(0xF0));
            Assert.That(keyBlock[4] & 0x0F, Is.EqualTo(7), "Volume name length should match 'TESTVOL'.");

            var name = System.Text.Encoding.ASCII.GetString(keyBlock, 5, 7);
            Assert.That(name, Is.EqualTo("TESTVOL"));

            // total_blocks little-endian at offset 0x29..0x2A.
            var total = (ushort)(keyBlock[0x29] | (keyBlock[0x2A] << 8));
            Assert.That(total, Is.EqualTo(280));
        });
    }

    /// <summary>ProDOS .hdv at 32M produces a valid block image accepted by the factory.</summary>
    [Test]
    public void DiskCreate_ProDosHdv32M_RoundTripsThroughFactory()
    {
        var path = this.TempPath(".hdv");
        var cmd = new DiskCreateCommand();
        var result = cmd.Execute(this.debugContext, [path, "--size", "32M", "--format", "prodos", "--volume-name", "BIG"]);
        Assert.That(result.Success, Is.True, result.Message);

        var open = (ImageBlockResult)new DiskImageFactory().Open(path, forceReadOnly: true);
        Assert.Multiple(() =>
        {
            Assert.That(open.Format, Is.EqualTo(DiskImageFormat.HdvBlockImage));
            Assert.That(open.Media.BlockCount, Is.EqualTo(65535));
        });
    }

    /// <summary>2MG with ProDOS format writes version 1 and a block count of data length / 512.</summary>
    [Test]
    public void DiskCreate_ProDosTwoImg_RoundTripsAndHasHeader()
    {
        var path = this.TempPath(".2mg");
        var cmd = new DiskCreateCommand();
        var result = cmd.Execute(this.debugContext, [path, "--format", "prodos", "--volume-name", "BLANK"]);
        Assert.That(result.Success, Is.True, result.Message);

        using var open = (Image525AndBlockResult)new DiskImageFactory().Open(path, forceReadOnly: true);
        Assert.That(open.Format, Is.EqualTo(DiskImageFormat.TwoImgProDos));

        // Header must parse correctly.
        var head = File.ReadAllBytes(path);
        var header = TwoImgHeader.Parse(head.AsSpan(0, 64));
        Assert.Multiple(() =>
        {
            Assert.That(header.Creator, Is.EqualTo("BMSL"));
            Assert.That(header.HeaderLength, Is.EqualTo(64));
            Assert.That(header.Version, Is.EqualTo(1));
            Assert.That(header.Format, Is.EqualTo(1));
            Assert.That(header.Flags, Is.EqualTo(0));
            Assert.That(header.DataOffset, Is.EqualTo(64));
            Assert.That(header.DataLength, Is.EqualTo(35 * 16 * 256));
            Assert.That(header.BlockCount, Is.EqualTo(280));
            Assert.That(header.BlockCount, Is.EqualTo(header.DataLength / 512));
        });
    }

    /// <summary>A 65,535-block ProDOS 2MG writes version 1 and that block count.</summary>
    [Test]
    public void DiskCreate_ProDosTwoImg32M_WritesVersionAndBlockCount()
    {
        const int blocks = 65535;
        var path = this.TempPath(".2mg");
        var cmd = new DiskCreateCommand();
        var result = cmd.Execute(this.debugContext, [path, "--size", "32M", "--format", "prodos", "--volume-name", "BIG"]);
        Assert.That(result.Success, Is.True, result.Message);

        using var open = (ImageBlockResult)new DiskImageFactory().Open(path, forceReadOnly: true);
        var head = new byte[64];
        using (var stream = File.OpenRead(path))
        {
            var read = stream.Read(head, 0, head.Length);
            Assert.That(read, Is.EqualTo(head.Length));
        }

        var header = TwoImgHeader.Parse(head);
        Assert.Multiple(() =>
        {
            Assert.That(open.Format, Is.EqualTo(DiskImageFormat.TwoImgProDos));
            Assert.That(open.Media.BlockCount, Is.EqualTo(blocks));
            Assert.That(header.Creator, Is.EqualTo("BMSL"));
            Assert.That(header.HeaderLength, Is.EqualTo(64));
            Assert.That(header.Version, Is.EqualTo(1));
            Assert.That(header.Format, Is.EqualTo(1));
            Assert.That(header.Flags, Is.EqualTo(0));
            Assert.That(header.DataOffset, Is.EqualTo(64));
            Assert.That(header.DataLength, Is.EqualTo(blocks * 512));
            Assert.That(header.BlockCount, Is.EqualTo(blocks));
            Assert.That(header.BlockCount, Is.EqualTo(header.DataLength / 512));
            Assert.That(new FileInfo(path).Length, Is.EqualTo(64L + (blocks * 512L)));
        });
    }

    /// <summary>A DOS-order 2MG writes version 1 and leaves the block count at zero.</summary>
    [Test]
    public void DiskCreate_DosOrderTwoImg_WritesVersionAndZeroBlockCount()
    {
        var path = this.TempPath(".2mg");
        var cmd = new DiskCreateCommand();
        var result = cmd.Execute(this.debugContext, [path, "--format", "dos33", "--volume-number", "200"]);
        Assert.That(result.Success, Is.True, result.Message);

        using var open = (Image525AndBlockResult)new DiskImageFactory().Open(path, forceReadOnly: true);
        var head = File.ReadAllBytes(path);
        var header = TwoImgHeader.Parse(head.AsSpan(0, 64));
        Assert.Multiple(() =>
        {
            Assert.That(open.Format, Is.EqualTo(DiskImageFormat.TwoImgDos));
            Assert.That(open.SectorOrder, Is.EqualTo(SectorOrder.Dos33));
            Assert.That(header.Creator, Is.EqualTo("BMSL"));
            Assert.That(header.HeaderLength, Is.EqualTo(64));
            Assert.That(header.Version, Is.EqualTo(1));
            Assert.That(header.Format, Is.EqualTo(0));
            Assert.That(header.DataOffset, Is.EqualTo(64));
            Assert.That(header.DataLength, Is.EqualTo(35 * 16 * 256));
            Assert.That(header.BlockCount, Is.EqualTo(0));
            Assert.That(header.HasDosVolumeNumber, Is.True);
            Assert.That(header.DosVolumeNumber, Is.EqualTo(200));
            Assert.That(header.Flags, Is.EqualTo(0x00000100u | 200));
        });
    }

    /// <summary>Bootable copies the boot blocks of the source into the new image.</summary>
    [Test]
    public void DiskCreate_Bootable_CopiesBootSectorsFromSource()
    {
        // Author a source DOS 3.3 image with a unique boot signature in track 0 / sector 0.
        var sourcePath = this.TempPath(".dsk");
        var src = new DiskCreateCommand().Execute(this.debugContext, [sourcePath, "--format", "dos33"]);
        Assert.That(src.Success, Is.True, src.Message);

        // Stamp a recognizable byte at file offset 0 (track 0, DOS-logical sector 0 == physical sector 0).
        var srcBytes = File.ReadAllBytes(sourcePath);
        srcBytes[0] = 0xA9; // LDA #imm — looks like 6502 boot code.
        srcBytes[1] = 0xFE;
        File.WriteAllBytes(sourcePath, srcBytes);

        var destPath = this.TempPath(".dsk");
        var dest = new DiskCreateCommand().Execute(this.debugContext, [destPath, "--format", "dos33", "--bootable", sourcePath]);
        Assert.That(dest.Success, Is.True, dest.Message);

        var destBytes = File.ReadAllBytes(destPath);
        Assert.Multiple(() =>
        {
            Assert.That(destBytes[0], Is.EqualTo(0xA9), "Boot byte 0 should be copied.");
            Assert.That(destBytes[1], Is.EqualTo(0xFE), "Boot byte 1 should be copied.");

            // VTOC at track 17 is still intact (boot must not overwrite VTOC).
            Assert.That(destBytes[(17 * 16 * 256) + 0x01], Is.EqualTo(0x11));
        });
    }

    /// <summary><c>--bootable</c> copies only ProDOS blocks 0–1 for formatted ProDOS output.</summary>
    [Test]
    public void DiskCreate_BootableProDos_CopiesOnlyBlocksZeroAndOne()
    {
        var sourcePath = this.TempPath(".po");
        var src = new DiskCreateCommand().Execute(this.debugContext, [sourcePath, "--format", "raw"]);
        Assert.That(src.Success, Is.True, src.Message);

        var source = File.ReadAllBytes(sourcePath);
        for (var block = 0; block < 8; block++)
        {
            source.AsSpan(block * 512, 512).Fill((byte)(0x20 + block));
        }

        File.WriteAllBytes(sourcePath, source);

        var destPath = this.TempPath(".po");
        var dest = new DiskCreateCommand().Execute(this.debugContext, [destPath, "--format", "prodos", "--bootable", sourcePath]);
        Assert.That(dest.Success, Is.True, dest.Message);

        var destBytes = File.ReadAllBytes(destPath);
        Assert.Multiple(() =>
        {
            Assert.That(destBytes.AsSpan(0, 512).ToArray(), Is.All.EqualTo(0x20));
            Assert.That(destBytes.AsSpan(512, 512).ToArray(), Is.All.EqualTo(0x21));
            Assert.That(destBytes.AsSpan(7 * 512, 512).ToArray(), Is.All.Zero);

            var bitmapBlock = destBytes.AsSpan(6 * 512, 512);
            Assert.That((bitmapBlock[0] & 0x01) != 0, Is.True, "Block 7 must be free in the volume bitmap.");
        });
    }

    /// <summary><c>--bootable</c> leaves only blocks 0–1 non-zero for raw ProDOS output.</summary>
    [Test]
    public void DiskCreate_BootableProDosRaw_CopiesOnlyBlocksZeroAndOne()
    {
        var sourcePath = this.TempPath(".po");
        var src = new DiskCreateCommand().Execute(this.debugContext, [sourcePath, "--format", "raw"]);
        Assert.That(src.Success, Is.True, src.Message);

        var source = File.ReadAllBytes(sourcePath);
        for (var block = 0; block < 8; block++)
        {
            source.AsSpan(block * 512, 512).Fill((byte)(0x30 + block));
        }

        File.WriteAllBytes(sourcePath, source);

        var destPath = this.TempPath(".po");
        var dest = new DiskCreateCommand().Execute(this.debugContext, [destPath, "--format", "raw", "--bootable", sourcePath]);
        Assert.That(dest.Success, Is.True, dest.Message);

        var destBytes = File.ReadAllBytes(destPath);
        Assert.Multiple(() =>
        {
            Assert.That(destBytes.AsSpan(0, 512).ToArray(), Is.All.EqualTo(0x30));
            Assert.That(destBytes.AsSpan(512, 512).ToArray(), Is.All.EqualTo(0x31));
            Assert.That(destBytes.AsSpan(1024).ToArray(), Is.All.Zero);
        });
    }

    /// <summary><c>--bootable</c> copies DOS tracks 0–2 sector by physical sector.</summary>
    [Test]
    public void DiskCreate_BootableDos33_CopiesTracksZeroThroughTwo()
    {
        var sourcePath = this.TempPath(".dsk");
        var src = new DiskCreateCommand().Execute(this.debugContext, [sourcePath, "--format", "dos33"]);
        Assert.That(src.Success, Is.True, src.Message);

        var source = File.ReadAllBytes(sourcePath);
        for (var track = 0; track < 3; track++)
        {
            for (var physicalSector = 0; physicalSector < 16; physicalSector++)
            {
                var logicalSector = SectorSkew.PhysicalToLogical(SectorOrder.Dos33, physicalSector);
                source.AsSpan(((track * 16) + logicalSector) * 256, 256).Fill((byte)(0x40 + (track * 16) + physicalSector));
            }
        }

        File.WriteAllBytes(sourcePath, source);

        var destPath = this.TempPath(".dsk");
        var dest = new DiskCreateCommand().Execute(this.debugContext, [destPath, "--format", "dos33", "--bootable", sourcePath]);
        Assert.That(dest.Success, Is.True, dest.Message);

        var destBytes = File.ReadAllBytes(destPath);
        Assert.Multiple(() =>
        {
            for (var track = 0; track < 3; track++)
            {
                for (var physicalSector = 0; physicalSector < 16; physicalSector++)
                {
                    var logicalSector = SectorSkew.PhysicalToLogical(SectorOrder.Dos33, physicalSector);
                    var actual = destBytes.AsSpan(((track * 16) + logicalSector) * 256, 256).ToArray();
                    Assert.That(actual, Is.All.EqualTo((byte)(0x40 + (track * 16) + physicalSector)), $"track {track} physical sector {physicalSector}");
                }
            }

            var vtocOffset = 17 * 16 * 256;
            Assert.That(destBytes[vtocOffset + 0x01], Is.EqualTo(0x11));
            Assert.That(destBytes[vtocOffset + 0x38], Is.EqualTo(0x00));
            Assert.That(destBytes[vtocOffset + 0x3C], Is.EqualTo(0x00));
            Assert.That(destBytes[vtocOffset + 0x40], Is.EqualTo(0x00));
        });
    }

    /// <summary><c>disk boot</c> copies ProDOS blocks 0-1 and leaves block 2 unchanged.</summary>
    [Test]
    public void DiskBoot_ProDosDefault_CopiesBlocksZeroAndOneOnly()
    {
        var sourcePath = this.TempPath(".po");
        var sourceCreate = new DiskCreateCommand().Execute(this.debugContext, [sourcePath, "--format", "raw"]);
        Assert.That(sourceCreate.Success, Is.True, sourceCreate.Message);
        var sourceBytes = File.ReadAllBytes(sourcePath);
        sourceBytes[0] = 0x01;
        sourceBytes[1] = 0x38;
        sourceBytes[2] = 0xB0;
        sourceBytes[3] = 0x03;
        sourceBytes.AsSpan(4, 508).Fill(0x11);
        sourceBytes.AsSpan(512, 512).Fill(0x22);
        File.WriteAllBytes(sourcePath, sourceBytes);

        var destinationPath = this.TempPath(".po");
        var destinationCreate = new DiskCreateCommand().Execute(this.debugContext, [destinationPath, "--format", "prodos", "--volume-name", "BOOTDST"]);
        Assert.That(destinationCreate.Success, Is.True, destinationCreate.Message);
        var before = File.ReadAllBytes(destinationPath);
        var block2Before = before.AsSpan(2 * 512, 512).ToArray();

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath]);
        Assert.That(result.Success, Is.True, result.Message);

        var after = File.ReadAllBytes(destinationPath);
        Assert.Multiple(() =>
        {
            Assert.That(after[0], Is.EqualTo(0x01));
            Assert.That(after[1], Is.EqualTo(0x38));
            Assert.That(after[2], Is.EqualTo(0xB0));
            Assert.That(after[3], Is.EqualTo(0x03));
            Assert.That(after.AsSpan(4, 508).ToArray(), Is.All.EqualTo(0x11));
            Assert.That(after.AsSpan(512, 512).ToArray(), Is.All.EqualTo(0x22));
            Assert.That(after.AsSpan(2 * 512, 512).ToArray(), Is.EqualTo(block2Before));
        });
    }

    /// <summary><c>disk boot --blocks 0</c> copies only block 0.</summary>
    [Test]
    public void DiskBoot_BlocksZeroOnly_CopiesOnlyBlockZero()
    {
        var sourcePath = this.TempPath(".po");
        var sourceCreate = new DiskCreateCommand().Execute(this.debugContext, [sourcePath, "--format", "raw"]);
        Assert.That(sourceCreate.Success, Is.True, sourceCreate.Message);
        var sourceBytes = File.ReadAllBytes(sourcePath);
        sourceBytes[0] = 0x01;
        sourceBytes[1] = 0x38;
        sourceBytes[2] = 0xB0;
        sourceBytes[3] = 0x03;
        sourceBytes.AsSpan(4, 508).Fill(0x61);
        sourceBytes.AsSpan(512, 512).Fill(0x62);
        File.WriteAllBytes(sourcePath, sourceBytes);

        var destinationPath = this.TempPath(".po");
        var destinationCreate = new DiskCreateCommand().Execute(this.debugContext, [destinationPath, "--format", "raw"]);
        Assert.That(destinationCreate.Success, Is.True, destinationCreate.Message);
        var destinationBefore = File.ReadAllBytes(destinationPath);
        destinationBefore.AsSpan(512, 512).Fill(0x7E);
        File.WriteAllBytes(destinationPath, destinationBefore);

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath, "--blocks", "0"]);
        Assert.That(result.Success, Is.True, result.Message);

        var after = File.ReadAllBytes(destinationPath);
        Assert.Multiple(() =>
        {
            Assert.That(after[0], Is.EqualTo(0x01));
            Assert.That(after[1], Is.EqualTo(0x38));
            Assert.That(after[2], Is.EqualTo(0xB0));
            Assert.That(after[3], Is.EqualTo(0x03));
            Assert.That(after.AsSpan(4, 508).ToArray(), Is.All.EqualTo(0x61));
            Assert.That(after.AsSpan(512, 512).ToArray(), Is.All.EqualTo(0x7E));
        });
    }

    /// <summary><c>disk boot --dry-run</c> reports work but writes nothing.</summary>
    [Test]
    public void DiskBoot_DryRun_DoesNotWriteDestination()
    {
        var sourcePath = this.TempPath(".po");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [sourcePath, "--format", "raw"]).Success, Is.True);
        var sourceBytes = File.ReadAllBytes(sourcePath);
        sourceBytes.AsSpan(0, 512).Fill(0x41);
        sourceBytes[0] = 0x01;
        sourceBytes[1] = 0x38;
        sourceBytes[2] = 0xB0;
        sourceBytes[3] = 0x03;
        File.WriteAllBytes(sourcePath, sourceBytes);

        var destinationPath = this.TempPath(".po");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [destinationPath, "--format", "raw"]).Success, Is.True);
        var before = File.ReadAllBytes(destinationPath);

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath, "--dry-run"]);
        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(File.ReadAllBytes(destinationPath), Is.EqualTo(before));
    }

    /// <summary>Unknown source signatures are rejected unless <c>--force</c> is supplied.</summary>
    [Test]
    public void DiskBoot_UnrecognizedSignature_RequiresForce()
    {
        var sourcePath = this.TempPath(".po");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [sourcePath, "--format", "raw"]).Success, Is.True);
        var sourceBytes = File.ReadAllBytes(sourcePath);
        sourceBytes.AsSpan(0, 512).Fill(0x55);
        File.WriteAllBytes(sourcePath, sourceBytes);

        var destinationPath = this.TempPath(".po");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [destinationPath, "--format", "raw"]).Success, Is.True);
        var rejected = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath]);
        Assert.That(rejected.Success, Is.False);

        var forced = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath, "--force"]);
        Assert.That(forced.Success, Is.True, forced.Message);
        Assert.That(File.ReadAllBytes(destinationPath).AsSpan(0, 512).ToArray(), Is.All.EqualTo(0x55));
    }

    /// <summary><c>disk boot</c> copies DOS tracks 0-2 by physical sector and keeps VTOC bytes unchanged.</summary>
    [Test]
    public void DiskBoot_DosTracks_CopyByPhysicalSector_LeavesVtocUntouched()
    {
        var sourcePath = this.TempPath(".do");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [sourcePath, "--format", "dos33"]).Success, Is.True);
        var sourceBytes = File.ReadAllBytes(sourcePath);
        for (var track = 0; track < 3; track++)
        {
            for (var physicalSector = 0; physicalSector < 16; physicalSector++)
            {
                var logicalSector = SectorSkew.PhysicalToLogical(SectorOrder.Dos33, physicalSector);
                var value = (byte)(0x40 + (track * 16) + physicalSector);
                sourceBytes.AsSpan(((track * 16) + logicalSector) * 256, 256).Fill(value);
            }
        }

        sourceBytes[0] = 0x01;
        sourceBytes[1] = 0xA5;
        sourceBytes[2] = 0x27;
        sourceBytes[3] = 0xC9;
        sourceBytes[4] = 0x09;
        File.WriteAllBytes(sourcePath, sourceBytes);

        var destinationPath = this.TempPath(".do");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [destinationPath, "--format", "dos33"]).Success, Is.True);
        var before = File.ReadAllBytes(destinationPath);
        var vtocOffset = 17 * 16 * 256;
        var vtocBefore = before.AsSpan(vtocOffset, 256).ToArray();

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath]);
        Assert.That(result.Success, Is.True, result.Message);

        var after = File.ReadAllBytes(destinationPath);
        Assert.Multiple(() =>
        {
            for (var track = 0; track < 3; track++)
            {
                for (var physicalSector = 0; physicalSector < 16; physicalSector++)
                {
                    var logicalSector = SectorSkew.PhysicalToLogical(SectorOrder.Dos33, physicalSector);
                    var value = (byte)(0x40 + (track * 16) + physicalSector);
                    var sector = after.AsSpan(((track * 16) + logicalSector) * 256, 256).ToArray();
                    if (track == 0 && physicalSector == 0)
                    {
                        Assert.That(sector[0], Is.EqualTo(0x01));
                        Assert.That(sector[1], Is.EqualTo(0xA5));
                        Assert.That(sector[2], Is.EqualTo(0x27));
                        Assert.That(sector[3], Is.EqualTo(0xC9));
                        Assert.That(sector[4], Is.EqualTo(0x09));
                        Assert.That(sector.AsSpan(5).ToArray(), Is.All.EqualTo(value));
                    }
                    else
                    {
                        Assert.That(sector, Is.All.EqualTo(value));
                    }
                }
            }

            Assert.That(after.AsSpan(vtocOffset, 256).ToArray(), Is.EqualTo(vtocBefore));
        });
    }

    /// <summary><c>disk boot</c> copies DOS tracks by physical sector across DOS/ProDOS sector orders.</summary>
    [Test]
    public void DiskBoot_DosCrossOrder_CopyTracksToProDosOrderImage()
    {
        var sourcePath = this.TempPath(".do");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [sourcePath, "--format", "dos33"]).Success, Is.True);
        var sourceBytes = File.ReadAllBytes(sourcePath);
        for (var track = 0; track < 3; track++)
        {
            for (var physicalSector = 0; physicalSector < 16; physicalSector++)
            {
                var logicalSector = SectorSkew.PhysicalToLogical(SectorOrder.Dos33, physicalSector);
                sourceBytes.AsSpan(((track * 16) + logicalSector) * 256, 256).Fill((byte)(0x60 + physicalSector));
            }
        }

        sourceBytes[0] = 0x01;
        sourceBytes[1] = 0xA5;
        sourceBytes[2] = 0x27;
        sourceBytes[3] = 0xC9;
        sourceBytes[4] = 0x09;
        File.WriteAllBytes(sourcePath, sourceBytes);

        var destinationPath = this.TempPath(".po");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [destinationPath, "--format", "raw"]).Success, Is.True);
        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath, "--tracks", "0-2"]);
        Assert.That(result.Success, Is.True, result.Message);

        using var open = new DiskImageFactory().Open(destinationPath, forceReadOnly: true);
        Assert.That(open, Is.InstanceOf<Image525AndBlockResult>());
        var sectorImage = ((Image525AndBlockResult)open).SectorImage!;
        Span<byte> sector = stackalloc byte[256];
        for (var physicalSector = 0; physicalSector < 16; physicalSector++)
        {
            sectorImage.ReadSectorPhysical(0, physicalSector, sector);
            if (physicalSector == 0)
            {
                Assert.That(sector[0], Is.EqualTo(0x01));
                Assert.That(sector[1], Is.EqualTo(0xA5));
                Assert.That(sector[2], Is.EqualTo(0x27));
                Assert.That(sector[3], Is.EqualTo(0xC9));
                Assert.That(sector[4], Is.EqualTo(0x09));
                Assert.That(sector.Slice(5).ToArray(), Is.All.EqualTo((byte)(0x60 + physicalSector)));
            }
            else
            {
                Assert.That(sector.ToArray(), Is.All.EqualTo((byte)(0x60 + physicalSector)));
            }
        }
    }

    /// <summary>Nibble-only source or destination is rejected for DOS track copies.</summary>
    [Test]
    public void DiskBoot_DosTracks_RejectsNibbleSourceOrDestination()
    {
        var sourceNibble = this.TempPath(".nib");
        File.WriteAllBytes(sourceNibble, new byte[35 * GcrEncoder.StandardTrackLength]);

        var destinationDo = this.TempPath(".do");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [destinationDo, "--format", "dos33"]).Success, Is.True);
        var sourceRejected = new DiskBootCommand().Execute(this.debugContext, [destinationDo, "--from", sourceNibble, "--tracks", "0"]);
        Assert.That(sourceRejected.Success, Is.False);

        var sourceDo = this.TempPath(".do");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [sourceDo, "--format", "dos33"]).Success, Is.True);
        var sourceBytes = File.ReadAllBytes(sourceDo);
        sourceBytes[0] = 0x01;
        sourceBytes[1] = 0xA5;
        sourceBytes[2] = 0x27;
        sourceBytes[3] = 0xC9;
        sourceBytes[4] = 0x09;
        File.WriteAllBytes(sourceDo, sourceBytes);

        var destinationNibble = this.TempPath(".nib");
        File.WriteAllBytes(destinationNibble, new byte[35 * GcrEncoder.StandardTrackLength]);
        var destinationRejected = new DiskBootCommand().Execute(this.debugContext, [destinationNibble, "--from", sourceDo, "--tracks", "0"]);
        Assert.Multiple(() =>
        {
            Assert.That(sourceRejected.Success, Is.False);
            Assert.That(sourceRejected.Message, Does.Contain("Nibble-only"));
            Assert.That(sourceRejected.ExitCode, Is.EqualTo(1));
            Assert.That(destinationRejected.Success, Is.False);
            Assert.That(destinationRejected.Message, Does.Contain("Nibble-only"));
        });
    }

    /// <summary><c>disk boot</c> help is wired through <c>disk</c> and the <c>disk-boot</c> alias.</summary>
    [Test]
    public void DiskBoot_HelpSurface_IsWiredThroughDiskCommand()
    {
        var boot = new DiskBootCommand();
        var disk = new DiskCommand();
        Assert.Multiple(() =>
        {
            Assert.That(boot.Name, Is.EqualTo("disk-boot"));
            Assert.That(boot.Aliases, Does.Contain("diskboot"));
            Assert.That(boot.Usage, Does.Contain("--from").And.Contain("--blocks").And.Contain("--tracks").And.Contain("--force").And.Contain("--dry-run"));
            Assert.That(boot.Examples, Is.Not.Empty);
            Assert.That(boot.SeeAlso, Does.Contain("disk-insert"));
            Assert.That(boot.DetailedDescription, Does.Contain("disk insert"));
            Assert.That(disk.Usage, Does.Contain("boot"));
            Assert.That(disk.SeeAlso, Does.Contain("disk-boot"));
            Assert.That(disk.Examples, Does.Contain("disk boot 5:3 --from donor.hdv"));
            Assert.That(disk.DetailedDescription, Does.Contain("disk boot"));
            Assert.That(disk.SideEffects, Does.Contain("disk boot"));
        });
    }

    /// <summary><c>disk boot</c> rejects malformed arguments with a failure status.</summary>
    [Test]
    public void DiskBoot_BadArguments_ReturnFailure()
    {
        var missing = new DiskBootCommand().Execute(this.debugContext, ["dest.po", "--blocks", "0"]);
        var both = new DiskBootCommand().Execute(this.debugContext, ["dest.po", "--from", "src.po", "--blocks", "0", "--tracks", "0"]);
        var badBlocks = new DiskBootCommand().Execute(this.debugContext, ["dest.po", "--from", "src.po", "--blocks", "2"]);
        var badTracks = new DiskBootCommand().Execute(this.debugContext, ["dest.po", "--from", "src.po", "--tracks", "1"]);
        var unknown = new DiskBootCommand().Execute(this.debugContext, ["dest.po", "--from", "src.po", "--nope"]);
        Assert.Multiple(() =>
        {
            Assert.That(missing.Success, Is.False);
            Assert.That(missing.ExitCode, Is.EqualTo(1));
            Assert.That(missing.Message, Does.Contain("--from"));
            Assert.That(both.Message, Does.Contain("cannot be used together"));
            Assert.That(badBlocks.Message, Does.Contain("--blocks"));
            Assert.That(badTracks.Message, Does.Contain("--tracks"));
            Assert.That(unknown.Message, Does.Contain("Unknown option"));
        });
    }

    /// <summary><c>disk boot --blocks 1</c> copies only block 1 when that block carries a boot signature.</summary>
    [Test]
    public void DiskBoot_BlocksOne_CopiesOnlyBlockOne()
    {
        var sourcePath = this.WriteStampedBlocks(".hdv", 4, block0: 0x11, block1: 0x22, signatureOnBlock: 1);
        var destinationPath = this.WriteStampedBlocks(".hdv", 4, block0: 0x7E, block1: 0x10, signatureOnBlock: -1);
        var beforeBlock0 = File.ReadAllBytes(destinationPath).AsSpan(0, 512).ToArray();

        var rejected = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", this.WriteStampedBlocks(".hdv", 4, block0: 0x11, block1: 0x55, signatureOnBlock: 0), "--blocks", "1"]);
        Assert.That(rejected.Success, Is.False);
        Assert.That(File.ReadAllBytes(destinationPath).AsSpan(512, 512).ToArray(), Is.All.EqualTo(0x10));

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath, "--blocks", "1"]);
        Assert.That(result.Success, Is.True, result.Message);
        var after = File.ReadAllBytes(destinationPath);
        Assert.Multiple(() =>
        {
            Assert.That(after.AsSpan(0, 512).ToArray(), Is.EqualTo(beforeBlock0));
            Assert.That(after[512], Is.EqualTo(0x01));
            Assert.That(after[513], Is.EqualTo(0x38));
            Assert.That(after[514], Is.EqualTo(0xB0));
            Assert.That(after[515], Is.EqualTo(0x03));
            Assert.That(after.AsSpan(516, 508).ToArray(), Is.All.EqualTo(0x22));
        });
    }

    /// <summary><c>--blocks</c> on a DOS image copies ProDOS blocks and leaves the next block unchanged.</summary>
    [Test]
    public void DiskBoot_BlocksOverrideOnDosImage_CopiesOnlyRequestedBlock()
    {
        var sourcePath = this.WriteStampedBlocks(".hdv", 4, block0: 0x61, block1: 0x62, signatureOnBlock: 0);
        var destinationPath = this.TempPath(".do");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [destinationPath, "--format", "dos33"]).Success, Is.True);
        using var beforeOpen = new DiskImageFactory().Open(destinationPath, forceReadOnly: true);
        var beforeBlock1 = new byte[512];
        ((Image525AndBlockResult)beforeOpen).BlockMedia.ReadBlock(1, beforeBlock1);

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath, "--blocks", "0"]);
        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.ExitCode, Is.EqualTo(0));

        using var afterOpen = new DiskImageFactory().Open(destinationPath, forceReadOnly: true);
        var block0 = new byte[512];
        var block1 = new byte[512];
        ((Image525AndBlockResult)afterOpen).BlockMedia.ReadBlock(0, block0);
        ((Image525AndBlockResult)afterOpen).BlockMedia.ReadBlock(1, block1);
        Assert.Multiple(() =>
        {
            Assert.That(block0[0], Is.EqualTo(0x01));
            Assert.That(block0[1], Is.EqualTo(0x38));
            Assert.That(block0[2], Is.EqualTo(0xB0));
            Assert.That(block0[3], Is.EqualTo(0x03));
            Assert.That(block0.AsSpan(4).ToArray(), Is.All.EqualTo(0x61));
            Assert.That(block1, Is.EqualTo(beforeBlock1));
        });
    }

    /// <summary><c>--tracks 0</c> copies track 0 and leaves the next track unchanged.</summary>
    [Test]
    public void DiskBoot_TracksZero_CopiesOnlyTrackZero()
    {
        var sourcePath = this.TempPath(".do");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [sourcePath, "--format", "dos33"]).Success, Is.True);
        var source = File.ReadAllBytes(sourcePath);
        source.AsSpan(0, 256).Fill(0x41);
        source[0] = 0x01;
        source[1] = 0xA5;
        source[2] = 0x27;
        source[3] = 0xC9;
        source[4] = 0x09;
        source.AsSpan(16 * 256, 256).Fill(0x55);
        File.WriteAllBytes(sourcePath, source);

        var destinationPath = this.TempPath(".do");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [destinationPath, "--format", "dos33"]).Success, Is.True);
        var destination = File.ReadAllBytes(destinationPath);
        destination.AsSpan(16 * 256, 256).Fill(0x3C);
        var trackOne = destination.AsSpan(16 * 256, 256).ToArray();
        File.WriteAllBytes(destinationPath, destination);

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath, "--tracks", "0"]);
        Assert.That(result.Success, Is.True, result.Message);
        var after = File.ReadAllBytes(destinationPath);
        Assert.Multiple(() =>
        {
            Assert.That(after[0], Is.EqualTo(0x01));
            Assert.That(after[5], Is.EqualTo(0x41));
            Assert.That(after.AsSpan(16 * 256, 256).ToArray(), Is.EqualTo(trackOne));
        });
    }

    /// <summary>An empty boot region is refused unless <c>--force</c> is supplied.</summary>
    [Test]
    public void DiskBoot_EmptyRegion_RequiresForce()
    {
        var sourcePath = this.WriteStampedBlocks(".hdv", 2, block0: 0xFF, block1: 0xFF, signatureOnBlock: -1);
        var destinationPath = this.WriteStampedBlocks(".hdv", 2, block0: 0x22, block1: 0x22, signatureOnBlock: -1);
        var before = File.ReadAllBytes(destinationPath);

        var rejected = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath]);
        Assert.That(rejected.Success, Is.False);
        Assert.That(rejected.Message, Does.Contain("empty"));
        Assert.That(File.ReadAllBytes(destinationPath), Is.EqualTo(before));

        var forced = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath, "--force"]);
        Assert.That(forced.Success, Is.True, forced.Message);
        Assert.That(File.ReadAllBytes(destinationPath).AsSpan(0, 1024).ToArray(), Is.All.EqualTo(0xFF));
    }

    /// <summary>A destination that lacks the requested blocks is refused and left unchanged.</summary>
    [Test]
    public void DiskBoot_DestinationTooSmall_IsRejected()
    {
        var sourcePath = this.WriteStampedBlocks(".hdv", 2, block0: 0x31, block1: 0x32, signatureOnBlock: 0);
        var destinationPath = this.WriteStampedBlocks(".hdv", 1, block0: 0x44, block1: 0, signatureOnBlock: -1);
        var before = File.ReadAllBytes(destinationPath);

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("Destination is too small").And.Contain("block 1"));
            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(File.ReadAllBytes(destinationPath), Is.EqualTo(before));
        });
    }

    /// <summary>A source that lacks the requested blocks is refused before the destination changes.</summary>
    [Test]
    public void DiskBoot_SourceTooSmall_IsRejected()
    {
        var sourcePath = this.WriteStampedBlocks(".hdv", 1, block0: 0x31, block1: 0, signatureOnBlock: 0);
        var destinationPath = this.WriteStampedBlocks(".hdv", 2, block0: 0x44, block1: 0x45, signatureOnBlock: -1);
        var before = File.ReadAllBytes(destinationPath);

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("Source is too small").And.Contain("block 1"));
            Assert.That(File.ReadAllBytes(destinationPath), Is.EqualTo(before));
        });
    }

    /// <summary>Block copies are allowed across different container sizes.</summary>
    [Test]
    public void DiskBoot_DifferentContainerSizes_CopiesBootBlocksOnly()
    {
        var sourcePath = this.WriteStampedBlocks(".hdv", 2, block0: 0x31, block1: 0x32, signatureOnBlock: 0);
        var destinationPath = this.WriteStampedBlocks(".po", 4, block0: 0x01, block1: 0x02, signatureOnBlock: -1);
        var destination = File.ReadAllBytes(destinationPath);
        destination.AsSpan(2 * 512, 512).Fill(0x44);
        File.WriteAllBytes(destinationPath, destination);

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath]);
        Assert.That(result.Success, Is.True, result.Message);
        var after = File.ReadAllBytes(destinationPath);
        Assert.Multiple(() =>
        {
            Assert.That(after[0], Is.EqualTo(0x01));
            Assert.That(after[3], Is.EqualTo(0x03));
            Assert.That(after.AsSpan(4, 508).ToArray(), Is.All.EqualTo(0x31));
            Assert.That(after.AsSpan(512, 512).ToArray(), Is.All.EqualTo(0x32));
            Assert.That(after.AsSpan(2 * 512, 512).ToArray(), Is.All.EqualTo(0x44));
        });
    }

    /// <summary>A 2MG write-protect flag refuses the copy.</summary>
    [Test]
    public void DiskBoot_TwoImgWriteProtectFlag_IsRejected()
    {
        var sourcePath = this.WriteStampedBlocks(".hdv", 2, block0: 0x31, block1: 0x32, signatureOnBlock: 0);
        var destinationPath = this.TempPath(".2mg");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [destinationPath, "--format", "prodos"]).Success, Is.True);
        var image = File.ReadAllBytes(destinationPath);
        var flags = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(0x10, 4));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x10, 4), flags | 0x80000000);
        File.WriteAllBytes(destinationPath, image);
        var before = File.ReadAllBytes(destinationPath);

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("write-protected"));
            Assert.That(File.ReadAllBytes(destinationPath), Is.EqualTo(before));
        });
    }

    /// <summary>An OS read-only file attribute refuses the copy.</summary>
    [Test]
    public void DiskBoot_ReadOnlyFileAttribute_IsRejected()
    {
        var sourcePath = this.WriteStampedBlocks(".hdv", 2, block0: 0x31, block1: 0x32, signatureOnBlock: 0);
        var destinationPath = this.WriteStampedBlocks(".hdv", 2, block0: 0x44, block1: 0x45, signatureOnBlock: -1);
        var before = File.ReadAllBytes(destinationPath);
        File.SetAttributes(destinationPath, File.GetAttributes(destinationPath) | FileAttributes.ReadOnly);
        try
        {
            var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath]);
            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Message, Does.Contain("write-protected"));
                Assert.That(File.ReadAllBytes(destinationPath), Is.EqualTo(before));
            });
        }
        finally
        {
            File.SetAttributes(destinationPath, File.GetAttributes(destinationPath) & ~FileAttributes.ReadOnly);
        }
    }

    /// <summary>Copying a file onto itself updates nothing outside the boot region and releases the handle.</summary>
    [Test]
    public void DiskBoot_SameFile_CopiesOntoItselfAndReleasesTheHandle()
    {
        var path = this.WriteStampedBlocks(".hdv", 4, block0: 0x31, block1: 0x32, signatureOnBlock: 0);
        var before = File.ReadAllBytes(path);
        before.AsSpan(2 * 512, 512).Fill(0x44);
        File.WriteAllBytes(path, before);

        var routed = new DiskCommand().Execute(this.debugContext, ["boot", path, "--from", path]);
        Assert.That(routed.Success, Is.True, routed.Message);
        Assert.That(routed.ExitCode, Is.EqualTo(0));
        var after = File.ReadAllBytes(path);
        Assert.Multiple(() =>
        {
            Assert.That(after.AsSpan(0, 512).ToArray(), Is.EqualTo(before.AsSpan(0, 512).ToArray()));
            Assert.That(after.AsSpan(2 * 512, 512).ToArray(), Is.All.EqualTo(0x44));
        });
        Assert.DoesNotThrow(() =>
        {
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        });
    }

    /// <summary>A refused copy still releases every image it opened.</summary>
    [Test]
    public void DiskBoot_FailedCopy_ReleasesOpenedImages()
    {
        var sourcePath = this.WriteStampedBlocks(".hdv", 2, block0: 0x55, block1: 0x55, signatureOnBlock: -1);
        var destinationPath = this.WriteStampedBlocks(".hdv", 2, block0: 0x44, block1: 0x44, signatureOnBlock: -1);
        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath]);
        Assert.That(result.Success, Is.False);
        Assert.DoesNotThrow(() =>
        {
            using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var destination = new FileStream(destinationPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        });
    }

    /// <summary>A DOS track copy onto a block-only image is refused.</summary>
    [Test]
    public void DiskBoot_TracksOnBlockOnlyImage_IsRejected()
    {
        var sourcePath = this.TempPath(".do");
        Assert.That(new DiskCreateCommand().Execute(this.debugContext, [sourcePath, "--format", "dos33"]).Success, Is.True);
        var source = File.ReadAllBytes(sourcePath);
        source[0] = 0x01;
        source[1] = 0xA5;
        source[2] = 0x27;
        source[3] = 0xC9;
        source[4] = 0x09;
        File.WriteAllBytes(sourcePath, source);
        var destinationPath = this.WriteStampedBlocks(".hdv", 4, block0: 0x11, block1: 0x11, signatureOnBlock: -1);

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath, "--tracks", "0"]);
        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.Contain("sector-image"));
    }

    /// <summary>A DiskCopy 4.2 destination accepts a ProDOS block copy and leaves later blocks unchanged.</summary>
    [Test]
    public void DiskBoot_DiskCopy42_CopiesBootBlocksOnly()
    {
        var sourcePath = this.WriteStampedBlocks(".hdv", 2, block0: 0x31, block1: 0x32, signatureOnBlock: 0);
        var destinationPath = this.TempPath(".dc42");
        File.WriteAllBytes(destinationPath, DiskCopy42Image.Compose(new byte[4 * 512], "BOOT"));

        var result = new DiskBootCommand().Execute(this.debugContext, [destinationPath, "--from", sourcePath]);
        Assert.That(result.Success, Is.True, result.Message);

        using var open = new DiskImageFactory().Open(destinationPath, forceReadOnly: true);
        var media = ((ImageBlockResult)open).Media;
        var block0 = new byte[512];
        var block1 = new byte[512];
        var block2 = new byte[512];
        media.ReadBlock(0, block0);
        media.ReadBlock(1, block1);
        media.ReadBlock(2, block2);
        Assert.Multiple(() =>
        {
            Assert.That(block0[0], Is.EqualTo(0x01));
            Assert.That(block0[3], Is.EqualTo(0x03));
            Assert.That(block0.AsSpan(4).ToArray(), Is.All.EqualTo(0x31));
            Assert.That(block1, Is.All.EqualTo(0x32));
            Assert.That(block2, Is.All.EqualTo(0));
        });
    }

    /// <summary><c>disk-info</c> requires a path argument.</summary>
    [Test]
    public void DiskInfo_NoArgs_ReturnsError()
    {
        var cmd = new DiskInfoCommand();
        var result = cmd.Execute(this.debugContext, []);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("Path required"));
        });
    }

    /// <summary><c>disk-info</c> reports a clear error for a missing file.</summary>
    [Test]
    public void DiskInfo_MissingFile_ReturnsError()
    {
        var cmd = new DiskInfoCommand();
        var result = cmd.Execute(this.debugContext, [Path.Combine(this.tempRoot, "no-such.dsk")]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("not found"));
        });
    }

    /// <summary><c>disk-info</c> reports format/geometry/sniff for a DOS 3.3 .dsk authored by <c>disk-create</c>.</summary>
    [Test]
    public void DiskInfo_OnDos33Dsk_ReportsExpectedMetadata()
    {
        var path = this.TempPath(".dsk");
        var c = new DiskCreateCommand().Execute(this.debugContext, [path, "--format", "dos33"]);
        Assert.That(c.Success, Is.True, c.Message);

        var result = new DiskInfoCommand().Execute(this.debugContext, [path]);
        Assert.That(result.Success, Is.True, result.Message);

        var output = this.outputWriter.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("Dos33SectorImage"));
            Assert.That(output, Does.Contain("Sector order:     Dos33"));
            Assert.That(output, Does.Contain("35 tracks"));
            Assert.That(output, Does.Contain(".dsk sniffed:     yes"));
            Assert.That(output, Does.Contain("Write-protected:  no"));
        });
    }

    /// <summary><c>disk-info</c> reports the sniffed order of Apple Pascal <c>.dsk</c> images.</summary>
    /// <param name="order">Sector ordering used to author the image.</param>
    /// <param name="expected">Expected display value.</param>
    [TestCase(SectorOrder.Dos33, "Dos33")]
    [TestCase(SectorOrder.ProDos, "ProDos")]
    public void DiskInfo_OnPascalDsk_ReportsSniffedOrder(SectorOrder order, string expected)
    {
        var fixture = PascalFixture.CreateBlank(280, "PASCAL");
        var payload = CreateSectorImage(fixture.Image.Span, order);
        var path = Path.Join(this.tempRoot, $"pascal-{order}.dsk");
        try
        {
            File.WriteAllBytes(path, payload);
            var result = new DiskInfoCommand().Execute(this.debugContext, [path]);

            Assert.That(result.Success, Is.True, result.Message);
            var output = this.outputWriter.ToString();
            Assert.Multiple(() =>
            {
                Assert.That(output, Does.Contain($"Sector order:     {expected}"));
                Assert.That(output, Does.Contain(".dsk sniffed:     yes"));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary><c>disk-info</c> reports 2MG header metadata for a 2MG image.</summary>
    [Test]
    public void DiskInfo_OnTwoImg_ReportsHeaderMetadata()
    {
        var path = this.TempPath(".2mg");
        var c = new DiskCreateCommand().Execute(this.debugContext, [path, "--format", "prodos"]);
        Assert.That(c.Success, Is.True, c.Message);

        var result = new DiskInfoCommand().Execute(this.debugContext, [path]);
        Assert.That(result.Success, Is.True, result.Message);

        var output = this.outputWriter.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("TwoImgProDos"));
            Assert.That(output, Does.Contain("2MG creator:      BMSL"));
            Assert.That(output, Does.Contain("2MG format code:  1"));
        });
    }

    /// <summary>
    /// <c>disk-info</c> opens read-only so it doesn't take the file's exclusive write share.
    /// Another reader must still be able to open the file after <c>disk-info</c> returns.
    /// </summary>
    [Test]
    public void DiskInfo_DoesNotBlockOtherReaders()
    {
        var path = this.TempPath(".dsk");
        var c = new DiskCreateCommand().Execute(this.debugContext, [path, "--format", "dos33"]);
        Assert.That(c.Success, Is.True, c.Message);

        var result = new DiskInfoCommand().Execute(this.debugContext, [path]);
        Assert.That(result.Success, Is.True, result.Message);

        // After disk-info, another reader (FileShare.Read) must still succeed. If disk-info
        // had taken a writable handle (FileShare.None), this would throw IOException.
        Assert.DoesNotThrow(() =>
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        });
    }

    /// <summary>
    /// <c>disk-info</c> must release the file handle before returning so the user can
    /// rename/delete the image afterwards. Verified by acquiring an exclusive
    /// (<see cref="FileShare.None"/>) writable handle, which fails if any other handle
    /// to the file is still open.
    /// </summary>
    [Test]
    public void DiskInfo_DoesNotLeaveFileOpen()
    {
        var path = this.TempPath(".dsk");
        var c = new DiskCreateCommand().Execute(this.debugContext, [path, "--format", "dos33"]);
        Assert.That(c.Success, Is.True, c.Message);

        var result = new DiskInfoCommand().Execute(this.debugContext, [path]);
        Assert.That(result.Success, Is.True, result.Message);

        // FileShare.None requires no other open handle on the file. If disk-info
        // had failed to dispose its DiskImageOpenResult, this would throw IOException
        // (matching the user-reported "file is open in emudbg" rename failure).
        Assert.DoesNotThrow(() =>
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        });
    }

    /// <summary>
    /// <c>disk-create --bootable</c> opens the boot source through the factory and must
    /// release that handle before returning so the source file is not locked.
    /// </summary>
    [Test]
    public void DiskCreate_Bootable_DoesNotLeaveSourceFileOpen()
    {
        var sourcePath = this.TempPath(".dsk");
        var src = new DiskCreateCommand().Execute(this.debugContext, [sourcePath, "--format", "dos33"]);
        Assert.That(src.Success, Is.True, src.Message);

        var destPath = this.TempPath(".dsk");
        var dest = new DiskCreateCommand().Execute(this.debugContext, [destPath, "--format", "dos33", "--bootable", sourcePath]);
        Assert.That(dest.Success, Is.True, dest.Message);

        // After disk-create --bootable returns, exclusive access to the source must succeed.
        Assert.DoesNotThrow(() =>
        {
            using var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        });
    }

    /// <summary><c>disk-info</c> reports HDV block image metadata.</summary>
    [Test]
    public void DiskInfo_OnHdv_ReportsBlockCount()
    {
        var path = this.TempPath(".hdv");
        var c = new DiskCreateCommand().Execute(this.debugContext, [path, "--size", "3.5", "--format", "prodos", "--volume-name", "TEST"]);
        Assert.That(c.Success, Is.True, c.Message);

        var result = new DiskInfoCommand().Execute(this.debugContext, [path]);
        Assert.That(result.Success, Is.True, result.Message);

        var output = this.outputWriter.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("HdvBlockImage"));
            Assert.That(output, Does.Contain("Block count:      1600"));
        });
    }

    /// <summary>
    /// <c>disk-info</c> on a 3.5" 800K ProDOS-formatted 2MG image must report a 3.5"
    /// block image rather than a 5.25" sector image (regression test for the bug where
    /// a 200-track "5.25" sector image (track + block views)" line was emitted instead).
    /// Also asserts that the ProDOS volume name is reported.
    /// </summary>
    [Test]
    public void DiskInfo_OnThreePointFiveProDosTwoImg_ReportsBlockImageAndVolumeName()
    {
        var path = this.TempPath(".2mg");
        var c = new DiskCreateCommand().Execute(this.debugContext, [path, "--format", "prodos", "--size", "3.5", "--volume-name", "BLANK35"]);
        Assert.That(c.Success, Is.True, c.Message);

        var result = new DiskInfoCommand().Execute(this.debugContext, [path]);
        Assert.That(result.Success, Is.True, result.Message);

        var output = this.outputWriter.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("TwoImgProDos"));
            Assert.That(output, Does.Not.Contain("5.25\""), "3.5\" disks must not be reported as 5.25\".");
            Assert.That(output, Does.Contain("3.5\" block image"));
            Assert.That(output, Does.Contain("Block count:      1600"));
            Assert.That(output, Does.Contain("Volume name:      BLANK35"));
        });
    }

    /// <summary>
    /// <c>disk-info</c> reports the ProDOS volume name for a 5.25" ProDOS 2MG image.
    /// </summary>
    [Test]
    public void DiskInfo_OnFivePointTwoFiveProDosTwoImg_ReportsVolumeName()
    {
        var path = this.TempPath(".2mg");
        var c = new DiskCreateCommand().Execute(this.debugContext, [path, "--format", "prodos", "--volume-name", "MYVOL"]);
        Assert.That(c.Success, Is.True, c.Message);

        var result = new DiskInfoCommand().Execute(this.debugContext, [path]);
        Assert.That(result.Success, Is.True, result.Message);

        var output = this.outputWriter.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("TwoImgProDos"));
            Assert.That(output, Does.Contain("5.25\" sector image"));
            Assert.That(output, Does.Contain("Volume name:      MYVOL"));
        });
    }

    /// <summary>
    /// <c>disk-info</c> reports the ProDOS volume name for a ProDOS-formatted .hdv image.
    /// </summary>
    [Test]
    public void DiskInfo_OnProDosHdv_ReportsVolumeName()
    {
        var path = this.TempPath(".hdv");
        var c = new DiskCreateCommand().Execute(this.debugContext, [path, "--size", "3.5", "--format", "prodos", "--volume-name", "BIGVOL"]);
        Assert.That(c.Success, Is.True, c.Message);

        var result = new DiskInfoCommand().Execute(this.debugContext, [path]);
        Assert.That(result.Success, Is.True, result.Message);

        var output = this.outputWriter.ToString();
        Assert.That(output, Does.Contain("Volume name:      BIGVOL"));
    }

    /// <summary>
    /// <c>disk-info</c> reports <c>Bootable: no</c> for a freshly-authored DOS 3.3 disk
    /// (block 0 is all zeros — the boot ROM would <c>BRK</c> at <c>$0801</c>).
    /// </summary>
    [Test]
    public void DiskInfo_OnNonBootableDos33Dsk_ReportsNotBootable()
    {
        var path = this.TempPath(".dsk");
        var c = new DiskCreateCommand().Execute(this.debugContext, [path, "--format", "dos33"]);
        Assert.That(c.Success, Is.True, c.Message);

        var result = new DiskInfoCommand().Execute(this.debugContext, [path]);
        Assert.That(result.Success, Is.True, result.Message);

        Assert.That(this.outputWriter.ToString(), Does.Contain("Bootable:         no"));
    }

    /// <summary>
    /// <c>disk-info</c> reports <c>Bootable: yes</c> after <c>disk-create --bootable</c>
    /// has copied a real boot sector into block 0.
    /// </summary>
    [Test]
    public void DiskInfo_OnBootableDos33Dsk_ReportsBootable()
    {
        // Author a source DOS 3.3 image with the real DOS boot opcode signature at $0801.
        var sourcePath = this.TempPath(".dsk");
        var src = new DiskCreateCommand().Execute(this.debugContext, [sourcePath, "--format", "dos33"]);
        Assert.That(src.Success, Is.True, src.Message);

        var srcBytes = File.ReadAllBytes(sourcePath);
        srcBytes[0] = 0x01;
        srcBytes[1] = 0xA5;
        srcBytes[2] = 0x27;
        srcBytes[3] = 0xC9;
        srcBytes[4] = 0x09;
        File.WriteAllBytes(sourcePath, srcBytes);

        var destPath = this.TempPath(".dsk");
        var dest = new DiskCreateCommand().Execute(this.debugContext, [destPath, "--format", "dos33", "--bootable", sourcePath]);
        Assert.That(dest.Success, Is.True, dest.Message);

        // Reset the captured output so we only inspect the disk-info output below.
        this.outputWriter.GetStringBuilder().Clear();

        var result = new DiskInfoCommand().Execute(this.debugContext, [destPath]);
        Assert.That(result.Success, Is.True, result.Message);

        Assert.That(this.outputWriter.ToString(), Does.Contain("Bootable:         yes"));
    }

    /// <summary>
    /// <c>disk-info</c> reports <c>Bootable: no</c> for a freshly-authored ProDOS .hdv —
    /// the ProDOS structures at blocks 2..N do not write a boot block at block 0.
    /// </summary>
    [Test]
    public void DiskInfo_OnNonBootableProDosHdv_ReportsNotBootable()
    {
        var path = this.TempPath(".hdv");
        var c = new DiskCreateCommand().Execute(this.debugContext, [path, "--size", "3.5", "--format", "prodos", "--volume-name", "BLANK"]);
        Assert.That(c.Success, Is.True, c.Message);

        var result = new DiskInfoCommand().Execute(this.debugContext, [path]);
        Assert.That(result.Success, Is.True, result.Message);

        Assert.That(this.outputWriter.ToString(), Does.Contain("Bootable:         no"));
    }

    /// <summary>
    /// <c>disk-info</c> reports nibble-only images as <c>unknown (nibble image)</c>
    /// because no block view is available for boot-block inspection.
    /// </summary>
    [Test]
    public void DiskInfo_OnNibImage_ReportsBootabilityUnknown()
    {
        var path = this.TempPath(".nib");
        File.WriteAllBytes(path, new byte[35 * GcrEncoder.StandardTrackLength]);

        var result = new DiskInfoCommand().Execute(this.debugContext, [path]);
        Assert.That(result.Success, Is.True, result.Message);

        Assert.That(this.outputWriter.ToString(), Does.Contain("Bootable:         unknown (nibble image)"));
    }

    /// <summary>
    /// <c>disk-info</c> logs boot-block read failures and continues reporting metadata.
    /// </summary>
    [Test]
    public void DiskInfo_OnBootBlockReadFailure_ReportsUnknownAndContinues()
    {
        var path = this.TempPath(".hdv");
        File.WriteAllBytes(path, new byte[512]);
        this.debugContext.AttachDiskImageFactory(new ThrowingBootBlockFactory());

        var result = new DiskInfoCommand().Execute(this.debugContext, [path]);
        Assert.That(result.Success, Is.True, result.Message);

        Assert.Multiple(() =>
        {
            Assert.That(this.outputWriter.ToString(), Does.Contain("Bootable:         unknown (boot block unreadable)"));
            Assert.That(this.errorWriter.ToString(), Does.Contain("disk-info: could not read boot block"));
            Assert.That(this.outputWriter.ToString(), Does.Contain("Detected format:  HdvBlockImage"));
        });
    }

    /// <summary>Both subcommands return an error when no DiskImageFactory is attached.</summary>
    [Test]
    public void Subcommands_RequireFactoryOnContext()
    {
        var dispatcher = new CommandDispatcher();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var bareContext = new DebugContext(dispatcher, output, error);

        var create = new DiskCreateCommand().Execute(bareContext, [this.TempPath(".dsk")]);
        var info = new DiskInfoCommand().Execute(bareContext, [this.TempPath(".dsk")]);

        Assert.Multiple(() =>
        {
            Assert.That(create.Success, Is.False);
            Assert.That(create.Message, Does.Contain("DiskImageFactory"));
            Assert.That(info.Success, Is.False);
            Assert.That(info.Message, Does.Contain("DiskImageFactory"));
        });
    }

    /// <summary>The parent <c>disk</c> command routes 'create' / 'info' to the matching subcommand.</summary>
    [Test]
    public void DiskCommand_RoutesSubcommands()
    {
        var path = this.TempPath(".po");
        var cmd = new DiskCommand();

        var create = cmd.Execute(this.debugContext, ["create", path, "--format", "prodos", "--volume-name", "ROUTED"]);
        Assert.That(create.Success, Is.True, create.Message);

        var info = cmd.Execute(this.debugContext, ["info", path]);
        Assert.That(info.Success, Is.True, info.Message);

        var output = this.outputWriter.ToString();
        Assert.That(output, Does.Contain("ProDosSectorImage"));
    }

    /// <summary>
    /// <c>--size</c> accepts <c>140K</c> / <c>140k</c> as case-insensitive aliases for
    /// <c>5.25</c> (280 blocks) and <c>800K</c> / <c>800k</c> as aliases for <c>3.5</c>
    /// (1600 blocks).
    /// </summary>
    /// <param name="sizeArg">The case-variant size alias to pass via <c>--size</c>.</param>
    [TestCase("140K")]
    [TestCase("140k")]
    public void DiskCreate_Size140KAlias_Produces525Image(string sizeArg)
    {
        var path = this.TempPath(".po");
        var result = new DiskCreateCommand().Execute(this.debugContext, [path, "--size", sizeArg, "--format", "prodos", "--volume-name", "BLANK"]);
        Assert.That(result.Success, Is.True, result.Message);

        var open = (Image525AndBlockResult)new DiskImageFactory().Open(path, forceReadOnly: true);
        Assert.That(open.BlockMedia.BlockCount, Is.EqualTo(280));
    }

    /// <summary><c>--size 160K</c> creates 40-track sector containers and 320-block volumes.</summary>
    /// <param name="extension">Container extension.</param>
    /// <param name="format">Filesystem format to author.</param>
    [TestCase(".dsk", "raw")]
    [TestCase(".do", "dos33")]
    [TestCase(".po", "prodos")]
    [TestCase(".2mg", "prodos")]
    public void DiskCreate_Size160K_ProducesFortyTrackImage(string extension, string format)
    {
        var path = this.TempPath(extension);
        var args = extension == ".po"
            ? new[] { path, "--size", "160K", "--format", format, "--volume-name", "BLANK" }
            : new[] { path, "--size", "160K", "--format", format };
        var result = new DiskCreateCommand().Execute(this.debugContext, args);
        Assert.That(result.Success, Is.True, result.Message);

        var open = (Image525AndBlockResult)new DiskImageFactory().Open(path, forceReadOnly: true);
        Assert.Multiple(() =>
        {
            Assert.That(new FileInfo(path).Length, Is.EqualTo(format == "raw" ? 163840 : (extension == ".2mg" ? 163904 : 163840)));
            Assert.That(open.TrackMedia.Geometry.TrackCount, Is.EqualTo(40));
            Assert.That(open.BlockMedia.BlockCount, Is.EqualTo(320));
        });
    }

    /// <summary>DOS 3.3 VTOC metadata uses 40 tracks for a 160K DOS image.</summary>
    [Test]
    public void DiskCreate_Size160K_Dos33WritesFortyTrackVtoc()
    {
        var path = this.TempPath(".do");
        var result = new DiskCreateCommand().Execute(this.debugContext, [path, "--size", "160K", "--format", "dos33"]);
        Assert.That(result.Success, Is.True, result.Message);

        var payload = File.ReadAllBytes(path);
        var vtocOffset = (17 * 16) * 256;
        Assert.Multiple(() =>
        {
            Assert.That(payload[vtocOffset + 0x34], Is.EqualTo(40));
            Assert.That(payload[vtocOffset + 0x38 + (39 * 4)], Is.Not.EqualTo(0));
        });
    }

    /// <summary><c>--size 800K</c> (case-insensitive) produces an 800K (1600 block) image.</summary>
    /// <param name="sizeArg">The case-variant 800K alias to pass via <c>--size</c>.</param>
    [TestCase("800K")]
    [TestCase("800k")]
    public void DiskCreate_Size800KAlias_Produces35Image(string sizeArg)
    {
        var path = this.TempPath(".hdv");
        var result = new DiskCreateCommand().Execute(this.debugContext, [path, "--size", sizeArg, "--format", "prodos", "--volume-name", "BLANK"]);
        Assert.That(result.Success, Is.True, result.Message);

        var open = (ImageBlockResult)new DiskImageFactory().Open(path, forceReadOnly: true);
        Assert.That(open.Media.BlockCount, Is.EqualTo(1600));
    }

    /// <summary>
    /// <c>disk create</c> allows <c>.po</c> 800K images and they round-trip as block media.
    /// </summary>
    [Test]
    public void DiskCreate_PoSize800K_ProducesHeaderlessBlockImage()
    {
        var path = this.TempPath(".po");
        var result = new DiskCreateCommand().Execute(
            this.debugContext,
            [path, "--size", "800K", "--format", "prodos", "--volume-name", "BLANK35"]);
        Assert.That(result.Success, Is.True, result.Message);

        var open = new DiskImageFactory().Open(path, forceReadOnly: true);
        Assert.That(open, Is.InstanceOf<ImageBlockResult>());
        Assert.That(((ImageBlockResult)open).Media.BlockCount, Is.EqualTo(1600));
    }

    /// <summary>
    /// <c>disk create foo.dc42 --size 800K --format prodos</c> round-trips and <c>disk info</c> names DiskCopy 4.2.
    /// </summary>
    [Test]
    public void DiskCreate_Dc42Size800K_RoundTripsAndInfoNamesDiskCopy()
    {
        var path = this.TempPath(".dc42");
        var create = new DiskCreateCommand().Execute(
            this.debugContext,
            [path, "--size", "800K", "--format", "prodos", "--volume-name", "DC42VOL"]);
        Assert.That(create.Success, Is.True, create.Message);

        using var open = new DiskImageFactory().Open(path);
        var media = (DiskCopy42Image)((ImageBlockResult)open).Media;
        Assert.Multiple(() =>
        {
            Assert.That(open.Format, Is.EqualTo(DiskImageFormat.DiskCopy42));
            Assert.That(media.BlockCount, Is.EqualTo(1600));
            Assert.That(media.EncodingByte, Is.EqualTo(1));
            Assert.That(media.FormatByte, Is.EqualTo(0x24));
            Assert.That(media.Name, Is.EqualTo("DC42VOL"));
        });

        this.outputWriter.GetStringBuilder().Clear();
        var info = new DiskInfoCommand().Execute(this.debugContext, [path]);
        Assert.That(info.Success, Is.True, info.Message);
        string output = this.outputWriter.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(output, Does.Contain("DiskCopy 4.2"));
            Assert.That(output, Does.Contain("DC42VOL"));
            Assert.That(output, Does.Contain("800K GCR"));
            Assert.That(output, Does.Contain("Block count:      1600"));
        });
    }

    /// <summary><c>disk create foo.img</c> writes DiskCopy 4.2, the Mac DiskCopy convention for that extension.</summary>
    [Test]
    public void DiskCreate_Img_WritesDiskCopy()
    {
        var path = this.TempPath(".img");
        var create = new DiskCreateCommand().Execute(
            this.debugContext,
            [path, "--size", "800K", "--format", "prodos", "--volume-name", "IMGVOL"]);
        Assert.That(create.Success, Is.True, create.Message);

        using var open = new DiskImageFactory().Open(path);
        var media = (DiskCopy42Image)((ImageBlockResult)open).Media;
        Assert.Multiple(() =>
        {
            Assert.That(open.Format, Is.EqualTo(DiskImageFormat.DiskCopy42));
            Assert.That(media.BlockCount, Is.EqualTo(1600));
            Assert.That(media.Name, Is.EqualTo("IMGVOL"));
        });
    }

    /// <summary>
    /// <c>--size NM</c> (1..32 megabytes, case-insensitive) selects an N-megabyte ProDOS
    /// volume. <c>32M</c> remains clamped at the ProDOS maximum of 65535 blocks.
    /// </summary>
    /// <param name="sizeArg">The megabyte alias to pass via <c>--size</c>.</param>
    /// <param name="expectedBlocks">The expected total block count of the resulting image.</param>
    [TestCase("1M", 2048)]
    [TestCase("2m", 4096)]
    [TestCase("4M", 8192)]
    [TestCase("8m", 16384)]
    [TestCase("16M", 32768)]
    [TestCase("32M", 65535)]
    [TestCase("32m", 65535)]
    public void DiskCreate_SizeMegabyteAlias_ProducesMatchingBlockCount(string sizeArg, int expectedBlocks)
    {
        var path = this.TempPath(".hdv");
        var result = new DiskCreateCommand().Execute(this.debugContext, [path, "--size", sizeArg, "--format", "prodos", "--volume-name", "BIG"]);
        Assert.That(result.Success, Is.True, result.Message);

        var open = (ImageBlockResult)new DiskImageFactory().Open(path, forceReadOnly: true);
        Assert.That(open.Media.BlockCount, Is.EqualTo(expectedBlocks));
    }

    /// <summary>An out-of-range megabyte alias is rejected with a helpful error.</summary>
    /// <param name="sizeArg">An out-of-range megabyte alias.</param>
    [TestCase("0M")]
    [TestCase("33M")]
    [TestCase("64M")]
    public void DiskCreate_SizeMegabyteOutOfRange_ReturnsError(string sizeArg)
    {
        var path = this.TempPath(".hdv");
        var result = new DiskCreateCommand().Execute(this.debugContext, [path, "--size", sizeArg, "--format", "prodos", "--volume-name", "BIG"]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("--size"));
        });
    }

    /// <summary>
    /// A lowercase ProDOS volume name is stored as uppercase bytes plus a ProDOS 8 Tech Note #8
    /// case-bit word at entry offset <see cref="ProdosLayout.VolumeHeader.CaseBitsOffset"/>.
    /// The creation time word at entry <c>$1A</c> stays zero.
    /// </summary>
    [Test]
    public void DiskCreate_LowercaseVolumeName_StoresUppercaseAndCaseBits()
    {
        var path = this.TempPath(".po");
        var result = new DiskCreateCommand().Execute(this.debugContext, [path, "--format", "prodos", "--volume-name", "MyVol"]);
        Assert.That(result.Success, Is.True, result.Message);

        var open = (Image525AndBlockResult)new DiskImageFactory().Open(path, forceReadOnly: true);
        var keyBlock = new byte[512];
        open.BlockMedia.ReadBlock(2, keyBlock);
        Assume.That(keyBlock[4] >> 4, Is.EqualTo(0x0F));

        var name = System.Text.Encoding.ASCII.GetString(keyBlock, 5, 5);
        var caseField = ReadCaseField(keyBlock);
        var creationTime = ReadCreationTimeWord(keyBlock);

        // Expected bits: M=0, y=1 (bit 13), V=0, o=1 (bit 11), l=1 (bit 10) plus the
        // valid-flag bit 15. That is 0x8000 | (1 << 13) | (1 << 11) | (1 << 10) = 0xAC00.
        const ushort expectedCaseField = 0x8000 | (1 << 13) | (1 << 11) | (1 << 10);

        Assert.Multiple(() =>
        {
            Assert.That(name, Is.EqualTo("MYVOL"), "On-disk volume name bytes must be uppercase.");
            Assert.That(keyBlock[4] & 0x0F, Is.EqualTo(5));
            Assert.That(caseField, Is.EqualTo(expectedCaseField));
            Assert.That(creationTime, Is.EqualTo(0));
            Assert.That(creationTime, Is.Not.EqualTo(caseField));
        });
    }

    /// <summary>
    /// An all-uppercase volume name leaves the ProDOS 8 Tech Note #8 case-bit field zero so older
    /// ProDOS tools that pre-date the case-bit convention continue to round-trip.
    /// </summary>
    [Test]
    public void DiskCreate_UppercaseVolumeName_LeavesCaseFieldZero()
    {
        var path = this.TempPath(".po");
        var result = new DiskCreateCommand().Execute(this.debugContext, [path, "--format", "prodos", "--volume-name", "PLAIN"]);
        Assert.That(result.Success, Is.True, result.Message);

        var open = (Image525AndBlockResult)new DiskImageFactory().Open(path, forceReadOnly: true);
        var keyBlock = new byte[512];
        open.BlockMedia.ReadBlock(2, keyBlock);
        Assume.That(keyBlock[4] >> 4, Is.EqualTo(0x0F));

        Assert.That(ReadCaseField(keyBlock), Is.EqualTo(0));
        Assert.That(ReadCreationTimeWord(keyBlock), Is.EqualTo(0));
    }

    /// <summary>
    /// <c>--only-uppercase</c> rejects a lowercase volume name with a clear error and
    /// does not write the destination file.
    /// </summary>
    [Test]
    public void DiskCreate_OnlyUppercase_RejectsLowercaseVolumeName()
    {
        var path = this.TempPath(".po");
        var result = new DiskCreateCommand().Execute(this.debugContext, [path, "--format", "prodos", "--volume-name", "MyVol", "--only-uppercase"]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("--only-uppercase"));
            Assert.That(File.Exists(path), Is.False, "No file should be written when the name is rejected.");
        });
    }

    /// <summary>
    /// <c>--only-uppercase</c> with an uppercase name still writes a zero case-bit field,
    /// matching the legacy on-disk layout.
    /// </summary>
    [Test]
    public void DiskCreate_OnlyUppercaseWithUppercaseName_LeavesCaseFieldZero()
    {
        var path = this.TempPath(".po");
        var result = new DiskCreateCommand().Execute(this.debugContext, [path, "--format", "prodos", "--volume-name", "PLAIN", "--only-uppercase"]);
        Assert.That(result.Success, Is.True, result.Message);

        var open = (Image525AndBlockResult)new DiskImageFactory().Open(path, forceReadOnly: true);
        var keyBlock = new byte[512];
        open.BlockMedia.ReadBlock(2, keyBlock);

        Assert.That(ReadCaseField(keyBlock), Is.EqualTo(0));
        Assert.That(ReadCreationTimeWord(keyBlock), Is.EqualTo(0));
    }

    /// <summary>
    /// <c>disk-info</c> restores the mixed-case volume name from the ProDOS 8 Tech Note #8
    /// case-bit word. A creation-time word with bit 15 set does not change that name.
    /// </summary>
    [Test]
    public void DiskInfo_OnLowercaseVolumeName_RestoresMixedCase()
    {
        var path = this.TempPath(".po");
        var c = new DiskCreateCommand().Execute(this.debugContext, [path, "--format", "prodos", "--volume-name", "MyVol"]);
        Assert.That(c.Success, Is.True, c.Message);

        var info = new DiskInfoCommand().Execute(this.debugContext, [path]);
        Assert.That(info.Success, Is.True, info.Message);
        Assert.That(this.outputWriter.ToString(), Does.Contain("Volume name:      MyVol"));

        using (var open = (Image525AndBlockResult)new DiskImageFactory().Open(path))
        {
            var keyBlock = new byte[512];
            open.BlockMedia.ReadBlock(2, keyBlock);
            Assume.That(ReadCaseField(keyBlock), Is.EqualTo((ushort)(0x8000 | (1 << 13) | (1 << 11) | (1 << 10))));
            Assume.That(ReadCreationTimeWord(keyBlock), Is.EqualTo(0));
            var timeOffset = ProdosLayout.Directory.FirstEntryOffset + 0x1A;
            keyBlock[timeOffset] = 0x00;
            keyBlock[timeOffset + 1] = 0xFE;
            open.BlockMedia.WriteBlock(2, keyBlock);
            open.BlockMedia.Flush();
        }

        this.outputWriter.GetStringBuilder().Clear();
        var again = new DiskInfoCommand().Execute(this.debugContext, [path]);

        Assert.That(again.Success, Is.True, again.Message);
        Assert.That(this.outputWriter.ToString(), Does.Contain("Volume name:      MyVol"));
        Assert.That(this.outputWriter.ToString(), Does.Not.Contain("Volume name:      myvol"));
    }

    /// <summary>An invalid first character (digit) in the volume name is rejected.</summary>
    [Test]
    public void DiskCreate_VolumeNameStartingWithDigit_ReturnsError()
    {
        var path = this.TempPath(".po");
        var result = new DiskCreateCommand().Execute(this.debugContext, [path, "--format", "prodos", "--volume-name", "1bad"]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("must start with a letter"));
        });
    }

    private static ushort ReadCaseField(byte[] keyBlock)
    {
        var offset = ProdosLayout.Directory.FirstEntryOffset + ProdosLayout.VolumeHeader.CaseBitsOffset;
        return (ushort)(keyBlock[offset] | (keyBlock[offset + 1] << 8));
    }

    private static byte[] CreateSectorImage(ReadOnlySpan<byte> blocks, SectorOrder order)
    {
        var payload = new byte[blocks.Length];
        for (var block = 0; block < blocks.Length / PascalLayout.BlockSize; block++)
        {
            for (var half = 0; half < 2; half++)
            {
                var proDosLogical = ((block % 8) * 2) + half;
                var physical = SectorSkew.LogicalToPhysical(SectorOrder.ProDos, proDosLogical);
                var backingLogical = SectorSkew.PhysicalToLogical(order, physical);
                var offset = (((block / 8) * 16) + backingLogical) * 256;
                blocks.Slice((block * PascalLayout.BlockSize) + (half * 256), 256)
                    .CopyTo(payload.AsSpan(offset, 256));
            }
        }

        return payload;
    }

    private static ushort ReadCreationTimeWord(byte[] keyBlock)
    {
        var offset = ProdosLayout.Directory.FirstEntryOffset + 0x1A;
        return (ushort)(keyBlock[offset] | (keyBlock[offset + 1] << 8));
    }

    private string TempPath(string ext)
    {
        var path = Path.Combine(this.tempRoot, $"img-{Guid.NewGuid():N}{ext}");
        this.tempFiles.Add(path);
        return path;
    }

    private string WriteStampedBlocks(string extension, int blocks, byte block0, byte block1, int signatureOnBlock)
    {
        var path = this.TempPath(extension);
        var bytes = new byte[blocks * 512];
        if (blocks > 0)
        {
            bytes.AsSpan(0, 512).Fill(block0);
        }

        if (blocks > 1)
        {
            bytes.AsSpan(512, 512).Fill(block1);
        }

        if (signatureOnBlock == 0)
        {
            bytes[0] = 0x01;
            bytes[1] = 0x38;
            bytes[2] = 0xB0;
            bytes[3] = 0x03;
        }
        else if (signatureOnBlock == 1 && blocks > 1)
        {
            bytes[512] = 0x01;
            bytes[513] = 0x38;
            bytes[514] = 0xB0;
            bytes[515] = 0x03;
        }

        File.WriteAllBytes(path, bytes);
        return path;
    }

    private sealed class ThrowingBootBlockFactory : DiskImageFactory
    {
        /// <inheritdoc/>
        public override DiskImageOpenResult Open(string path, bool forceReadOnly = false)
            => new ImageBlockResult(new ThrowingBlockMedia(), DiskImageFormat.HdvBlockImage, path, isReadOnly: true);
    }

    private sealed class ThrowingBlockMedia : IBlockMedia
    {
        /// <inheritdoc/>
        public int BlockSize => 512;

        /// <inheritdoc/>
        public int BlockCount => 1;

        /// <inheritdoc/>
        public bool IsReadOnly => true;

        /// <inheritdoc/>
        public void ReadBlock(int blockIndex, Span<byte> destination)
            => throw new IOException("Synthetic boot-block read failure.");

        /// <inheritdoc/>
        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
            => throw new InvalidOperationException("Read-only test media.");

        /// <inheritdoc/>
        public void Flush()
        {
            // No-op: test media does not buffer writes.
        }
    }
}