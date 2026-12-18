// <copyright file="VideoPipelineExceptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Exceptions the video pipeline must not catch. Everything else is logged and counted.
/// </summary>
internal static class VideoPipelineExceptions
{
    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="ex"/> must propagate.
    /// </summary>
    /// <param name="ex">The exception a capture, scan, signal, or provide path observed.</param>
    /// <returns>
    /// <see langword="true"/> for <see cref="OutOfMemoryException"/>, <see cref="AccessViolationException"/>,
    /// <see cref="InvalidProgramException"/>, and <see cref="BadImageFormatException"/>.
    /// </returns>
    internal static bool IsCritical(Exception ex) =>
        ex is OutOfMemoryException
            or AccessViolationException
            or InvalidProgramException
            or BadImageFormatException;
}