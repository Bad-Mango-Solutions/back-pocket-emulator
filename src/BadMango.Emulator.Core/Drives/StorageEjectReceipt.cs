// <copyright file="StorageEjectReceipt.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

/// <summary>
/// Result details for one storage-controller eject operation.
/// </summary>
/// <param name="Message">An optional informational message.</param>
public readonly record struct StorageEjectReceipt(string? Message)
{
    /// <summary>
    /// Gets the default successful receipt with no message.
    /// </summary>
    public static StorageEjectReceipt Completed { get; } = new(null);
}