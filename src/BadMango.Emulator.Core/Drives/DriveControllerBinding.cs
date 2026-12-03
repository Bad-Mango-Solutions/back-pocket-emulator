// <copyright file="DriveControllerBinding.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

/// <summary>
/// One registered drive set: the controller, the device that hosts it, and the addresses that reach it.
/// </summary>
/// <remarks>
/// Two logical slots on one binding reach the same drive set. A host that answers slot 5 and slot 6
/// with different drives registers two bindings. The address list can also carry a form other than
/// a logical slot or a profile alias; those addresses still resolve through
/// <see cref="IDriveControllerRegistry.TryResolve"/>.
/// </remarks>
public sealed class DriveControllerBinding
{
    private readonly int[] logicalSlots;
    private readonly ControllerAddress[] addresses;

    /// <summary>
    /// Initializes a new instance of the <see cref="DriveControllerBinding"/> class.
    /// </summary>
    /// <param name="controller">The object that exposes the drive set.</param>
    /// <param name="host">The slot card or motherboard device that owns <paramref name="controller"/>.</param>
    /// <param name="name">The display name.</param>
    /// <param name="logicalSlots">Logical slots published by this binding. May be empty.</param>
    /// <param name="alias">The profile alias, or <see langword="null"/>.</param>
    /// <param name="addresses">Every address that resolves to <paramref name="controller"/>.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="controller"/>, <paramref name="host"/>, <paramref name="name"/>,
    /// <paramref name="logicalSlots"/>, or <paramref name="addresses"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="name"/> or <paramref name="addresses"/> is empty.</exception>
    public DriveControllerBinding(
        object controller,
        object host,
        string name,
        IReadOnlyList<int> logicalSlots,
        string? alias,
        IReadOnlyList<ControllerAddress> addresses)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(logicalSlots);
        ArgumentNullException.ThrowIfNull(addresses);
        if (addresses.Count == 0)
        {
            throw new ArgumentException("A drive controller binding needs at least one address.", nameof(addresses));
        }

        Controller = controller;
        Host = host;
        Name = name;
        Alias = alias;
        this.logicalSlots = [.. logicalSlots];
        this.addresses = [.. addresses];
    }

    /// <summary>
    /// Gets the object that exposes the drive set.
    /// </summary>
    public object Controller { get; }

    /// <summary>
    /// Gets the slot card or motherboard device that owns <see cref="Controller"/>.
    /// </summary>
    public object Host { get; }

    /// <summary>
    /// Gets the display name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the logical slots published by this binding.
    /// </summary>
    public IReadOnlyList<int> LogicalSlots => logicalSlots;

    /// <summary>
    /// Gets the profile alias, or <see langword="null"/> when the binding has none.
    /// </summary>
    public string? Alias { get; }

    /// <summary>
    /// Gets every address that resolves to <see cref="Controller"/>.
    /// </summary>
    public IReadOnlyList<ControllerAddress> Addresses => addresses;

    /// <summary>
    /// Gets the first logical slot, or zero when this binding is reached only by another address form.
    /// </summary>
    public int PrimarySlot => logicalSlots.Length == 0 ? 0 : logicalSlots[0];
}