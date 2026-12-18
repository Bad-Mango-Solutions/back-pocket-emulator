// <copyright file="HubLeasePool.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using Interfaces;

/// <summary>
/// Growing pool of frame or signal slots for one hub cache.
/// </summary>
/// <remarks>
/// <para>
/// Starts at <see cref="InitialBufferCount"/> buffers and grows on demand to
/// <see cref="MaxBufferCount"/>. Buffers are exact-length arrays, or one signal object
/// per slot, owned here. Not <c>ArrayPool&lt;T&gt;.Shared</c> and not <c>IMemoryOwner&lt;T&gt;</c>.
/// </para>
/// <para>
/// The hub calls every method under its lock. Slot locks are nested inside that lock.
/// A buffer is handed out only when <see cref="FrameSlot.IsFree"/> is true, which means
/// its holder table is empty and it is not the latest cache entry.
/// </para>
/// </remarks>
internal sealed class HubLeasePool
{
    /// <summary>
    /// Buffers allocated when the pool is constructed.
    /// </summary>
    internal const int InitialBufferCount = 3;

    /// <summary>
    /// Upper bound. A further acquire fails and counts <see cref="VideoPipelineStats.PoolExhausted"/>.
    /// </summary>
    internal const int MaxBufferCount = 8;

    private readonly FrameSlot?[] slots = new FrameSlot[MaxBufferCount];
    private readonly IVideoSignal?[] signals = new IVideoSignal[MaxBufferCount];
    private readonly int pixelLength;
    private readonly Func<IVideoSignal>? createSignal;
    private int created;

    /// <summary>
    /// Initializes a new instance of the <see cref="HubLeasePool"/> class.
    /// </summary>
    /// <param name="pixelLength">
    /// Exact pixel length of each frame buffer. Zero means each slot holds a signal instead.
    /// </param>
    /// <param name="createSignal">
    /// Builds one signal object per slot. Required when <paramref name="pixelLength"/> is zero,
    /// and omitted for a frame pool.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="pixelLength"/> is negative.</exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when a signal pool is constructed without <paramref name="createSignal"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when a frame pool is given <paramref name="createSignal"/>.
    /// </exception>
    internal HubLeasePool(int pixelLength, Func<IVideoSignal>? createSignal)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pixelLength);
        if (pixelLength == 0)
        {
            ArgumentNullException.ThrowIfNull(createSignal);
        }
        else if (createSignal is not null)
        {
            throw new ArgumentException("A frame pool does not create signals.", nameof(createSignal));
        }

        this.pixelLength = pixelLength;
        this.createSignal = createSignal;
        for (int i = 0; i < InitialBufferCount; i++)
        {
            AddBuffer();
        }
    }

    /// <summary>
    /// Gets the exact pixel length of each frame buffer.
    /// </summary>
    /// <value>Zero for a signal pool.</value>
    internal int PixelLength { get => pixelLength; }

    /// <summary>
    /// Gets the signal stored in the first slot, used to check the output's signal type.
    /// </summary>
    /// <value>The prototype signal, or <see langword="null"/> for a frame pool.</value>
    internal IVideoSignal? Prototype { get => signals[0]; }

    /// <summary>
    /// Returns a slot whose holder table is empty and which is not cached, growing the pool when it can.
    /// </summary>
    /// <param name="slot">The free slot when this method returns <see langword="true"/>.</param>
    /// <param name="signal">The signal object paired with <paramref name="slot"/>, or <see langword="null"/> for a frame.</param>
    /// <returns><see langword="false"/> when all <see cref="MaxBufferCount"/> buffers are still held or cached.</returns>
    internal bool TryTakeFree(out FrameSlot? slot, out IVideoSignal? signal)
    {
        for (int i = 0; i < created; i++)
        {
            FrameSlot candidate = slots[i]!;
            if (candidate.IsFree)
            {
                slot = candidate;
                signal = signals[i];
                return true;
            }
        }

        if (created < MaxBufferCount)
        {
            int index = created;
            AddBuffer();
            slot = slots[index];
            signal = signals[index];
            return true;
        }

        slot = null;
        signal = null;
        return false;
    }

    /// <summary>
    /// Sums the holder tables of every slot that has been created.
    /// </summary>
    /// <returns>The number of outstanding leases in this pool.</returns>
    internal long CountHolders()
    {
        long count = 0;
        for (int i = 0; i < created; i++)
        {
            count += slots[i]!.HolderCount;
        }

        return count;
    }

    private void AddBuffer()
    {
        slots[created] = new FrameSlot(pixelLength);
        signals[created] = createSignal?.Invoke();
        created++;
    }
}