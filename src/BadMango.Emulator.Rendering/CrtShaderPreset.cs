// <copyright file="CrtShaderPreset.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

/// <summary>
/// Named CRT shader preset. <see cref="Custom"/> means the strengths no longer match a named preset.
/// </summary>
public enum CrtShaderPreset
{
    /// <summary>
    /// All shader strengths are zero. The GPU pass is skipped.
    /// </summary>
    Off = 0,

    /// <summary>
    /// Light glow, curvature, and aperture-grille mask.
    /// </summary>
    Subtle = 1,

    /// <summary>
    /// Stronger glow, curvature, and aperture-grille mask. Shown as Classic CRT.
    /// </summary>
    Classic = 2,

    /// <summary>
    /// Strengths or mask style no longer match a named preset.
    /// </summary>
    Custom = 3,
}