// <copyright file="DrivePortFloppyMountTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Storage;
using BadMango.Emulator.Storage.Backends;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

using Moq;

using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Re-insert, eject, and flush failure behavior for a DrivePort 5.25" unit.
/// Media is a synthetic temp nibble image, created and removed in <c>try</c> / <c>finally</c>.
/// </summary>
[TestFixture]
public sealed class DrivePortFloppyMountTests
{
    private const byte OriginalNibble = 0x80;
    private const byte WrittenNibble = 0xD5;
    private const byte LateNibble = 0x3C;
    private const int ProfileUnit = 1;
    private static readonly (string Name, DiskGeometry Geometry, MediaFormat Format)[] ProDosAutoCases =
    [
        ("Apple 140K", DiskGeometry.Standard525ProDos, MediaFormats.Apple140K),
        ("Apple 147K", DiskGeometry.ExtraTrack525ProDos, MediaFormats.Apple147K),
        ("Apple 160K", new DiskGeometry(40, 16, 256, SectorOrder.ProDos), MediaFormats.Apple160K),
    ];

    private static readonly (string Name, DiskGeometry Geometry, MediaFormat Format)[] DosAutoCases =
    [
        ("Apple 140K", DiskGeometry.Standard525Dos, MediaFormats.Apple140K),
        ("Apple 147K", DiskGeometry.ExtraTrack525Dos, MediaFormats.Apple147K),
        ("Apple 160K", new DiskGeometry(40, 16, 256, SectorOrder.Dos33), MediaFormats.Apple160K),
    ];

    /// <summary>
    /// A failed write-back rejects <see cref="DrivePortCard.MountFloppyProfileUnit(int, I525Media, string?)"/> and leaves the dirty disk mounted.
    /// </summary>
    [Test]
    public void MountFloppyProfileUnit_OverDirtyDisk_RejectsWhenFlushFails()
    {
        WithTempFloppy((card, backend, mounted, replacement, mountedPath, _) =>
        {
            DirtySelectedTrack(card);
            backend.FailWrites = true;

            Assert.That(
                () => card.MountFloppyProfileUnit(ProfileUnit, replacement, "library://disks/replacement.nib"),
                Throws.TypeOf<InvalidOperationException>()
                    .With.Message.Contains("flush of currently mounted disk failed")
                    .And.Message.Contains("drive 1")
                    .And.InnerException.TypeOf<IOException>());

            Assert.Multiple(() =>
            {
                Assert.That(card.GetFloppyMedia(0), Is.SameAs(mounted));
                Assert.That(Snapshot(card).MountedImagePath, Is.EqualTo(mountedPath));
                Assert.That(Snapshot(card).HasMedia, Is.True);
                Assert.That(Snapshot(card).UnflushedChanges, Is.True);
            });
            AssertTrackByte(mounted, 0, OriginalNibble);
        });
    }

    /// <summary>
    /// The flush probe runs before <c>Post</c>, so a queued machine thread never sees the rejected swap.
    /// </summary>
    [Test]
    public void MountFloppyProfileUnit_OverDirtyDisk_RejectsBeforeQueuedSwap()
    {
        WithTempFloppy((card, backend, mounted, replacement, mountedPath, replacementPath) =>
        {
            DirtySelectedTrack(card);
            backend.FailWrites = true;
            List<Action> queued = [];
            Mock<IEventContext> context = new();
            Mock<IMachineDispatcher> dispatcher = context.As<IMachineDispatcher>();
            dispatcher.Setup(machine => machine.Post(It.IsAny<Action>())).Callback<Action>(queued.Add);
            card.Initialize(context.Object);

            Assert.That(
                () => card.MountFloppyProfileUnit(ProfileUnit, replacement, replacementPath),
                Throws.TypeOf<InvalidOperationException>()
                    .With.Message.Contains("flush of currently mounted disk failed")
                    .And.InnerException.TypeOf<IOException>());

            foreach (Action pending in queued)
            {
                pending();
            }

            Assert.Multiple(() =>
            {
                Assert.That(queued, Is.Empty);
                Assert.That(card.GetFloppyMedia(0), Is.SameAs(mounted));
                Assert.That(Snapshot(card).MountedImagePath, Is.EqualTo(mountedPath));
                Assert.That(Snapshot(card).UnflushedChanges, Is.True);
            });
            AssertTrackByte(mounted, 0, OriginalNibble);
        });
    }

