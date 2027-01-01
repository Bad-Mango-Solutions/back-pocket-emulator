// <copyright file="Drive525FlushRetentionTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Storage.Media;
using BadMango.Unit.Components;

using Moq;

using Serilog;

/// <summary>
/// Regression tests for retaining a dirty <see cref="Drive525"/> track after a failed write-back.
/// </summary>
[TestFixture]
public sealed class Drive525FlushRetentionTests
{
    /// <summary>
    /// A failed flush keeps the dirty cache, logs one warning, and does not report a commit.
    /// </summary>
    /// <param name="writeTrackFails">Whether the injected error is thrown from <c>WriteTrack</c> rather than <c>Flush</c>.</param>
    /// <param name="errorKind">The storage error to inject.</param>
    [TestCase(true, "invalid")]
    [TestCase(true, "argument")]
    [TestCase(true, "io")]
    [TestCase(true, "unauthorized")]
    [TestCase(false, "invalid")]
    [TestCase(false, "argument")]
    [TestCase(false, "io")]
    [TestCase(false, "unauthorized")]
    public void Flush_FailedWriteBack_RetainsDirtyTrack(bool writeTrackFails, string errorKind)
    {
        using var setup = DefaultSetup();
        InjectFailure(setup.Media, writeTrackFails, CreateError(errorKind));

        var flushed = setup.Drive.Flush();

        Assert.Multiple(() =>
        {
            Assert.That(flushed, Is.False);
            Assert.That(setup.Drive.IsTrackDirty, Is.True);
            Assert.That(setup.Drive.CachedTrack![0], Is.EqualTo(0xD5));
            Assert.That(WarningCount(setup.Logger), Is.EqualTo(1));
            Assert.That(setup.WrittenCount, Is.Zero);
        });
    }

    /// <summary>
    /// After the storage error is cleared, a retry writes the retained bytes and a later flush is a no-op.
    /// </summary>
    [Test]
    public void Flush_AfterClearedFailure_RetriesAndCommitsLatestBytes()
    {
        using var setup = DefaultSetup();
        setup.Media.WriteTrackFailure = new IOException("write failed");
        Assert.That(setup.Drive.Flush(), Is.False);

        setup.Media.WriteTrackFailure = null;
        setup.Drive.WriteData(0xAA, now: null);
        var writesBeforeRetry = setup.Media.WriteTrackCallCount;

        Assert.Multiple(() =>
        {
            Assert.That(setup.Drive.Flush(), Is.True);
            Assert.That(setup.Media.Peek(0, 0), Is.EqualTo(0xD5));
            Assert.That(setup.Media.Peek(0, 1), Is.EqualTo(0xAA));
            Assert.That(setup.Drive.IsTrackDirty, Is.False);
            Assert.That(setup.WrittenCount, Is.EqualTo(1));
            Assert.That(setup.Drive.Flush(), Is.False);
            Assert.That(setup.Media.WriteTrackCallCount, Is.EqualTo(writesBeforeRetry + 1));
        });
    }

    /// <summary>
    /// <see cref="Drive525.FlushOrThrow"/> rethrows while the failure is active and commits after recovery.
    /// </summary>
    [Test]
    public void FlushOrThrow_AfterClearedFailure_RetriesAndCommitsLatestBytes()
    {
        using var setup = DefaultSetup();
        var failure = new IOException("write failed");
        setup.Media.WriteTrackFailure = failure;

        var thrown = Assert.Throws<IOException>(() => setup.Drive.FlushOrThrow());
        Assert.Multiple(() =>
        {
            Assert.That(thrown, Is.SameAs(failure));
            Assert.That(setup.Drive.IsTrackDirty, Is.True);
            Assert.That(setup.Drive.CachedTrack![0], Is.EqualTo(0xD5));
        });

        setup.Media.WriteTrackFailure = null;
        setup.Drive.WriteData(0xAA, now: null);
        setup.Drive.FlushOrThrow();
        var writesAfterCommit = setup.Media.WriteTrackCallCount;

        Assert.Multiple(() =>
        {
            Assert.That(setup.Media.Peek(0, 0), Is.EqualTo(0xD5));
            Assert.That(setup.Media.Peek(0, 1), Is.EqualTo(0xAA));
            Assert.That(setup.Drive.IsTrackDirty, Is.False);
            Assert.That(setup.WrittenCount, Is.EqualTo(1));
            setup.Drive.FlushOrThrow();
            Assert.That(setup.Media.WriteTrackCallCount, Is.EqualTo(writesAfterCommit));
        });
    }

