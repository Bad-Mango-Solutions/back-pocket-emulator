// <copyright file="DiskFileSystemCommandsTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

using Autofac;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Debug.Abstractions;
using BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;
using BadMango.Emulator.Storage.FileSystems;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;
using BadMango.Emulator.Storage.Tests.FileSystems;

using Moq;

using Serilog;

/// <summary>
/// <c>disk fsinfo</c>, <c>disk cat</c>, and <c>disk read</c> against synthetic images.
/// </summary>
[TestFixture]
public sealed class DiskFileSystemCommandsTests
{
    private readonly ILogger logger = Serilog.Core.Logger.None;
    private string tempRoot = null!;
    private string exportRoot = null!;
    private DebugContext context = null!;
    private StringWriter output = null!;
    private IAppleFileSystemDetector detector = null!;
    private DiskFsInfoCommand fsInfo = null!;
    private DiskCatCommand catalog = null!;
    private DiskReadCommand read = null!;

    /// <summary>Builds a temp workspace, a detector, and the three commands.</summary>
    [SetUp]
    public void SetUp()
    {
        this.tempRoot = Directory.CreateTempSubdirectory("bms-disk-fs-").FullName;
        this.exportRoot = Path.Join(this.tempRoot, "out");
        Directory.CreateDirectory(this.exportRoot);
        this.output = new StringWriter();
        var dispatcher = new CommandDispatcher();
        this.context = new DebugContext(dispatcher, this.output, new StringWriter());
        this.context.AttachDiskImageFactory(new DiskImageFactory());
        this.detector = new AppleFileSystemDetector(
            this.logger,
            [
                new ProdosFileSystemProbe(this.logger),
                new Dos33FileSystemProbe(this.logger),
                new PascalFileSystemProbe(this.logger),
            ]);
        var renderer = DebugOutputRenderer.PlainText;
        this.fsInfo = new DiskFsInfoCommand(this.detector, renderer, this.logger);
        this.catalog = new DiskCatCommand(this.detector, renderer, this.logger);
        this.read = new DiskReadCommand(this.detector, renderer, this.logger, new DebugExportRoot(this.exportRoot));
        dispatcher.Register(this.fsInfo);
        dispatcher.Register(this.catalog);
        dispatcher.Register(this.read);
    }

    /// <summary>Removes the temp workspace.</summary>
    [TearDown]
    public void TearDown()
    {
        this.output.Dispose();
        this.context.Dispose();
        try
        {
            if (Directory.Exists(this.tempRoot))
            {
                Directory.Delete(this.tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // The test already finished. A locked temp file is not a product failure.
        }
    }

    /// <summary>The DI module registers probes in the recommended order.</summary>
    [Test]
    public void Module_RegistersProbesInRecommendedOrder()
    {
        var builder = new ContainerBuilder();
        builder.RegisterModule<AppleFileSystemModule>();
        using var container = builder.Build();
        var registered = container.Resolve<IAppleFileSystemDetector>();
        var image = new byte[PascalLayout.FirstDataBlock * PascalLayout.BlockSize];
        var result = registered.Detect(new FileSystemSource(new MemoryBlockReader(image, PascalLayout.FirstDataBlock, PascalLayout.BlockSize), null));

        Assume.That(result.IsRecognized, Is.False);
        Assert.That(result.Attempts.Select(attempt => attempt.Kind).ToArray(), Is.EqualTo(AppleFileSystemDetector.RecommendedProbeOrder().ToArray()));
    }

    /// <summary>Device commands resolve the file-system handlers and do not add <c>disk ls</c>.</summary>
    [Test]
    public void Module_RegistersFileSystemCommandsWithoutLs()
    {
        var builder = new ContainerBuilder();
        builder.RegisterModule<DeviceDebugCommandsModule>();
        using var container = builder.Build();
        var names = container.Resolve<IEnumerable<ICommandHandler>>().Select(handler => handler.Name).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(names, Does.Contain("disk-fsinfo"));
            Assert.That(names, Does.Contain("disk-cat"));
            Assert.That(names, Does.Contain("disk-read"));
            Assert.That(names, Does.Not.Contain("disk-ls"));
            Assert.That(names, Does.Not.Contain("read"));
            Assert.That(new ReadCommand().Name, Is.EqualTo("read"));
        });
    }

    /// <summary><c>disk fsinfo --image</c> text and JSON describe a DOS 3.3 volume.</summary>
    [Test]
    public void FsInfo_DosImage_PrintsTextAndJsonEnvelope()
    {
        var fixture = this.DosVolume();
        var allocation = new Dos33FileSystem(fixture.CreateSectorReader(), this.logger).Allocation;
        var path = this.Write(fixture.Image, "dos.do");
        Assume.That(File.Exists(path), Is.True);

        var text = this.fsInfo.Execute(this.context, ["--image", path]);
        var textOutput = this.output.ToString();
        this.ClearOutput();
        var renderer = new DebugOutputRenderer(new EmudbgOptions(JsonOutput: true), () => new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var jsonCommand = new DiskFsInfoCommand(this.detector, renderer, this.logger);
        var json = jsonCommand.Execute(this.context, ["--image", path]);

        Assert.Multiple(() =>
        {
            Assert.That(text.Success, Is.True, text.Message);
            Assert.That(textOutput, Does.Contain("File system: DOS 3.3"));
            Assert.That(textOutput, Does.Contain("Volume: 254"));
            Assert.That(textOutput, Does.Contain("Container: DO"));
            Assert.That(textOutput, Does.Contain("Sector order: DOS 3.3"));
            Assert.That(textOutput, Does.Contain("Used: " + DiskFileSystemSupport.FormatUnitCount(allocation.UsedUnits, Dos33Layout.SectorSize, "sector")));
            Assert.That(textOutput, Does.Contain("Free: " + DiskFileSystemSupport.FormatUnitCount(allocation.FreeUnits, Dos33Layout.SectorSize, "sector")));
            Assert.That(textOutput, Does.Contain("Total: " + DiskFileSystemSupport.FormatUnitCount(allocation.TotalUnits, Dos33Layout.SectorSize, "sector")));
            Assert.That(textOutput, Does.Not.Contain("emudbg/v1"));
            Assert.That(json.Success, Is.True, json.Message);
        });

        using var document = JsonDocument.Parse(this.output.ToString());
        var root = document.RootElement;
        var payload = root.GetProperty("payload");
        var probes = payload.GetProperty("probes");
        var space = payload.GetProperty("space");
        Assert.Multiple(() =>
        {
            Assert.That(root.GetProperty("schema").GetString(), Is.EqualTo("emudbg/v1"));
            Assert.That(root.GetProperty("timestamp").GetString(), Is.EqualTo("2020-01-02T03:04:05+00:00"));
            Assert.That(payload.GetProperty("recognized").GetBoolean(), Is.True);
            Assert.That(payload.GetProperty("kind").GetString(), Is.EqualTo("Dos33"));
            Assert.That(payload.GetProperty("volumeName").GetString(), Is.EqualTo("254"));
            Assert.That(payload.GetProperty("source").GetString(), Is.EqualTo("image"));
            Assert.That(payload.GetProperty("container").GetProperty("kind").GetString(), Is.EqualTo("DO"));
            Assert.That(payload.TryGetProperty("created", out _), Is.False);
            Assert.That(payload.TryGetProperty("fileCount", out _), Is.False);
            Assert.That(space.GetProperty("unit").GetString(), Is.EqualTo("sector"));
            Assert.That(space.GetProperty("bytesPerUnit").GetInt32(), Is.EqualTo(Dos33Layout.SectorSize));
            Assert.That(space.GetProperty("usedUnits").GetInt32(), Is.EqualTo(allocation.UsedUnits));
            Assert.That(space.GetProperty("freeUnits").GetInt32(), Is.EqualTo(allocation.FreeUnits));
            Assert.That(space.GetProperty("totalUnits").GetInt32(), Is.EqualTo(allocation.TotalUnits));
            Assert.That(space.GetProperty("used").GetString(), Does.Contain("sectors"));
            Assert.That(probes.GetArrayLength(), Is.EqualTo(3));
            Assert.That(probes[0].GetProperty("kind").GetString(), Is.EqualTo("Prodos"));
            Assert.That(probes[0].GetProperty("recognized").GetBoolean(), Is.False);
            Assert.That(probes[1].GetProperty("kind").GetString(), Is.EqualTo("Dos33"));
            Assert.That(probes[1].GetProperty("selected").GetBoolean(), Is.True);
            Assert.That(probes[2].GetProperty("kind").GetString(), Is.EqualTo("Pascal"));
        });
    }

    /// <summary><c>disk fsinfo</c> reads a drive mounted by the debug console.</summary>
    [Test]
    public void FsInfo_MountedDrive_UsesTheTrackedImage()
    {
        var path = this.Write(this.DosVolume().Image, "mounted.do");
        var open = new DiskImageFactory().Open(path, forceReadOnly: true);
        this.context.MountedDisks.Track(6, 0, open);
        Assume.That(this.context.MountedDisks.TryGet(6, 0, out _), Is.True);

        var result = new DiskCommand().Execute(this.context, ["fsinfo", "6:1"]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(this.output.ToString(), Does.Contain("File system: DOS 3.3"));
            Assert.That(this.output.ToString(), Does.Contain("Source: drive"));
        });
    }

    /// <summary>ProDOS and Pascal offline images are recognized.</summary>
    [Test]
    public void FsInfo_ProdosAndPascalImages_ReportTheirKinds()
    {
        var prodos = this.Write(this.ProdosVolume().Image, "prodos.hdv");
        var pascal = this.Write(this.PascalVolume().Image, "pascal.hdv");

        var prodosResult = this.fsInfo.Execute(this.context, ["--image", prodos]);
        var prodosOutput = this.output.ToString();
        this.ClearOutput();
        var pascalResult = this.fsInfo.Execute(this.context, ["--image", pascal]);

        Assert.Multiple(() =>
        {
            Assert.That(prodosResult.Success, Is.True, prodosResult.Message);
            Assert.That(prodosOutput, Does.Contain("File system: ProDOS"));
            Assert.That(prodosOutput, Does.Contain("Volume: BLANK"));
            Assert.That(pascalResult.Success, Is.True, pascalResult.Message);
            Assert.That(this.output.ToString(), Does.Contain("File system: Pascal"));
            Assert.That(this.output.ToString(), Does.Contain("Volume: PASCAL"));
        });
    }

