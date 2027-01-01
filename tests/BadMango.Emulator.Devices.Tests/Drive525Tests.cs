// <copyright file="Drive525Tests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Core;
using BadMango.Emulator.Storage.Backends;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

using Serilog;

/// <summary>
/// Line-level tests for the extracted <see cref="Drive525"/> mechanism.
/// Media is a synthetic temp nibble image, created and removed in <c>try</c> / <c>finally</c>.
/// </summary>
[TestFixture]
public class Drive525Tests
{
    /// <summary>
    /// Energizing the next phase steps two quarter-tracks. Releasing a phase does not.
    /// The head clamps at quarter-track 0 and at the last whole track of a 35-track image.
    /// </summary>
    [Test]
    public void SetPhaseLines_StepsHalfTracks_AndClamps()
    {
        using var logger = NewLogger();
        WithTempNib(trackCount: 35, readOnly: false, media =>
        {
            var drive = new Drive525(0, logger, static _ => { }, static (_, _, _) => { });
            drive.Media = media;

            var opposite = drive.SetPhaseLines(1 << 2);
            Assert.Multiple(() =>
            {
                Assert.That(opposite.Kind, Is.EqualTo(DriveStepKind.NoMovement));
                Assert.That(drive.QuarterTrack, Is.EqualTo(0));
                Assert.That(drive.PhaseLines, Is.EqualTo(1 << 2));
            });

            var cleared = drive.SetPhaseLines(0);
            Assert.Multiple(() =>
            {
                Assert.That(cleared.Kind, Is.EqualTo(DriveStepKind.Ignored));
                Assert.That(drive.QuarterTrack, Is.EqualTo(0));
                Assert.That(drive.PhaseLines, Is.EqualTo(0));
            });

            var forward = Step(drive, direction: 1);
            Assert.Multiple(() =>
            {
                Assert.That(forward.Kind, Is.EqualTo(DriveStepKind.Moved));
                Assert.That(forward.OldQuarterTrack, Is.EqualTo(0));
                Assert.That(forward.NewQuarterTrack, Is.EqualTo(2));
                Assert.That(forward.Delta, Is.EqualTo(2));
                Assert.That(forward.Flushed, Is.False);
                Assert.That(drive.QuarterTrack, Is.EqualTo(2));
            });

            var held = drive.SetPhaseLines(0);
            Assert.Multiple(() =>
            {
                Assert.That(held.Kind, Is.EqualTo(DriveStepKind.Ignored));
                Assert.That(drive.QuarterTrack, Is.EqualTo(2));
            });

            var back = Step(drive, direction: -1);
            Assert.That(back.Kind, Is.EqualTo(DriveStepKind.Moved));
            Assert.That(drive.QuarterTrack, Is.EqualTo(0));

            var clamped = Step(drive, direction: -1);
            Assert.Multiple(() =>
            {
                Assert.That(clamped.Kind, Is.EqualTo(DriveStepKind.NoMovement));
                Assert.That(drive.QuarterTrack, Is.EqualTo(0));
            });

            // The backward clamp left phase 3 energized. A later forward pulse of that
            // same phase would be ignored, so drop the magnets before the long seek.
            drive.SetPhaseLines(0);
            DriveStepResult last = default;
            var steps = 0;
            while (drive.QuarterTrack < 136 && steps < 80)
            {
                last = Step(drive, direction: 1);
                steps++;
            }

            Assert.Multiple(() =>
            {
                Assert.That(steps, Is.EqualTo(68));
                Assert.That(last.Kind, Is.EqualTo(DriveStepKind.Moved));
                Assert.That(drive.QuarterTrack, Is.EqualTo(136));
            });

            var end = Step(drive, direction: 1);
            Assert.Multiple(() =>
            {
                Assert.That(end.Kind, Is.EqualTo(DriveStepKind.NoMovement));
                Assert.That(drive.QuarterTrack, Is.EqualTo(136));
            });
        });
    }

    /// <summary>
    /// A 36-track image clamps at quarter-track 140, the extra outer cylinder.
    /// </summary>
    [Test]
    public void SetPhaseLines_ClampsAtExtraCylinder_OnThirtySixTrackImage()
    {
        using var logger = NewLogger();
        WithTempNib(trackCount: 36, readOnly: false, media =>
        {
            var drive = new Drive525(0, logger, static _ => { }, static (_, _, _) => { });
            drive.Media = media;
            for (var i = 0; i < 80 && drive.QuarterTrack < 140; i++)
            {
                Step(drive, direction: 1);
            }

            Assert.That(drive.QuarterTrack, Is.EqualTo(140));
            var end = Step(drive, direction: 1);
            Assert.Multiple(() =>
            {
                Assert.That(end.Kind, Is.EqualTo(DriveStepKind.NoMovement));
                Assert.That(drive.QuarterTrack, Is.EqualTo(140));
            });
        });
    }