    /// <summary>
    /// Reads of another quarter-track use that medium track and never retry the retained write-back.
    /// </summary>
    [Test]
    public void ReadData_OtherQuarterTrackAfterFailedFlush_ReadsMediumWithoutWriting()
    {
        using var setup = DefaultSetup();
        setup.Media.WriteTrackFailure = new IOException("write failed");
        Assert.That(setup.Drive.Flush(), Is.False);
        MoveToQuarterTrack(setup.Drive, 4);
        var readsBefore = setup.Media.ReadTrackCallCount;
        var writesBefore = setup.Media.WriteTrackCallCount;

        var first = setup.Drive.ReadData(now: null);
        var second = setup.Drive.ReadData(now: null);

        Assert.Multiple(() =>
        {
            Assert.That(first.Data, Is.EqualTo(0x91));
            Assert.That(second.Data, Is.EqualTo(0x91));
            Assert.That(first.TrackLoaded, Is.True);
            Assert.That(second.TrackLoaded, Is.False);
            Assert.That(setup.Drive.QuarterTrack, Is.EqualTo(4));
            Assert.That(setup.Media.ReadTrackCallCount, Is.EqualTo(readsBefore + 1));
            Assert.That(setup.Media.WriteTrackCallCount, Is.EqualTo(writesBefore));
            Assert.That(setup.Drive.IsTrackDirty, Is.True);
        });
    }

    /// <summary>
    /// Writes on another quarter-track retry the retained flush once, then reject further writes.
    /// </summary>
    [Test]
    public void WriteData_OtherQuarterTrackAfterFailedFlush_RetriesOnceThenRejects()
    {
        using var setup = DefaultSetup();
        setup.Media.WriteTrackFailure = new IOException("write failed");
        Assert.That(setup.Drive.Flush(), Is.False);
        MoveToQuarterTrack(setup.Drive, 4);
        var writesBefore = setup.Media.WriteTrackCallCount;
        var warningsBefore = WarningCount(setup.Logger);

        var first = setup.Drive.WriteData(0xAA, now: null);
        var second = setup.Drive.WriteData(0xAB, now: null);

        Assert.Multiple(() =>
        {
            Assert.That(first.Stored, Is.False);
            Assert.That(second.Stored, Is.False);
            Assert.That(setup.Media.WriteTrackCallCount, Is.EqualTo(writesBefore + 1));
            Assert.That(WarningCount(setup.Logger), Is.EqualTo(warningsBefore + 1));
            Assert.That(setup.Drive.CachedTrack![0], Is.EqualTo(0xD5));
            Assert.That(setup.Media.Peek(4, 0), Is.EqualTo(0x91));
            Assert.That(setup.Drive.IsTrackDirty, Is.True);
        });
    }

