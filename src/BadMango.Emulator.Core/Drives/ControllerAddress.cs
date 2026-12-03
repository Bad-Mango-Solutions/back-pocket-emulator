// <copyright file="ControllerAddress.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

/// <summary>
/// Opaque address of a disk controller that exposes drives.
/// </summary>
/// <remarks>
/// <para>
/// Callers pass an address to <see cref="IDriveControllerRegistry.TryResolve"/> and do not
/// inspect which form it is. A logical slot and a profile alias are the forms shipped here.
/// A later form, such as a PCIe-style <c>bus:device.function</c>, is another subclass plus an
/// <see cref="IControllerAddressForm"/> registered with <see cref="DriveAddressParser"/>.
/// </para>
/// <para>
/// Equality is the registry key. Two addresses are equal only when they name the same
/// controller in the same form.
/// </para>
/// </remarks>
public abstract class ControllerAddress : IEquatable<ControllerAddress>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ControllerAddress"/> class.
    /// </summary>
    protected ControllerAddress()
    {
    }

    /// <summary>
    /// Gets the text of this address without the profile unit, such as <c>6</c> or <c>driveport</c>.
    /// </summary>
    public abstract string Display { get; }

    /// <summary>
    /// Gets the mid-sentence label, such as <c>slot 6</c> or <c>driveport</c>.
    /// </summary>
    public abstract string PhraseLabel { get; }

    /// <summary>
    /// Gets the start-of-sentence label, such as <c>Slot 6</c> or <c>driveport</c>.
    /// </summary>
    public abstract string SentenceLabel { get; }

    /// <summary>
    /// Determines whether two addresses name the same controller.
    /// </summary>
    /// <param name="left">The first address.</param>
    /// <param name="right">The second address.</param>
    /// <returns><see langword="true"/> when the addresses are equal.</returns>
    public static bool operator ==(ControllerAddress? left, ControllerAddress? right)
        => left is null ? right is null : left.Equals(right);

    /// <summary>
    /// Determines whether two addresses name different controllers.
    /// </summary>
    /// <param name="left">The first address.</param>
    /// <param name="right">The second address.</param>
    /// <returns><see langword="true"/> when the addresses are not equal.</returns>
    public static bool operator !=(ControllerAddress? left, ControllerAddress? right) => !(left == right);

    /// <summary>
    /// Determines whether this address names the same controller as <paramref name="other"/>.
    /// </summary>
    /// <param name="other">The address to compare.</param>
    /// <returns><see langword="true"/> when both addresses are the same form and value.</returns>
    public abstract bool Equals(ControllerAddress? other);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as ControllerAddress);

    /// <inheritdoc />
    public abstract override int GetHashCode();
}