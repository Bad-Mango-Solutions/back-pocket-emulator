// <copyright file="IFramePresenter.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using BadMango.Emulator.Devices;

/// <summary>
/// Presents BGRA8888 frames into a destination buffer.
/// </summary>
/// <remarks>
/// Strides are in pixels, the same unit <see cref="VideoFrameInfo.Stride"/> uses.
/// The caller keeps ownership of a <see cref="VideoFrame"/> and disposes it.
/// </remarks>
public interface IFramePresenter : IDisposable
{
    /// <summary>
    /// Gets the presenter width in pixels.
    /// </summary>
    int Width { get; }

    /// <summary>
    /// Gets the presenter height in pixels.
    /// </summary>
    int Height { get; }

    /// <summary>
    /// Copies a leased frame into the presenter.
    /// </summary>
    /// <param name="frame">The leased frame. The caller keeps ownership and disposes it.</param>
    void Present(VideoFrame frame);

    /// <summary>
    /// Copies pixels into the presenter.
    /// </summary>
    /// <param name="pixels">The BGRA8888 source pixels.</param>
    /// <param name="stride">The source row stride in pixels.</param>
    void Present(ReadOnlySpan<uint> pixels, int stride);

    /// <summary>
    /// Fills the presenter with a single color.
    /// </summary>
    /// <param name="color">The BGRA8888 fill color.</param>
    void Clear(uint color);

    /// <summary>
    /// Changes the presenter size, recreating the destination buffer when needed.
    /// </summary>
    /// <param name="width">The new width in pixels.</param>
    /// <param name="height">The new height in pixels.</param>
    void Resize(int width, int height);
}