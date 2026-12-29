// <copyright file="UnixPollResult.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Result of waiting for a POSIX descriptor to become readable.
/// </summary>
internal enum UnixPollResult
{
    /// <summary>
    /// The wait timed out with no data.
    /// </summary>
    Timeout,

    /// <summary>
    /// The descriptor has bytes to read.
    /// </summary>
    Readable,

    /// <summary>
    /// The peer hung up and no data is available.
    /// </summary>
    Hangup,
}