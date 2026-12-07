// <copyright file="DrivePortFloppyMountTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Storage;
using BadMango.Emulator.Storage.Backends;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

using Moq;

using Serilog;

/// <summary>
/// Re-insert, eject, and flush failure behavior for a DrivePort 5.25" unit.
/// Media is a synthetic temp nibble image, created and removed in <c>try</c> / <c>finally</c>.
/// </summary>
[TestFixture]
public sealed class DrivePortFloppyMountTests
{
    private const byte OriginalNibble = 0x80;
    private const byte WrittenNibble = 0xD5;
    private const int ProfileUnit = 1;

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
        Action<DrivePortCard, FailWriteFileBackend, I525Media, I525Media, string, string> body)
    {
        string root = Path.Join(Path.GetTempPath(), "bpe-driveport-flush-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string mountedPath = WriteNib(root, "mounted.nib");
            string replacementPath = WriteNib(root, "replacement.nib");
            using Serilog.Core.Logger logger = new LoggerConfiguration().CreateLogger();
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

    private static void DirtySelectedTrack(DrivePortCard card)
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
        io.Write(0xED, WrittenNibble, in access);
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
        }

        /// <inheritdoc />
        public void Flush()
        {
            ThrowIfRejected();
            inner.Flush();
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
}