    /// <summary>A 40-track image reaches quarter-track 156 by default.</summary>
    [Test]
    public void SetPhaseLines_ClampsAtFortyTrackCylinder()
    {
        using var logger = NewLogger();
        WithTempNib(trackCount: 40, readOnly: false, media =>
        {
            var drive = new Drive525(0, logger, static _ => { }, static (_, _, _) => { });
            drive.Media = media;
            for (var i = 0; i < 80 && drive.QuarterTrack < 156; i++)
            {
                Step(drive, direction: 1);
            }

            Assert.That(drive.QuarterTrack, Is.EqualTo(156));
        });
    }

    /// <summary>A drive can declare a lower mechanical track capability.</summary>
    [Test]
    public void SetPhaseLines_LowerCapabilityClampsBelowMediaTrackCount()
    {
        using var logger = NewLogger();
        WithTempNib(trackCount: 40, readOnly: false, media =>
        {
            var drive = new Drive525(0, logger, static _ => { }, static (_, _, _) => { }, maximumTrackCount: 30);
            drive.Media = media;
            for (var i = 0; i < 80 && drive.QuarterTrack < 116; i++)
            {
                Step(drive, direction: 1);
            }

            Assert.That(drive.QuarterTrack, Is.EqualTo(116));
            Assert.That(drive.MaximumTrackCount, Is.EqualTo(30));
        });
    }

    /// <summary>
    /// Enable gates the read sample. A clock advances one nibble per
    /// <see cref="DiskIIController.CyclesPerByte"/>; a null clock does not, and it
    /// does not apply the settle window.
    /// </summary>
    [Test]
    public void DriveEnable_GatesRead_AndClockAdvancesOneNibblePerByte()
    {
        using var logger = NewLogger();
        var bare = new Drive525(0, logger, static _ => { }, static (_, _, _) => { });
        bare.SetDriveEnable(true);
        Assert.That(bare.ReadData(null).Kind, Is.EqualTo(DriveReadKind.NoMedia));

        WithTempNib(trackCount: 35, readOnly: false, media =>
        {
            var drive = new Drive525(0, logger, static _ => { }, static (_, _, _) => { });
            drive.Media = media;

            var blocked = drive.ReadData(new Cycle(DiskIIController.CyclesPerByte * 2));
            Assert.Multiple(() =>
            {
                Assert.That(drive.DriveEnable, Is.False);
                Assert.That(blocked.Kind, Is.EqualTo(DriveReadKind.Disabled));
                Assert.That(drive.SpinPosition, Is.EqualTo(0));
            });

            drive.SetDriveEnable(true);
            drive.SettleUntil = new Cycle(1_000_000);
            var unclocked = drive.ReadData(null);
            Assert.Multiple(() =>
            {
                Assert.That(unclocked.Kind, Is.EqualTo(DriveReadKind.Data));
                Assert.That(unclocked.TrackLoaded, Is.True);
                Assert.That(unclocked.Data, Is.EqualTo(0x80));
                Assert.That(drive.SpinPosition, Is.EqualTo(0));
            });

            var settling = drive.ReadData(new Cycle(10));
            Assert.Multiple(() =>
            {
                Assert.That(settling.Kind, Is.EqualTo(DriveReadKind.Settling));
                Assert.That(drive.SpinPosition, Is.EqualTo(0));
            });

            drive.SettleUntil = Cycle.Zero;
            var first = drive.ReadData(Cycle.Zero);
            var second = drive.ReadData(new Cycle(DiskIIController.CyclesPerByte));
            var held = drive.ReadData(new Cycle(DiskIIController.CyclesPerByte + 8));
            Assert.Multiple(() =>
            {
                Assert.That(first.Data, Is.EqualTo(0x80));
                Assert.That(first.TrackLoaded, Is.False);
                Assert.That(second.Data, Is.EqualTo(0x81));
                Assert.That(second.TrackLoaded, Is.False);
                Assert.That(held.Data, Is.EqualTo(0x81));
                Assert.That(drive.SpinPosition, Is.EqualTo(1));
            });

            drive.SetDriveEnable(false);
            var dropped = drive.ReadData(new Cycle(DiskIIController.CyclesPerByte * 4));
            Assert.Multiple(() =>
            {
                Assert.That(dropped.Kind, Is.EqualTo(DriveReadKind.Disabled));
                Assert.That(drive.SpinPosition, Is.EqualTo(1));
            });
        });
    }

