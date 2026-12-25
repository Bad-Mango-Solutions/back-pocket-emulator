// <copyright file="FrameProviderOptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Options shared by every frame provider. Value equality lets a hub share one provided
/// frame between consumers whose options compare equal.
/// </summary>
/// <remarks>
/// Signal-level decode choices live on the derived records. Surface cosmetics such as
/// scanline gaps, phosphor softening, and picture dials belong to
/// <c>DisplaySurfaceOptions</c> on the subscriber side.
/// </remarks>
public abstract record FrameProviderOptions
{
}