    /// <summary>
    /// Returning to the retained quarter-track lets later writes extend the dirty cache.
    /// </summary>
    [Test]
    public void WriteData_ReturnToRetainedTrack_ExtendsDirtyCache()
    {
        using var setup = DefaultSetup();
        setup.Media.WriteTrackFailure = new IOException("write failed");
        Assert.That(setup.Drive.Flush(), Is.False);
        MoveToQuarterTrack(setup.Drive, 4);
        MoveToQuarterTrack(setup.Drive, 0);

        var stored = setup.Drive.WriteData(0xAA, now: null);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Stored, Is.True);
            Assert.That(setup.Drive.CachedTrack![0], Is.EqualTo(0xD5));
            Assert.That(setup.Drive.CachedTrack[1], Is.EqualTo(0xAA));
        });

        setup.Media.WriteTrackFailure = null;
        Assert.That(setup.Drive.Flush(), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(setup.Media.Peek(0, 0), Is.EqualTo(0xD5));
            Assert.That(setup.Media.Peek(0, 1), Is.EqualTo(0xAA));
        });
    }

    /// <summary>
    /// A successful flush while the head is elsewhere writes the retained track and drops the cache.
    /// </summary>
    [Test]
    public void Flush_SuccessfulCommitAwayFromHead_ReleasesRetainedTrack()
    {
        using var setup = DefaultSetup();
        setup.Media.WriteTrackFailure = new IOException("write failed");
        Assert.That(setup.Drive.Flush(), Is.False);
        MoveToQuarterTrack(setup.Drive, 4);
        setup.Media.WriteTrackFailure = null;

        Assert.That(setup.Drive.Flush(), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(setup.Media.Peek(0, 0), Is.EqualTo(0xD5));
            Assert.That(setup.Drive.QuarterTrack, Is.EqualTo(4));
            Assert.That(setup.Drive.CachedTrack, Is.Null);
        });

        var slot = setup.Drive.SpinPosition;
        var stored = setup.Drive.WriteData(0xAA, now: null);
        Assert.That(stored.Stored, Is.True);
        Assert.That(setup.Drive.Flush(), Is.True);
        Assert.That(setup.Media.Peek(4, slot), Is.EqualTo(0xAA));
    }

    /// <summary>
    /// The first write on another quarter-track commits the retained track, then stores the new nibble.
    /// </summary>
    [Test]
    public void WriteData_OtherQuarterTrackAfterRecovery_CommitsRetainedThenStores()
    {
        using var setup = DefaultSetup();
        setup.Media.WriteTrackFailure = new IOException("write failed");
        Assert.That(setup.Drive.Flush(), Is.False);
        MoveToQuarterTrack(setup.Drive, 4);
        setup.Media.WriteTrackFailure = null;

        var slot = setup.Drive.SpinPosition;
        var stored = setup.Drive.WriteData(0xAA, now: null);

        Assert.Multiple(() =>
        {
            Assert.That(stored.Stored, Is.True);
            Assert.That(setup.Media.Peek(0, 0), Is.EqualTo(0xD5));
            Assert.That(setup.Drive.CachedTrack![slot], Is.EqualTo(0xAA));
            Assert.That(setup.Drive.IsTrackDirty, Is.True);
        });
    }

    /// <summary>
    /// A quarter-track copy after a failed flush reads the requested medium track and keeps the retained bytes.
    /// </summary>
    [Test]
    public void TryCopyQuarterTrack_AfterFailedFlush_CopiesRequestedTrackAndKeepsRetained()
    {
        using var setup = DefaultSetup();
        setup.Media.WriteTrackFailure = new IOException("write failed");
        Assert.That(setup.Drive.Flush(), Is.False);

        var other = new byte[setup.Media.OptimalTrackLength];
        var retained = new byte[setup.Media.OptimalTrackLength];

        Assert.Multiple(() =>
        {
            Assert.That(setup.Drive.TryCopyQuarterTrack(4, other), Is.True);
            Assert.That(other[0], Is.EqualTo(0x91));
            Assert.That(setup.Drive.IsTrackDirty, Is.True);
            Assert.That(setup.Drive.TryCopyQuarterTrack(0, retained), Is.True);
            Assert.That(retained[0], Is.EqualTo(0xD5));
        });
    }

    /// <summary>
    /// IWM reset keeps a dirty track that could not be flushed, then a later flush writes the retained quarter-track.
    /// </summary>
    [Test]
    public void Reset_FailedFlush_PreservesDirtyTrackUntilRetry()
    {
        using var media = new SyntheticTrackMedia();
        var logger = Generator.Log();
        var drive = new Drive525(0, logger.Object, static _ => { }, static (_, _, _) => { });
        drive.Media = media;
        var block = new IwmRegisterBlock(logger.Object, motorSettleCycles: 0, motorOffDelayCycles: 0);
        block.SupplyDrives([drive]);
        drive.SetWriteRequest(true);
        MoveToQuarterTrack(drive, 4);
        Assert.That(drive.WriteData(0xD5, now: null).Stored, Is.True);
        media.WriteTrackFailure = new IOException("write failed");

        block.Reset();

        Assert.Multiple(() =>
        {
            Assert.That(drive.QuarterTrack, Is.EqualTo(0));
            Assert.That(drive.IsTrackDirty, Is.True);
        });

        media.WriteTrackFailure = null;
        block.Flush(0);
        Assert.That(media.Peek(4, 0), Is.EqualTo(0xD5));
    }

    /// <summary>
    /// Drive switching under a write failure leaves the outgoing drive dirty.
    /// </summary>
    [Test]
    public void SelectDrive_FailedFlush_LeavesOutgoingDriveDirty()
    {
        using var setup = DefaultSetup();
        using var otherMedia = new SyntheticTrackMedia();
        var other = new Drive525(1, setup.Logger.Object, static _ => { }, static (_, _, _) => { });
        other.Media = otherMedia;
        var block = new IwmRegisterBlock(setup.Logger.Object, motorSettleCycles: 0, motorOffDelayCycles: 0);
        block.SupplyDrives([setup.Drive, other]);
        setup.Media.WriteTrackFailure = new IOException("write failed");

        block.SelectDrive(1);

        Assert.That(setup.Drive.IsTrackDirty, Is.True);
        Assert.That(setup.Drive.CachedTrack![0], Is.EqualTo(0xD5));
    }

    /// <summary>
    /// Motor-off under a write failure leaves the selected drive dirty.
    /// </summary>
    [Test]
    public void MotorOff_FailedFlush_LeavesDriveDirty()
    {
        using var setup = DefaultSetup();
        var access = Access();
        var block = new IwmRegisterBlock(setup.Logger.Object, motorSettleCycles: 0, motorOffDelayCycles: 0);
        block.SupplyDrives([setup.Drive]);
        block.Write(0x09, 0, in access);
        setup.Media.WriteTrackFailure = new IOException("write failed");

        block.Write(0x08, 0, in access);

        Assert.That(block.IsMotorOn, Is.False);
        Assert.That(setup.Drive.IsTrackDirty, Is.True);
        Assert.That(setup.Drive.CachedTrack![0], Is.EqualTo(0xD5));
    }

    private static Setup DefaultSetup()
    {
        var media = new SyntheticTrackMedia();
        var logger = Generator.Log();
        var written = 0;
        var drive = new Drive525(0, logger.Object, _ => written++, static (_, _, _) => { });
        drive.Media = media;
        drive.SetDriveEnable(true);
        drive.SetWriteRequest(true);
        Assert.That(drive.WriteData(0xD5, now: null).Stored, Is.True);
        return new Setup(drive, media, logger, () => written);
    }

    private static void MoveToQuarterTrack(Drive525 drive, int quarterTrack)
    {
        while (drive.QuarterTrack < quarterTrack)
        {
            Drive525Tests.Step(drive, direction: 1);
        }

        while (drive.QuarterTrack > quarterTrack)
        {
            Drive525Tests.Step(drive, direction: -1);
        }
    }

    private static void InjectFailure(SyntheticTrackMedia media, bool writeTrackFails, Exception error)
    {
        media.WriteTrackFailure = writeTrackFails ? error : null;
        media.FlushFailure = writeTrackFails ? null : error;
    }

    private static Exception CreateError(string errorKind) => errorKind switch
    {
        "invalid" => new InvalidOperationException("write rejected"),
        "argument" => new ArgumentException("bad track"),
        "io" => new IOException("disk full"),
        "unauthorized" => new UnauthorizedAccessException("denied"),
        _ => throw new ArgumentOutOfRangeException(nameof(errorKind), errorKind, "Unknown storage error."),
    };

    private static int WarningCount(Mock<ILogger> logger)
        => logger.Invocations.Count(invocation => invocation.Method.Name == "Warning");

    private static BusAccess Access() => new(
        Address: 0,
        Value: 0,
        WidthBits: 8,
        Mode: BusAccessMode.Decomposed,
        EmulationFlag: true,
        Intent: AccessIntent.DataRead,
        SourceId: 0,
        Cycle: 0,
        Flags: AccessFlags.None);

    private sealed class Setup : IDisposable
    {
        private readonly Func<int> writtenCount;

        public Setup(Drive525 drive, SyntheticTrackMedia media, Mock<ILogger> logger, Func<int> writtenCount)
        {
            this.Drive = drive;
            this.Media = media;
            this.Logger = logger;
            this.writtenCount = writtenCount;
        }

        public Drive525 Drive { get; }

        public SyntheticTrackMedia Media { get; }

        public Mock<ILogger> Logger { get; }

        public int WrittenCount => this.writtenCount();

        public void Dispose() => this.Media.Dispose();
    }
}