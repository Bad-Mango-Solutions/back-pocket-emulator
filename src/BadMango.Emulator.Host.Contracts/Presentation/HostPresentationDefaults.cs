// <copyright file="HostPresentationDefaults.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts;

/// <summary>
/// Default presentation metadata used when a publisher or an older stream omits the field.
/// </summary>
public static class HostPresentationDefaults
{
    /// <summary>
    /// Opaque black border, BGRA8888.
    /// </summary>
    public const uint BorderColor = 0xFF000000;

    /// <summary>
    /// Default source pixel-aspect horizontal term. Pocket2e reports <c>1:2</c>.
    /// </summary>
    public const int PixelAspectX = 1;

    /// <summary>
    /// Default source pixel-aspect vertical term. Pocket2e reports <c>1:2</c>.
    /// </summary>
    public const int PixelAspectY = 2;

    /// <summary>
    /// Default composite output name when a client omits one.
    /// </summary>
    public const string CompositeOutputName = "composite";

    /// <summary>
    /// Default RGB output name.
    /// </summary>
    public const string RgbOutputName = "rgb";

    /// <summary>
    /// Default composite word stride for the Pocket2e 560-dot layout.
    /// </summary>
    public const int CompositeStrideWords = 9;
}