    /// <summary>
    /// A successful write-back of the mounted disk is kept, then the replacement medium is installed.
    /// </summary>
    [Test]
    public void MountFloppyProfileUnit_OverDirtyDisk_FlushesThenReplaces()
    {
        WithTempFloppy((card, _, mounted, replacement, _, replacementPath) =>
        {
            DirtySelectedTrack(card);

            card.MountFloppyProfileUnit(ProfileUnit, replacement, replacementPath);

            Assert.Multiple(() =>
            {
                Assert.That(card.GetFloppyMedia(0), Is.SameAs(replacement));
                Assert.That(Snapshot(card).MountedImagePath, Is.EqualTo(replacementPath));
                Assert.That(Snapshot(card).UnflushedChanges, Is.False);
            });
            AssertTrackByte(mounted, 0, WrittenNibble);
            AssertTrackByte(mounted, 1, 0x81);
        });
    }

    /// <summary>
    /// <see cref="IStorageController.Mount(int, DiskImageOpenResult, string, StorageMountOptions)"/> posts the routing swap and the deferred re-insert flush.
    /// </summary>
    [Test]
    public void StorageMount_WithDispatcher_QueuesRoutingAndDeferredFlush()
    {
        WithTempFloppy((card, backend, mounted, _, mountedPath, replacementPath) =>
        {
            DirtySelectedTrack(card);
            List<Action> queued = InstallQueue(card);
            using DiskImageOpenResult open = new DiskImageFactory().Open(replacementPath, forceReadOnly: false);
            int persistedAfterProbe = backend.PersistCount;
            IStorageController storage = card;

            storage.Mount(ProfileUnit, open, replacementPath, new StorageMountOptions(Force: true));

            Assert.Multiple(() =>
            {
                Assert.That(queued, Has.Count.EqualTo(1));
                Assert.That(backend.PersistCount, Is.GreaterThan(0));
                Assert.That(card.GetFloppyMedia(0), Is.SameAs(mounted));
                Assert.That(Snapshot(card).MountedImagePath, Is.EqualTo(mountedPath));
            });

            DirtySelectedTrack(card, LateNibble);
            queued[0]();

            Assert.Multiple(() =>
            {
                Assert.That(backend.PersistCount, Is.GreaterThan(persistedAfterProbe));
                Assert.That(TrackContains(mounted, LateNibble), Is.True);
                Assert.That(Snapshot(card).MountedImagePath, Is.EqualTo(replacementPath));
                Assert.That(card.GetFloppyMedia(0), Is.Not.SameAs(mounted));
            });
        });
    }

    /// <summary>
    /// A dirty nibble unit rejects storage mount and eject until <see cref="StorageMountOptions.Force"/> or a force eject.
    /// </summary>
    [Test]
    public void StorageMountAndEject_WhenTrackDirty_RejectsUntilForced()
    {
        WithTempFloppy((card, _, mounted, _, mountedPath, replacementPath) =>
        {
            DirtySelectedTrack(card);
            using DiskImageOpenResult open = new DiskImageFactory().Open(replacementPath, forceReadOnly: false);
            IStorageController storage = card;

            Assert.That(
                () => storage.Mount(ProfileUnit, open, replacementPath),
                Throws.TypeOf<InvalidOperationException>().With.Message.EqualTo(
                    "Insert of drive 1 rejected: unit is busy (motor is on)."));
            Assert.That(
                () => storage.Eject(ProfileUnit, new StorageEjectOptions(StorageEjectKind.Soft)),
                Throws.TypeOf<InvalidOperationException>().With.Message.EqualTo(
                    "Eject of drive 1 rejected: unit is busy (motor is on)."));
            Assert.Multiple(() =>
            {
                Assert.That(card.GetFloppyMedia(0), Is.SameAs(mounted));
                Assert.That(Snapshot(card).MountedImagePath, Is.EqualTo(mountedPath));
                Assert.That(Snapshot(card).UnflushedChanges, Is.True);
            });

            storage.Mount(ProfileUnit, open, replacementPath, new StorageMountOptions(Force: true));

            Assert.Multiple(() =>
            {
                Assert.That(Snapshot(card).MountedImagePath, Is.EqualTo(replacementPath));
                Assert.That(Snapshot(card).UnflushedChanges, Is.False);
            });
            AssertTrackByte(mounted, 0, WrittenNibble);
        });
    }

