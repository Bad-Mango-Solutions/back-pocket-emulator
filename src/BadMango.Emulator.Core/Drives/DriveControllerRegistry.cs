// <copyright file="DriveControllerRegistry.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;

/// <summary>
/// In-memory <see cref="IDriveControllerRegistry"/> owned by one machine.
/// </summary>
public sealed class DriveControllerRegistry : IDriveControllerRegistry
{
    private readonly Dictionary<ControllerAddress, object> byAddress = [];
    private readonly Dictionary<object, DriveControllerBinding> byController = new(ReferenceEqualityComparer.Instance);
    private readonly List<DriveControllerBinding> order = [];

    /// <inheritdoc />
    public IReadOnlyList<DriveControllerBinding> Bindings => order;

    /// <summary>
    /// Publishes <paramref name="controller"/> under its current logical slot and profile alias.
    /// </summary>
    /// <param name="context">The machine context. Registration is skipped when it has no registry.</param>
    /// <param name="controller">The slot card or other object that exposes the drives. It is also the host.</param>
    /// <param name="slotNumber">The logical slot, or a value outside 1..7 when the controller has no slot yet.</param>
    /// <param name="alias">The optional profile id.</param>
    /// <remarks>
    /// Slot cards call this from initialization and from the slot-number setter. Profile builds
    /// initialize a card before the slot manager assigns its slot, so the first call may publish
    /// only the alias and the setter publishes the slot.
    /// </remarks>
    public static void Sync(IEventContext? context, object controller, int slotNumber, string? alias)
    {
        ArgumentNullException.ThrowIfNull(controller);
        if (context?.GetComponent<IDriveControllerRegistry>() is not IDriveControllerRegistry registry)
        {
            return;
        }

        string name = controller is IPeripheral peripheral ? peripheral.Name : controller.GetType().Name;
        int[] slots = slotNumber is >= PeripheralSlots.Minimum and <= PeripheralSlots.Maximum
            ? [slotNumber]
            : [];
        registry.Replace(controller, controller, name, slots, string.IsNullOrWhiteSpace(alias) ? null : alias);
    }

    /// <summary>
    /// Drops <paramref name="controller"/> from the registry on <paramref name="context"/>, when one is present.
    /// </summary>
    /// <param name="context">The machine context.</param>
    /// <param name="controller">The drive-set identity to remove.</param>
    public static void Detach(IEventContext? context, object controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        context?.GetComponent<IDriveControllerRegistry>()?.Remove(controller);
    }

    /// <inheritdoc />
    public void Replace(object controller, object host, string name, IReadOnlyList<int> logicalSlots, string? alias)
    {
        ArgumentNullException.ThrowIfNull(logicalSlots);
        var addresses = new List<ControllerAddress>(logicalSlots.Count + 1);
        var seen = new HashSet<int>();
        foreach (int slot in logicalSlots)
        {
            if (slot < PeripheralSlots.Minimum || slot > PeripheralSlots.Maximum)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(logicalSlots),
                    $"Logical slot {slot} is outside {PeripheralSlots.Minimum}..{PeripheralSlots.Maximum}.");
            }

            if (!seen.Add(slot))
            {
                throw new ArgumentException($"Logical slot {slot} is listed more than once.", nameof(logicalSlots));
            }

            addresses.Add(new LogicalSlotAddress(slot));
        }

        if (!string.IsNullOrWhiteSpace(alias))
        {
            addresses.Add(new ProfileAliasAddress(alias));
        }

        Replace(controller, host, name, addresses);
    }

    /// <inheritdoc />
    public void Replace(object controller, object host, string name, IReadOnlyList<ControllerAddress> addresses)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(addresses);

        ControllerAddress[] copy = [.. addresses];
        var distinct = new HashSet<ControllerAddress>();
        foreach (ControllerAddress address in copy)
        {
            ArgumentNullException.ThrowIfNull(address);
            if (!distinct.Add(address))
            {
                throw new ArgumentException($"Address '{address.Display}' is listed more than once.", nameof(addresses));
            }

            if (byAddress.TryGetValue(address, out object? owner) && !ReferenceEquals(owner, controller))
            {
                throw new InvalidOperationException(
                    $"Disk controller address '{address.Display}' is already registered.");
            }
        }

        Remove(controller);
        if (copy.Length == 0)
        {
            return;
        }

        var slots = new List<int>();
        string? alias = null;
        foreach (ControllerAddress address in copy)
        {
            if (address is LogicalSlotAddress slot)
            {
                slots.Add(slot.Slot);
                continue;
            }

            if (address is ProfileAliasAddress profile && alias is null)
            {
                alias = profile.Alias;
            }
        }

        var binding = new DriveControllerBinding(controller, host, name, slots, alias, copy);
        byController.Add(controller, binding);
        order.Add(binding);
        foreach (ControllerAddress address in copy)
        {
            byAddress.Add(address, controller);
        }
    }

    /// <inheritdoc />
    public bool Remove(object controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        if (!byController.Remove(controller, out DriveControllerBinding? binding))
        {
            return false;
        }

        order.Remove(binding);
        foreach (ControllerAddress address in binding.Addresses)
        {
            byAddress.Remove(address);
        }

        return true;
    }

    /// <inheritdoc />
    public bool TryResolve(ControllerAddress address, out DriveControllerBinding? binding)
    {
        ArgumentNullException.ThrowIfNull(address);
        binding = null;
        return byAddress.TryGetValue(address, out object? controller)
            && byController.TryGetValue(controller, out binding);
    }
}