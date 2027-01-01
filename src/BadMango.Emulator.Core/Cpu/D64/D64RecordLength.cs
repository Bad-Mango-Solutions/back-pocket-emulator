// <copyright file="D64RecordLength.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Shared length check for firmware §4 partition records.
/// </summary>
internal static class D64RecordLength
{
    /// <summary>
    /// Throws when <paramref name="length"/> is not <paramref name="expected"/>.
    /// </summary>
    /// <param name="length">The supplied record length.</param>
    /// <param name="expected">The required record length.</param>
    /// <param name="paramName">The parameter name for the exception.</param>
    /// <param name="recordName">The record name used in the exception message.</param>
    internal static void Require(int length, int expected, string paramName, string recordName)
    {
        if (length != expected)
        {
            throw new ArgumentException($"{recordName} length must be {expected} bytes.", paramName);
        }
    }
}