    /// <summary>
    /// Block-mount validation fails before <c>Post</c>, so a queued dispatcher never sees the rejected media.
    /// </summary>
    [Test]
    public void MountFloppyProfileUnit_InvalidBlockMedia_ThrowsSynchronouslyAndLeavesRouting()
    {
        const string mountedPath = "library://disks/original.do";
        using RamStorageBackend backend = new(DiskGeometry.Standard525Dos.TotalBytes);
        var image = new SectorImageMedia(backend, DiskGeometry.Standard525Dos);
        I525Media track = image.As525Media();
        IBlockMedia block = image.AsBlockMedia();
        using Logger logger = new LoggerConfiguration().CreateLogger();
        using DrivePortCard card = new(logger);
        card.AddUnit(Floppy(Floppy525Mode.Block), block, track, MediaFormats.Apple140K, mountedPath);
        List<Action> queued = InstallQueue(card);

        Assert.That(
            () => card.MountFloppyProfileUnit(ProfileUnit, track, new RejectedBlockMedia(), MediaFormats.Apple140K, "library://disks/rejected.do"),
            Throws.TypeOf<ArgumentException>().With.Message.Contains("block count"));

        foreach (Action pending in queued)
        {
            pending();
        }

        Assert.Multiple(() =>
        {
            Assert.That(queued, Is.Empty);
            Assert.That(card.TryGetFloppyProfileUnitMode(ProfileUnit, out Floppy525Mode mode), Is.True);
            Assert.That(mode, Is.EqualTo(Floppy525Mode.Block));
            Assert.That(card.GetFloppyMedia(0), Is.Null);
            Assert.That(card.GetMedia(0), Is.SameAs(block));
            Assert.That(card.GetUnit(0).ImagePath, Is.EqualTo(mountedPath));
            Assert.That(card.GetUnit(0).HasMedia, Is.True);
        });
    }

    /// <summary>
    /// A dispatcher queues the nibble swap. The synchronous flush has already landed, and the new disk waits.
    /// </summary>
    [Test]
    public void MountFloppyProfileUnit_WithDispatcher_QueuesRoutingUntilPosted()
    {
        WithTempFloppy((card, backend, mounted, replacement, mountedPath, replacementPath) =>
        {
            DirtySelectedTrack(card);
            List<Action> queued = InstallQueue(card);
            int persistedBefore = backend.PersistCount;

            card.MountFloppyProfileUnit(ProfileUnit, replacement, replacementPath);

            Assert.Multiple(() =>
            {
                Assert.That(queued, Has.Count.EqualTo(1));
                Assert.That(backend.PersistCount, Is.GreaterThan(persistedBefore));
                Assert.That(card.GetFloppyMedia(0), Is.SameAs(mounted));
                Assert.That(Snapshot(card).MountedImagePath, Is.EqualTo(mountedPath));
                Assert.That(Snapshot(card).UnflushedChanges, Is.False);
            });
            AssertTrackByte(mounted, 0, WrittenNibble);

            queued[0]();

            Assert.Multiple(() =>
            {
                Assert.That(card.GetFloppyMedia(0), Is.SameAs(replacement));
                Assert.That(Snapshot(card).MountedImagePath, Is.EqualTo(replacementPath));
                Assert.That(Snapshot(card).UnflushedChanges, Is.False);
            });
        });
    }

    /// <summary>
    /// Writes that land after the probe flush are written by the deferred re-insert flush inside the posted swap.
    /// </summary>
    [Test]
    public void MountFloppyProfileUnit_QueuedSwap_DeferredFlushWritesLateTrackChanges()
    {
        WithTempFloppy((card, backend, mounted, replacement, _, replacementPath) =>
        {
            DirtySelectedTrack(card);
            List<Action> queued = InstallQueue(card);
            card.MountFloppyProfileUnit(ProfileUnit, replacement, replacementPath);
            int persistedAfterProbe = backend.PersistCount;
            DirtySelectedTrack(card, LateNibble);

            Assert.Multiple(() =>
            {
                Assert.That(queued, Has.Count.EqualTo(1));
                Assert.That(card.GetFloppyMedia(0), Is.SameAs(mounted));
                Assert.That(Snapshot(card).UnflushedChanges, Is.True);
                Assert.That(TrackContains(mounted, LateNibble), Is.False);
            });

            queued[0]();

            Assert.Multiple(() =>
            {
                Assert.That(backend.PersistCount, Is.GreaterThan(persistedAfterProbe));
                Assert.That(TrackContains(mounted, LateNibble), Is.True);
                Assert.That(card.GetFloppyMedia(0), Is.SameAs(replacement));
                Assert.That(Snapshot(card).MountedImagePath, Is.EqualTo(replacementPath));
            });
        });
    }

