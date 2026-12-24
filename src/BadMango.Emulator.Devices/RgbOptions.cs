// <copyright file="RgbOptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Options for an RGB monitor. The property initializer is the exact v1 default.
/// </summary>
public sealed record RgbOptions : FrameProviderOptions
{
    /// <summary>
    /// Gets the Video-7 6-color hi-res decode. Other RGB modes ignore this choice.
    /// </summary>
    /// <value><see cref="Video7HiResDecode.SelectiveFill"/> is the default.</value>
    public Video7HiResDecode HiResDecode { get; init; } = Video7HiResDecode.SelectiveFill;
}