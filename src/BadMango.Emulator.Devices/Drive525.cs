// <copyright file="Drive525.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Numerics;

using BadMango.Emulator.Core;
using BadMango.Emulator.Storage.Gcr;
using BadMango.Emulator.Storage.Media;

using Serilog;

/// <summary>
/// A 5.25" nibble mechanism: stepper, head, media, write-protect sense, and the nibble stream.
/// </summary>
/// <remarks>
/// <para>
/// Extracted from <see cref="DiskIIController"/> so a Disk II card and, later, an IWM core
/// drive the same mechanism through <see cref="IDriveLines"/>. The host still owns soft
/// switches, Q6/Q7, the motor timer, drive select, byte-ready gating, and when the settle
/// window opens. This type owns the phase response, the quarter-track, the cached track,
/// and the spin position.
/// </para>
/// <para>
/// <see cref="ResetTransientState"/> clears the head and the stream parser stage. It does
/// not release enable or write request, and it does not zero the cumulative address-field
/// and data-field counters. Those counters survive a head reset, matching the nested
/// mechanism this type replaced.
/// </para>
/// </remarks>
public sealed class Drive525 : IDriveLines
{
    /// <summary>
    /// Bytes captured after a data-field prologue: 343 6-and-2 nibbles plus two epilogue bytes.
    /// The third epilogue byte, <c>$EB</c>, is not required for RWTS acceptance.
    /// </summary>
    internal const int DataFieldCaptureLength = 345;

    private const int CyclesPerByte = DiskIIController.CyclesPerByte;

    /// <summary>Quarter-tracks assumed when no disk is mounted: 35 tracks × 4.</summary>
    private const int EmptyDriveQuarterTracks = 4 * 35;

    private readonly int index;

    private readonly ILogger logger;

    private readonly Action<int> onWritten;

    private readonly Action<int, int, IReadOnlyList<int>> onUndecoded;

    private int cachedQuarterTrack = -1;

    private ulong syncCarryCycles;