    /// <summary>Friendly sizes use integer K under 1024 KiB and one-decimal M above that.</summary>
    [Test]
    public void FormatUnitCount_MatchesTheSizeRule()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DiskFileSystemSupport.FormatUnitCount(200, 512, "block"), Is.EqualTo("100K (200 blocks)"));
            Assert.That(DiskFileSystemSupport.FormatUnitCount(1600, 512, "block"), Is.EqualTo("800K (1600 blocks)"));
            Assert.That(DiskFileSystemSupport.FormatUnitCount(2880, 512, "block"), Is.EqualTo("1.4M (2880 blocks)"));
            Assert.That(DiskFileSystemSupport.FormatUnitCount(200, 256, "sector"), Is.EqualTo("50K (200 sectors)"));
            Assert.That(DiskFileSystemSupport.FormatUnitCount(65535, 512, "block"), Is.EqualTo("32.0M (65535 blocks)"));
            Assert.That(DiskFileSystemSupport.FormatUnitCount(1, 512, "block"), Is.EqualTo("1K (1 block)"));
            Assert.That(DiskFileSystemSupport.FormatByteCount(143360), Is.EqualTo("140K (143360 bytes)"));
            Assert.That(DiskFileSystemSupport.FormatByteCount(-1), Is.EqualTo("0K (0 bytes)"));
            Assert.That(DiskFileSystemSupport.FormatUnitCount(-3, 512, "block"), Is.EqualTo("0K (0 blocks)"));
        });
    }

    /// <summary>ProDOS <c>--image</c> reports the header date, file count, and bitmap space, and does not write the file.</summary>
    [Test]
    public void FsInfo_ProdosImage_ReportsIdentitySpaceAndLeavesTheFileUnchanged()
    {
        var builder = new ProdosImageBuilder(ProdosLayout.StandardFloppyBlocks, "SAMPLE");
        builder.AddSeedling("NOTE", ProdosFileType.Text, 0, "Hi"u8.ToArray(), false);
        var image = builder.Build().Image.ToArray();
        var entry = (ProdosLayout.VolumeKeyBlock * ProdosLayout.BlockSize) + ProdosLayout.Directory.FirstEntryOffset;
        image[entry + ProdosLayout.VolumeHeader.FileCountOffset] = 7;
        var dated = (byte[])image.Clone();
        var stamp = ProdosTimestamp.Encode(18, 2, 13, 9, 9);
        BinaryPrimitives.WriteUInt16LittleEndian(dated.AsSpan(entry + ProdosLayout.Entry.CreationDateOffset), stamp.DateWord);
        BinaryPrimitives.WriteUInt16LittleEndian(dated.AsSpan(entry + ProdosLayout.Entry.CreationTimeOffset), stamp.TimeWord);
        var undatedPath = this.Write(image, "undated.po");
        var datedPath = this.Write(dated, "dated.po");
        var before = File.ReadAllBytes(datedPath);
        var allocation = new ProdosFileSystem(
            new MemoryBlockReader(dated, ProdosLayout.StandardFloppyBlocks, ProdosLayout.BlockSize),
            this.logger).Allocation;

        var undated = this.fsInfo.Execute(this.context, ["--image", undatedPath]);
        var undatedText = this.output.ToString();
        this.ClearOutput();
        var result = this.fsInfo.Execute(this.context, ["--image", datedPath, "--json"]);
        var after = File.ReadAllBytes(datedPath);
        using var document = JsonDocument.Parse(this.output.ToString());
        var payload = document.RootElement.GetProperty("payload");

        Assert.Multiple(() =>
        {
            Assert.That(undated.Success, Is.True, undated.Message);
            Assert.That(undatedText, Does.Contain("Volume: SAMPLE"));
            Assert.That(undatedText, Does.Contain("Created: <NO DATE>"));
            Assert.That(undatedText, Does.Contain("Files: 7"));
            Assert.That(undatedText, Does.Contain("Container: PO"));
            Assert.That(undatedText, Does.Contain("Sector order: ProDOS"));
            Assert.That(undatedText, Does.Contain("Size: 140K (143360 bytes)"));
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(after, Is.EqualTo(before));
            Assert.That(payload.GetProperty("volumeName").GetString(), Is.EqualTo("SAMPLE"));
            Assert.That(payload.GetProperty("created").GetString(), Is.EqualTo(stamp.ToCatalogText()));
            Assert.That(payload.GetProperty("fileCount").GetInt32(), Is.EqualTo(7));
            Assert.That(payload.GetProperty("space").GetProperty("usedUnits").GetInt32(), Is.EqualTo(allocation.UsedUnits));
            Assert.That(payload.GetProperty("space").GetProperty("freeUnits").GetInt32(), Is.EqualTo(allocation.FreeUnits));
            Assert.That(payload.GetProperty("space").GetProperty("totalUnits").GetInt32(), Is.EqualTo(allocation.TotalUnits));
            Assert.That(payload.GetProperty("space").GetProperty("unit").GetString(), Is.EqualTo("block"));
            Assert.That(
                payload.GetProperty("space").GetProperty("used").GetString(),
                Is.EqualTo(DiskFileSystemSupport.FormatUnitCount(allocation.UsedUnits, ProdosLayout.BlockSize, "block")));
        });
    }

    /// <summary>A format-1 2IMG report includes the stored header, including an absent comment.</summary>
    [Test]
    public void FsInfo_TwoImg_PrintsTheFullHeader()
    {
        var image = ProdosFixture.CreateBlank(ProdosLayout.StandardFloppyBlocks, "BLANK").Image.ToArray();
        const uint flags = 0x800001FEu;
        var rich = WrapTwoImg(image, flags, "note", [9, 8, 7, 6]);
        var plain = WrapTwoImg(image, 0, string.Empty, []);
        var richPath = this.Write(rich, "rich.2mg");
        var plainPath = this.Write(plain, "plain.2img");

        var richResult = this.fsInfo.Execute(this.context, ["--image", richPath]);
        var richText = this.output.ToString();
        this.ClearOutput();
        var jsonResult = this.fsInfo.Execute(this.context, ["--image", richPath, "--json"]);
        using var document = JsonDocument.Parse(this.output.ToString());
        this.ClearOutput();
        var plainResult = this.fsInfo.Execute(this.context, ["--image", plainPath]);
        var plainText = this.output.ToString();
        var header = document.RootElement.GetProperty("payload").GetProperty("container").GetProperty("twoImg");

        Assert.Multiple(() =>
        {
            Assert.That(richResult.Success, Is.True, richResult.Message);
            Assert.That(jsonResult.Success, Is.True, jsonResult.Message);
            Assert.That(plainResult.Success, Is.True, plainResult.Message);
            Assert.That(header.GetProperty("creator").GetString(), Is.EqualTo("BMSL"));
            Assert.That(header.GetProperty("version").GetInt32(), Is.EqualTo(1));
            Assert.That(header.GetProperty("format").GetInt32(), Is.EqualTo(1));
            Assert.That(header.GetProperty("formatName").GetString(), Is.EqualTo("ProDOS order"));
            Assert.That(header.GetProperty("flags").GetUInt32(), Is.EqualTo(flags));
            Assert.That(header.GetProperty("locked").GetBoolean(), Is.True);
            Assert.That(header.GetProperty("dosVolume").GetInt32(), Is.EqualTo(254));
            Assert.That(header.GetProperty("blockCount").GetInt32(), Is.EqualTo(ProdosLayout.StandardFloppyBlocks));
            Assert.That(header.GetProperty("dataOffset").GetInt32(), Is.EqualTo(72));
            Assert.That(header.GetProperty("dataLength").GetInt32(), Is.EqualTo(image.Length));
            Assert.That(header.GetProperty("commentPresent").GetBoolean(), Is.True);
            Assert.That(header.GetProperty("commentLength").GetInt32(), Is.EqualTo(4));
            Assert.That(header.GetProperty("commentOffset").GetInt32(), Is.EqualTo(64));
            Assert.That(header.GetProperty("creatorDataPresent").GetBoolean(), Is.True);
            Assert.That(header.GetProperty("creatorDataLength").GetInt32(), Is.EqualTo(4));
            Assert.That(plainText, Does.Contain("Container: 2IMG"));
            Assert.That(plainText, Does.Contain("Version: 1"));
            Assert.That(plainText, Does.Contain("Format: 1 (ProDOS order)"));
            Assert.That(plainText, Does.Contain("Locked: no"));
            Assert.That(plainText, Does.Contain("Block count: 280"));
            Assert.That(plainText, Does.Contain("Comment: absent"));
            Assert.That(plainText, Does.Contain("Creator-data: absent"));
            Assert.That(plainText, Does.Not.Contain("DOS volume:"));
            Assert.That(richText, Does.Contain("Creator: BMSL"));
            Assert.That(richText, Does.Contain("Flags: 0x800001FE"));
            Assert.That(richText, Does.Contain("Locked: yes"));
            Assert.That(richText, Does.Contain("DOS volume: 254"));
            Assert.That(richText, Does.Contain("Comment: present, 4 bytes at offset 64"));
            Assert.That(richText, Does.Contain("Creator-data: present, 4 bytes at offset 68"));
        });
    }

    /// <summary>A mounted 2IMG image reports the header retained by the open result.</summary>
    [Test]
    public void FsInfo_MountedTwoImg_UsesTheRetainedHeader()
    {
        var image = ProdosFixture.CreateBlank(ProdosLayout.StandardFloppyBlocks, "BLANK").Image.ToArray();
        var path = this.Write(this.WrapTwoImg(image, 0, string.Empty, []), "mounted.2mg");
        var counting = new CountingDiskImageFactory();
        this.context.AttachDiskImageFactory(counting);
        var open = new DiskImageFactory().Open(path, forceReadOnly: true);
        this.context.MountedDisks.Track(6, 0, open);
        Assume.That(open.TwoImg, Is.Not.Null);

        var drive = this.fsInfo.Execute(this.context, ["6:1"]);
        var driveText = this.output.ToString();
        this.ClearOutput();
        var again = this.fsInfo.Execute(this.context, ["--image", path]);

        Assert.Multiple(() =>
        {
            Assert.That(drive.Success, Is.True, drive.Message);
            Assert.That(driveText, Does.Contain("Container: 2IMG"));
            Assert.That(driveText, Does.Contain("Creator: BMSL"));
            Assert.That(driveText, Does.Contain("Version: 1"));
            Assert.That(again.Success, Is.True, again.Message);
            Assert.That(this.output.ToString(), Does.Contain("Creator: BMSL"));
            Assert.That(counting.OpenCount, Is.EqualTo(0));
        });
    }

    /// <summary>DiskCopy 4.2 <c>fsinfo</c> prints the header fields from the open image.</summary>
    [Test]
    public void FsInfo_DiskCopy_PrintsTheHeader()
    {
        var payload = this.PascalVolume().Image.ToArray();
        var file = DiskCopy42Image.Compose(payload, "PASCAL");
        var path = this.Write(file, "pascal.dc42");
        var before = File.ReadAllBytes(path);
        uint dataChecksum;
        using (var open = (ImageBlockResult)new DiskImageFactory().Open(path, forceReadOnly: true))
        {
            var media = (DiskCopy42Image)open.Media;
            dataChecksum = media.DataChecksum;
            Assume.That(dataChecksum, Is.EqualTo(DiskCopy42Image.Checksum(payload)));
            Assume.That(media.Magic, Is.EqualTo((ushort)0x0100));
        }

        var result = this.fsInfo.Execute(this.context, ["--image", path]);
        var text = this.output.ToString();
        this.ClearOutput();
        var json = this.fsInfo.Execute(this.context, ["--image", path, "--json"]);
        using var document = JsonDocument.Parse(this.output.ToString());
        var header = document.RootElement.GetProperty("payload").GetProperty("container").GetProperty("diskCopy");

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(json.Success, Is.True, json.Message);
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
            Assert.That(text, Does.Contain("Container: DiskCopy 4.2"));
            Assert.That(text, Does.Contain("Name: PASCAL"));
            Assert.That(text, Does.Contain("Data size: " + payload.Length.ToString(CultureInfo.InvariantCulture)));
            Assert.That(text, Does.Contain("Tag size: 0"));
            Assert.That(text, Does.Contain("Data checksum: 0x" + dataChecksum.ToString("X8", CultureInfo.InvariantCulture)));
            Assert.That(text, Does.Contain("Tag checksum: 0x00000000"));
            Assert.That(text, Does.Contain("Encoding: 1 (800K GCR)"));
            Assert.That(text, Does.Contain("Format byte: 0x24"));
            Assert.That(text, Does.Contain("Magic: 0x0100"));
            Assert.That(header.GetProperty("name").GetString(), Is.EqualTo("PASCAL"));
            Assert.That(header.GetProperty("dataSize").GetInt64(), Is.EqualTo(payload.Length));
            Assert.That(header.GetProperty("tagSize").GetInt32(), Is.EqualTo(0));
            Assert.That(header.GetProperty("dataChecksum").GetUInt32(), Is.EqualTo(dataChecksum));
            Assert.That(header.GetProperty("tagChecksum").GetUInt32(), Is.EqualTo(0u));
            Assert.That(header.GetProperty("encoding").GetInt32(), Is.EqualTo(1));
            Assert.That(header.GetProperty("formatByte").GetInt32(), Is.EqualTo(0x24));
            Assert.That(header.GetProperty("magic").GetInt32(), Is.EqualTo(0x0100));
        });
    }

    /// <summary>Pascal <c>fsinfo</c> reports the volume name, header file count, and block space.</summary>
    [Test]
    public void FsInfo_PascalImage_ReportsNameFileCountAndBlockSpace()
    {
        var fixture = this.PascalVolume();
        var allocation = new PascalFileSystem(
            this.logger,
            new MemoryBlockReader(fixture.Image, 8, PascalLayout.BlockSize)).Allocation;
        var path = this.Write(fixture.Image, "pascal-info.hdv");

        var result = this.fsInfo.Execute(this.context, ["--image", path]);
        var text = this.output.ToString();
        this.ClearOutput();
        var json = this.fsInfo.Execute(this.context, ["--image", path, "--json"]);
        using var document = JsonDocument.Parse(this.output.ToString());
        var payload = document.RootElement.GetProperty("payload");

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(json.Success, Is.True, json.Message);
            Assert.That(text, Does.Contain("File system: Pascal"));
            Assert.That(text, Does.Contain("Volume: PASCAL"));
            Assert.That(text, Does.Contain("Files: 1"));
            Assert.That(text, Does.Not.Contain("Created:"));
            Assert.That(text, Does.Contain("Used: " + DiskFileSystemSupport.FormatUnitCount(allocation.UsedUnits, PascalLayout.BlockSize, "block")));
            Assert.That(text, Does.Contain("Free: " + DiskFileSystemSupport.FormatUnitCount(allocation.FreeUnits, PascalLayout.BlockSize, "block")));
            Assert.That(text, Does.Contain("Total: " + DiskFileSystemSupport.FormatUnitCount(allocation.TotalUnits, PascalLayout.BlockSize, "block")));
            Assert.That(payload.GetProperty("recognized").GetBoolean(), Is.True);
            Assert.That(payload.GetProperty("fileCount").GetInt32(), Is.EqualTo(1));
            Assert.That(payload.GetProperty("space").GetProperty("unit").GetString(), Is.EqualTo("block"));
            Assert.That(payload.GetProperty("space").GetProperty("totalUnits").GetInt32(), Is.EqualTo(allocation.TotalUnits));
            Assert.That(payload.TryGetProperty("created", out _), Is.False);
        });
    }

    /// <summary>A mounted drive and <c>--image</c> of that path both use the tracked open, not a second <c>Open</c>.</summary>
    [Test]
    public void FsInfo_MountedPath_DoesNotOpenTheFileAgain()
    {
        var path = this.Write(this.DosVolume().Image, "tracked.do");
        var counting = new CountingDiskImageFactory();
        this.context.AttachDiskImageFactory(counting);
        var open = new DiskImageFactory().Open(path, forceReadOnly: true);
        this.context.MountedDisks.Track(6, 0, open);
        Assume.That(counting.OpenCount, Is.EqualTo(0));

        var drive = this.fsInfo.Execute(this.context, ["6:1"]);
        var driveText = this.output.ToString();
        this.ClearOutput();
        var image = this.fsInfo.Execute(this.context, ["--image", path]);

        Assert.Multiple(() =>
        {
            Assert.That(drive.Success, Is.True, drive.Message);
            Assert.That(driveText, Does.Contain("Source: drive"));
            Assert.That(driveText, Does.Contain("File system: DOS 3.3"));
            Assert.That(image.Success, Is.True, image.Message);
            Assert.That(this.output.ToString(), Does.Contain("Source: image"));
            Assert.That(counting.OpenCount, Is.EqualTo(0));
        });
    }

    /// <summary>A blank block image is reported as unrecognized, and cat refuses it.</summary>
    [Test]
    public void UnrecognizedImage_FsInfoReportsProbes_CatFails()
    {
        var path = this.Write(new byte[8 * 512], "blank.hdv");
        var textResult = this.fsInfo.Execute(this.context, ["--image", path]);
        var text = this.output.ToString();
        this.ClearOutput();
        var info = this.fsInfo.Execute(this.context, ["--image", path, "--json"]);
        using var document = JsonDocument.Parse(this.output.ToString());
        var payload = document.RootElement.GetProperty("payload");
        Assume.That(payload.GetProperty("recognized").GetBoolean(), Is.False);
        this.ClearOutput();
        var listed = this.catalog.Execute(this.context, ["--image", path]);

        Assert.Multiple(() =>
        {
            Assert.That(textResult.Success, Is.True, textResult.Message);
            Assert.That(text, Does.Contain("File system: unrecognized"));
            Assert.That(text, Does.Contain("Container: HDV"));
            Assert.That(text, Does.Contain("Probes:"));
            Assert.That(text, Does.Not.Contain("Used:"));
            Assert.That(text, Does.Not.Contain("Free:"));
            Assert.That(info.Success, Is.True, info.Message);
            Assert.That(document.RootElement.GetProperty("schema").GetString(), Is.EqualTo("emudbg/v1"));
            Assert.That(payload.GetProperty("probes").GetArrayLength(), Is.EqualTo(3));
            Assert.That(payload.TryGetProperty("space", out _), Is.False);
            Assert.That(listed.Success, Is.False);
            Assert.That(listed.Message, Is.EqualTo("No DOS 3.3, ProDOS, or Pascal volume was recognized."));
        });
    }

    /// <summary>
    /// <c>disk cat</c> and <c>disk read</c> keep probe reasons behind <c>--verbose</c>.
    /// </summary>
    [Test]
    public void UnrecognizedImage_VerboseListsProbeReasons_ForCatAndRead()
    {
        var fixture = ProdosFixture.CreateBlank(blockCount: 1600, volumeName: "BLANK");
        var image = fixture.Image.ToArray();
        int totalBlocksOffset = (ProdosLayout.VolumeKeyBlock * ProdosLayout.BlockSize)
            + ProdosLayout.Directory.FirstEntryOffset
            + ProdosLayout.VolumeHeader.TotalBlocksOffset;
        image[totalBlocksOffset] = 0xEA;
        image[totalBlocksOffset + 1] = 0xEA;
        var path = this.Write(image, "oversize.hdv");
        const string summary = "No DOS 3.3, ProDOS, or Pascal volume was recognized.";
        const string oversized = "Prodos rejected (Block 2 volume header total_blocks 60138 exceeds media size 1600.).";
        var disk = new DiskCommand();

        var cat = disk.Execute(this.context, ["cat", "--image", path]);
        var readResult = disk.Execute(this.context, ["read", "--image", path, "HELLO"]);
        var catVerbose = disk.Execute(this.context, ["catalog", "--verbose", "--image", path]);
        var readVerbose = disk.Execute(this.context, ["read", "--image", path, "HELLO", "--Verbose"]);
        var infoVerbose = this.fsInfo.Execute(this.context, ["--image", path, "--verbose"]);

        Assert.Multiple(() =>
        {
            Assert.That(cat.Success, Is.False);
            Assert.That(cat.Message, Is.EqualTo(summary));
            Assert.That(readResult.Success, Is.False);
            Assert.That(readResult.Message, Is.EqualTo(summary));
            Assert.That(catVerbose.Success, Is.False);
            Assert.That(catVerbose.Message, Does.Contain(summary));
            Assert.That(catVerbose.Message, Does.Contain(oversized));
            Assert.That(catVerbose.Message, Does.Contain("Dos33 rejected"));
            Assert.That(catVerbose.Message, Does.Contain("Pascal rejected"));
            Assert.That(readVerbose.Message, Is.EqualTo(catVerbose.Message));
            Assert.That(infoVerbose.Success, Is.False);
            Assert.That(infoVerbose.Message, Does.Contain("disk fsinfo accepts only"));
            Assert.That(this.catalog.Usage, Does.Contain("--verbose"));
            Assert.That(this.read.Usage, Does.Contain("--verbose"));
            Assert.That(this.catalog.Options.Select(option => option.Name), Does.Contain("--verbose"));
            Assert.That(this.read.Options.Select(option => option.Name), Does.Contain("--verbose"));
        });
    }

    /// <summary>Catalog text and JSON escape inverse and flashing DOS names.</summary>
    [Test]
    public void Cat_DosImage_EscapesInverseAndFlashingNames()
    {
        var fixture = this.DosVolume();
        var path = this.Write(fixture.Image, "names.do");
        var direct = new Dos33FileSystem(fixture.CreateSectorReader(), this.logger).ListDirectory(null);
        var fancy = direct.Entries.Single(entry => entry.Name == "ABC");
        Assume.That(direct.Succeeded, Is.True);
        Assume.That(fancy.DisplayName, Is.EqualTo("\\i{A}\\f{B}C"));
        Assume.That(fancy.IsLocked, Is.True);

        var text = this.catalog.Execute(this.context, ["--image", path]);
        var textOutput = this.output.ToString();
        this.ClearOutput();
        var json = this.catalog.Execute(this.context, ["--image", path, "--json"]);
        using var document = JsonDocument.Parse(this.output.ToString());
        var entries = document.RootElement.GetProperty("payload").GetProperty("entries");
        var match = entries.EnumerateArray().Single(entry => entry.GetProperty("name").GetString() == "ABC");

        Assert.Multiple(() =>
        {
            Assert.That(text.Success, Is.True, text.Message);
            Assert.That(textOutput, Does.Contain("\\i{A}\\f{B}C"));
            Assert.That(textOutput, Does.Contain("NOTE"));
            Assert.That(textOutput, Does.Not.Contain("emudbg/v1"));
            Assert.That(json.Success, Is.True, json.Message);
            Assert.That(document.RootElement.GetProperty("schema").GetString(), Is.EqualTo("emudbg/v1"));
            Assert.That(match.GetProperty("displayName").GetString(), Is.EqualTo("\\i{A}\\f{B}C"));
            Assert.That(match.GetProperty("locked").GetBoolean(), Is.True);
            Assert.That(entries.GetArrayLength(), Is.EqualTo(3));
        });
    }

    /// <summary><c>disk catalog</c> and <c>disk cat</c> run the same handler.</summary>
    [Test]
    public void CatalogAlias_MatchesCat()
    {
        var path = this.Write(this.DosVolume().Image, "alias.do");
        var parent = new DiskCommand();
        var cat = parent.Execute(this.context, ["cat", "--image", path]);
        var catOutput = this.output.ToString();
        this.ClearOutput();
        var catalogResult = parent.Execute(this.context, ["catalog", "--image", path]);

        Assert.Multiple(() =>
        {
            Assert.That(cat.Success, Is.True, cat.Message);
            Assert.That(catalogResult.Success, Is.True, catalogResult.Message);
            Assert.That(this.output.ToString(), Is.EqualTo(catOutput));
            Assert.That(this.catalog.Aliases, Does.Contain("disk-catalog"));
            Assert.That(this.catalog.Aliases, Does.Contain("diskcatalog"));
        });
    }

    /// <summary>A ProDOS subdirectory path lists that directory and not the volume root.</summary>
    [Test]
    public void Cat_ProdosSubdirectory_ListsThatDirectory()
    {
        var path = this.Write(this.ProdosVolume().Image, "tree.hdv");
        var root = this.catalog.Execute(this.context, ["--image", path]);
        var rootOutput = this.output.ToString();
        this.ClearOutput();
        var sub = this.catalog.Execute(this.context, ["--image", path, "SUB", "--json"]);
        using var document = JsonDocument.Parse(this.output.ToString());
        var names = document.RootElement.GetProperty("payload").GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("name").GetString()).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(root.Success, Is.True, root.Message);
            Assert.That(rootOutput, Does.Contain("SUB"));
            Assert.That(rootOutput, Does.Not.Contain("NOTE"));
            Assert.That(sub.Success, Is.True, sub.Message);
            Assert.That(names, Is.EqualTo(new[] { "NOTE" }));
            Assert.That(document.RootElement.GetProperty("payload").GetProperty("path").GetString(), Is.EqualTo("SUB"));
        });
    }

    /// <summary>Pascal catalog text names the file.</summary>
    [Test]
    public void Cat_PascalImage_ListsTheFile()
    {
        var path = this.Write(this.PascalVolume().Image, "files.hdv");
        var result = this.catalog.Execute(this.context, ["--image", path]);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.Message);
            Assert.That(this.output.ToString(), Does.Contain("NOTE.TEXT"));
            Assert.That(this.output.ToString(), Does.Contain("Pascal volume PASCAL"));
            Assert.That(this.output.ToString(), Does.Contain("BLOCKS FREE: 1     BLOCKS USED: 7     TOTAL BLOCKS: 8"));
        });
    }

    /// <summary>
    /// A ProDOS catalog uses named types, dates, aux type, and bitmap totals.
    /// </summary>
    [Test]
    public void Cat_ProdosImage_PrintsCatalogColumnsAndBitmapFooter()
    {
        var builder = new ProdosImageBuilder(ProdosLayout.StandardFloppyBlocks, "SAMPLE");
        var february = ProdosTimestamp.Encode(18, 2, 13, 9, 9);
        var december = ProdosTimestamp.Encode(23, 12, 30, 2, 43);
        builder.AddSeedling("VIEW.README", ProdosFileType.Applesoft, 0x0801, new byte[512], false);
        builder.SetDates(february, february);
        builder.AddSeedling("BITSY.BOOT", ProdosFileType.Sys, 0, new byte[365], false);
        builder.SetDates(february, february);
        builder.AddSeedling("BASIC.SYSTEM", ProdosFileType.Sys, 0, new byte[21], false);
        builder.SetDates(december, december);
        builder.AddSeedling("CD.EXT", ProdosFileType.Text, 0, new byte[10], false);
        builder.SetFileType(0xF1);
        builder.SetDates(february, february);
        builder.AddSeedling("FASTDSK", ProdosFileType.Binary, 0x8E00, new byte[19], false);
        builder.SetDates(february, february);
        builder.AddSeedling("NODATE", ProdosFileType.Text, 0, new byte[] { 1 }, false);
        builder.AddSeedling("LOCKED", ProdosFileType.Binary, 0, new byte[] { 1 }, true);
        foreach (var named in new (byte Type, string Name)[]
        {
            (0x01, "BAD"),
            (0x19, "ADB"),
            (0x1A, "AWP"),
            (0x1B, "ASP"),
            (0xB3, "S16"),
            (0xEF, "PAS"),
            (0xF0, "CMD"),
            (0xFA, "INT"),
            (0xFB, "IVR"),
            (0xFD, "VAR"),
            (0xFE, "REL"),
        })
        {
            builder.AddSeedling(named.Name, ProdosFileType.Text, 0, new byte[] { 1 }, false);
            builder.SetFileType(named.Type);
        }

        var fixture = builder.Build();
        var path = this.Write(fixture.Image, "catalog.hdv");
        var text = this.catalog.Execute(this.context, ["--image", path]);
        var textOutput = this.output.ToString();
        this.ClearOutput();
        var json = this.catalog.Execute(this.context, ["--image", path, "--json"]);
        using var document = JsonDocument.Parse(this.output.ToString());
        var payload = document.RootElement.GetProperty("payload");
        var readme = payload.GetProperty("entries").EnumerateArray().Single(entry => entry.GetProperty("name").GetString() == "VIEW.README");
        var nodate = payload.GetProperty("entries").EnumerateArray().Single(entry => entry.GetProperty("name").GetString() == "NODATE");
        var custom = payload.GetProperty("entries").EnumerateArray().Single(entry => entry.GetProperty("name").GetString() == "CD.EXT");
        var free = 0;
        var bitmapAt = ProdosLayout.BitmapPointer(fixture.BlockCount) * ProdosLayout.BlockSize;
        var bitmap = fixture.Image.Span.Slice(bitmapAt, ProdosLayout.BitmapBlockCount(fixture.BlockCount) * ProdosLayout.BlockSize);
        for (var block = 0; block < fixture.BlockCount; block++)
        {
            if (ProdosLayout.IsBlockFree(bitmap, block))
            {
                free++;
            }
        }

        var footer = string.Format(
            CultureInfo.InvariantCulture,
            "BLOCKS FREE: {0}     BLOCKS USED: {1}     TOTAL BLOCKS: {2}",
            free,
            fixture.BlockCount - free,
            fixture.BlockCount);
        Assert.Multiple(() =>
        {
            Assert.That(text.Success, Is.True, text.Message);
            Assert.That(textOutput, Does.Contain("IMAGE " + path));
            Assert.That(textOutput, Does.Contain("/SAMPLE"));
            Assert.That(textOutput, Does.Contain(" NAME            TYPE  BLKS  MODIFIED         CREATED          ENDFILE SUBTYPE"));
            Assert.That(textOutput, Does.Contain(" VIEW.README     BAS      1  13-FEB-18  9:09  13-FEB-18  9:09      512 A=$0801"));
            Assert.That(textOutput, Does.Contain(" BITSY.BOOT      SYS      1  13-FEB-18  9:09  13-FEB-18  9:09      365"));
            Assert.That(textOutput, Does.Contain(" BASIC.SYSTEM    SYS      1  30-DEC-23  2:43  30-DEC-23  2:43       21"));
            Assert.That(textOutput, Does.Contain(" CD.EXT          $F1      1  13-FEB-18  9:09  13-FEB-18  9:09       10"));
            Assert.That(textOutput, Does.Contain(" FASTDSK         BIN      1  13-FEB-18  9:09  13-FEB-18  9:09       19 A=$8E00"));
            Assert.That(textOutput, Does.Contain(" NODATE          TXT      1  <NO DATE>        <NO DATE>              1"));
            Assert.That(textOutput, Does.Contain("*LOCKED          BIN      1  <NO DATE>        <NO DATE>              1"));
            Assert.That(textOutput, Does.Contain(" BAD             BAD      1  <NO DATE>        <NO DATE>              1"));
            Assert.That(textOutput, Does.Contain(" ADB             ADB      1"));
            Assert.That(textOutput, Does.Contain(" AWP             AWP      1"));
            Assert.That(textOutput, Does.Contain(" ASP             ASP      1"));
            Assert.That(textOutput, Does.Contain(" S16             S16      1"));
            Assert.That(textOutput, Does.Contain(" PAS             PAS      1"));
            Assert.That(textOutput, Does.Contain(" CMD             CMD      1"));
            Assert.That(textOutput, Does.Contain(" INT             INT      1"));
            Assert.That(textOutput, Does.Contain(" IVR             IVR      1"));
            Assert.That(textOutput, Does.Contain(" VAR             VAR      1"));
            Assert.That(textOutput, Does.Contain(" REL             REL      1"));
            Assert.That(textOutput, Does.Not.Contain("A=$0000"));
            Assert.That(textOutput, Does.Contain(footer));
            Assert.That(textOutput.TrimEnd(), Does.EndWith(footer));
            Assert.That(json.Success, Is.True, json.Message);
            Assert.That(readme.GetProperty("fileType").GetString(), Is.EqualTo("BAS"));
            Assert.That(readme.GetProperty("auxType").GetInt32(), Is.EqualTo(0x0801));
            Assert.That(readme.GetProperty("eofBytes").GetInt32(), Is.EqualTo(512));
            Assert.That(readme.GetProperty("allocatedUnits").GetInt32(), Is.EqualTo(1));
            Assert.That(readme.GetProperty("created").GetProperty("year").GetInt32(), Is.EqualTo(2018));
            Assert.That(readme.GetProperty("created").GetProperty("month").GetInt32(), Is.EqualTo(2));
            Assert.That(readme.GetProperty("created").GetProperty("day").GetInt32(), Is.EqualTo(13));
            Assert.That(readme.GetProperty("created").GetProperty("hour").GetInt32(), Is.EqualTo(9));
            Assert.That(readme.GetProperty("created").GetProperty("minute").GetInt32(), Is.EqualTo(9));
            Assert.That(readme.GetProperty("modified").GetProperty("year").GetInt32(), Is.EqualTo(2018));
            Assert.That(nodate.GetProperty("created").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(nodate.GetProperty("modified").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(custom.GetProperty("fileType").GetString(), Is.EqualTo("$F1"));
            Assert.That(payload.GetProperty("freeUnits").GetInt32(), Is.EqualTo(free));
            Assert.That(payload.GetProperty("usedUnits").GetInt32(), Is.EqualTo(fixture.BlockCount - free));
            Assert.That(payload.GetProperty("totalUnits").GetInt32(), Is.EqualTo(fixture.BlockCount));
            Assert.That(payload.GetProperty("unit").GetString(), Is.EqualTo("block"));
        });
    }

    /// <summary>A DOS 3.3 catalog keeps type letters and takes its footer from the VTOC bitmap.</summary>
    [Test]
    public void Cat_DosImage_PrintsTypeLettersAndSectorFooter()
    {
        var builder = new Dos33ImageBuilder(35, 254);
        builder.AddFile("NOTE", Dos33FileType.Text, false, false, new byte[]?[] { new byte[] { 0xC8 } });
        builder.AddFile("CODE", Dos33FileType.Binary, true, false, new byte[]?[] { new byte[] { 0x00, 0x08, 0x01, 0x00, 0x22 } });
        var fixture = builder.Build();
        var path = this.Write(fixture.Image, "catalog.do");
        var text = this.catalog.Execute(this.context, ["--image", path]);
        var textOutput = this.output.ToString();
        this.ClearOutput();
        var json = this.catalog.Execute(this.context, ["--image", path, "--json"]);
        using var document = JsonDocument.Parse(this.output.ToString());
        var payload = document.RootElement.GetProperty("payload");
        var note = payload.GetProperty("entries").EnumerateArray().Single(entry => entry.GetProperty("name").GetString() == "NOTE");
        var vtocAt = ((Dos33Layout.VtocTrack * Dos33Layout.DefaultSectorsPerTrack) + Dos33Layout.VtocSector) * Dos33Layout.SectorSize;
        var vtoc = fixture.Image.Span.Slice(vtocAt, Dos33Layout.SectorSize);
        var total = fixture.TrackCount * Dos33Layout.DefaultSectorsPerTrack;
        var free = 0;
        for (var track = 0; track < fixture.TrackCount; track++)
        {
            for (var sector = 0; sector < Dos33Layout.DefaultSectorsPerTrack; sector++)
            {
                if (Dos33Layout.IsSectorFree(vtoc, track, sector))
                {
                    free++;
                }
            }
        }

        var footer = string.Format(
            CultureInfo.InvariantCulture,
            "SECTORS FREE: {0}     SECTORS USED: {1}     TOTAL SECTORS: {2}",
            free,
            total - free,
            total);
        Assert.Multiple(() =>
        {
            Assert.That(text.Success, Is.True, text.Message);
            Assert.That(textOutput, Does.Contain("DISK VOLUME 254"));
            Assert.That(textOutput, Does.Contain(" T "));
            Assert.That(textOutput, Does.Contain("NOTE"));
            Assert.That(textOutput, Does.Contain("*B "));
            Assert.That(textOutput, Does.Contain("CODE"));
            Assert.That(textOutput, Does.Not.Contain("MODIFIED"));
            Assert.That(textOutput, Does.Contain(footer));
            Assert.That(json.Success, Is.True, json.Message);
            Assert.That(note.GetProperty("fileType").GetString(), Is.EqualTo("T"));
            Assert.That(note.GetProperty("created").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(payload.GetProperty("freeUnits").GetInt32(), Is.EqualTo(free));
            Assert.That(payload.GetProperty("usedUnits").GetInt32(), Is.EqualTo(total - free));
            Assert.That(payload.GetProperty("totalUnits").GetInt32(), Is.EqualTo(total));
            Assert.That(payload.GetProperty("unit").GetString(), Is.EqualTo("sector"));
        });
    }

    /// <summary>A mounted-drive banner names the slot and drive.</summary>
    [Test]
    public void FormatCatalog_ProdosDrive_UsesSlotAndDrive()
    {
        var created = new DiskCatalogTimestamp(2018, 2, 13, 9, 9);
        var payload = new DiskCatalogPayload(
            "drive",
            "6:1",
            nameof(AppleFileSystemKind.Prodos),
            "PRODOS.2.4.3",
            "/",
            [
                new DiskCatalogEntryPayload(
                    "VIEW.README",
                    "VIEW.README",
                    "VIEW.README",
                    "BAS",
                    0xFC,
                    0x0801,
                    512,
                    1,
                    false,
                    false,
                    created,
                    created),
            ],
            123,
            157,
            280,
            "block");

        var text = DiskFileSystemSupport.FormatCatalog(payload);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("CATALOG DISK"));
            Assert.That(text, Does.Contain("SLOT 6  DRIVE 1"));
            Assert.That(text, Does.Contain("/PRODOS.2.4.3"));
            Assert.That(text, Does.Contain(" VIEW.README     BAS      1  13-FEB-18  9:09  13-FEB-18  9:09      512 A=$0801"));
            Assert.That(text, Does.Contain("BLOCKS FREE: 123     BLOCKS USED: 157     TOTAL BLOCKS: 280"));
        });
    }

    /// <summary><c>disk read</c> prints text, and raw versus logical bytes differ for a DOS binary.</summary>
    [Test]
    public void Read_DosImage_PrintsTextAndSeparatesRawFromLogical()
    {
        var fixture = this.DosVolume();
        var path = this.Write(fixture.Image, "read.do");
        var code = fixture.Entries.Single(entry => entry.Name == "CODE");
        Assume.That(code.RawBytes.Length, Is.GreaterThan(code.LogicalBytes.Length));
        Assume.That(code.LogicalBytes.ToArray(), Is.EqualTo(new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55 }));

        var text = this.read.Execute(this.context, ["--image", path, "NOTE"]);
        var textOutput = this.output.ToString();
        this.ClearOutput();
        var logical = this.read.Execute(this.context, ["--image", path, "CODE", "--json"]);
        using var logicalJson = JsonDocument.Parse(this.output.ToString());
        this.ClearOutput();
        var raw = this.read.Execute(this.context, ["--image", path, "CODE", "--raw", "--hex", "--json"]);
        using var rawJson = JsonDocument.Parse(this.output.ToString());

        Assert.Multiple(() =>
        {
            Assert.That(text.Success, Is.True, text.Message);
            Assert.That(textOutput, Does.Contain("HI\n"));
            Assert.That(textOutput, Does.Contain("logical"));
            Assert.That(logical.Success, Is.True, logical.Message);
            Assert.That(logicalJson.RootElement.GetProperty("schema").GetString(), Is.EqualTo("emudbg/v1"));
            Assert.That(logicalJson.RootElement.GetProperty("payload").GetProperty("view").GetString(), Is.EqualTo("logical"));
            Assert.That(logicalJson.RootElement.GetProperty("payload").GetProperty("data").GetString(), Is.EqualTo(Convert.ToHexStringLower(code.LogicalBytes.Span)));
            Assert.That(raw.Success, Is.True, raw.Message);
            Assert.That(rawJson.RootElement.GetProperty("payload").GetProperty("view").GetString(), Is.EqualTo("raw"));
            Assert.That(rawJson.RootElement.GetProperty("payload").GetProperty("presentation").GetString(), Is.EqualTo("hex"));
            Assert.That(rawJson.RootElement.GetProperty("payload").GetProperty("data").GetString(), Is.EqualTo(Convert.ToHexStringLower(code.RawBytes.Span)));
            Assert.That(rawJson.RootElement.GetProperty("payload").TryGetProperty("text", out _), Is.False);
        });
    }

    /// <summary>
    /// Logical DOS 3.3 text stops at the first <c>$00</c> for text, hex, JSON, and <c>--to</c>.
    /// <c>--raw</c> keeps the last-sector padding, and a sector with no <c>$00</c> stays whole.
    /// </summary>
    [Test]
    public void Read_DosText_StopsAtFirstZero()
    {
        var builder = new Dos33ImageBuilder(35, 254);
        builder.AddFile(
            "NOTE",
            Dos33FileType.Text,
            false,
            false,
            new byte[]?[] { new byte[] { 0xC8, 0xC9, 0x8D, 0x00, 0xD4, 0xC8, 0xC5, 0xD2, 0xC5 } });
        var full = new byte[Dos33Layout.SectorSize];
        Array.Fill(full, (byte)0xC1);
        builder.AddFile("FULL", Dos33FileType.Text, false, false, new byte[]?[] { full });
        var path = this.Write(builder.Build().Image, "text.do");
        var presented = new byte[] { 0xC8, 0xC9, 0x8D };

        var printed = this.read.Execute(this.context, ["--image", path, "NOTE"]);
        var printedOutput = this.output.ToString();
        this.ClearOutput();
        var hex = this.read.Execute(this.context, ["--image", path, "NOTE", "--hex"]);
        var hexOutput = this.output.ToString();
        this.ClearOutput();
        var json = this.read.Execute(this.context, ["--image", path, "NOTE", "--json", "--to", "note.bin"]);
        using var document = JsonDocument.Parse(this.output.ToString());
        var exported = File.ReadAllBytes(Path.Join(this.exportRoot, "note.bin"));
        this.ClearOutput();
        var raw = this.read.Execute(this.context, ["--image", path, "NOTE", "--raw", "--json", "--to", "note.raw"]);
        using var rawDocument = JsonDocument.Parse(this.output.ToString());
        var rawExported = File.ReadAllBytes(Path.Join(this.exportRoot, "note.raw"));
        this.ClearOutput();
        var fullRead = this.read.Execute(this.context, ["--image", path, "FULL", "--json"]);
        using var fullDocument = JsonDocument.Parse(this.output.ToString());
        var payload = document.RootElement.GetProperty("payload");
        var rawPayload = rawDocument.RootElement.GetProperty("payload");
        var fullPayload = fullDocument.RootElement.GetProperty("payload");

        Assert.Multiple(() =>
        {
            Assert.That(printed.Success, Is.True, printed.Message);
            Assert.That(printedOutput, Does.Contain("HI\n"));
            Assert.That(printedOutput, Does.Contain("logical 3 bytes"));
            Assert.That(printedOutput, Does.Not.Contain("\\x00"));
            Assert.That(printedOutput, Does.Not.Contain("THERE"));
            Assert.That(hex.Success, Is.True, hex.Message);
            Assert.That(hexOutput, Does.Contain("0000: C8 C9 8D\n"));
            Assert.That(hexOutput, Does.Not.Contain("0010:"));
            Assert.That(hexOutput, Does.Not.Contain("D4"));
            Assert.That(json.Success, Is.True, json.Message);
            Assert.That(payload.GetProperty("view").GetString(), Is.EqualTo("logical"));
            Assert.That(payload.GetProperty("length").GetInt32(), Is.EqualTo(presented.Length));
            Assert.That(payload.GetProperty("data").GetString(), Is.EqualTo(Convert.ToHexStringLower(presented)));
            Assert.That(payload.GetProperty("text").GetString(), Is.EqualTo("HI\n"));
            Assert.That(exported, Is.EqualTo(presented));
            Assert.That(raw.Success, Is.True, raw.Message);
            Assert.That(rawPayload.GetProperty("view").GetString(), Is.EqualTo("raw"));
            Assert.That(rawPayload.GetProperty("length").GetInt32(), Is.EqualTo(Dos33Layout.SectorSize));
            Assert.That(rawPayload.GetProperty("data").GetString(), Does.StartWith("c8c98d00d4c8c5d2c5"));
            Assert.That(rawExported, Has.Length.EqualTo(Dos33Layout.SectorSize));
            Assert.That(rawExported[3], Is.EqualTo(0));
            Assert.That(rawExported[^1], Is.EqualTo(0));
            Assert.That(fullRead.Success, Is.True, fullRead.Message);
            Assert.That(fullPayload.GetProperty("length").GetInt32(), Is.EqualTo(Dos33Layout.SectorSize));
            Assert.That(this.read.DetailedDescription, Does.Contain("first $00").And.Contain("last-sector padding"));
            Assert.That(this.read.Options.Single(option => option.Name == "--raw").Description, Does.Contain("padding"));
            Assert.That(this.read.Options.Single(option => option.Name == "--logical").Description, Does.Contain("$00"));
        });
    }

    /// <summary>
    /// Logical DOS binary, Applesoft, and Integer reads match the header length word.
    /// <c>--raw</c> keeps the header and the last-sector pad.
    /// </summary>
    [Test]
    public void Read_DosHeaderedFiles_MatchTheLengthWord()
    {
        var builder = new Dos33ImageBuilder(35, 254);
        builder.AddFile("BIN", Dos33FileType.Binary, false, false, new byte[]?[] { PaddedSector(new byte[] { 0x00, 0x08, 0x02, 0x00, 0x11, 0x22 }, 0xFF) });
        builder.AddFile("BAS", Dos33FileType.Applesoft, false, false, new byte[]?[] { PaddedSector(new byte[] { 0x03, 0x00, 0x01, 0x02, 0x03 }, 0xEE) });
        builder.AddFile("INT", Dos33FileType.Integer, false, false, new byte[]?[] { PaddedSector(new byte[] { 0x01, 0x00, 0x42 }, 0xDD) });
        var path = this.Write(builder.Build().Image, "headers.do");

        var binary = this.ReadFileBytes(path, "BIN", raw: false);
        var binaryRaw = this.ReadFileBytes(path, "BIN", raw: true);
        var basic = this.ReadFileBytes(path, "BAS", raw: false);
        var basicRaw = this.ReadFileBytes(path, "BAS", raw: true);
        var integer = this.ReadFileBytes(path, "INT", raw: false);
        var integerRaw = this.ReadFileBytes(path, "INT", raw: true);

        Assert.Multiple(() =>
        {
            Assert.That(binary, Is.EqualTo(new byte[] { 0x11, 0x22 }));
            Assert.That(binaryRaw, Has.Length.EqualTo(Dos33Layout.SectorSize));
            Assert.That(binaryRaw.AsSpan(0, 6).ToArray(), Is.EqualTo(new byte[] { 0x00, 0x08, 0x02, 0x00, 0x11, 0x22 }));
            Assert.That(binaryRaw[6], Is.EqualTo(0xFF));
            Assert.That(basic, Is.EqualTo(new byte[] { 0x01, 0x02, 0x03 }));
            Assert.That(basicRaw, Has.Length.EqualTo(Dos33Layout.SectorSize));
            Assert.That(basicRaw[0], Is.EqualTo(0x03));
            Assert.That(basicRaw[5], Is.EqualTo(0xEE));
            Assert.That(integer, Is.EqualTo(new byte[] { 0x42 }));
            Assert.That(integerRaw, Has.Length.EqualTo(Dos33Layout.SectorSize));
            Assert.That(integerRaw[0], Is.EqualTo(0x01));
            Assert.That(integerRaw[3], Is.EqualTo(0xDD));
        });
    }

    /// <summary>
    /// ProDOS and Pascal logical reads are the directory length, including zeros inside that length.
    /// </summary>
    [Test]
    public void Read_ProdosAndPascal_HonorDirectoryEof()
    {
        var prodosBuilder = new ProdosImageBuilder(ProdosLayout.StandardFloppyBlocks, "EOFVOL");
        var noteBytes = new byte[] { 0x48, 0x69, 0x00, 0x21 };
        prodosBuilder.AddSeedling("NOTE", ProdosFileType.Text, 0, noteBytes, false);
        var tail = new byte[6];
        tail[0] = 0x10;
        tail[5] = 0x20;
        prodosBuilder.AddSapling("SPARSE", ProdosFileType.Binary, 0, new byte[]?[] { null, tail }, false);
        var prodos = this.Write(prodosBuilder.Build().Image, "eof-pro.hdv");
        var pascalBuilder = new PascalImageBuilder(8, "EOFVOL");
        pascalBuilder.AddFile("NOTE.TEXT", PascalFileKind.Text, noteBytes);
        pascalBuilder.AddFile("CODE.CODE", PascalFileKind.Code, new byte[] { 0x01, 0x02, 0x03 });
        var pascal = this.Write(pascalBuilder.Build().Image, "eof-pas.hdv");

        var note = this.read.Execute(this.context, ["--image", prodos, "NOTE", "--json", "--to", "note.bin"]);
        using var noteJson = JsonDocument.Parse(this.output.ToString());
        var noteFile = File.ReadAllBytes(Path.Join(this.exportRoot, "note.bin"));
        this.ClearOutput();
        var sparse = this.ReadFileBytes(prodos, "SPARSE", raw: false);
        var pascalText = this.read.Execute(this.context, ["--image", pascal, "NOTE.TEXT", "--json"]);
        using var pascalTextJson = JsonDocument.Parse(this.output.ToString());
        this.ClearOutput();
        var pascalCode = this.ReadFileBytes(pascal, "CODE.CODE", raw: true);
        var notePayload = noteJson.RootElement.GetProperty("payload");
        var pascalPayload = pascalTextJson.RootElement.GetProperty("payload");

        Assert.Multiple(() =>
        {
            Assert.That(note.Success, Is.True, note.Message);
            Assert.That(notePayload.GetProperty("length").GetInt32(), Is.EqualTo(noteBytes.Length));
            Assert.That(notePayload.GetProperty("data").GetString(), Is.EqualTo(Convert.ToHexStringLower(noteBytes)));
            Assert.That(notePayload.GetProperty("text").GetString(), Is.EqualTo("Hi\\x00!"));
            Assert.That(noteFile, Is.EqualTo(noteBytes));
            Assert.That(sparse, Has.Length.EqualTo(ProdosLayout.BlockSize + tail.Length));
            Assert.That(sparse[0], Is.EqualTo(0));
            Assert.That(sparse[ProdosLayout.BlockSize - 1], Is.EqualTo(0));
            Assert.That(sparse[ProdosLayout.BlockSize], Is.EqualTo(0x10));
            Assert.That(sparse[^1], Is.EqualTo(0x20));
            Assert.That(pascalText.Success, Is.True, pascalText.Message);
            Assert.That(pascalPayload.GetProperty("length").GetInt32(), Is.EqualTo(noteBytes.Length));
            Assert.That(pascalPayload.GetProperty("data").GetString(), Is.EqualTo(Convert.ToHexStringLower(noteBytes)));
            Assert.That(pascalPayload.GetProperty("text").GetString(), Is.EqualTo("Hi\\x00!"));
            Assert.That(pascalCode, Is.EqualTo(new byte[] { 0x01, 0x02, 0x03 }));
        });
    }

    /// <summary>ProDOS and Pascal logical reads match the raw bytes.</summary>
    [Test]
    public void Read_ProdosAndPascal_LogicalMatchesRaw()
    {
        var prodos = this.Write(this.ProdosVolume().Image, "note.hdv");
        var pascal = this.Write(this.PascalVolume().Image, "note-p.hdv");
        var prodosRead = this.read.Execute(this.context, ["--image", prodos, "SUB/NOTE", "--json"]);
        using var prodosJson = JsonDocument.Parse(this.output.ToString());
        this.ClearOutput();
        var pascalRead = this.read.Execute(this.context, ["--image", pascal, "NOTE.TEXT", "--raw", "--json"]);
        using var pascalJson = JsonDocument.Parse(this.output.ToString());

        Assert.Multiple(() =>
        {
            Assert.That(prodosRead.Success, Is.True, prodosRead.Message);
            Assert.That(prodosJson.RootElement.GetProperty("payload").GetProperty("text").GetString(), Does.Contain("Hi"));
            Assert.That(pascalRead.Success, Is.True, pascalRead.Message);
            Assert.That(pascalJson.RootElement.GetProperty("payload").GetProperty("data").GetString(), Does.StartWith(Convert.ToHexStringLower("Hi"u8)));
            Assert.That(pascalJson.RootElement.GetProperty("payload").GetProperty("view").GetString(), Is.EqualTo("raw"));
        });
    }

    /// <summary><c>--to</c> writes inside the output root and refuses paths outside it.</summary>
    [Test]
    public void Read_To_StaysInsideTheOutputRoot()
    {
        var path = this.Write(this.DosVolume().Image, "export.do");
        var inside = this.read.Execute(this.context, ["--image", path, "CODE", "--logical", "--to", "nested/code.bin"]);
        var written = File.ReadAllBytes(Path.Join(this.exportRoot, "nested", "code.bin"));
        var outside = this.read.Execute(this.context, ["--image", path, "CODE", "--to", "../code.bin"]);
        var absolute = this.read.Execute(this.context, ["--image", path, "CODE", "--to", "/tmp/code.bin"]);
        var unconfigured = new DiskReadCommand(this.detector, DebugOutputRenderer.PlainText, this.logger, new DebugExportRoot(null));
        var missingRoot = unconfigured.Execute(this.context, ["--image", path, "CODE", "--to", "code.bin"]);

        Assert.Multiple(() =>
        {
            Assert.That(inside.Success, Is.True, inside.Message);
            Assert.That(written, Is.EqualTo(new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55 }));
            Assert.That(this.output.ToString(), Does.Contain("nested/code.bin"));
            Assert.That(outside.Success, Is.False);
            Assert.That(outside.Message, Does.Contain("outside"));
            Assert.That(File.Exists(Path.Join(this.tempRoot, "code.bin")), Is.False);
            Assert.That(absolute.Success, Is.False);
            Assert.That(absolute.Message, Does.Contain("relative"));
            Assert.That(missingRoot.Success, Is.False);
            Assert.That(missingRoot.Message, Does.Contain("output root"));
        });
    }

    /// <summary>A missing file is an error, and <c>disk ls</c> is not a command.</summary>
    [Test]
    public void Read_UnknownFile_AndDiskLs_Fail()
    {
        var path = this.Write(this.DosVolume().Image, "missing.do");
        var missing = this.read.Execute(this.context, ["--image", path, "NOPE"]);
        var both = this.read.Execute(this.context, ["--image", path, "NOTE", "--raw", "--logical"]);
        var ls = new DiskCommand().Execute(this.context, ["ls"]);
        var memory = new ReadCommand();

        Assert.Multiple(() =>
        {
            Assert.That(missing.Success, Is.False);
            Assert.That(missing.Message, Does.Contain("NOPE"));
            Assert.That(both.Success, Is.False);
            Assert.That(both.Message, Does.Contain("--raw"));
            Assert.That(ls.Success, Is.False);
            Assert.That(ls.Message, Does.Contain("Unknown"));
            Assert.That(ls.Message, Does.Not.Contain("disk-ls"));
            Assert.That(memory.Name, Is.EqualTo("read"));
            Assert.That(memory.Name, Is.Not.EqualTo(this.read.Name));
            Assert.That(this.read.Name, Is.EqualTo("disk-read"));
        });
    }

    /// <summary>A mounted drive can read the same file as <c>--image</c>.</summary>
    [Test]
    public void Read_MountedDrive_MatchesTheOfflineImage()
    {
        var imagePath = this.Write(this.DosVolume().Image, "slot.do");
        this.context.MountedDisks.Track(6, 0, new DiskImageFactory().Open(imagePath, forceReadOnly: true));
        var mounted = new DiskCommand().Execute(this.context, ["read", "6:1", "NOTE", "--json"]);
        using var mountedJson = JsonDocument.Parse(this.output.ToString());
        var mountedData = mountedJson.RootElement.GetProperty("payload").GetProperty("data").GetString();
        this.ClearOutput();
        var offline = this.read.Execute(this.context, ["--image", imagePath, "NOTE", "--json"]);
        using var offlineJson = JsonDocument.Parse(this.output.ToString());

        Assert.Multiple(() =>
        {
            Assert.That(mounted.Success, Is.True, mounted.Message);
            Assert.That(offline.Success, Is.True, offline.Message);
            Assert.That(mountedJson.RootElement.GetProperty("payload").GetProperty("source").GetString(), Is.EqualTo("drive"));
            Assert.That(offlineJson.RootElement.GetProperty("payload").GetProperty("data").GetString(), Is.EqualTo(mountedData));
        });
    }

    /// <summary>A mounted nibble image is not a catalog, and the drive file stays open.</summary>
    [Test]
    public void Cat_MountedNib_LeavesTheDriveReadable()
    {
        var path = Path.Join(this.tempRoot, "blank.nib");
        File.WriteAllBytes(path, new byte[35 * GcrEncoder.StandardTrackLength]);
        var open = new DiskImageFactory().Open(path, forceReadOnly: true);
        Assume.That(open, Is.InstanceOf<Image525Result>());
        this.context.MountedDisks.Track(6, 0, open);
        var result = this.catalog.Execute(this.context, ["6:1"]);
        var track = new byte[((Image525Result)open).Media.OptimalTrackLength];

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Does.Contain("no sector or block view"));
            Assert.DoesNotThrow(() => ((Image525Result)open).Media.ReadTrack(0, track));
        });
    }

    /// <summary>ProDOS and Pascal volumes can be catalogued from a mounted drive.</summary>
    [Test]
    public void CatAndRead_MountedProdosAndPascal()
    {
        var prodos = this.Write(this.ProdosVolume().Image, "mounted-pro.hdv");
        var pascal = this.Write(this.PascalVolume().Image, "mounted-pas.hdv");
        this.context.MountedDisks.Track(6, 0, new DiskImageFactory().Open(prodos, forceReadOnly: true));
        this.context.MountedDisks.Track(6, 1, new DiskImageFactory().Open(pascal, forceReadOnly: true));

        var prodosCat = new DiskCommand().Execute(this.context, ["cat", "6:1", "SUB"]);
        var prodosOutput = this.output.ToString();
        this.ClearOutput();
        var pascalRead = new DiskCommand().Execute(this.context, ["read", "6:2", "NOTE.TEXT"]);

        Assert.Multiple(() =>
        {
            Assert.That(prodosCat.Success, Is.True, prodosCat.Message);
            Assert.That(prodosOutput, Does.Contain("NOTE"));
            Assert.That(prodosOutput, Does.Contain("SLOT 6  DRIVE 1"));
            Assert.That(prodosOutput, Does.Contain("/BLANK/SUB"));
            Assert.That(pascalRead.Success, Is.True, pascalRead.Message);
            Assert.That(this.output.ToString(), Does.Contain("Hi"));
            Assert.That(this.output.ToString(), Does.Contain("Pascal"));
        });
    }

    /// <summary>A dirty mounted drive is flushed before the catalog is read.</summary>
    [Test]
    public void Cat_MountedDrive_FlushesDirtyTracksFirst()
    {
        var path = this.Write(this.DosVolume().Image, "dirty.do");
        this.context.MountedDisks.Track(6, 0, new DiskImageFactory().Open(path, forceReadOnly: true));
        var card = new Mock<ISlotCard>();
        var controller = card.As<IDiskController>();
        card.SetupGet(item => item.Name).Returns("Disk II Controller");
        controller.SetupGet(item => item.DriveCount).Returns(1);
        controller.Setup(item => item.GetDriveSnapshot(0)).Returns(new DriveSnapshot(
            Selected: true,
            MotorOn: false,
            PhaseLatch: 0,
            QuarterTrack: 0,
            WriteProtect: false,
            HasMedia: true,
            MountedImagePath: path,
            UnflushedChanges: true));
        var slots = new Mock<ISlotManager>();
        slots.Setup(item => item.GetCard(6)).Returns(card.Object);
        var machine = new Mock<IMachine>();
        machine.Setup(item => item.GetComponent<ISlotManager>()).Returns(slots.Object);
        this.context.AttachMachine(machine.Object);

        var result = this.catalog.Execute(this.context, ["6:1"]);

        Assert.That(result.Success, Is.True, result.Message);
        controller.Verify(item => item.Flush(0), Times.Once);
    }

    /// <summary>A write-protected drive is not flushed, even when the snapshot reports dirty tracks.</summary>
    [Test]
    public void Cat_WriteProtectedDrive_DoesNotFlush()
    {
        var path = this.Write(this.DosVolume().Image, "protected.do");
        this.context.MountedDisks.Track(6, 0, new DiskImageFactory().Open(path, forceReadOnly: true));
        var card = new Mock<ISlotCard>();
        var controller = card.As<IDiskController>();
        card.SetupGet(item => item.Name).Returns("Disk II Controller");
        controller.SetupGet(item => item.DriveCount).Returns(1);
        controller.Setup(item => item.GetDriveSnapshot(0)).Returns(new DriveSnapshot(
            Selected: true,
            MotorOn: false,
            PhaseLatch: 0,
            QuarterTrack: 0,
            WriteProtect: true,
            HasMedia: true,
            MountedImagePath: path,
            UnflushedChanges: true));
        var slots = new Mock<ISlotManager>();
        slots.Setup(item => item.GetCard(6)).Returns(card.Object);
        var machine = new Mock<IMachine>();
        machine.Setup(item => item.GetComponent<ISlotManager>()).Returns(slots.Object);
        this.context.AttachMachine(machine.Object);

        var result = this.catalog.Execute(this.context, ["6:1"]);

        Assert.That(result.Success, Is.True, result.Message);
        controller.Verify(item => item.Flush(It.IsAny<int>()), Times.Never);
    }

    /// <summary>
    /// DOS keeps stored case. <c>disk read</c> hits an exact lowercase name, falls back
    /// when the fold is unique, and reports both candidates when it is not.
    /// </summary>
    [Test]
    public void Read_DosCase_ExactFallbackAndAmbiguous()
    {
        var lowerOnly = this.Write(this.CaseVolume(upper: false, lower: true).Image, "lower.do");
        var upperOnly = this.Write(this.CaseVolume(upper: true, lower: false).Image, "upper.do");
        var bothPath = this.Write(this.CaseVolume(upper: true, lower: true).Image, "both.do");
        var exact = this.read.Execute(this.context, ["--image", lowerOnly, "hello", "--hex"]);
        var exactOutput = this.output.ToString();
        this.ClearOutput();
        var fallback = this.read.Execute(this.context, ["--image", upperOnly, "Hello", "--hex"]);
        var fallbackOutput = this.output.ToString();
        this.ClearOutput();
        var ambiguous = this.read.Execute(this.context, ["--image", bothPath, "Hello"]);

        Assert.Multiple(() =>
        {
            Assert.That(exact.Success, Is.True, exact.Message);
            Assert.That(exactOutput, Does.Contain("22"));
            Assert.That(exactOutput, Does.Contain("hello"));
            Assert.That(fallback.Success, Is.True, fallback.Message);
            Assert.That(fallbackOutput, Does.Contain("11"));
            Assert.That(fallbackOutput, Does.Contain("HELLO"));
            Assert.That(ambiguous.Success, Is.False);
            Assert.That(ambiguous.Message, Does.Contain("HELLO"));
            Assert.That(ambiguous.Message, Does.Contain("hello"));
            Assert.That(DiskFileSystemSupport.ToText(new byte[] { 0xDC }), Is.EqualTo("\\\\"));
        });
    }

    /// <summary><c>--</c> lets a file name start with a dash.</summary>
    [Test]
    public void Read_DoubleDash_AllowsALeadingDash()
    {
        var builder = new Dos33ImageBuilder(35, 254);
        builder.AddCatalogName(new byte[] { 0xAD, 0xC8, 0xC5, 0xCC, 0xCC, 0xCF }, Dos33FileType.Text, false, false, new byte[]?[] { new byte[] { 0x41 } });
        var path = this.Write(builder.Build().Image, "dash.do");
        var rejected = this.read.Execute(this.context, ["--image", path, "-HELLO"]);
        var accepted = this.read.Execute(this.context, ["--image", path, "--", "-HELLO"]);

        Assert.Multiple(() =>
        {
            Assert.That(rejected.Success, Is.False);
            Assert.That(rejected.Message, Does.Contain("Unknown option"));
            Assert.That(accepted.Success, Is.True, accepted.Message);
        });
    }

    /// <summary><c>--to</c> refuses a symlink that leaves the output root.</summary>
    [Test]
    public void Read_To_RefusesSymlinkEscape()
    {
        var outside = Directory.CreateTempSubdirectory("bms-disk-out-");
        try
        {
            var directoryLink = Path.Join(this.exportRoot, "link");
            var directoryLinked = TryLink(directoryLink, outside.FullName, file: false);
            Assume.That(directoryLinked, Is.True, "This platform did not create a directory symlink.");
            var path = this.Write(this.DosVolume().Image, "link.do");
            var throughDirectory = this.read.Execute(this.context, ["--image", path, "CODE", "--to", "link/x.bin"]);
            var outsideFile = Path.Join(outside.FullName, "target.bin");
            File.WriteAllBytes(outsideFile, new byte[] { 1 });
            var fileLink = Path.Join(this.exportRoot, "file.bin");
            var fileLinked = TryLink(fileLink, outsideFile, file: true);
            Assume.That(fileLinked, Is.True, "This platform did not create a file symlink.");
            var throughFile = this.read.Execute(this.context, ["--image", path, "CODE", "--to", "file.bin"]);

            Assert.Multiple(() =>
            {
                Assert.That(throughDirectory.Success, Is.False);
                Assert.That(throughDirectory.Message, Does.Contain("outside"));
                Assert.That(File.Exists(Path.Join(outside.FullName, "x.bin")), Is.False);
                Assert.That(throughFile.Success, Is.False);
                Assert.That(throughFile.Message, Does.Contain("outside"));
                Assert.That(File.ReadAllBytes(outsideFile), Is.EqualTo(new byte[] { 1 }));
            });
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }

    private static byte[] PaddedSector(byte[] head, byte pad)
    {
        var sector = new byte[Dos33Layout.SectorSize];
        Array.Fill(sector, pad);
        head.CopyTo(sector, 0);
        return sector;
    }

    private static bool TryLink(string link, string target, bool file)
    {
        try
        {
            if (file)
            {
                File.CreateSymbolicLink(link, target);
            }
            else
            {
                Directory.CreateSymbolicLink(link, target);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private byte[] ReadFileBytes(string image, string name, bool raw)
    {
        string[] args = raw
            ? ["--image", image, name, "--raw", "--json"]
            : ["--image", image, name, "--json"];
        var result = this.read.Execute(this.context, args);
        Assert.That(result.Success, Is.True, result.Message);
        using var document = JsonDocument.Parse(this.output.ToString());
        var data = Convert.FromHexString(document.RootElement.GetProperty("payload").GetProperty("data").GetString()!);
        this.ClearOutput();
        return data;
    }

    private Dos33Fixture DosVolume()
    {
        var builder = new Dos33ImageBuilder(35, 254);
        builder.AddFile("NOTE", Dos33FileType.Text, false, false, new byte[]?[] { new byte[] { 0xC8, 0xC9, 0x8D } });
        builder.AddFile("CODE", Dos33FileType.Binary, false, false, new byte[]?[] { new byte[] { 0x00, 0x08, 0x05, 0x00, 0x11, 0x22, 0x33, 0x44, 0x55 } });
        builder.AddCatalogName(new byte[] { 0x01, 0x42, 0xC3 }, Dos33FileType.Text, true, false, new byte[]?[] { new byte[] { 0xC1 } });
        return builder.Build();
    }

    private ProdosFixture ProdosVolume()
    {
        var builder = new ProdosImageBuilder(ProdosLayout.StandardFloppyBlocks, "BLANK");
        builder.AddSubdirectory("SUB", new[] { new ProdosFixture.SeedlingSpec("NOTE", ProdosFileType.Text, 0, "Hi"u8.ToArray(), false) });
        return builder.Build();
    }

    private PascalFixture PascalVolume()
    {
        var builder = new PascalImageBuilder(8, "PASCAL");
        builder.AddFile("NOTE.TEXT", PascalFileKind.Text, "Hi"u8.ToArray());
        return builder.Build();
    }

    private Dos33Fixture CaseVolume(bool upper, bool lower)
    {
        var builder = new Dos33ImageBuilder(35, 254);
        if (upper)
        {
            builder.AddFile("HELLO", Dos33FileType.Text, false, false, new byte[]?[] { new byte[] { 0x11 } });
        }

        if (lower)
        {
            builder.AddCatalogName(new byte[] { 0xE8, 0xE5, 0xEC, 0xEC, 0xEF }, Dos33FileType.Text, false, false, new byte[]?[] { new byte[] { 0x22 } });
        }

        return builder.Build();
    }

    private string Write(ReadOnlyMemory<byte> image, string name)
    {
        var path = Path.Join(this.tempRoot, name);
        File.WriteAllBytes(path, image.ToArray());
        return path;
    }

    private byte[] WrapTwoImg(byte[] payload, uint flags, string comment, byte[] creatorData)
    {
        var commentBytes = Encoding.ASCII.GetBytes(comment);
        var dataOffset = 64 + commentBytes.Length + creatorData.Length;
        var file = new byte[dataOffset + payload.Length];
        "2IMG"u8.CopyTo(file);
        Encoding.ASCII.GetBytes("BMSL").CopyTo(file.AsSpan(4));
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(8), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x0A), 1);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x0C), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x10), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x14), (uint)(payload.Length / 512));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x18), dataOffset);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x1C), payload.Length);
        if (commentBytes.Length > 0)
        {
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x20), 64);
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x24), commentBytes.Length);
            commentBytes.CopyTo(file.AsSpan(64));
        }

        if (creatorData.Length > 0)
        {
            var creatorOffset = 64 + commentBytes.Length;
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x28), creatorOffset);
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x2C), creatorData.Length);
            creatorData.CopyTo(file.AsSpan(creatorOffset));
        }

        payload.CopyTo(file.AsSpan(dataOffset));
        return file;
    }

    private void ClearOutput() => this.output.GetStringBuilder().Clear();

    private sealed class CountingDiskImageFactory : DiskImageFactory
    {
        public int OpenCount { get; private set; }

        public override DiskImageOpenResult Open(string path, bool forceReadOnly = false)
        {
            this.OpenCount++;
            return base.Open(path, forceReadOnly);
        }
    }
}