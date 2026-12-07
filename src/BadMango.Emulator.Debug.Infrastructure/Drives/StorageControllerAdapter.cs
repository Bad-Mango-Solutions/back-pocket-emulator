// <copyright file="StorageControllerAdapter.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Drives;

using System.Diagnostics.CodeAnalysis;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Storage;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Adapts controller shapes to <see cref="IStorageController"/> for debugger flows.
/// </summary>
internal static class StorageControllerAdapter
{
    /// <summary>
    /// Attempts to adapt one controller object to <see cref="IStorageController"/>.
    /// </summary>
    /// <param name="controller">The controller object.</param>
    /// <param name="storageController">The adapted storage controller when successful.</param>
    /// <returns><see langword="true"/> when the controller can be adapted.</returns>
    public static bool TryCreate(object controller, [NotNullWhen(true)] out IStorageController? storageController)
    {
        ArgumentNullException.ThrowIfNull(controller);
        if (controller is IStorageController storage)
        {
            storageController = storage;
            return true;
        }

        if (controller is IDiskController disk)
        {
            storageController = new DiskControllerStorageAdapter(disk);
            return true;
        }

        if (controller is IBlockDeviceController block)
        {
            storageController = new BlockDeviceStorageAdapter(block);
            return true;
        }

        storageController = null;
        return false;
    }

    private sealed class DiskControllerStorageAdapter : IStorageController
    {
        private readonly IDiskController disk;

        public DiskControllerStorageAdapter(IDiskController disk)
        {
            ArgumentNullException.ThrowIfNull(disk);
            this.disk = disk;
        }

        public UnitTable UnitTable => BuildUnitTable();

        public void Mount(int profileUnit, DiskImageOpenResult openResult, string resolvedPath)
        {
            ArgumentNullException.ThrowIfNull(openResult);
            ArgumentException.ThrowIfNullOrWhiteSpace(resolvedPath);
            int driveIndex = this.GetDriveIndex(profileUnit);
            I525Media? media = openResult switch
            {
                Image525AndBlockResult both => both.TrackMedia,
                Image525Result trackOnly => trackOnly.Media,
                _ => null,
            };
            if (media is null)
            {
                throw new InvalidOperationException(
                    $"Image '{resolvedPath}' has no 5.25\" track view (format: {openResult.Format}); cannot mount on drive {profileUnit} (floppy525).");
            }

            this.disk.Mount(driveIndex, media, resolvedPath);
        }

        public StorageEjectReceipt Eject(int profileUnit, StorageEjectOptions options)
        {
            _ = options;
            int driveIndex = this.GetDriveIndex(profileUnit);
            bool ejected = this.disk.Eject(driveIndex);
            if (!ejected)
            {
                throw new InvalidOperationException($"Eject of drive {profileUnit} rejected.");
            }

            return StorageEjectReceipt.Completed;
        }

        public void Flush(int profileUnit)
        {
            this.disk.Flush(this.GetDriveIndex(profileUnit));
        }

        public StorageUnitSnapshot GetUnitSnapshot(int profileUnit)
        {
            int driveIndex = this.GetDriveIndex(profileUnit);
            DriveSnapshot snapshot = this.disk.GetDriveSnapshot(driveIndex);
            return new StorageUnitSnapshot(
                Kind: VolumeKind.Floppy525,
                Removable: true,
                HasMedia: snapshot.HasMedia,
                WriteProtect: snapshot.WriteProtect,
                MountedImagePath: snapshot.MountedImagePath,
                Geometry: snapshot.Geometry,
                BlockCount: null,
                Selected: snapshot.Selected,
                MotorOn: snapshot.MotorOn,
                PhaseLatch: (byte)snapshot.PhaseLatch,
                QuarterTrack: snapshot.QuarterTrack,
                MotorOffPending: snapshot.MotorOffPending,
                SmartPortUnit: null);
        }

        public bool TryGetTrackAccess(int profileUnit, [NotNullWhen(true)] out StorageTrackAccess? trackAccess)
        {
            int driveIndex = this.GetDriveIndex(profileUnit);
            DriveSnapshot snapshot = this.disk.GetDriveSnapshot(driveIndex);
            I525Media? media = this.disk.GetMedia(driveIndex);
            if (media is null)
            {
                trackAccess = null;
                return false;
            }

            trackAccess = new StorageTrackAccess(media, snapshot);
            return true;
        }

        private int GetDriveIndex(int profileUnit)
        {
            if (profileUnit < 1 || profileUnit > this.disk.DriveCount)
            {
                throw new ArgumentOutOfRangeException(nameof(profileUnit), profileUnit, $"Drive must be in 1..{this.disk.DriveCount}; got {profileUnit}.");
            }

            return profileUnit - 1;
        }

        private UnitTable BuildUnitTable()
        {
            var declarations = new List<DriveDeclaration>(this.disk.DriveCount);
            for (int index = 0; index < this.disk.DriveCount; index++)
            {
                declarations.Add(new DriveDeclaration(
                    index + 1,
                    VolumeKind.Floppy525,
                    VolumeBacking.Image,
                    null,
                    null,
                    null,
                    Removable: true,
                    WriteProtect: false,
                    Floppy525Mode.Nibble));
            }

            return UnitTable.Create(declarations);
        }
    }