    /// <summary>
    /// Initializes a new instance of the <see cref="Drive525"/> class.
    /// </summary>
    /// <param name="driveIndex">Host unit token passed to <paramref name="written"/> and <paramref name="undecoded"/>.</param>
    /// <param name="logger">Logger used when a dirty-track write-back fails. Stored and reused; not re-contextualized.</param>
    /// <param name="written">Called after a dirty track is committed, with <paramref name="driveIndex"/>.</param>
    /// <param name="undecoded">
    /// Called when a whole-track write reports sectors that did not decode, with the unit token,
    /// the whole-track number, and the physical sector list.
    /// </param>
    /// <param name="maximumTrackCount">Maximum whole-track position the mechanism can reach.</param>
    /// <exception cref="ArgumentNullException">A delegate or <paramref name="logger"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="driveIndex"/> is negative.</exception>
    public Drive525(int driveIndex, ILogger logger, Action<int> written, Action<int, int, IReadOnlyList<int>> undecoded, int maximumTrackCount = 40)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(driveIndex);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(written);
        ArgumentNullException.ThrowIfNull(undecoded);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumTrackCount);

        this.index = driveIndex;
        this.logger = logger;
        this.onWritten = written;
        this.onUndecoded = undecoded;
        this.MaximumTrackCount = maximumTrackCount;
    }

    /// <summary>
    /// Gets the maximum track count the mechanical mechanism can reach.
    /// </summary>
    /// <value>The configured capability, defaulting to 40 tracks.</value>
    public int MaximumTrackCount { get; }

    /// <inheritdoc />
    public int PhaseLines { get; private set; }

    /// <inheritdoc />
    public bool DriveEnable { get; private set; }

    /// <inheritdoc />
    public bool WriteRequest { get; private set; }

    /// <summary>
    /// Gets or sets the mounted 5.25" medium. <see langword="null"/> means the drive is empty.
    /// </summary>
    /// <value>The current medium, or <see langword="null"/>.</value>
    public I525Media? Media { get; set; }

    /// <summary>
    /// Gets or sets the host path recorded for the mounted image.
    /// The mechanism stores the string and does not open it.
    /// </summary>
    /// <value>The image path, or <see langword="null"/> when the host did not supply one.</value>
    public string? ImagePath { get; set; }

    /// <summary>
    /// Gets the head position in quarter-tracks.
    /// </summary>
    /// <value>Zero after a mechanical reset. The stepper clamp is <c>0</c> through <c>quarterTrackCount − 4</c>.</value>
    public int QuarterTrack { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the cached track has nibbles that <see cref="Flush"/> has not committed.
    /// </summary>
    /// <value><see langword="true"/> after a storing <see cref="WriteData"/> until the cache is flushed or dropped.</value>
    public bool IsTrackDirty { get; private set; }

    /// <inheritdoc />
    public bool Sense => Media?.IsReadOnly == true;

    /// <summary>Gets the nibble index under the head.</summary>
    internal int SpinPosition { get; private set; }

    /// <summary>Gets the cached nibble buffer for the loaded or retained quarter-track, or <see langword="null"/> when none is loaded.</summary>
    internal byte[]? CachedTrack { get; private set; }

    /// <summary>Gets or sets the scheduler time of the last spin update.</summary>
    internal Cycle LastUpdateCycle { get; set; }

    /// <summary>Gets or sets the scheduler time before which a clocked read or write holds the head.</summary>
    internal Cycle SettleUntil { get; set; }

    /// <summary>Gets or sets the most recent nibble shifted into the three-byte window.</summary>
    internal byte SlidingW0 { get; set; }

    /// <summary>Gets or sets the middle nibble of the three-byte window.</summary>
    internal byte SlidingW1 { get; set; }

    /// <summary>Gets or sets the oldest nibble of the three-byte window.</summary>
    internal byte SlidingW2 { get; set; }

    /// <summary>Gets the 8-byte buffer that captures the vol/trk/sec/chk pairs after a <c>$D5 $AA $96</c> prologue.</summary>
    internal byte[] AddressParseBuffer { get; } = new byte[8];

    /// <summary>Gets or sets the address-field stage: <c>0</c> idle, <c>1..8</c> collecting.</summary>
    internal int AddressParseStage { get; set; }

    /// <summary>Gets or sets a value indicating whether an address field has been decoded since the last mechanical reset.</summary>
    internal bool HasObservedAddressField { get; set; }

    /// <summary>Gets or sets the volume from the latest decoded address field.</summary>
    internal int LastObservedVolume { get; set; }

    /// <summary>Gets or sets the track from the latest decoded address field.</summary>
    internal int LastObservedTrack { get; set; }

    /// <summary>Gets or sets the sector from the latest decoded address field.</summary>
    internal int LastObservedSector { get; set; }

    /// <summary>Gets or sets the checksum from the latest decoded address field.</summary>
    internal int LastObservedChecksum { get; set; }

    /// <summary>Gets or sets a value indicating whether the latest address-field checksum matched.</summary>
    internal bool LastObservedChecksumValid { get; set; }

    /// <summary>Gets or sets how many address fields have been decoded. Not cleared by <see cref="ResetTransientState"/>.</summary>
    internal long ObservedAddressFields { get; set; }

    /// <summary>Gets or sets how many decoded address fields had a bad checksum. Not cleared by <see cref="ResetTransientState"/>.</summary>
    internal long ObservedAddressFieldChecksumErrors { get; set; }

    /// <summary>Gets or sets fresh bytes the host has served since the head arrived on this quarter-track.</summary>
    internal long BytesServedOnCurrentTrack { get; set; }

    /// <summary>Gets the 345-byte buffer that captures the nibbles and epilogue after a <c>$D5 $AA $AD</c> prologue.</summary>
    internal byte[] DataParseBuffer { get; } = new byte[DataFieldCaptureLength];

    /// <summary>Gets or sets the data-field stage: <c>0</c> idle, <c>1..345</c> collecting.</summary>
    internal int DataParseStage { get; set; }

    /// <summary>Gets or sets a value indicating whether a paired address-to-data gap is being measured.</summary>
    internal bool DataPrologueGapActive { get; set; }

    /// <summary>Gets or sets the running byte count of the in-flight address-to-data gap.</summary>
    internal int DataPrologueGapBytes { get; set; }

    /// <summary>Gets or sets a value indicating whether any paired address-to-data gap has been recorded.</summary>
    internal bool HasMeasuredDataPrologueGap { get; set; }

    /// <summary>Gets or sets the most recent paired address-to-data gap, in bytes.</summary>
    internal int LastDataPrologueGapBytes { get; set; }

    /// <summary>Gets or sets the smallest paired address-to-data gap recorded.</summary>
    internal int MinDataPrologueGapBytes { get; set; }

    /// <summary>Gets or sets the largest paired address-to-data gap recorded.</summary>
    internal int MaxDataPrologueGapBytes { get; set; }

    /// <summary>Gets or sets how many data prologues have been seen. Not cleared by <see cref="ResetTransientState"/>.</summary>
    internal long ObservedDataPrologues { get; set; }

    /// <summary>Gets or sets how many data fields decoded with a zero checksum. Not cleared by <see cref="ResetTransientState"/>.</summary>
    internal long ObservedDataFieldDecodeSuccesses { get; set; }

    /// <summary>Gets or sets how many data fields failed the checksum. Not cleared by <see cref="ResetTransientState"/>.</summary>
    internal long ObservedDataFieldChecksumErrors { get; set; }

    /// <summary>Gets or sets how many data fields contained a nibble that is not valid 6-and-2. Not cleared by <see cref="ResetTransientState"/>.</summary>
    internal long ObservedDataFieldDecodeErrors { get; set; }

    /// <summary>Gets or sets how many data fields did not end in <c>$DE $AA</c>. Not cleared by <see cref="ResetTransientState"/>.</summary>
    internal long ObservedDataFieldEpilogueMismatches { get; set; }

    private byte[]? OtherTrackReadBuffer { get; set; }

    private int OtherTrackReadQuarter { get; set; } = -1;

    private bool OtherTrackWriteRejected { get; set; }

    /// <inheritdoc />
    public DriveStepResult SetPhaseLines(int phaseMask)
    {
        var newLatch = phaseMask & 0x0F;
        var newlyOn = newLatch & ~PhaseLines;
        PhaseLines = newLatch;
        if (newlyOn == 0)
        {
            return new DriveStepResult(DriveStepKind.Ignored, QuarterTrack, QuarterTrack, Delta: 0, Flushed: false);
        }

        // One Disk II access energizes one phase. Extra new bits stay latched; the step uses the lowest.
        var phase = BitOperations.TrailingZeroCount((uint)newlyOn);
        int currentPhase = (QuarterTrack >> 1) & 3;
        int diff = (phase - currentPhase) & 3;
        int delta = diff switch
        {
            1 => 2,
            3 => -2,
            _ => 0,
        };

        if (delta == 0)
        {
            return new DriveStepResult(DriveStepKind.NoMovement, QuarterTrack, QuarterTrack, Delta: 0, Flushed: false);
        }

        // Clamp at track 0 and the last even quarter-track that still maps to a real cylinder.
        // For a 35-track disk this is qt=136 (track 34); for a 36-track image (the occasional
        // extra outer cylinder) this is qt=140 (track 35). The stepper moves two quarter-tracks
        // at a time, so the highest reachable even index is quarterTrackCount - 4, from the
        // mounted geometry rather than a hard-coded 35-track constant. An earlier formula
        // clamped at 2 * trackCount - 2, which stopped the head at qt=68 (track $11) and made
        // every later track a permanent I/O ERROR: RWTS read the address field of the clamp
        // position instead of the requested track.
        var mediaTrackCount = Media is not null ? Media.Geometry.TrackCount : EmptyDriveQuarterTracks / 4;
        var effectiveTrackCount = Math.Min(mediaTrackCount, this.MaximumTrackCount);
        var maxQuarter = (effectiveTrackCount * 4) - 4;
        var stepped = QuarterTrack + delta;
        var newQuarter = stepped < 0 ? 0 : (stepped > maxQuarter ? maxQuarter : stepped);
        if (newQuarter == QuarterTrack)
        {
            return new DriveStepResult(DriveStepKind.NoMovement, QuarterTrack, QuarterTrack, delta, Flushed: false);
        }

        var flushed = OnTrackChanging();
        var oldQuarter = QuarterTrack;
        QuarterTrack = newQuarter;
        BytesServedOnCurrentTrack = 0;
        return new DriveStepResult(DriveStepKind.Moved, oldQuarter, newQuarter, delta, flushed);
    }

    /// <inheritdoc />
    public void SetDriveEnable(bool enabled) => DriveEnable = enabled;

    /// <inheritdoc />
    public void SetWriteRequest(bool asserted) => WriteRequest = asserted;

    /// <inheritdoc />
    public DriveWriteResult WriteData(byte data, Cycle? now)
    {
        if (!WriteRequest || Media is null || Media.IsReadOnly)
        {
            return default;
        }

        if (now is Cycle settledNow && SettleUntil > settledNow)
        {
            return default;
        }

        if (this.HasDirtyRetainedTrackAwayFromHead())
        {
            if (this.OtherTrackWriteRejected)
            {
                return default;
            }

            this.OtherTrackWriteRejected = true;
            if (!this.Flush())
            {
                return default;
            }
        }

        var loaded = EnsureTrackLoaded();

        // One strobe ships one nibble. DOS 3.3's aux loop is 31 cycles, its six-bit
        // loop is 32, and a self-sync byte is 40. All three are a single slot on a
        // byte-aligned track. Adding the elapsed byte count and then stepping one
        // more slot skips every other nibble. A gap of a full extra byte-time (the
        // shift register ran dry) is the only case that skips slots. The clock is
        // anchored to this strobe. A 40-cycle self-sync has eight extra cycles beyond
        // one 32-cycle slot; those cycles accumulate until they provide another $FF
        // slot every 32 cycles.
        ulong extraSlots = 0;
        if (now is Cycle clock)
        {
            var elapsed = (ulong)(clock - LastUpdateCycle);
            var wholeBytes = elapsed / CyclesPerByte;
            if (wholeBytes > 1)
            {
                var skip = wholeBytes - 1;
                SpinPosition = (int)(((ulong)SpinPosition + skip) % (ulong)CachedTrack!.Length);
                syncCarryCycles = 0;
            }
            else if (data == GcrEncoder.GapByte && elapsed > CyclesPerByte)
            {
                syncCarryCycles += elapsed - CyclesPerByte;
                extraSlots = syncCarryCycles / CyclesPerByte;
                syncCarryCycles %= CyclesPerByte;
            }

            LastUpdateCycle = clock;
        }

        CachedTrack![SpinPosition] = data;
        IsTrackDirty = true;
        SpinPosition = (SpinPosition + 1) % CachedTrack!.Length;
        for (ulong slot = 0; slot < extraSlots; slot++)
        {
            CachedTrack![SpinPosition] = GcrEncoder.GapByte;
            IsTrackDirty = true;
            SpinPosition = (SpinPosition + 1) % CachedTrack!.Length;
        }

        return new DriveWriteResult(Stored: true, TrackLoaded: loaded);
    }

    /// <inheritdoc />
    public DriveReadSample ReadData(Cycle? now)
    {
        if (!DriveEnable)
        {
            return new DriveReadSample(DriveReadKind.Disabled, 0, TrackLoaded: false);
        }

        if (Media is null)
        {
            return new DriveReadSample(DriveReadKind.NoMedia, 0, TrackLoaded: false);
        }

        if (now is Cycle settledNow && SettleUntil > settledNow)
        {
            return new DriveReadSample(DriveReadKind.Settling, 0, TrackLoaded: false);
        }

        if (this.HasDirtyRetainedTrackAwayFromHead())
        {
            var otherLoaded = this.EnsureOtherTrackReadBuffer();
            if (now is Cycle otherClock)
            {
                this.AdvanceSpin(otherClock, this.OtherTrackReadBuffer!.Length);
            }

            return new DriveReadSample(DriveReadKind.Data, this.OtherTrackReadBuffer![SpinPosition], otherLoaded);
        }

        var loaded = EnsureTrackLoaded();
        if (now is Cycle clock)
        {
            AdvanceSpin(clock);
        }

        return new DriveReadSample(DriveReadKind.Data, CachedTrack![SpinPosition], loaded);
    }

    /// <summary>
    /// Clears the head, the spin position, the phase latch, the track cache, and the
    /// in-progress stream-parser stage.
    /// </summary>
    /// <remarks>
    /// Enable, write request, and the cumulative address-field and data-field counters
    /// stay as they are. A hot-swap while the host still asserts enable must not drop
    /// that line, and a power-on reset relies on the host to release the lines itself.
    /// </remarks>
    public void ResetTransientState() => this.ResetTransientCore(preserveDirtyTrack: false);

    /// <summary>
    /// Writes a dirty cached track back to the medium.
    /// Storage failures are logged and the dirty flag and cached bytes are retained for a later retry.
    /// </summary>
    /// <returns><see langword="true"/> when a dirty track was written; <see langword="false"/> when there was nothing to write or the write failed and was retained.</returns>
    public bool Flush()
    {
        if (Media is null || !IsTrackDirty || CachedTrack is null || cachedQuarterTrack < 0)
        {
            return false;
        }

        try
        {
            FlushOrThrow();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            logger.Warning(ex, "DiskII: write-back of quarter-track {QuarterTrack} failed.", cachedQuarterTrack);
            return false;
        }
    }

    /// <summary>
    /// Writes a dirty cached track back to the medium and lets media failures propagate.
    /// </summary>
    /// <exception cref="InvalidOperationException">The medium rejected the write.</exception>
    /// <exception cref="ArgumentException">The medium rejected the track address or the buffer.</exception>
    /// <exception cref="IOException">The backing store failed.</exception>
    /// <exception cref="UnauthorizedAccessException">The host denied the write.</exception>
    public void FlushOrThrow()
    {
        if (Media is null || !IsTrackDirty || CachedTrack is null || cachedQuarterTrack < 0)
        {
            return;
        }

        Media.WriteTrack(cachedQuarterTrack, CachedTrack);
        if ((cachedQuarterTrack & 0x03) == 0 &&
            Media is ITrackWriteDiagnostic diagnostic &&
            diagnostic.LastWriteUndecodedSectors.Count > 0)
        {
            var track = cachedQuarterTrack >> 2;
            this.onUndecoded(this.index, track, diagnostic.LastWriteUndecodedSectors);
        }

        Media.Flush();
        IsTrackDirty = false;
        this.onWritten(this.index);
        this.ReleaseRetainedCacheIfHeadMoved();
    }

    /// <summary>
    /// Writes a dirty track back, then drops the cache so the next access reloads it.
    /// </summary>
    /// <remarks>
    /// When the write throws, the dirty flag and the cache stay as <see cref="FlushOrThrow"/> left them.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The medium rejected the write.</exception>
    /// <exception cref="ArgumentException">The medium rejected the track address or the buffer.</exception>
    /// <exception cref="IOException">The backing store failed.</exception>
    /// <exception cref="UnauthorizedAccessException">The host denied the write.</exception>
    public void InvalidateTrackCache()
    {
        FlushOrThrow();
        CachedTrack = null;
        cachedQuarterTrack = -1;
        IsTrackDirty = false;
        this.ClearOtherTrackReadState();
    }

    /// <summary>
    /// Determines whether the cached nibble track is the on-axis quarter-track of <paramref name="track"/>.
    /// </summary>
    /// <param name="track">The whole-track index.</param>
    /// <returns>
    /// <see langword="true"/> when the cache is loaded at quarter-track <c>track * 4</c>.
    /// An off-axis quarter-track of the same whole track is not a match.
    /// </returns>
    internal bool IsTrackCached(int track)
        => CachedTrack is not null && cachedQuarterTrack == track * 4;

    /// <summary>
    /// Drops a clean cache for the specified whole track without writing it back.
    /// </summary>
    /// <param name="track">The whole-track index.</param>
    internal void DropTrackCache(int track)
    {
        if (!IsTrackCached(track))
        {
            return;
        }

        if (IsTrackDirty)
        {
            throw new InvalidOperationException("Cannot drop a dirty track cache.");
        }

        CachedTrack = null;
        cachedQuarterTrack = -1;
        this.ClearOtherTrackReadState();
    }

    /// <summary>
    /// Copies the nibble image the read head would return for <paramref name="quarterTrack"/>.
    /// </summary>
    /// <param name="quarterTrack">The quarter-track to copy.</param>
    /// <param name="destination">The destination. Its length must equal <see cref="I525Media.OptimalTrackLength"/>.</param>
    /// <returns>
    /// <see langword="true"/> when the nibbles were copied. A dirty cache for that quarter-track
    /// is copied as stored. Any other dirty cache is committed with <see cref="Flush"/> before
    /// the requested quarter-track is loaded through the same cache the IWM read path uses.
    /// If that flush fails, the head still moves, the requested quarter-track is copied from
    /// the medium, and the retained dirty track stays cached.
    /// </returns>
    internal bool TryCopyQuarterTrack(int quarterTrack, Span<byte> destination)
    {
        I525Media? mounted = Media;
        if (mounted is null)
        {
            return false;
        }

        if ((uint)quarterTrack >= (uint)mounted.Geometry.QuarterTrackCount
            || destination.Length != mounted.OptimalTrackLength)
        {
            return false;
        }

        if (CachedTrack is not null && cachedQuarterTrack == quarterTrack)
        {
            if (CachedTrack.Length != destination.Length)
            {
                return false;
            }

            CachedTrack.AsSpan().CopyTo(destination);
            return true;
        }

        if (cachedQuarterTrack != quarterTrack)
        {
            this.Flush();
            if (!this.IsTrackDirty)
            {
                CachedTrack = null;
                cachedQuarterTrack = -1;
                this.ClearOtherTrackReadState();
            }
        }

        QuarterTrack = quarterTrack;
        this.OtherTrackWriteRejected = false;
        if (this.HasDirtyRetainedTrackAwayFromHead())
        {
            mounted.ReadTrack(quarterTrack, destination);
            this.ClearOtherTrackReadState();
            return true;
        }

        EnsureTrackLoaded();
        if (CachedTrack is null || CachedTrack.Length != destination.Length)
        {
            return false;
        }

        CachedTrack.AsSpan().CopyTo(destination);
        return true;
    }

    /// <summary>
    /// Advances the platter to <paramref name="now"/> in whole nibble-times.
    /// A null cache leaves the spin position unchanged.
    /// </summary>
    /// <param name="now">The scheduler time to catch the platter up to.</param>
    internal void AdvanceSpin(Cycle now)
    {
        if (CachedTrack is null)
        {
            return;
        }

        this.AdvanceSpin(now, CachedTrack.Length);
    }

    /// <summary>
    /// Resets the head, spin position, phase latch, and stream parser while keeping a dirty retained track.
    /// </summary>
    /// <remarks>
    /// Used after a reset flush that could not commit. A clean drive still drops its cache.
    /// </remarks>
    internal void ResetTransientStatePreservingDirtyTrack() => this.ResetTransientCore(preserveDirtyTrack: true);

    /// <summary>
    /// Loads the cached nibble buffer for the current quarter-track when it is not already loaded.
    /// </summary>
    /// <returns><see langword="true"/> when a load was performed.</returns>
    private bool EnsureTrackLoaded()
    {
        if (Media is null)
        {
            CachedTrack = null;
            cachedQuarterTrack = -1;
            return false;
        }

        if (CachedTrack is not null && cachedQuarterTrack == QuarterTrack)
        {
            return false;
        }

        if (this.HasDirtyRetainedTrackAwayFromHead())
        {
            return false;
        }

        var len = Media.OptimalTrackLength;
        if (CachedTrack is null || CachedTrack.Length != len)
        {
            CachedTrack = new byte[len];
        }

        Media.ReadTrack(QuarterTrack, CachedTrack);
        cachedQuarterTrack = QuarterTrack;
        IsTrackDirty = false;
        SpinPosition %= len;
        return true;
    }

    /// <summary>
    /// Flushes a dirty cache and drops it so the next read reloads the new quarter-track.
    /// </summary>
    /// <returns><see langword="true"/> when a dirty flush was performed.</returns>
    private bool OnTrackChanging()
    {
        var flushed = Flush();
        if (!this.IsTrackDirty)
        {
            CachedTrack = null;
            cachedQuarterTrack = -1;
        }

        this.ClearOtherTrackReadState();
        return flushed;
    }

    private bool HasDirtyRetainedTrackAwayFromHead()
        => this.IsTrackDirty && CachedTrack is not null && cachedQuarterTrack >= 0 && cachedQuarterTrack != QuarterTrack;

    private void ResetTransientCore(bool preserveDirtyTrack)
    {
        var keepDirtyTrack = preserveDirtyTrack && this.IsTrackDirty && CachedTrack is not null && cachedQuarterTrack >= 0;
        QuarterTrack = 0;
        SpinPosition = 0;
        PhaseLines = 0;
        if (!keepDirtyTrack)
        {
            CachedTrack = null;
            cachedQuarterTrack = -1;
            IsTrackDirty = false;
        }

        this.ClearOtherTrackReadState();
        LastUpdateCycle = Cycle.Zero;
        SettleUntil = Cycle.Zero;
        syncCarryCycles = 0;
        SlidingW0 = SlidingW1 = SlidingW2 = 0;
        AddressParseStage = 0;
        HasObservedAddressField = false;
        BytesServedOnCurrentTrack = 0;
        DataParseStage = 0;
        DataPrologueGapActive = false;
        DataPrologueGapBytes = 0;
        HasMeasuredDataPrologueGap = false;
    }

    private bool EnsureOtherTrackReadBuffer()
    {
        if (Media is null)
        {
            return false;
        }

        if (this.OtherTrackReadBuffer is not null && this.OtherTrackReadQuarter == QuarterTrack)
        {
            return false;
        }

        var len = Media.OptimalTrackLength;
        if (this.OtherTrackReadBuffer is null || this.OtherTrackReadBuffer.Length != len)
        {
            this.OtherTrackReadBuffer = new byte[len];
        }

        Media.ReadTrack(QuarterTrack, this.OtherTrackReadBuffer);
        this.OtherTrackReadQuarter = QuarterTrack;
        SpinPosition %= len;
        return true;
    }

    private void AdvanceSpin(Cycle now, int trackLength)
    {
        var elapsed = (ulong)(now - LastUpdateCycle);
        var byteAdvance = elapsed / CyclesPerByte;
        if (byteAdvance > 0)
        {
            SpinPosition = (int)(((ulong)SpinPosition + byteAdvance) % (ulong)trackLength);
            LastUpdateCycle += new Cycle(byteAdvance * CyclesPerByte);
        }
    }

    private void ReleaseRetainedCacheIfHeadMoved()
    {
        this.OtherTrackWriteRejected = false;
        if (cachedQuarterTrack == QuarterTrack)
        {
            return;
        }

        CachedTrack = null;
        cachedQuarterTrack = -1;
        this.ClearOtherTrackReadState();
    }

    private void ClearOtherTrackReadState()
    {
        this.OtherTrackReadBuffer = null;
        this.OtherTrackReadQuarter = -1;
        this.OtherTrackWriteRejected = false;
    }
}