    /// <summary>
    /// A deferred re-insert flush that fails is logged and the swap still installs the new disk.
    /// </summary>
    [Test]
    public void MountFloppyProfileUnit_QueuedSwap_DeferredFlushFailureLogsAndStillSwaps()
    {
        var sink = new WarningSink();
        WithTempFloppy(
            (card, backend, mounted, replacement, _, replacementPath) =>
            {
                DirtySelectedTrack(card);
                List<Action> queued = InstallQueue(card);
                card.MountFloppyProfileUnit(ProfileUnit, replacement, replacementPath);
                DirtySelectedTrack(card, LateNibble);
                backend.FailWrites = true;

                queued[0]();

                Assert.Multiple(() =>
                {
                    Assert.That(string.Join('\n', sink.Warnings), Does.Contain("deferred re-insert flush").And.Contain("Data may be lost"));
                    Assert.That(TrackContains(mounted, LateNibble), Is.False);
                    Assert.That(card.GetFloppyMedia(0), Is.SameAs(replacement));
                    Assert.That(Snapshot(card).MountedImagePath, Is.EqualTo(replacementPath));
                });
            },
            sink);
    }

    /// <summary>
    /// Switching a nibble-only unit to block throws before routing changes.
    /// </summary>
    [Test]
    public void SetFloppyProfileUnitMode_BlockWithoutSmartPort_ThrowsAndLeavesNibbleRouting()
    {
        const string mountedPath = "library://disks/nibble.do";
        const string replacementPath = "library://disks/still-nibble.do";
        using RamStorageBackend backend = new(DiskGeometry.Standard525Dos.TotalBytes);
        var image = new SectorImageMedia(backend, DiskGeometry.Standard525Dos);
        I525Media track = image.As525Media();
        IBlockMedia block = image.AsBlockMedia();
        using Logger logger = new LoggerConfiguration().CreateLogger();
        using DrivePortCard card = new(logger);
        card.AddUnit(Floppy(Floppy525Mode.Nibble), block, track, MediaFormats.Apple140K, mountedPath);
        List<Action> queued = InstallQueue(card);

        Assert.That(
            () => card.SetFloppyProfileUnitMode(ProfileUnit, Floppy525Mode.Block),
            Throws.TypeOf<InvalidOperationException>().With.Message.Contains("no SmartPort unit is reserved"));
        Assert.That(queued, Is.Empty);

        card.MountFloppyProfileUnit(ProfileUnit, track, block, MediaFormats.Apple140K, replacementPath);
        foreach (Action pending in queued)
        {
            pending();
        }

        Assert.Multiple(() =>
        {
            Assert.That(card.TryGetFloppyProfileUnitMode(ProfileUnit, out Floppy525Mode mode), Is.True);
            Assert.That(mode, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(card.GetFloppyMedia(0), Is.SameAs(track));
            Assert.That(Snapshot(card).MountedImagePath, Is.EqualTo(replacementPath));
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(ProfileUnit, out _), Is.False);
        });
    }

    /// <summary>
    /// Auto mode offers sector but stays active on nibble for DOS-order Apple 140K/147K/160K mounts.
    /// </summary>
    [Test]
    public void AddUnit_AutoMode_DosAppleFormatsOfferSectorAndStayNibble()
    {
        foreach ((string name, DiskGeometry geometry, MediaFormat format) in DosAutoCases)
        {
            using RamStorageBackend backend = new(geometry.TotalBytes);
            var image = new SectorImageMedia(backend, geometry);
            I525Media track = image.As525Media();
            IBlockMedia block = image.AsBlockMedia();
            using Logger logger = new LoggerConfiguration().CreateLogger();
            using DrivePortCard card = new(logger);

            card.AddUnit(Floppy(Floppy525Mode.Auto), block, track, format, $"library://disks/{name}.dsk");

            Assert.Multiple(() =>
            {
                Assert.That(card.TryGetFloppyProfileUnitModes(ProfileUnit, out Floppy525Mode offered, out Floppy525Mode active), Is.True, name);
                Assert.That(offered, Is.EqualTo(Floppy525Mode.Sector), name);
                Assert.That(active, Is.EqualTo(Floppy525Mode.Nibble), name);
                Assert.That(card.TryGetSmartPortUnitForProfileUnit(ProfileUnit, out int smartPortUnit), Is.True, name);
                Assert.That(smartPortUnit, Is.EqualTo(1), name);
                Assert.That(card.GetFloppyMedia(0), Is.SameAs(track), name);
                Assert.That(card.GetMedia(0), Is.Null, name);
            });
        }
    }

