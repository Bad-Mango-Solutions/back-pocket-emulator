// <copyright file="CrtMaskStyle.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

/// <summary>
/// Phosphor mask pattern used when <see cref="CrtShaderOptions.MaskStrength"/> is greater than zero.
/// </summary>
public enum CrtMaskStyle
{
    /// <summary>
    /// Vertical RGB aperture-grille stripes with a period of three logical destination pixels.
    /// </summary>
    ApertureGrille = 0,

    /// <summary>
    /// Staggered RGB shadow-mask triad dots.
    /// </summary>
    ShadowMask = 1,
}