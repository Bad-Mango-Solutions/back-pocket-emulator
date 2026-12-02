// <copyright file="RecoveredDiskEjectException.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

/// <summary>
/// Signals that an eject recovered from a closed image backend and still succeeded.
/// </summary>
internal sealed class RecoveredDiskEjectException : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RecoveredDiskEjectException"/> class.
    /// </summary>
    /// <param name="message">The user-facing recovery message.</param>
    public RecoveredDiskEjectException(string message)
        : base(message)
    {
    }
}