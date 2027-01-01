// <copyright file="D64ContainableException.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using BadMango.Emulator.Core.Diagnostics;

/// <summary>
/// Shared filter for host callout failures that become <c>HVCALL</c> Failed instead of crashing.
/// D64 containment lets cancellation and startup or reflection failures escape to the
/// process boundary, and contains missing-key failures from hypervisor callouts.
/// The process boundary reports cancellation and those startup or reflection failures
/// before exiting or abandoning startup.
/// </summary>
internal static class D64ContainableException
{
    /// <summary>
    /// Determines whether <paramref name="exception"/> is a realistic host-callout failure.
    /// </summary>
    /// <param name="exception">The exception to test.</param>
    /// <returns><see langword="true"/> when the failure should be contained.</returns>
    internal static bool IsContainable(Exception exception) =>
        HostProcessExceptions.IsCommonFailure(exception) || exception is KeyNotFoundException;
}