    /// <summary>
    /// Auto mode resolves ProDOS-order Apple 140K/147K/160K mounts to block routing.
    /// </summary>
    [Test]
    public void AddUnit_AutoMode_ProDosAppleFormatsResolveToBlock()
    {
        foreach ((string name, DiskGeometry geometry, MediaFormat format) in ProDosAutoCases)
        {
            using RamStorageBackend backend = new(geometry.TotalBytes);
            var image = new SectorImageMedia(backend, geometry);
            I525Media track = image.As525Media();
            IBlockMedia block = image.AsBlockMedia();
            using Logger logger = new LoggerConfiguration().CreateLogger();
            using DrivePortCard card = new(logger);

            card.AddUnit(Floppy(Floppy525Mode.Auto), block, track, format, $"library://disks/{name}.dsk");

            Assert.Multiple(() =>
            {
                Assert.That(card.TryGetFloppyProfileUnitModes(ProfileUnit, out Floppy525Mode offered, out Floppy525Mode mode), Is.True);
                Assert.That(offered, Is.EqualTo(Floppy525Mode.Block), name);
                Assert.That(mode, Is.EqualTo(Floppy525Mode.Block), name);
                Assert.That(card.GetMedia(0), Is.Not.Null, name);
                Assert.That(card.GetFloppyMedia(0), Is.Null, name);
            });
        }
    }

    /// <summary>
    /// Nibble-only units can switch between nibble and sector but cannot switch to block without a reserved SmartPort number.
    /// </summary>
    [Test]
    public void SetFloppyProfileUnitMode_NibbleAndSectorRoundTrip_ThenBlockFailsWithoutReservation()
    {
        using RamStorageBackend backend = new(DiskGeometry.Standard525Dos.TotalBytes);
        var image = new SectorImageMedia(backend, DiskGeometry.Standard525Dos);
        I525Media track = image.As525Media();
        IBlockMedia block = image.AsBlockMedia();
        using Logger logger = new LoggerConfiguration().CreateLogger();
        using DrivePortCard card = new(logger);
        card.AddUnit(Floppy(Floppy525Mode.Nibble), block, track, MediaFormats.Apple140K, "library://disks/nibble.do");

        Floppy525Mode toSector = card.SetFloppyProfileUnitMode(ProfileUnit, Floppy525Mode.Sector);
        Floppy525Mode toNibble = card.SetFloppyProfileUnitMode(ProfileUnit, Floppy525Mode.Nibble);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => card.SetFloppyProfileUnitMode(ProfileUnit, Floppy525Mode.Block))!;

