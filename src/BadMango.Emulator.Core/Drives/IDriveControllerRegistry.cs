// <copyright file="IDriveControllerRegistry.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

/// <summary>
/// The machine's registry of controllers that expose drives.
/// </summary>
/// <remarks>
/// A controller is hosted by a slot card or an <see cref="BadMango.Emulator.Bus.Interfaces.IMotherboardDevice"/>.
/// It is bound to zero or more logical slots and any number of opaque
/// <see cref="ControllerAddress"/> values, including an optional profile alias.
/// Lookup takes the address and does not ask the caller which form it is.
/// </remarks>
public interface IDriveControllerRegistry
{
    /// <summary>
    /// Gets the current bindings, one per controller, in registration order.
    /// </summary>
    IReadOnlyList<DriveControllerBinding> Bindings { get; }

    /// <summary>
    /// Replaces every address binding for <paramref name="controller"/>.
    /// </summary>
    /// <param name="controller">The object that exposes the drive set. The same instance is the lookup identity.</param>
    /// <param name="host">The slot card or motherboard device that owns <paramref name="controller"/>.</param>
    /// <param name="name">The display name used by <c>disk drives</c>.</param>
    /// <param name="addresses">
    /// The addresses that resolve to this drive set. An empty list removes the controller.
    /// A future address form is passed here without a registry change.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="controller"/>, <paramref name="host"/>, <paramref name="name"/>,
    /// or <paramref name="addresses"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="name"/> is empty or an address is repeated.</exception>
    /// <exception cref="InvalidOperationException">Thrown when another controller already owns one of the addresses.</exception>
    void Replace(object controller, object host, string name, IReadOnlyList<ControllerAddress> addresses);

    /// <summary>
    /// Replaces every address binding for <paramref name="controller"/> with the given logical slots and alias.
    /// </summary>
    /// <param name="controller">The object that exposes the drive set.</param>
    /// <param name="host">The slot card or motherboard device that owns <paramref name="controller"/>.</param>
    /// <param name="name">The display name used by <c>disk drives</c>.</param>
    /// <param name="logicalSlots">Logical slots guest software uses. May be empty when the alias is the only address.</param>
    /// <param name="alias">The optional profile id, or <see langword="null"/> when the controller has no alias.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="controller"/>, <paramref name="host"/>, <paramref name="name"/>,
    /// or <paramref name="logicalSlots"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">Thrown when a slot is repeated or <paramref name="alias"/> is not a valid alias.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when a logical slot is outside the peripheral range.</exception>
    /// <exception cref="InvalidOperationException">Thrown when another controller already owns one of the addresses.</exception>
    void Replace(object controller, object host, string name, IReadOnlyList<int> logicalSlots, string? alias);

    /// <summary>
    /// Removes every address binding for <paramref name="controller"/>.
    /// </summary>
    /// <param name="controller">The drive-set identity previously passed to <see cref="Replace(object, object, string, IReadOnlyList{ControllerAddress})"/>.</param>
    /// <returns><see langword="true"/> when a binding was removed.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="controller"/> is <see langword="null"/>.</exception>
    bool Remove(object controller);

    /// <summary>
    /// Resolves <paramref name="address"/> to the drive set bound to it.
    /// </summary>
    /// <param name="address">The opaque controller address.</param>
    /// <param name="binding">The binding when an entry exists.</param>
    /// <returns><see langword="true"/> when a controller is bound to <paramref name="address"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="address"/> is <see langword="null"/>.</exception>
    bool TryResolve(ControllerAddress address, out DriveControllerBinding? binding);
}