    /// <summary>
    /// Write request stores a nibble and <see cref="Drive525.Flush"/> commits it.
    /// A clear write-request line, a write-protected image, and a settle window do not.
    /// </summary>
    [Test]
    public void WriteRequest_StoresNibble_AndSenseFollowsWriteProtect()
    {
        using var logger = NewLogger();
        var writes = 0;
        WithTempNib(trackCount: 35, readOnly: false, media =>
        {
            var drive = new Drive525(1, logger, _ => writes++, static (_, _, _) => { });
            drive.Media = media;
            Assert.That(drive.Sense, Is.False);

            drive.SetDriveEnable(true);
            var denied = drive.WriteData(0xD5, null);
            Assert.Multiple(() =>
            {
                Assert.That(drive.WriteRequest, Is.False);
                Assert.That(denied.Stored, Is.False);
                Assert.That(drive.IsTrackDirty, Is.False);
            });

            drive.SetWriteRequest(true);
            drive.SettleUntil = new Cycle(100);
            var settling = drive.WriteData(0xD5, new Cycle(50));
            Assert.That(settling.Stored, Is.False);

            drive.SettleUntil = Cycle.Zero;
            var stored = drive.WriteData(0xD5, null);
            Assert.Multiple(() =>
            {
                Assert.That(stored.Stored, Is.True);
                Assert.That(stored.TrackLoaded, Is.True);
                Assert.That(drive.IsTrackDirty, Is.True);
            });

            Assert.That(drive.Flush(), Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(writes, Is.EqualTo(1));
                Assert.That(drive.IsTrackDirty, Is.False);
                Assert.That(drive.Flush(), Is.False);
                Assert.That(writes, Is.EqualTo(1));
            });

            var buffer = new byte[GcrEncoder.StandardTrackLength];
            media.ReadTrack(0, buffer);
            Assert.Multiple(() =>
            {
                Assert.That(buffer[0], Is.EqualTo(0xD5));
                Assert.That(buffer[1], Is.EqualTo(0x81));
            });
        });

        WithTempNib(trackCount: 35, readOnly: true, media =>
        {
            var drive = new Drive525(0, logger, static _ => { }, static (_, _, _) => { });
            drive.Media = media;
            drive.SetWriteRequest(true);
            var rejected = drive.WriteData(0xD5, null);
            Assert.Multiple(() =>
            {
                Assert.That(drive.Sense, Is.True);
                Assert.That(rejected.Stored, Is.False);
                Assert.That(drive.IsTrackDirty, Is.False);
            });
        });
    }

    /// <summary>
    /// Four 40-cycle <c>$FF</c> strobes accumulate the eight extra cycles and insert one
    /// additional gap nibble, matching the Disk II self-sync carry.
    /// </summary>
    [Test]
    public void WriteData_SelfSyncCarry_InsertsExtraGapByte()
    {
        using var logger = NewLogger();
        WithTempNib(trackCount: 35, readOnly: false, media =>
        {
            var drive = new Drive525(0, logger, static _ => { }, static (_, _, _) => { });
            drive.Media = media;
            drive.SetWriteRequest(true);
            for (var strobe = 1; strobe <= 4; strobe++)
            {
                var written = drive.WriteData(GcrEncoder.GapByte, new Cycle((ulong)(strobe * 40)));
                Assert.That(written.Stored, Is.True);
            }

            Assert.Multiple(() =>
            {
                Assert.That(drive.CachedTrack![0], Is.EqualTo(GcrEncoder.GapByte));
                Assert.That(drive.CachedTrack[1], Is.EqualTo(GcrEncoder.GapByte));
                Assert.That(drive.CachedTrack[2], Is.EqualTo(GcrEncoder.GapByte));
                Assert.That(drive.CachedTrack[3], Is.EqualTo(GcrEncoder.GapByte));
                Assert.That(drive.CachedTrack[4], Is.EqualTo(GcrEncoder.GapByte));
                Assert.That(drive.CachedTrack[5], Is.EqualTo(0x85));
                Assert.That(drive.SpinPosition, Is.EqualTo(5));
            });
        });
    }

    /// <summary>
    /// Energizes the next or previous phase, then releases the current phase.
    /// </summary>
    /// <param name="drive">The mechanism to step.</param>
    /// <param name="direction"><c>1</c> to step forward, <c>-1</c> to step back.</param>
    /// <returns>The stepper result of the phase-on access.</returns>
    internal static DriveStepResult Step(Drive525 drive, int direction)
    {
        var current = (drive.QuarterTrack >> 1) & 3;
        var next = (current + direction) & 3;
        var result = drive.SetPhaseLines(drive.PhaseLines | (1 << next));
        drive.SetPhaseLines(drive.PhaseLines & ~(1 << current));
        return result;
    }

    private static Serilog.Core.Logger NewLogger() => new LoggerConfiguration().CreateLogger();

    private static void WithTempNib(int trackCount, bool readOnly, Action<I525Media> body)
    {
        var root = Path.Join(Path.GetTempPath(), "bpe-drive525-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Join(root, "disk.nib");
            var raw = new byte[trackCount * GcrEncoder.StandardTrackLength];
            for (var i = 0; i < GcrEncoder.StandardTrackLength; i++)
            {
                raw[i] = (byte)(0x80 | (i & 0x7F));
            }

            File.WriteAllBytes(path, raw);
            using var backend = new FileStorageBackend(path, readOnly);
            body(new NibbleImageMedia(backend, trackCount, writeProtected: readOnly));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}