        Assert.Multiple(() =>
        {
            Assert.That(toSector, Is.EqualTo(Floppy525Mode.Sector));
            Assert.That(toNibble, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(card.GetFloppyMedia(0), Is.SameAs(track));
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(ProfileUnit, out _), Is.False);
            Assert.That(error.Message, Does.Contain("no SmartPort unit is reserved"));
        });
    }

    /// <summary>
    /// A unit that reserved a SmartPort number through auto mode keeps that number after switching to sector.
    /// </summary>
    [Test]
    public void SetFloppyProfileUnitMode_AutoToSector_KeepsReservedSmartPortNumber()
    {
        using RamStorageBackend backend = new(DiskGeometry.Standard525ProDos.TotalBytes);
        var image = new SectorImageMedia(backend, DiskGeometry.Standard525ProDos);
        I525Media track = image.As525Media();
        IBlockMedia block = image.AsBlockMedia();
        using Logger logger = new LoggerConfiguration().CreateLogger();
        using DrivePortCard card = new(logger);
        card.AddUnit(Floppy(Floppy525Mode.Auto), block, track, MediaFormats.Apple140K, "library://disks/prodos.po");

        Assert.That(card.TryGetSmartPortUnitForProfileUnit(ProfileUnit, out int before), Is.True);
        Assert.That(before, Is.EqualTo(1));
        Assert.That(card.TryGetFloppyProfileUnitMode(ProfileUnit, out Floppy525Mode initial), Is.True);
        Assert.That(initial, Is.EqualTo(Floppy525Mode.Block));

        Floppy525Mode switched = card.SetFloppyProfileUnitMode(ProfileUnit, Floppy525Mode.Sector);

        Assert.Multiple(() =>
        {
            Assert.That(switched, Is.EqualTo(Floppy525Mode.Sector));
            Assert.That(card.TryGetSmartPortUnitForProfileUnit(ProfileUnit, out int after), Is.True);
            Assert.That(after, Is.EqualTo(before));
            Assert.That(card.GetFloppyMedia(0), Is.SameAs(track));
            Assert.That(card.GetMedia(0), Is.Null);
        });
    }

    /// <summary>
    /// P5A override rejects sector mode at runtime.
    /// </summary>
    [Test]
    public void SetFloppyProfileUnitMode_P5aOverride_RejectsSectorMode()
    {
        using Logger logger = new LoggerConfiguration().CreateLogger();
        using DrivePortCard card = new(logger);
        card.LoadBootRom(new byte[DiskIIBootRom.RomSize]);
        card.AddUnit(Floppy(Floppy525Mode.Nibble), blockMedia: null, trackMedia: null, mediaFormat: null, imagePath: null);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => card.SetFloppyProfileUnitMode(ProfileUnit, Floppy525Mode.Sector))!;

        Assert.That(error.Message, Does.Contain("mode 'sector' is not allowed"));
    }

    /// <summary>
    /// Mode resolution is visible immediately, and the drive/SmartPort swap waits for the dispatcher.
    /// </summary>
    [Test]
    public void SetFloppyProfileUnitMode_WithDispatcher_QueuesRoutingUntilPosted()
    {
        const string mountedPath = "library://disks/block.do";
        using RamStorageBackend backend = new(DiskGeometry.Standard525Dos.TotalBytes);
        var image = new SectorImageMedia(backend, DiskGeometry.Standard525Dos);
        I525Media track = image.As525Media();
        IBlockMedia block = image.AsBlockMedia();
        using Logger logger = new LoggerConfiguration().CreateLogger();
        using DrivePortCard card = new(logger);
        card.AddUnit(Floppy(Floppy525Mode.Block), block, track, MediaFormats.Apple140K, mountedPath);
        List<Action> queued = InstallQueue(card);

        Floppy525Mode resolved = card.SetFloppyProfileUnitMode(ProfileUnit, Floppy525Mode.Nibble);

        Assert.Multiple(() =>
        {
            Assert.That(resolved, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(queued, Has.Count.EqualTo(1));
            Assert.That(card.TryGetFloppyProfileUnitMode(ProfileUnit, out Floppy525Mode mode), Is.True);
            Assert.That(mode, Is.EqualTo(Floppy525Mode.Nibble));
            Assert.That(card.GetFloppyMedia(0), Is.Null);
            Assert.That(card.GetMedia(0), Is.SameAs(block));
            Assert.That(card.GetUnit(0).ImagePath, Is.EqualTo(mountedPath));
        });

        queued[0]();

        Assert.Multiple(() =>
        {
            Assert.That(card.GetFloppyMedia(0), Is.SameAs(track));
            Assert.That(Snapshot(card).MountedImagePath, Is.EqualTo(mountedPath));
            Assert.That(card.GetMedia(0), Is.Null);
            Assert.That(card.GetUnit(0).HasMedia, Is.False);
        });
    }

    /// <summary>
    /// Config-time <c>AddUnit</c> applies routing inline when no dispatcher is installed, and queues it when one is.
    /// </summary>
    [Test]
    public void AddFloppyUnit_AppliesInlineWithoutDispatcher_AndQueuesWhenOneIsInstalled()
    {
        using RamStorageBackend backend = new(DiskGeometry.Standard525Dos.TotalBytes);
        I525Media track = new SectorImageMedia(backend, DiskGeometry.Standard525Dos).As525Media();
        using Logger logger = new LoggerConfiguration().CreateLogger();
        using DrivePortCard inline = new(logger);
        inline.AddUnit(Floppy(Floppy525Mode.Nibble), blockMedia: null, track, mediaFormat: null, "library://disks/inline.do");
        Assert.That(inline.GetFloppyMedia(0), Is.SameAs(track));

        using DrivePortCard deferred = new(logger);
        List<Action> queued = InstallQueue(deferred);
        deferred.AddUnit(Floppy(Floppy525Mode.Nibble), blockMedia: null, track, mediaFormat: null, "library://disks/queued.do");

        Assert.Multiple(() =>
        {
            Assert.That(queued, Has.Count.EqualTo(1));
            Assert.That(deferred.GetFloppyMedia(0), Is.Null);
            Assert.That(deferred.TryGetFloppyProfileUnitMode(ProfileUnit, out Floppy525Mode mode), Is.True);
            Assert.That(mode, Is.EqualTo(Floppy525Mode.Nibble));
        });

        queued[0]();
        Assert.Multiple(() =>
        {
            Assert.That(deferred.GetFloppyMedia(0), Is.SameAs(track));
            Assert.That(deferred.TryGetFloppyDriveSnapshotForProfileUnit(ProfileUnit, out _, out DriveSnapshot snapshot), Is.True);
            Assert.That(snapshot.MountedImagePath, Is.EqualTo("library://disks/queued.do"));
        });
    }

    /// <summary>
    /// Eject probes the write-back before queueing, and a failure leaves the disk mounted.
    /// </summary>
    [Test]
    public void EjectFloppyProfileUnit_WhenFlushFails_KeepsMountedDisk()
    {
        WithTempFloppy((card, backend, mounted, _, mountedPath, _) =>
        {
            DirtySelectedTrack(card);
            backend.FailWrites = true;
            List<Action> queued = [];
            Mock<IEventContext> context = new();
            Mock<IMachineDispatcher> dispatcher = context.As<IMachineDispatcher>();
            dispatcher.Setup(machine => machine.Post(It.IsAny<Action>())).Callback<Action>(queued.Add);
            card.Initialize(context.Object);

            bool ejected = card.EjectFloppyProfileUnit(ProfileUnit);

            foreach (Action pending in queued)
            {
                pending();
            }

            Assert.Multiple(() =>
            {
                Assert.That(ejected, Is.False);
                Assert.That(queued, Is.Empty);
                Assert.That(card.GetFloppyMedia(0), Is.SameAs(mounted));
                Assert.That(Snapshot(card).MountedImagePath, Is.EqualTo(mountedPath));
                Assert.That(Snapshot(card).UnflushedChanges, Is.True);
            });
            AssertTrackByte(mounted, 0, OriginalNibble);
        });
    }

    /// <summary>
    /// Explicit flush of a 5.25" unit lets the write-back failure propagate and keeps the dirty disk.
    /// </summary>
    [Test]
    public void FlushFloppyProfileUnit_WhenWriteBackFails_ThrowsAndKeepsDirtyDisk()
    {
        WithTempFloppy((card, backend, mounted, _, _, _) =>
        {
            DirtySelectedTrack(card);
            backend.FailWrites = true;

            Assert.That(() => card.FlushFloppyProfileUnit(ProfileUnit), Throws.TypeOf<IOException>());
            Assert.Multiple(() =>
            {
                Assert.That(card.GetFloppyMedia(0), Is.SameAs(mounted));
                Assert.That(Snapshot(card).UnflushedChanges, Is.True);
            });
            AssertTrackByte(mounted, 0, OriginalNibble);
        });
    }

    private static void WithTempFloppy(
        Action<DrivePortCard, FailWriteFileBackend, I525Media, I525Media, string, string> body,
        ILogEventSink? sink = null)
    {
        string root = Path.Join(Path.GetTempPath(), "bpe-driveport-flush-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string mountedPath = WriteNib(root, "mounted.nib");
            string replacementPath = WriteNib(root, "replacement.nib");
            LoggerConfiguration configuration = new();
            if (sink is not null)
            {
                configuration.WriteTo.Sink(sink);
            }

            using Logger logger = configuration.CreateLogger();
            using FailWriteFileBackend mountedBackend = new(mountedPath);
            using FileStorageBackend replacementBackend = new(replacementPath);
            I525Media mounted = new NibbleImageMedia(mountedBackend);
            I525Media replacement = new NibbleImageMedia(replacementBackend);
            using DrivePortCard card = new(logger);
            card.AddUnit(
                new DriveDeclaration(ProfileUnit, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Nibble),
                null,
                mounted,
                mediaFormat: null,
                mountedPath);
            body(card, mountedBackend, mounted, replacement, mountedPath, replacementPath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static DriveDeclaration Floppy(Floppy525Mode mode)
        => new(ProfileUnit, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, mode);

    private static List<Action> InstallQueue(DrivePortCard card)
    {
        List<Action> queued = [];
        Mock<IEventContext> context = new();
        context.SetupGet(machine => machine.Now).Returns(new Cycle(5_000));
        Mock<IMachineDispatcher> dispatcher = context.As<IMachineDispatcher>();
        dispatcher.Setup(machine => machine.Post(It.IsAny<Action>())).Callback<Action>(queued.Add);
        card.Initialize(context.Object);
        return queued;
    }

    private static void DirtySelectedTrack(DrivePortCard card, byte nibble = WrittenNibble)
    {
        IOPageDispatcher io = new();
        SlotIOHandlers handlers = card.IOHandlers ?? throw new InvalidOperationException("DrivePort I/O handlers are missing.");
        io.InstallSlotHandlers(6, handlers);
        BusAccess access = new(
            Address: 0,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataWrite,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);
        io.Write(0xE9, 0, in access);
        io.Write(0xEF, 0, in access);
        io.Write(0xED, nibble, in access);
        io.Write(0xEC, 0, in access);
        Assert.That(Snapshot(card).UnflushedChanges, Is.True);
    }

    private static DriveSnapshot Snapshot(DrivePortCard card)
    {
        Assert.That(card.TryGetFloppyDriveSnapshotForProfileUnit(ProfileUnit, out _, out DriveSnapshot snapshot), Is.True);
        return snapshot;
    }

    private static void AssertTrackByte(I525Media media, int index, byte expected)
    {
        byte[] track = new byte[GcrEncoder.StandardTrackLength];
        media.ReadTrack(0, track);
        Assert.That(track[index], Is.EqualTo(expected));
    }

    private static bool TrackContains(I525Media media, byte nibble)
    {
        byte[] track = new byte[GcrEncoder.StandardTrackLength];
        media.ReadTrack(0, track);
        for (int index = 0; index < track.Length; index++)
        {
            if (track[index] == nibble)
            {
                return true;
            }
        }

        return false;
    }

    private static string WriteNib(string root, string name)
    {
        string path = Path.Join(root, name);
        byte[] raw = new byte[35 * GcrEncoder.StandardTrackLength];
        for (int index = 0; index < GcrEncoder.StandardTrackLength; index++)
        {
            raw[index] = (byte)(OriginalNibble | (index & 0x7F));
        }

        File.WriteAllBytes(path, raw);
        return path;
    }

    /// <summary>
    /// File-backed nibble store whose write-back can be forced to fail after the track is dirtied.
    /// </summary>
    private sealed class FailWriteFileBackend : IStorageBackend
    {
        private readonly FileStorageBackend inner;

        /// <summary>
        /// Initializes a new instance of the <see cref="FailWriteFileBackend"/> class.
        /// </summary>
        /// <param name="path">Path to an existing nibble image.</param>
        public FailWriteFileBackend(string path)
        {
            inner = new FileStorageBackend(path);
        }

        /// <summary>
        /// Gets or sets a value indicating whether the next write or flush throws.
        /// </summary>
        /// <value><see langword="true"/> when write-back should fail.</value>
        public bool FailWrites { get; set; }

        /// <summary>
        /// Gets how many writes and flushes reached the inner file.
        /// </summary>
        /// <value>The number of successful persist calls.</value>
        public int PersistCount { get; private set; }

        /// <inheritdoc />
        public long Length => inner.Length;

        /// <inheritdoc />
        public bool CanWrite => inner.CanWrite;

        /// <inheritdoc />
        public void Read(long offset, Span<byte> destination) => inner.Read(offset, destination);

        /// <inheritdoc />
        public void Write(long offset, ReadOnlySpan<byte> source)
        {
            ThrowIfRejected();
            inner.Write(offset, source);
            PersistCount++;
        }

        /// <inheritdoc />
        public void Flush()
        {
            ThrowIfRejected();
            inner.Flush();
            PersistCount++;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            inner.Dispose();
            GC.SuppressFinalize(this);
        }

        private void ThrowIfRejected()
        {
            if (FailWrites)
            {
                throw new IOException("synthetic write-back failed");
            }
        }
    }

    /// <summary>
    /// Block media whose size is not on the 5.25&quot; compatibility list.
    /// </summary>
    private sealed class RejectedBlockMedia : IBlockMedia
    {
        /// <inheritdoc />
        public int BlockSize => 512;

        /// <inheritdoc />
        public int BlockCount => 1;

        /// <inheritdoc />
        public bool IsReadOnly => false;

        /// <inheritdoc />
        public void ReadBlock(int blockIndex, Span<byte> destination)
            => throw new InvalidOperationException("Rejected block media cannot be read.");

        /// <inheritdoc />
        public void WriteBlock(int blockIndex, ReadOnlySpan<byte> source)
            => throw new InvalidOperationException("Rejected block media cannot be written.");

        /// <inheritdoc />
        public void Flush()
            => throw new InvalidOperationException("Rejected block media cannot be flushed.");
    }

    /// <summary>
    /// Collects warning text emitted while a deferred re-insert flush fails.
    /// </summary>
    private sealed class WarningSink : ILogEventSink
    {
        /// <summary>
        /// Gets the rendered warning messages.
        /// </summary>
        /// <value>The warnings, in emit order.</value>
        public List<string> Warnings { get; } = [];

        /// <inheritdoc />
        public void Emit(LogEvent logEvent)
        {
            if (logEvent.Level == LogEventLevel.Warning)
            {
                Warnings.Add(logEvent.RenderMessage());
            }
        }
    }
}