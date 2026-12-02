// <copyright file="DiskEjectReceipt.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// Describes a successful disk eject.
/// </summary>
/// <param name="RecoveryMessage">
/// The plain message when the image file was already closed and the drive was still marked empty.
/// <see langword="null"/> for an ordinary eject. The eject succeeded in either case.
/// </param>
public sealed record DiskEjectReceipt(string? RecoveryMessage)
{
    /// <summary>
    /// Gets a receipt for an eject that did not need the closed-backend recovery message.
    /// </summary>
    public static DiskEjectReceipt Completed { get; } = new(RecoveryMessage: null);
}