// <copyright file="D64ContainableException.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Shared filter for host callout failures that become <c>HVCALL</c> Failed instead of crashing.
/// </summary>
internal static class D64ContainableException
{
    /// <summary>
    /// Determines whether <paramref name="exception"/> is a realistic host-callout failure.
    /// </summary>
    /// <param name="exception">The exception to test.</param>
    /// <returns><see langword="true"/> when the failure should be contained.</returns>
    internal static bool IsContainable(Exception exception) =>
        exception is InvalidOperationException
            or ArgumentException
            or NotSupportedException
            or IOException
            or UnauthorizedAccessException
            or ObjectDisposedException
            or FormatException
            or KeyNotFoundException;
}