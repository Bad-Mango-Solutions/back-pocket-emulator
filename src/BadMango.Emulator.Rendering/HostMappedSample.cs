// <copyright file="HostMappedSample.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Host.Contracts;

/// <summary>
/// One mapped presentation sample and the packed buffers it owns.
/// </summary>
public sealed class HostMappedSample : IDisposable
{
    private IDisposable? ownedBuffers;

    /// <summary>
    /// Initializes a new instance of the <see cref="HostMappedSample"/> class.
    /// </summary>
    /// <param name="sample">The host sample.</param>
    /// <param name="ownedBuffers">Packed storage owned by this sample, or <see langword="null"/>.</param>
    internal HostMappedSample(HostPresentationSample sample, IDisposable? ownedBuffers)
    {
        Sample = sample;
        this.ownedBuffers = ownedBuffers;
    }

    /// <summary>
    /// Gets the host sample.
    /// </summary>
    public HostPresentationSample Sample { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        ownedBuffers?.Dispose();
        ownedBuffers = null;
    }

    /// <summary>
    /// Transfers buffer ownership to a publication slot.
    /// </summary>
    /// <returns>The owned buffers, or <see langword="null"/>.</returns>
    internal IDisposable? DetachBuffers()
    {
        IDisposable? owned = ownedBuffers;
        ownedBuffers = null;
        return owned;
    }
}