    private sealed class BlockDeviceStorageAdapter : IStorageController
    {
        private readonly IBlockDeviceController block;

        public BlockDeviceStorageAdapter(IBlockDeviceController block)
        {
            ArgumentNullException.ThrowIfNull(block);
            this.block = block;
        }

        public UnitTable UnitTable => BuildUnitTable(this.block);

        public void Mount(int profileUnit, DiskImageOpenResult openResult, string resolvedPath)
        {
            ArgumentNullException.ThrowIfNull(openResult);
            ArgumentException.ThrowIfNullOrWhiteSpace(resolvedPath);
            int index = profileUnit - 1;
            BlockUnitSnapshot unit = this.block.GetUnit(index);
            if (!unit.Removable)
            {
                throw new InvalidOperationException($"Drive {profileUnit} is not removable (kind: {unit.Kind}).");
            }

            IBlockMedia? media = openResult switch
            {
                Image525AndBlockResult both => both.BlockMedia,
                ImageBlockResult blockOnly => blockOnly.Media,
                _ => null,
            };
            if (media is null)
            {
                throw new InvalidOperationException(
                    $"Image '{resolvedPath}' has no block view (format: {openResult.Format}); cannot mount on drive {profileUnit} ({unit.Kind}).");
            }

            if (BlockDriveMediaSizes.HasCompatibilityList(unit.Kind.ToString())
                && !BlockDriveMediaSizes.IsAllowed(unit.Kind.ToString(), media.BlockCount))
            {
                throw new InvalidOperationException(
                    "Mount rejected: " + BlockDriveMediaSizes.FormatMountRejection("Drive", profileUnit, unit.Kind.ToString(), media.BlockCount));
            }

            if (unit.HasMedia)
            {
                this.block.Flush(index);
            }

            this.block.Mount(index, media, resolvedPath, unit.Removable);
        }

        public StorageEjectReceipt Eject(int profileUnit, StorageEjectOptions options)
        {
            int index = profileUnit - 1;
            BlockUnitSnapshot before = this.block.GetUnit(index);
            if (!before.Removable)
            {
                throw new InvalidOperationException($"Drive {profileUnit} is not removable (kind: {before.Kind}).");
            }

            if (!before.HasMedia)
            {
                throw new InvalidOperationException($"Drive {profileUnit} is already empty.");
            }

            EjectKind ejectKind = options.Kind == StorageEjectKind.Force ? EjectKind.Force : EjectKind.Soft;
            bool ejected = this.block.Eject(index, ejectKind);
            if (!ejected)
            {
                throw new InvalidOperationException(options.Kind == StorageEjectKind.Force
                    ? $"Force-eject of drive {profileUnit} was rejected."
                    : $"Eject of drive {profileUnit} rejected: unit is busy (image remains mounted).");
            }

            return StorageEjectReceipt.Completed;
        }

        public void Flush(int profileUnit)
        {
            int index = profileUnit - 1;
            BlockUnitSnapshot unit = this.block.GetUnit(index);
            if (!unit.HasMedia)
            {
                throw new InvalidOperationException($"Drive {profileUnit} is empty; nothing to flush.");
            }

            this.block.Flush(index);
        }

        public StorageUnitSnapshot GetUnitSnapshot(int profileUnit)
        {
            BlockUnitSnapshot unit = this.block.GetUnit(profileUnit - 1);
            return new StorageUnitSnapshot(
                Kind: unit.Kind,
                Removable: unit.Removable,
                HasMedia: unit.HasMedia,
                WriteProtect: unit.WriteProtect,
                MountedImagePath: unit.ImagePath,
                Geometry: null,
                BlockCount: unit.HasMedia ? unit.BlockCount : null,
                Selected: false,
                MotorOn: false,
                PhaseLatch: 0,
                QuarterTrack: 0,
                MotorOffPending: false,
                SmartPortUnit: profileUnit);
        }

        public bool TryGetTrackAccess(int profileUnit, [NotNullWhen(true)] out StorageTrackAccess? trackAccess)
        {
            _ = profileUnit;
            trackAccess = null;
            return false;
        }

        private static UnitTable BuildUnitTable(IBlockDeviceController block)
        {
            var declarations = new List<DriveDeclaration>(block.UnitCount);
            for (int index = 0; index < block.UnitCount; index++)
            {
                BlockUnitSnapshot unit;
                try
                {
                    unit = block.GetUnit(index);
                }
                catch (ArgumentOutOfRangeException)
                {
                    break;
                }

                declarations.Add(new DriveDeclaration(
                    index + 1,
                    unit.Kind,
                    VolumeBacking.Image,
                    null,
                    null,
                    unit.BlockCount == 0 ? null : unit.BlockCount,
                    unit.Removable,
                    unit.WriteProtect,
                    unit.Kind == VolumeKind.Floppy525 ? Floppy525Mode.Block : Floppy525Mode.Auto));
            }

            return declarations.Count == 0 ? UnitTable.Empty : UnitTable.Create(declarations);
        }
    }
}