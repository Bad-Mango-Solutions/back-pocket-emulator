// <copyright file="SyntheticTrackMedia.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Storage.Backends;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// In-memory 5.25" medium that wraps <see cref="NibbleImageMedia"/> over <see cref="RamStorageBackend"/>.
/// Track <c>t</c> is filled with byte <c>0x90 + t</c>. Write and flush failures are injectable.
/// </summary>
internal sealed class SyntheticTrackMedia : I525Media, IDisposable
{
    private const int TrackCount = 35;

    private readonly RamStorageBackend backing;

    private readonly NibbleImageMedia inner;

    /// <summary>
    /// Initializes a new instance of the <see cref="SyntheticTrackMedia"/> class.
    /// </summary>
    public SyntheticTrackMedia()
    {
        var image = new byte[TrackCount * GcrEncoder.StandardTrackLength];
        for (var track = 0; track < TrackCount; track++)
        {
            image.AsSpan(track * GcrEncoder.StandardTrackLength, GcrEncoder.StandardTrackLength)
                .Fill((byte)(0x90 + track));
        }

        this.backing = new RamStorageBackend(image);
        this.inner = new NibbleImageMedia(this.backing, TrackCount);
    }

    /// <inheritdoc />
    public DiskGeometry Geometry => this.inner.Geometry;

    /// <inheritdoc />
    public int OptimalTrackLength => this.inner.OptimalTrackLength;

    /// <inheritdoc />
    public bool IsReadOnly => this.inner.IsReadOnly;

    /// <summary>
    /// Gets or sets the exception thrown by <see cref="WriteTrack"/> when non-null.
    /// </summary>
    public Exception? WriteTrackFailure { get; set; }

    /// <summary>
    /// Gets or sets the exception thrown by <see cref="Flush"/> when non-null.
    /// </summary>
    public Exception? FlushFailure { get; set; }

    /// <summary>Gets how many times <see cref="ReadTrack"/> was called.</summary>
    public int ReadTrackCallCount { get; private set; }

    /// <summary>Gets how many times <see cref="WriteTrack"/> was called.</summary>
    public int WriteTrackCallCount { get; private set; }

    /// <summary>Gets how many times <see cref="Flush"/> was called.</summary>
    public int FlushCallCount { get; private set; }

    /// <summary>Gets how many <see cref="WriteTrack"/> calls reached the wrapped medium.</summary>
    public int SuccessfulWriteCount { get; private set; }

    /// <summary>Gets how many <see cref="Flush"/> calls reached the wrapped medium.</summary>
    public int SuccessfulFlushCount { get; private set; }

    /// <summary>Gets the quarter-tracks successfully written to the wrapped medium.</summary>
    public List<int> WrittenQuarterTracks { get; } = [];

    /// <summary>
    /// Creates one of the four storage errors used by the flush-retention tests.
    /// </summary>
    /// <param name="errorKind">One of <c>invalid</c>, <c>argument</c>, <c>io</c>, or <c>unauthorized</c>.</param>
    /// <returns>The matching storage exception.</returns>
    public static Exception CreateStorageError(string errorKind) => errorKind switch
    {
        "invalid" => new InvalidOperationException("write rejected"),
        "argument" => new ArgumentException("bad track"),
        "io" => new IOException("disk full"),
        "unauthorized" => new UnauthorizedAccessException("denied"),
        _ => throw new ArgumentOutOfRangeException(nameof(errorKind), errorKind, "Unknown storage error."),
    };

    /// <inheritdoc />
    public void ReadTrack(int quarterTrack, Span<byte> destination)
    {
        this.ReadTrackCallCount++;
        this.inner.ReadTrack(quarterTrack, destination);
    }

    /// <inheritdoc />
    public void WriteTrack(int quarterTrack, ReadOnlySpan<byte> source)
    {
        this.WriteTrackCallCount++;
        if (this.WriteTrackFailure is Exception failure)
        {
            throw failure;
        }

        this.inner.WriteTrack(quarterTrack, source);
        this.SuccessfulWriteCount++;
        this.WrittenQuarterTracks.Add(quarterTrack);
    }

    /// <inheritdoc />
    public void Flush()
    {
        this.FlushCallCount++;
        if (this.FlushFailure is Exception failure)
        {
            throw failure;
        }

        this.inner.Flush();
        this.SuccessfulFlushCount++;
    }

    /// <summary>
    /// Reads one nibble from the wrapped medium without affecting the call counters.
    /// </summary>
    /// <param name="quarterTrack">The quarter-track to sample.</param>
    /// <param name="index">The nibble index on that quarter-track.</param>
    /// <returns>The stored nibble.</returns>
    public byte Peek(int quarterTrack, int index)
    {
        var buffer = new byte[this.OptimalTrackLength];
        this.inner.ReadTrack(quarterTrack, buffer);
        return buffer[index];
    }

    /// <inheritdoc />
    public void Dispose() => this.backing.Dispose();
}