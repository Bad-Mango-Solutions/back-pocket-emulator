// <copyright file="StorageControllerContractTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Tests;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Debug.Infrastructure.Drives;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage.Formats;

using Serilog;

/// <summary>
/// Contract coverage for storage-controller adapters and direct implementations.
/// </summary>
[TestFixture]
public sealed class StorageControllerContractTests
{
    /// <summary>
    /// Mount / flush / eject / snapshot behavior is consistent across storage-controller implementations.
    /// </summary>
    [Test]
    public void StorageControllers_MountFlushEjectSnapshotContract()
    {
        this.RunContractCase(CreateDiskIiCase());
        this.RunContractCase(CreateDrivePortFloppyCase());
        this.RunContractCase(CreateSmartPortCase());
        this.RunContractCase(CreateScsiCase());
    }

    /// <summary>
    /// Track-access capability reports supported only on nibble-capable units.
    /// </summary>
    [Test]
    public void StorageControllers_TrackAccessCapabilityContract()
    {
        this.RunTrackCapabilityCase(CreateDiskIiCase(), expectedSupported: true);
        this.RunTrackCapabilityCase(CreateDrivePortFloppyCase(), expectedSupported: true);
        this.RunTrackCapabilityCase(CreateSmartPortCase(), expectedSupported: false);
        this.RunTrackCapabilityCase(CreateScsiCase(), expectedSupported: false);
    }

    private static StorageCase CreateDiskIiCase()
    {
        var logger = new LoggerConfiguration().CreateLogger();
        var controller = new DiskIIController(logger);
        Assert.That(StorageControllerAdapter.TryCreate(controller, out IStorageController? storage), Is.True);
        return new StorageCase("DiskII", storage!, unit: 1, imageExtension: ".do", imageBytes: 35 * 16 * 256, () => logger.Dispose());
    }

    private static StorageCase CreateDrivePortFloppyCase()
    {
        var logger = new LoggerConfiguration().CreateLogger();
        var controller = new DrivePortCard(logger);
        controller.AddUnit(new DriveDeclaration(1, VolumeKind.Floppy525, VolumeBacking.Image, null, null, null, true, false, Floppy525Mode.Nibble), null, null, null);
        return new StorageCase("DrivePort", controller, unit: 1, imageExtension: ".do", imageBytes: 35 * 16 * 256, () =>
        {
            controller.Dispose();
            logger.Dispose();
        });
    }

    private static StorageCase CreateSmartPortCase()
    {
        var logger = new LoggerConfiguration().CreateLogger();
        var controller = new SmartPortCard(logger);
        controller.AddUnit(new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false), null, null);
        Assert.That(StorageControllerAdapter.TryCreate(controller, out IStorageController? storage), Is.True);
        return new StorageCase("SmartPort", storage!, unit: 1, imageExtension: ".po", imageBytes: 800 * 512, () =>
        {
            controller.Dispose();
            logger.Dispose();
        });
    }

    private static StorageCase CreateScsiCase()
    {
        var logger = new LoggerConfiguration().CreateLogger();
        var controller = new ScsiCard(logger);
        controller.AddUnit(new DriveDeclaration(1, VolumeKind.Floppy35, VolumeBacking.Image, null, null, null, true, false), null, null);
        Assert.That(StorageControllerAdapter.TryCreate(controller, out IStorageController? storage), Is.True);
        return new StorageCase("Scsi", storage!, unit: 1, imageExtension: ".po", imageBytes: 800 * 512, () =>
        {
            controller.Dispose();
            logger.Dispose();
        });
    }

    private void RunContractCase(StorageCase storageCase)
    {
        string tempRoot = Path.Join(Path.GetTempPath(), "bms-storage-contract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        string path = Path.Join(tempRoot, "image" + storageCase.ImageExtension);
        File.WriteAllBytes(path, new byte[storageCase.ImageBytes]);

        var factory = new DiskImageFactory();
        DiskImageOpenResult? open = null;
        try
        {
            open = factory.Open(path, forceReadOnly: false);
            storageCase.Storage.Mount(storageCase.Unit, open, path);
            StorageUnitSnapshot mounted = storageCase.Storage.GetUnitSnapshot(storageCase.Unit);
            Assert.That(mounted.HasMedia, Is.True, storageCase.Name);

            storageCase.Storage.Flush(storageCase.Unit);
            _ = storageCase.Storage.Eject(storageCase.Unit, new StorageEjectOptions(StorageEjectKind.Soft));

            StorageUnitSnapshot empty = storageCase.Storage.GetUnitSnapshot(storageCase.Unit);
            Assert.That(empty.HasMedia, Is.False, storageCase.Name);
        }
        finally
        {
            open?.Dispose();
            storageCase.Dispose();
            try
            {
                Directory.Delete(tempRoot, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort temp cleanup; a locked or already-removed directory must not fail the test.
            }
        }
    }

    private void RunTrackCapabilityCase(StorageCase storageCase, bool expectedSupported)
    {
        string tempRoot = Path.Join(Path.GetTempPath(), "bms-storage-capability-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        string path = Path.Join(tempRoot, "image" + storageCase.ImageExtension);
        File.WriteAllBytes(path, new byte[storageCase.ImageBytes]);

        var factory = new DiskImageFactory();
        DiskImageOpenResult? open = null;
        try
        {
            open = factory.Open(path, forceReadOnly: false);
            storageCase.Storage.Mount(storageCase.Unit, open, path);

            bool supported = storageCase.Storage.TryGetTrackAccess(storageCase.Unit, out StorageTrackAccess? access);
            Assert.That(supported, Is.EqualTo(expectedSupported), storageCase.Name);
            Assert.That(access, supported ? Is.Not.Null : Is.Null);

            _ = storageCase.Storage.Eject(storageCase.Unit, new StorageEjectOptions(StorageEjectKind.Soft));
        }
        finally
        {
            open?.Dispose();
            storageCase.Dispose();
            try
            {
                Directory.Delete(tempRoot, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort temp cleanup; a locked or already-removed directory must not fail the test.
            }
        }
    }

    private sealed class StorageCase : IDisposable
    {
        private readonly Action disposeAction;

        public StorageCase(string name, IStorageController storage, int unit, string imageExtension, int imageBytes, Action disposeAction)
        {
            this.Name = name;
            this.Storage = storage;
            this.Unit = unit;
            this.ImageExtension = imageExtension;
            this.ImageBytes = imageBytes;
            this.disposeAction = disposeAction;
        }

        public string Name { get; }

        public IStorageController Storage { get; }

        public int Unit { get; }

        public string ImageExtension { get; }

        public int ImageBytes { get; }

        public void Dispose()
        {
            this.disposeAction();
        }
    }
}