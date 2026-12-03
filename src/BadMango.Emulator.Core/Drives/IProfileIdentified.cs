// <copyright file="IProfileIdentified.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

/// <summary>
/// A device that can be addressed by the optional profile <c>id</c> alias.
/// </summary>
/// <remarks>
/// Slot cards and motherboard devices that expose drives implement this. The profile
/// <c>id</c> is not the device <c>name</c>: <c>name</c> is a display label, and <c>id</c>
/// is the left-hand side of <c>alias:unit</c>.
/// </remarks>
public interface IProfileIdentified
{
    /// <summary>
    /// Gets or sets the profile alias, or <see langword="null"/> when the device has none.
    /// </summary>
    string? ProfileId { get; set; }
}