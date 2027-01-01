// <copyright file="HostProcessExceptions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Diagnostics;

using System.Reflection;

/// <summary>
/// Shared filter for exceptions a host process reports as a startup or runtime failure.
/// The process boundary reports cancellation and startup or reflection failures before
/// exiting or abandoning startup. D64 containment lets those failures escape to this
/// outer boundary and contains missing-key failures from hypervisor callouts.
/// </summary>
public static class HostProcessExceptions
{
    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="exception"/> is a failure a host executable handles.
    /// </summary>
    /// <param name="exception">The exception to classify.</param>
    /// <returns><see langword="true"/> when the host should log the failure and exit.</returns>
    public static bool IsHostFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return IsCommonFailure(exception)
            || exception is OperationCanceledException
                or AggregateException
                or TypeInitializationException
                or TargetInvocationException;
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="exception"/> is a failure shared by the host and D64 filters.
    /// </summary>
    /// <param name="exception">The exception to classify.</param>
    /// <returns><see langword="true"/> when the exception is on the common list.</returns>
    internal static bool IsCommonFailure(Exception? exception) =>
        exception is InvalidOperationException
            or ArgumentException
            or IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or FormatException;
}