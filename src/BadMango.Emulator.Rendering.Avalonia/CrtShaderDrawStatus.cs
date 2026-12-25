// <copyright file="CrtShaderDrawStatus.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Avalonia;

/// <summary>
/// Outcome of one CRT shader custom draw.
/// </summary>
public enum CrtShaderDrawStatus
{
    /// <summary>
    /// The shader ran on a GPU-backed Skia context.
    /// </summary>
    DrawnGpu = 0,

    /// <summary>
    /// The shader ran on a raster Skia surface because <c>GrContext</c> was null.
    /// </summary>
    DrawnRaster = 1,

    /// <summary>
    /// No Skia lease was available. The caller should present the plain CRT surface.
    /// </summary>
    MissingLease = 2,

    /// <summary>
    /// SkSL compilation failed. The caller should present the plain CRT surface.
    /// </summary>
    CompileFailed = 3,

    /// <summary>
    /// The shader could not be drawn for another reason. The caller should present the plain CRT surface.
    /// </summary>
    DrawFailed = 4,
}