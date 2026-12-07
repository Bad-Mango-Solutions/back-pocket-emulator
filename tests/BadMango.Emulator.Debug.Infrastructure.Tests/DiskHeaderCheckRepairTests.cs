// <copyright file="DiskHeaderCheckRepairTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using System.Buffers.Binary;
using System.Text.Json;

using Autofac;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Interfaces;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;
using BadMango.Emulator.Storage.FileSystems;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Media;
using BadMango.Emulator.Storage.Tests.FileSystems;

using Moq;

using Serilog;

/// <summary>
/// <c>disk check</c> and <c>disk repair</c> against synthetic headers.
/// </summary>
[TestFixture]
public sealed class DiskHeaderCheckRepairTests
{
    private const int EaeaTotalBlocks = 60138;

    private readonly ILogger logger = Serilog.Core.Logger.None;

    /// <summary>The device-command module registers both handlers.</summary>
    [Test]
    public void Module_RegistersCheckAndRepair()
    {
        var builder = new ContainerBuilder();
        builder.RegisterModule<DeviceDebugCommandsModule>();
        using var container = builder.Build();
        var names = container.Resolve<IEnumerable<ICommandHandler>>().Select(handler => handler.Name).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(names, Does.Contain("disk-check"));
            Assert.That(names, Does.Contain("disk-repair"));
        });
    }

    /// <summary>Help text names both commands, the safe patches, and the default output name.</summary>
    [Test]
    public void Help_DocumentsCheckAndRepair()
    {
        var check = new DiskCheckCommand(null, this.logger);
        var repair = new DiskRepairCommand(null, this.logger);
        var disk = new DiskCommand();

        Assert.Multiple(() =>
        {
            Assert.That(disk.Usage, Does.Contain("check"));
            Assert.That(disk.Usage, Does.Contain("repair"));
            Assert.That(disk.DetailedDescription, Does.Contain("disk check"));
            Assert.That(disk.DetailedDescription, Does.Contain("disk repair"));
            Assert.That(check.Usage, Does.Contain("slot:drive"));
            Assert.That(check.DetailedDescription, Does.Contain("$EAEA"));
            Assert.That(check.DetailedDescription, Does.Contain("60138"));
            Assert.That(check.SideEffects, Does.Contain("Read-only"));
            Assert.That(check.SideEffects, Does.Contain("flushed"));
            Assert.That(repair.SideEffects, Does.Contain("Unmount"));
            Assert.That(repair.Usage, Does.Contain("--dry-run"));
            Assert.That(repair.Usage, Does.Contain("--in-place"));
            Assert.That(repair.Usage, Does.Contain("--to"));
            Assert.That(repair.DetailedDescription, Does.Contain(".repaired."));
            Assert.That(repair.DetailedDescription, Does.Contain("mounted"));
            Assert.That(repair.DetailedDescription, Does.Contain("file_count"));
            Assert.That(string.Join(' ', repair.Examples), Does.Contain("--dry-run"));
        });
    }

    /// <summary>A clean ProDOS image has no header findings.</summary>
    [Test]
    public void Check_CleanProdos_HasNoFindings()
    {
        this.Run(harness =>
        {
            var path = harness.Write(ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray(), "clean.hdv");
            var result = harness.Disk.Execute(harness.Context, ["check", path]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(harness.Text, Does.Contain("No header findings."));
                Assert.That(harness.Text, Does.Contain("0 errors"));
            });
        });
    }

    /// <summary>The #861 <c>$EAEA</c> total is an error and names the fix.</summary>
    [Test]
    public void Check_EaeaTotalBlocks_IsAnErrorAndNamesTheFix()
    {
        this.Run(harness =>
        {
            var path = harness.Write(this.EaeaImage(), "bad.2mg");
            var result = harness.Disk.Execute(harness.Context, ["check", path]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(harness.Text, Does.Contain("error prodos-eaea-signature:"));
                Assert.That(harness.Text, Does.Contain("$EAEA (60138)"));
                Assert.That(harness.Text, Does.Contain("Set total_blocks to 2880"));
                Assert.That(harness.Text, Does.Contain("error prodos-total-blocks-larger:"));
                Assert.That(harness.Text, Does.Contain("error prodos-bitmap-length:"));
                Assert.That(harness.Text, Does.Contain("15 blocks"));
                Assert.That(harness.Text, Does.Contain("error prodos-bitmap-past-end:"));
                Assert.That(harness.Text, Does.Contain("1216 blocks"));
                Assert.That(harness.Text, Does.Contain("error twomg-block-count:"));
                Assert.That(harness.Text, Does.Contain("block count is 0"));
            });
        });
    }

    /// <summary><c>--json</c> is one <c>emudbg/v1</c> envelope.</summary>
    [Test]
    public void Check_Json_UsesTheSharedEnvelope()
    {
        this.Run(harness =>
        {
            var path = harness.Write(this.EaeaImage(), "bad.2mg");
            var renderer = new DebugOutputRenderer(
                new EmudbgOptions(JsonOutput: true),
                () => new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
            var command = new DiskCheckCommand(renderer, this.logger);
            var result = command.Execute(harness.Context, [path]);

            Assert.That(result.Success, Is.True, result.Message);
            using var document = JsonDocument.Parse(harness.Text);
            var root = document.RootElement;
            var findings = root.GetProperty("payload").GetProperty("findings");
            var eaea = findings.EnumerateArray().Single(item => item.GetProperty("code").GetString() == "prodos-eaea-signature");
            Assert.Multiple(() =>
            {
                Assert.That(root.GetProperty("schema").GetString(), Is.EqualTo("emudbg/v1"));
                Assert.That(root.GetProperty("timestamp").GetString(), Is.EqualTo("2020-01-02T03:04:05+00:00"));
                Assert.That(root.GetProperty("payload").GetProperty("source").GetString(), Is.EqualTo("image"));
                Assert.That(root.GetProperty("payload").GetProperty("mediaBlocks").GetInt32(), Is.EqualTo(2880));
                Assert.That(root.GetProperty("payload").GetProperty("errorCount").GetInt32(), Is.GreaterThan(0));
                Assert.That(eaea.GetProperty("severity").GetString(), Is.EqualTo("error"));
                Assert.That(eaea.GetProperty("fix").GetString(), Does.Contain("2880"));
                Assert.That(eaea.GetProperty("block").GetInt32(), Is.EqualTo(2));
                Assert.That(eaea.GetProperty("offset").GetInt32(), Is.EqualTo(0x29));
            });
        });
    }

    /// <summary>
    /// Repair of the #861 image is accepted by fsinfo, cat, and read. The original is unchanged.
    /// </summary>
    [Test]
    public void Repair_EaeaImage_RestoresReadersAndLeavesTheOriginal()
    {
        this.Run(harness =>
        {
            var original = this.EaeaImage();
            var path = harness.Write(original, "bad.2mg");
            var before = File.ReadAllBytes(path);
            var repaired = Path.Join(harness.Root, "bad.repaired.2mg");

            var result = harness.Disk.Execute(harness.Context, ["repair", path]);
            Assert.That(result.Success, Is.True, result.Message);
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
                Assert.That(File.Exists(repaired), Is.True);
                Assert.That(harness.Text, Does.Contain("block 2 offset $29: EA EA → 40 0B"));
                Assert.That(harness.Text, Does.Contain("2MG header offset $14: 00 00 00 00 → 40 0B 00 00"));
                Assert.That(harness.Text, Does.Contain("stay allocated"));
                Assert.That(harness.Text, Does.Contain($"Wrote: {repaired}"));
            });

            var repairedBytes = File.ReadAllBytes(repaired);
            var header = TwoImgHeader.Parse(repairedBytes.AsSpan(0, 64));
            Assert.That(header.BlockCount, Is.EqualTo(2880));
            var payload = repairedBytes.AsSpan(64);
            var total = ReadU16(payload, ProdosField(ProdosLayout.VolumeHeader.TotalBlocksOffset));
            Assert.That(total, Is.EqualTo(2880));
            Assert.That(CountFreeBits(payload, 2880, 6), Is.EqualTo(0));
            for (var block = 8; block <= 20; block++)
            {
                Assert.That(BitFree(payload, 6, block), Is.False, $"Block {block} was freed.");
            }

            var free = ProdosLayout.CountFreeBlocks(payload.Slice(6 * 512, 512), 2880).FreeUnits;
            harness.Clear();
            var info = harness.Disk.Execute(harness.Context, ["fsinfo", "--image", repaired]);
            var infoText = harness.Text;
            harness.Clear();
            var catalog = harness.Disk.Execute(harness.Context, ["cat", "--image", repaired]);
            var catalogText = harness.Text;
            harness.Clear();
            var read = harness.Disk.Execute(harness.Context, ["read", "--image", repaired, "HELLO"]);

            Assert.Multiple(() =>
            {
                Assert.That(info.Success, Is.True, info.Message);
                Assert.That(infoText, Does.Contain("File system: ProDOS"));
                Assert.That(catalog.Success, Is.True, catalog.Message);
                Assert.That(catalogText, Does.Contain("HELLO"));
                Assert.That(catalogText, Does.Contain($"BLOCKS FREE: {free}"));
                Assert.That(read.Success, Is.True, read.Message);
                Assert.That(harness.Text, Does.Contain("hi"));
            });
        });
    }

    /// <summary>A non-zero 2MG block count that disagrees with the data length is repaired.</summary>
    [Test]
    public void CheckAndRepair_TwoMgBlockCountMismatch()
    {
        this.Run(harness =>
        {
            var payload = ProdosFixture.CreateBlank(16, "BLANK").Image.ToArray();
            var path = harness.Write(Wrap2Mg(payload, format: 1, blockCount: 1), "count.2mg");
            var check = harness.Disk.Execute(harness.Context, ["check", path]);
            Assert.That(check.Success, Is.True, check.Message);
            Assert.That(harness.Text, Does.Contain("error twomg-block-count:"));
            Assert.That(harness.Text, Does.Contain("block count is 1"));
            harness.Clear();
            var repair = harness.Disk.Execute(harness.Context, ["repair", path]);
            var repaired = File.ReadAllBytes(Path.Join(harness.Root, "count.repaired.2mg"));

            Assert.Multiple(() =>
            {
                Assert.That(repair.Success, Is.True, repair.Message);
                Assert.That(TwoImgHeader.Parse(repaired.AsSpan(0, 64)).BlockCount, Is.EqualTo(16));
                Assert.That(File.ReadAllBytes(path).AsSpan(0x14, 4).ToArray(), Is.EqualTo(new byte[] { 1, 0, 0, 0 }));
            });
        });
    }

    /// <summary>A 2MG data range past EOF is reported and not rewritten.</summary>
    [Test]
    public void Check_TwoMgDataRangePastEof_IsReportOnly()
    {
        this.Run(harness =>
        {
            var payload = new byte[512 * 4];
            var path = harness.Write(Wrap2Mg(payload, format: 1, blockCount: 4, dataLength: payload.Length + 512), "past.2mg");
            var before = File.ReadAllBytes(path);
            var check = harness.Disk.Execute(harness.Context, ["check", path]);
            harness.Clear();
            var repair = harness.Disk.Execute(harness.Context, ["repair", "--dry-run", path]);

            Assert.Multiple(() =>
            {
                Assert.That(check.Success, Is.True, check.Message);
                Assert.That(repair.Success, Is.True, repair.Message);
                Assert.That(harness.Text, Does.Contain("error twomg-data-range:"));
                Assert.That(harness.Text, Does.Contain("No data-safe byte patches"));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
                Assert.That(File.Exists(Path.Join(harness.Root, "past.repaired.2mg")), Is.False);
            });
        });
    }

    /// <summary>A 2MG format code that disagrees with the sniffed sector order is report-only.</summary>
    [Test]
    public void Check_TwoMgFormatOrder_IsReportOnly()
    {
        this.Run(harness =>
        {
            var payload = Dos33Fixture.CreateBlank(trackCount: 35).Image.ToArray();
            var blocks = (uint)(payload.Length / 512);
            var path = harness.Write(Wrap2Mg(payload, format: 1, blockCount: blocks), "order.2mg");
            var result = harness.Disk.Execute(harness.Context, ["check", path]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(harness.Text, Does.Contain("error twomg-format-order:"));
                Assert.That(harness.Text, Does.Contain("Report only"));
            });
        });
    }

    /// <summary>An image whose length is not a whole number of blocks is reported.</summary>
    [Test]
    public void Check_ImageSizeNotWholeBlocks()
    {
        this.Run(harness =>
        {
            var path = harness.Write(new byte[1000], "short.hdv");
            var result = harness.Disk.Execute(harness.Context, ["check", path]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(harness.Text, Does.Contain("error image-size:"));
                Assert.That(harness.Text, Does.Contain("not a whole number of 512-byte blocks"));
            });
        });
    }

    /// <summary><c>total_blocks</c> of 0 is an error and is not rewritten.</summary>
    [Test]
    public void Check_ProdosTotalBlocksZero_IsReportOnly()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray();
            WriteU16(image, ProdosField(ProdosLayout.VolumeHeader.TotalBlocksOffset), 0);
            var path = harness.Write(image, "zero.hdv");
            var before = File.ReadAllBytes(path);
            var check = harness.Disk.Execute(harness.Context, ["check", path]);
            harness.Clear();
            var repair = harness.Disk.Execute(harness.Context, ["repair", "--dry-run", path]);

            Assert.Multiple(() =>
            {
                Assert.That(check.Success, Is.True, check.Message);
                Assert.That(repair.Success, Is.True, repair.Message);
                Assert.That(harness.Text, Does.Contain("error prodos-total-blocks-zero:"));
                Assert.That(harness.Text, Does.Contain("No data-safe byte patches"));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
            });
        });
    }

    /// <summary>An oversized total that is not <c>$EAEA</c> is shrunk and the extra free bits are cleared.</summary>
    [Test]
    public void Repair_ProdosTotalBlocksLarger_ShrinksAndClearsBits()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray();
            WriteU16(image, ProdosField(ProdosLayout.VolumeHeader.TotalBlocksOffset), 5000);
            SetFree(image, 6, 280);
            var path = harness.Write(image, "large.hdv");
            var result = harness.Disk.Execute(harness.Context, ["repair", path]);
            var repaired = File.ReadAllBytes(Path.Join(harness.Root, "large.repaired.hdv"));

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(harness.Text, Does.Contain("error prodos-total-blocks-larger:"));
                Assert.That(harness.Text, Does.Contain("error prodos-bitmap-length:"));
                Assert.That(ReadU16(repaired, ProdosField(ProdosLayout.VolumeHeader.TotalBlocksOffset)), Is.EqualTo(280));
                Assert.That(BitFree(repaired, 6, 280), Is.False);
                Assert.That(harness.Text, Does.Contain("stays allocated"));
            });
        });
    }

    /// <summary>A total smaller than the media is a warning and is not grown.</summary>
    [Test]
    public void Check_ProdosTotalBlocksSmaller_IsReportOnly()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray();
            WriteU16(image, ProdosField(ProdosLayout.VolumeHeader.TotalBlocksOffset), 100);
            var path = harness.Write(image, "small.hdv");
            var before = File.ReadAllBytes(path);
            var result = harness.Disk.Execute(harness.Context, ["check", path]);
            harness.Clear();
            harness.Disk.Execute(harness.Context, ["repair", "--dry-run", path]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(harness.Text, Does.Contain("warning prodos-total-blocks-smaller:"));
                Assert.That(harness.Text, Does.Contain("not grown"));
                Assert.That(harness.Text, Does.Contain("No data-safe byte patches"));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
            });
        });
    }

    /// <summary>A bitmap pointer outside the media is report-only.</summary>
    [Test]
    public void Check_ProdosBitmapPointerOutside()
    {
        this.Run(harness => this.AssertCode(harness, PokeTotalKept(280, ProdosLayout.VolumeHeader.BitmapPointerOffset, 4000), "outside.hdv", "error prodos-bitmap-pointer-outside:"));
    }

    /// <summary>A bitmap pointer inside the volume directory chain is report-only.</summary>
    [Test]
    public void Check_ProdosBitmapPointerInDirectory()
    {
        this.Run(harness => this.AssertCode(harness, PokeTotalKept(280, ProdosLayout.VolumeHeader.BitmapPointerOffset, 2), "directory.hdv", "error prodos-bitmap-pointer-directory:"));
    }

    /// <summary>Free bits past the media end are reported and left alone when <c>total_blocks</c> already matches.</summary>
    [Test]
    public void Check_ProdosBitmapPastEnd_IsReportOnlyWhenTotalMatches()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray();
            SetFree(image, 6, 280);
            var path = harness.Write(image, "bits.hdv");
            var before = File.ReadAllBytes(path);
            var check = harness.Disk.Execute(harness.Context, ["check", path]);
            harness.Clear();
            var repair = harness.Disk.Execute(harness.Context, ["repair", "--dry-run", path]);

            Assert.Multiple(() =>
            {
                Assert.That(check.Success, Is.True, check.Message);
                Assert.That(repair.Success, Is.True, repair.Message);
                Assert.That(harness.Text, Does.Contain("error prodos-bitmap-past-end:"));
                Assert.That(harness.Text, Does.Contain("No data-safe byte patches"));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
            });
        });
    }

    /// <summary><c>entry_length</c> other than <c>$27</c> is report-only.</summary>
    [Test]
    public void Check_ProdosEntryLength()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray();
            image[ProdosField(ProdosLayout.VolumeHeader.EntryLengthOffset)] = 0x26;
            this.AssertCode(harness, image, "entry.hdv", "error prodos-entry-length:");
        });
    }

    /// <summary><c>entries_per_block</c> other than <c>$0D</c> is report-only.</summary>
    [Test]
    public void Check_ProdosEntriesPerBlock()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray();
            image[ProdosField(ProdosLayout.VolumeHeader.EntriesPerBlockOffset)] = 0x0C;
            this.AssertCode(harness, image, "slots.hdv", "error prodos-entries-per-block:");
        });
    }

    /// <summary>An invalid storage or name-length nibble is report-only.</summary>
    [Test]
    public void Check_ProdosStorageNibble()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray();
            image[(ProdosLayout.VolumeKeyBlock * ProdosLayout.BlockSize) + ProdosLayout.Directory.FirstEntryOffset] = 0x15;
            this.AssertCode(harness, image, "nibble.hdv", "error prodos-storage-nibble:");
        });
    }

    /// <summary>An illegal volume-name character is report-only.</summary>
    [Test]
    public void Check_ProdosVolumeName()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray();
            var name = (ProdosLayout.VolumeKeyBlock * ProdosLayout.BlockSize) + ProdosLayout.Directory.FirstEntryOffset + ProdosLayout.Entry.NameOffset;
            image[name + 1] = (byte)' ';
            this.AssertCode(harness, image, "name.hdv", "error prodos-volume-name:");
        });
    }

    /// <summary>A directory next pointer outside the media is report-only.</summary>
    [Test]
    public void Check_ProdosDirectoryLinks()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray();
            WriteU16(image, (ProdosLayout.VolumeKeyBlock * ProdosLayout.BlockSize) + 2, 2000);
            this.AssertCode(harness, image, "links.hdv", "error prodos-directory-links:");
        });
    }

    /// <summary><c>file_count</c> is reported and recomputed from the live entries.</summary>
    [Test]
    public void Repair_ProdosFileCount_MatchesLiveEntries()
    {
        this.Run(harness =>
        {
            var image = new ProdosImageBuilder(280, "BLANK")
                .AddSeedling("HELLO", ProdosFileType.Text, 0, "hi"u8.ToArray(), locked: false)
                .Build()
                .Image
                .ToArray();
            WriteU16(image, ProdosField(ProdosLayout.VolumeHeader.FileCountOffset), 9);
            var path = harness.Write(image, "count.hdv");
            var check = harness.Disk.Execute(harness.Context, ["check", path]);
            Assert.That(harness.Text, Does.Contain("warning prodos-file-count:"));
            Assert.That(check.Success, Is.True, check.Message);
            harness.Clear();
            var repair = harness.Disk.Execute(harness.Context, ["repair", path]);
            var repaired = File.ReadAllBytes(Path.Join(harness.Root, "count.repaired.hdv"));

            Assert.Multiple(() =>
            {
                Assert.That(repair.Success, Is.True, repair.Message);
                Assert.That(ReadU16(repaired, ProdosField(ProdosLayout.VolumeHeader.FileCountOffset)), Is.EqualTo(1));
                Assert.That(ReadU16(File.ReadAllBytes(path), ProdosField(ProdosLayout.VolumeHeader.FileCountOffset)), Is.EqualTo(9));
            });
        });
    }

    /// <summary>DOS tracks per disk are compared with the media.</summary>
    [Test]
    public void Check_DosTrackCount()
    {
        this.Run(harness => this.AssertDos(harness, Dos33Layout.Vtoc.TrackCountOffset, 34, "dos-tracks.do", "error dos-track-count:"));
    }

    /// <summary>DOS sectors per track are compared with the media.</summary>
    [Test]
    public void Check_DosSectorsPerTrack()
    {
        this.Run(harness => this.AssertDos(harness, Dos33Layout.Vtoc.SectorsPerTrackOffset, 13, "dos-sectors.do", "error dos-sectors-per-track:"));
    }

    /// <summary>DOS bytes per sector are compared with the media.</summary>
    [Test]
    public void Check_DosBytesPerSector()
    {
        this.Run(harness =>
        {
            var image = Dos33Fixture.CreateBlank(trackCount: 35).Image.ToArray();
            var offset = DosVtoc() + Dos33Layout.Vtoc.BytesPerSectorOffset;
            image[offset] = 1;
            image[offset + 1] = 0;
            this.AssertCode(harness, image, "dos-bytes.do", "error dos-bytes-per-sector:");
        });
    }

    /// <summary>A DOS catalog pointer outside the media is report-only.</summary>
    [Test]
    public void Check_DosCatalogPointer()
    {
        this.Run(harness => this.AssertDos(harness, Dos33Layout.Vtoc.CatalogSectorOffset, 16, "dos-catalog.do", "error dos-catalog-pointer:"));
    }

    /// <summary>A Pascal block count that does not match the media is report-only.</summary>
    [Test]
    public void Check_PascalBlockCount()
    {
        this.Run(harness =>
        {
            var image = PascalFixture.CreateBlank(8, "PASCAL").Image.ToArray();
            WriteU16(image, (PascalLayout.DirectoryStartBlock * PascalLayout.BlockSize) + PascalLayout.VolumeHeader.BlocksOffset, 99);
            this.AssertCode(harness, image, "pascal.hdv", "error pascal-block-count:");
        });
    }

    /// <summary>A Pascal volume name length outside 1–7 is report-only.</summary>
    [Test]
    public void Check_PascalNameLength()
    {
        this.Run(harness =>
        {
            var image = PascalFixture.CreateBlank(8, "PASCAL").Image.ToArray();
            image[(PascalLayout.DirectoryStartBlock * PascalLayout.BlockSize) + PascalLayout.VolumeHeader.NameOffset] = 0;
            this.AssertCode(harness, image, "pascal-name.hdv", "error pascal-name-length:");
        });
    }

    /// <summary><c>--dry-run</c> lists byte patches and writes nothing.</summary>
    [Test]
    public void Repair_DryRun_ListsPatchesAndWritesNothing()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray();
            WriteU16(image, ProdosField(ProdosLayout.VolumeHeader.TotalBlocksOffset), 5000);
            var path = harness.Write(image, "dry.hdv");
            var before = File.ReadAllBytes(path);
            var result = harness.Disk.Execute(harness.Context, ["repair", path, "--dry-run"]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(harness.Text, Does.Contain("Dry run: no bytes written."));
                Assert.That(harness.Text, Does.Contain("block 2 offset $29: 88 13 → 18 01"));
                Assert.That(harness.Text, Does.Contain("Would write:"));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
                Assert.That(File.Exists(Path.Join(harness.Root, "dry.repaired.hdv")), Is.False);
            });
        });
    }

    /// <summary><c>--to</c> writes that path and leaves the original unchanged.</summary>
    [Test]
    public void Repair_ToPath_LeavesTheOriginal()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(16, "BLANK").Image.ToArray();
            var wrapped = Wrap2Mg(image, format: 1, blockCount: 0);
            var path = harness.Write(wrapped, "source.2mg");
            var before = File.ReadAllBytes(path);
            var destination = Path.Join(harness.Root, "fixed.2mg");
            var result = harness.Disk.Execute(harness.Context, ["repair", path, "--to", destination]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
                Assert.That(TwoImgHeader.Parse(File.ReadAllBytes(destination).AsSpan(0, 64)).BlockCount, Is.EqualTo(16));
                Assert.That(File.Exists(Path.Join(harness.Root, "source.repaired.2mg")), Is.False);
            });
        });
    }

    /// <summary><c>--in-place</c> patches the original path.</summary>
    [Test]
    public void Repair_InPlace_PatchesTheOriginal()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(16, "BLANK").Image.ToArray();
            var path = harness.Write(Wrap2Mg(image, format: 1, blockCount: 0), "inplace.2mg");
            var result = harness.Disk.Execute(harness.Context, ["repair", "--in-place", path]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(TwoImgHeader.Parse(File.ReadAllBytes(path).AsSpan(0, 64)).BlockCount, Is.EqualTo(16));
                Assert.That(File.Exists(Path.Join(harness.Root, "inplace.repaired.2mg")), Is.False);
            });
        });
    }

    /// <summary>A <c>slot:drive</c> repair is refused.</summary>
    [Test]
    public void Repair_SlotDrive_IsRefused()
    {
        this.Run(harness =>
        {
            var result = harness.Disk.Execute(harness.Context, ["repair", "6:1"]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Message, Does.Contain("mounted drive"));
                Assert.That(result.Message, Does.Contain("Unmount"));
            });
        });
    }

    /// <summary>A mounted image is refused for a copy, <c>--dry-run</c>, and <c>--in-place</c>.</summary>
    [Test]
    public void Repair_MountedImage_IsRefusedUntilUnmounted()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(16, "BLANK").Image.ToArray();
            var path = harness.Write(Wrap2Mg(image, format: 1, blockCount: 0), "mounted.2mg");
            var before = File.ReadAllBytes(path);
            var open = new DiskImageFactory().Open(path, forceReadOnly: true);
            harness.Context.MountedDisks.Track(6, 0, open);
            var copy = harness.Disk.Execute(harness.Context, ["repair", path]);
            var dry = harness.Disk.Execute(harness.Context, ["repair", path, "--dry-run"]);
            var inPlace = harness.Disk.Execute(harness.Context, ["repair", path, "--in-place"]);

            Assert.Multiple(() =>
            {
                Assert.That(copy.Success, Is.False);
                Assert.That(copy.Message, Does.Contain("Unmount"));
                Assert.That(dry.Success, Is.False);
                Assert.That(dry.Message, Does.Contain("Unmount"));
                Assert.That(inPlace.Success, Is.False);
                Assert.That(inPlace.Message, Does.Contain("Unmount"));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
                Assert.That(File.Exists(Path.Join(harness.Root, "mounted.repaired.2mg")), Is.False);
            });
        });
    }

    /// <summary>File bytes after the single media bitmap block survive an <c>$EAEA</c> repair.</summary>
    [Test]
    public void Repair_Eaea_LeavesBlocksAfterTheMediaBitmap()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(2880, "BLANK").Image.ToArray();
            for (var block = 7; block <= 12; block++)
            {
                image.AsSpan(block * ProdosLayout.BlockSize, ProdosLayout.BlockSize).Fill(0xA5);
            }

            WriteU16(image, ProdosField(ProdosLayout.VolumeHeader.TotalBlocksOffset), EaeaTotalBlocks);
            for (var block = 2880; block < ProdosLayout.BitsPerBitmapBlock; block++)
            {
                SetFree(image, 6, block);
            }

            var path = harness.Write(image, "keep.hdv");
            var result = harness.Disk.Execute(harness.Context, ["repair", path]);
            var repaired = File.ReadAllBytes(Path.Join(harness.Root, "keep.repaired.hdv"));

            Assert.That(result.Success, Is.True, result.Message);
            Assert.Multiple(() =>
            {
                Assert.That(ReadU16(repaired, ProdosField(ProdosLayout.VolumeHeader.TotalBlocksOffset)), Is.EqualTo(2880));
                Assert.That(harness.Text, Does.Contain("152 bytes changed"));
                for (var block = 7; block <= 12; block++)
                {
                    Assert.That(repaired.AsSpan(block * ProdosLayout.BlockSize, ProdosLayout.BlockSize).ContainsAnyExcept((byte)0xA5), Is.False, $"Block {block} was modified.");
                }
            });
        });
    }

    /// <summary>A DOS-order 2MG with block count 0 is not an error and is not patched.</summary>
    [Test]
    public void CheckAndRepair_DosOrderTwoMgBlockCountZero_IsNotPatched()
    {
        this.Run(harness =>
        {
            var payload = Dos33Fixture.CreateBlank(trackCount: 35).Image.ToArray();
            var path = harness.Write(Wrap2Mg(payload, format: 0, blockCount: 0), "dos.2mg");
            var before = File.ReadAllBytes(path);
            var check = harness.Disk.Execute(harness.Context, ["check", path]);
            var checkText = harness.Text;
            harness.Clear();
            var repair = harness.Disk.Execute(harness.Context, ["repair", "--dry-run", path]);

            Assert.Multiple(() =>
            {
                Assert.That(check.Success, Is.True, check.Message);
                Assert.That(checkText, Does.Not.Contain("error twomg-block-count"));
                Assert.That(repair.Success, Is.True, repair.Message);
                Assert.That(harness.Text, Does.Contain("No data-safe byte patches"));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
                Assert.That(File.Exists(Path.Join(harness.Root, "dos.repaired.2mg")), Is.False);
            });
        });
    }

    /// <summary>Bitmap length is reported for a non-<c>$EAEA</c> total that needs more bitmap blocks than the media.</summary>
    [Test]
    public void Check_ProdosBitmapLength_NonEaeaMismatch()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray();
            WriteU16(image, ProdosField(ProdosLayout.VolumeHeader.TotalBlocksOffset), 5000);
            var path = harness.Write(image, "length.hdv");
            var result = harness.Disk.Execute(harness.Context, ["check", path]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(harness.Text, Does.Contain("error prodos-bitmap-length:"));
                Assert.That(harness.Text, Does.Contain("2 blocks"));
                Assert.That(harness.Text, Does.Not.Contain("prodos-eaea-signature"));
            });
        });
    }

    /// <summary>Bitmap length is reported on its own when a smaller total still names fewer bitmap blocks than the media.</summary>
    [Test]
    public void Check_ProdosBitmapLength_StandaloneWhenTotalIsSmaller()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(4100, "BLANK").Image.ToArray();
            WriteU16(image, ProdosField(ProdosLayout.VolumeHeader.TotalBlocksOffset), 100);
            var path = harness.Write(image, "length-small.hdv");
            var result = harness.Disk.Execute(harness.Context, ["check", path]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(harness.Text, Does.Contain("error prodos-bitmap-length:"));
                Assert.That(harness.Text, Does.Contain("warning prodos-total-blocks-smaller:"));
                Assert.That(harness.Text, Does.Not.Contain("prodos-eaea-signature"));
                Assert.That(harness.Text, Does.Not.Contain("prodos-total-blocks-larger"));
            });
        });
    }

    /// <summary>A broken directory chain skips the <c>total_blocks</c> patch.</summary>
    [Test]
    public void Repair_BrokenDirectory_DoesNotPatchTotalBlocks()
    {
        this.Run(harness =>
        {
            var image = ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray();
            WriteU16(image, ProdosField(ProdosLayout.VolumeHeader.TotalBlocksOffset), 5000);
            WriteU16(image, (ProdosLayout.VolumeKeyBlock * ProdosLayout.BlockSize) + 2, 2000);
            var path = harness.Write(image, "broken.hdv");
            var before = File.ReadAllBytes(path);
            var result = harness.Disk.Execute(harness.Context, ["repair", "--dry-run", path]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(harness.Text, Does.Contain("error prodos-directory-links:"));
                Assert.That(harness.Text, Does.Contain("total_blocks was not changed because the directory chain is broken"));
                Assert.That(harness.Text, Does.Not.Contain("block 2 offset $29"));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
            });
        });
    }

    /// <summary><c>disk check slot:drive</c> flushes a dirty mounted drive before reading.</summary>
    [Test]
    public void Check_MountedDrive_FlushesDirtyMediaFirst()
    {
        this.Run(harness =>
        {
            var path = harness.Write(ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray(), "dirty.hdv");
            var controller = this.TrackDirtyDrive(harness, path, writeProtect: false);
            var result = harness.Disk.Execute(harness.Context, ["check", "6:1"]);

            Assert.That(result.Success, Is.True, result.Message);
            controller.Verify(item => item.Flush(0), Times.Once);
        });
    }

    /// <summary><c>disk check --image</c> flushes when that path is mounted and dirty.</summary>
    [Test]
    public void Check_MountedImagePath_FlushesDirtyMediaFirst()
    {
        this.Run(harness =>
        {
            var path = harness.Write(ProdosFixture.CreateBlank(280, "BLANK").Image.ToArray(), "dirty-path.hdv");
            var controller = this.TrackDirtyDrive(harness, path, writeProtect: false);
            var result = harness.Disk.Execute(harness.Context, ["check", "--image", path]);

            Assert.That(result.Success, Is.True, result.Message);
            controller.Verify(item => item.Flush(0), Times.Once);
        });
    }

    /// <summary><c>disk check slot:drive</c> reads the tracked image.</summary>
    [Test]
    public void Check_MountedDrive_ReportsTheTrackedImage()
    {
        this.Run(harness =>
        {
            var path = harness.Write(this.EaeaImage(), "drive.2mg");
            var open = new DiskImageFactory().Open(path, forceReadOnly: true);
            harness.Context.MountedDisks.Track(6, 0, open);
            var result = harness.Disk.Execute(harness.Context, ["check", "6:1"]);

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.True, result.Message);
                Assert.That(harness.Text, Does.Contain("Source: drive"));
                Assert.That(harness.Text, Does.Contain("error prodos-eaea-signature:"));
            });
        });
    }

    private void AssertCode(Harness harness, byte[] image, string name, string code)
    {
        var path = harness.Write(image, name);
        var result = harness.Disk.Execute(harness.Context, ["check", path]);
        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(harness.Text, Does.Contain(code));
        });
    }

    private void AssertDos(Harness harness, int field, byte value, string name, string code)
    {
        var image = Dos33Fixture.CreateBlank(trackCount: 35).Image.ToArray();
        image[DosVtoc() + field] = value;
        this.AssertCode(harness, image, name, code);
    }

    private byte[] EaeaImage()
    {
        var image = new ProdosImageBuilder(2880, "BLANK")
            .AddSeedling("HELLO", ProdosFileType.Text, 0, "hi"u8.ToArray(), locked: false)
            .Build()
            .Image
            .ToArray();
        const int relocated = 21;
        var entry = (ProdosLayout.VolumeKeyBlock * ProdosLayout.BlockSize) + ProdosLayout.Directory.FirstEntryOffset + ProdosLayout.Entry.Length;
        var keyOffset = entry + ProdosLayout.Entry.KeyPointerOffset;
        var key = image[keyOffset] | (image[keyOffset + 1] << 8);
        if (key != relocated)
        {
            image.AsSpan(key * ProdosLayout.BlockSize, ProdosLayout.BlockSize).CopyTo(image.AsSpan(relocated * ProdosLayout.BlockSize));
            image.AsSpan(key * ProdosLayout.BlockSize, ProdosLayout.BlockSize).Clear();
            image[keyOffset] = (byte)relocated;
            image[keyOffset + 1] = (byte)(relocated >> 8);
        }

        // The #861 formatter reserved 15 bitmap blocks (6 through 20). The file lives after them.
        for (var block = 6; block <= 20; block++)
        {
            SetUsed(image, 6, block);
        }

        SetUsed(image, 6, relocated);
        for (var block = 2880; block < ProdosLayout.BitsPerBitmapBlock; block++)
        {
            SetFree(image, 6, block);
        }

        WriteU16(image, ProdosField(ProdosLayout.VolumeHeader.TotalBlocksOffset), EaeaTotalBlocks);
        return Wrap2Mg(image, format: 1, blockCount: 0);
    }

    private byte[] PokeTotalKept(int blocks, int field, int value)
    {
        var image = ProdosFixture.CreateBlank(blocks, "BLANK").Image.ToArray();
        WriteU16(image, ProdosField(field), value);
        return image;
    }

    private byte[] Wrap2Mg(byte[] payload, int format, uint blockCount, int? dataLength = null)
    {
        var length = dataLength ?? payload.Length;
        var file = new byte[64 + payload.Length];
        "2IMG"u8.CopyTo(file);
        "BMSL"u8.CopyTo(file.AsSpan(4));
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(8), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x0A), 1);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x0C), format);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x14), blockCount);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x18), 64);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x1C), length);
        payload.CopyTo(file.AsSpan(64));
        return file;
    }

    private int ProdosField(int entryOffset)
        => (ProdosLayout.VolumeKeyBlock * ProdosLayout.BlockSize) + ProdosLayout.Directory.FirstEntryOffset + entryOffset;

    private int DosVtoc() => Dos33Layout.VtocTrack * Dos33Layout.DefaultSectorsPerTrack * Dos33Layout.SectorSize;

    private int ReadU16(ReadOnlySpan<byte> data, int offset) => data[offset] | (data[offset + 1] << 8);

    private void WriteU16(byte[] data, int offset, int value)
    {
        data[offset] = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
    }

    private void SetFree(byte[] image, int bitmapBlock, int block)
    {
        var offset = (bitmapBlock * ProdosLayout.BlockSize) + (block >> 3);
        image[offset] |= (byte)(0x80 >> (block & 7));
    }

    private void SetUsed(byte[] image, int bitmapBlock, int block)
    {
        var offset = (bitmapBlock * ProdosLayout.BlockSize) + (block >> 3);
        var mask = (byte)(0x80 >> (block & 7));
        image[offset] = (byte)(image[offset] & ~mask);
    }

    private bool BitFree(ReadOnlySpan<byte> image, int bitmapBlock, int block)
    {
        var offset = (bitmapBlock * ProdosLayout.BlockSize) + (block >> 3);
        var mask = (byte)(0x80 >> (block & 7));
        return (image[offset] & mask) != 0;
    }

    private int CountFreeBits(ReadOnlySpan<byte> payload, int media, int bitmapBlock)
    {
        var count = 0;
        for (var block = media; block < ProdosLayout.BitsPerBitmapBlock; block++)
        {
            if (BitFree(payload, bitmapBlock, block))
            {
                count++;
            }
        }

        return count;
    }

    private Mock<IDiskController> TrackDirtyDrive(Harness harness, string path, bool writeProtect)
    {
        harness.Context.MountedDisks.Track(6, 0, new DiskImageFactory().Open(path, forceReadOnly: true));
        var card = new Mock<ISlotCard>();
        var controller = card.As<IDiskController>();
        card.SetupGet(item => item.Name).Returns("Disk II Controller");
        controller.SetupGet(item => item.DriveCount).Returns(1);
        controller.Setup(item => item.GetDriveSnapshot(0)).Returns(new DriveSnapshot(
            Selected: true,
            MotorOn: false,
            PhaseLatch: 0,
            QuarterTrack: 0,
            WriteProtect: writeProtect,
            HasMedia: true,
            MountedImagePath: path,
            UnflushedChanges: true));
        var slots = new Mock<ISlotManager>();
        slots.Setup(item => item.GetCard(6)).Returns(card.Object);
        var machine = new Mock<IMachine>();
        machine.Setup(item => item.GetComponent<ISlotManager>()).Returns(slots.Object);
        harness.Context.AttachMachine(machine.Object);
        return controller;
    }

    private void Run(Action<Harness> body)
    {
        var root = Directory.CreateTempSubdirectory("bms-disk-header-").FullName;
        var output = new StringWriter();
        var error = new StringWriter();
        var dispatcher = new CommandDispatcher();
        var context = new DebugContext(dispatcher, output, error);
        try
        {
            context.AttachDiskImageFactory(new DiskImageFactory());
            var renderer = DebugOutputRenderer.PlainText;
            var detector = new AppleFileSystemDetector(
                this.logger,
                [
                    new ProdosFileSystemProbe(this.logger),
                    new Dos33FileSystemProbe(this.logger),
                    new PascalFileSystemProbe(this.logger),
                ]);
            var export = Path.Join(root, "out");
            Directory.CreateDirectory(export);
            dispatcher.Register(new DiskCheckCommand(renderer, this.logger));
            dispatcher.Register(new DiskRepairCommand(renderer, this.logger));
            dispatcher.Register(new DiskFsInfoCommand(detector, renderer, this.logger));
            dispatcher.Register(new DiskCatCommand(detector, renderer, this.logger));
            dispatcher.Register(new DiskReadCommand(detector, renderer, this.logger, new DebugExportRoot(export)));
            body(new Harness(root, context, output, new DiskCommand()));
        }
        finally
        {
            output.Dispose();
            error.Dispose();
            context.Dispose();
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The test already finished. A locked temp file is not a product failure.
                _ = ex.Message;
            }
        }
    }

    private sealed class Harness
    {
        private readonly StringWriter output;

        internal Harness(string root, DebugContext context, StringWriter output, DiskCommand disk)
        {
            this.Root = root;
            this.Context = context;
            this.output = output;
            this.Disk = disk;
        }

        internal string Root { get; }

        internal DebugContext Context { get; }

        internal DiskCommand Disk { get; }

        internal string Text => this.output.ToString();

        internal string Write(byte[] bytes, string name)
        {
            var path = Path.Join(this.Root, name);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        internal void Clear() => this.output.GetStringBuilder().Clear();
    }
}