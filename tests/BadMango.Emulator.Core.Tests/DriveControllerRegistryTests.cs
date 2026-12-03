// <copyright file="DriveControllerRegistryTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Tests;

using System.Text.Json;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Drives;

/// <summary>
/// Parser, address equality, and registry behavior for disk-controller addressing.
/// </summary>
[TestFixture]
public sealed class DriveControllerRegistryTests
{
    /// <summary><c>6:1</c> and <c>driveport:1</c> are different forms of one controller.</summary>
    [Test]
    public void Parse_SlotAndAlias_ResolveToTheSameController()
    {
        var registry = new DriveControllerRegistry();
        var controller = new object();
        var host = new object();
        registry.Replace(controller, host, "DrivePort", [6], "driveport");

        Assert.Multiple(() =>
        {
            Assert.That(DriveAddressParser.TryParse("6:1", out ControllerAddress? slotAddress, out int slotUnit, out _), Is.True);
            Assert.That(slotAddress, Is.InstanceOf<LogicalSlotAddress>());
            Assert.That(slotUnit, Is.EqualTo(1));
            Assert.That(DriveAddressParser.TryParse("driveport:1", out ControllerAddress? aliasAddress, out int aliasUnit, out _), Is.True);
            Assert.That(aliasAddress, Is.InstanceOf<ProfileAliasAddress>());
            Assert.That(aliasUnit, Is.EqualTo(1));
            Assert.That(registry.TryResolve(slotAddress!, out DriveControllerBinding? bySlot), Is.True);
            Assert.That(registry.TryResolve(aliasAddress!, out DriveControllerBinding? byAlias), Is.True);
            Assert.That(bySlot!.Controller, Is.SameAs(controller));
            Assert.That(byAlias!.Controller, Is.SameAs(controller));
            Assert.That(byAlias.Host, Is.SameAs(host));
        });
    }

    /// <summary>An unknown alias parses, then resolution says it is not registered.</summary>
    [Test]
    public void Resolve_UnknownAlias_FailsWithTheAliasName()
    {
        Assert.That(DriveAddressParser.TryParse("missing:1", out ControllerAddress? address, out _, out string? parseError), Is.True, parseError);
        var registry = new DriveControllerRegistry();

        Assert.Multiple(() =>
        {
            Assert.That(registry.TryResolve(address!, out _), Is.False);
            Assert.That(address!.Display, Is.EqualTo("missing"));
        });
    }

    /// <summary>Out-of-range slots and non-positive units keep the existing errors.</summary>
    [Test]
    public void Parse_RejectsOutOfRangeSlotAndUnit()
    {
        bool slot = DriveAddressParser.TryParse("8:1", out _, out _, out string? slotError);
        bool unit = DriveAddressParser.TryParse("driveport:0", out _, out _, out string? unitError);
        bool blank = DriveAddressParser.TryParse("   ", out _, out _, out string? blankError);

        Assert.Multiple(() =>
        {
            Assert.That(slot, Is.False);
            Assert.That(slotError, Does.Contain("Slot must be an integer in 1..7"));
            Assert.That(unit, Is.False);
            Assert.That(unitError, Does.Contain("Drive must be a positive integer"));
            Assert.That(blank, Is.False);
            Assert.That(blankError, Does.Contain("6:1"));
        });
    }

    /// <summary>A controller with no logical slot is reached only by its alias.</summary>
    [Test]
    public void Replace_AliasOnly_IsNotALogicalSlot()
    {
        var registry = new DriveControllerRegistry();
        var controller = new object();
        registry.Replace(controller, controller, "Motherboard", [], "onlyalias");

        Assert.Multiple(() =>
        {
            Assert.That(registry.TryResolve(new ProfileAliasAddress("OnlyAlias"), out DriveControllerBinding? binding), Is.True);
            Assert.That(binding!.Controller, Is.SameAs(controller));
            Assert.That(binding.PrimarySlot, Is.Zero);
            Assert.That(binding.LogicalSlots, Is.Empty);
            Assert.That(registry.TryResolve(new LogicalSlotAddress(6), out _), Is.False);
        });
    }

    /// <summary>Slots 5 and 6 on one host are different drive sets.</summary>
    [Test]
    public void Replace_TwoLogicalSlots_AreDifferentDriveSets()
    {
        var registry = new DriveControllerRegistry();
        var host = new object();
        var chain35 = new object();
        var drives525 = new object();
        registry.Replace(chain35, host, "3.5", [5], alias: null);
        registry.Replace(drives525, host, "5.25", [6], alias: null);

        Assert.Multiple(() =>
        {
            Assert.That(registry.TryResolve(new LogicalSlotAddress(5), out DriveControllerBinding? slot5), Is.True);
            Assert.That(registry.TryResolve(new LogicalSlotAddress(6), out DriveControllerBinding? slot6), Is.True);
            Assert.That(slot5!.Controller, Is.SameAs(chain35));
            Assert.That(slot6!.Controller, Is.SameAs(drives525));
            Assert.That(slot5.Host, Is.SameAs(host));
            Assert.That(slot6.Host, Is.SameAs(host));
            Assert.That(slot5.Controller, Is.Not.SameAs(slot6.Controller));
        });
    }

    /// <summary>A third address form resolves without the registry knowing its spelling.</summary>
    [Test]
    public void Parser_ExtraForm_ResolvesThroughTheSameRegistry()
    {
        IControllerAddressForm[] forms = [new BusFunctionForm(), .. DriveAddressParser.DefaultForms];
        bool parsed = DriveAddressParser.TryParse("1:2.3:4", forms, out ControllerAddress? address, out int unit, out string? error);
        bool withoutForm = DriveAddressParser.TryParse("1:2.3:4", out _, out _, out string? defaultError);

        var registry = new DriveControllerRegistry();
        var controller = new object();
        registry.Replace(controller, controller, "PCIe", [address!]);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True, error);
            Assert.That(unit, Is.EqualTo(4));
            Assert.That(address, Is.InstanceOf<BusFunctionAddress>());
            Assert.That(withoutForm, Is.False);
            Assert.That(defaultError, Does.Contain("Unknown disk controller address"));
            Assert.That(registry.TryResolve(address!, out DriveControllerBinding? binding), Is.True);
            Assert.That(binding!.Controller, Is.SameAs(controller));
            Assert.That(binding.PrimarySlot, Is.Zero);
            Assert.That(binding.Alias, Is.Null);
        });
    }

    /// <summary>An integer profile id is a logical slot, not an alias.</summary>
    [Test]
    public void Replace_IntegerAlias_IsRejected()
    {
        var registry = new DriveControllerRegistry();
        Assert.Throws<ArgumentException>(() => registry.Replace(new object(), new object(), "Bad", [], "6"));
    }

    /// <summary>Two controllers cannot publish the same logical slot.</summary>
    [Test]
    public void Replace_DuplicateLogicalSlot_IsRejected()
    {
        var registry = new DriveControllerRegistry();
        registry.Replace(new object(), new object(), "First", [6], alias: null);
        Assert.Throws<InvalidOperationException>(() => registry.Replace(new object(), new object(), "Second", [6], alias: null));
    }

    /// <summary>Replacing a controller drops its previous addresses.</summary>
    [Test]
    public void Replace_SameController_MovesItsAddress()
    {
        var registry = new DriveControllerRegistry();
        var controller = new object();
        registry.Replace(controller, controller, "Disk", [6], "driveport");
        registry.Replace(controller, controller, "Disk", [5], alias: null);

        Assert.Multiple(() =>
        {
            Assert.That(registry.TryResolve(new LogicalSlotAddress(5), out DriveControllerBinding? binding), Is.True);
            Assert.That(binding!.Controller, Is.SameAs(controller));
            Assert.That(registry.TryResolve(new LogicalSlotAddress(6), out _), Is.False);
            Assert.That(registry.TryResolve(new ProfileAliasAddress("driveport"), out _), Is.False);
            Assert.That(registry.Bindings, Has.Count.EqualTo(1));
        });
    }

    /// <summary>Profile <c>id</c> round-trips on a slot card and a motherboard device.</summary>
    [Test]
    public void ProfileId_RoundTripsThroughJson()
    {
        var card = new SlotCardProfile { Slot = 6, Type = "disk-ii-compatible", Id = "driveport" };
        var device = new MotherboardDeviceEntry { Type = "keyboard", Name = "Keyboard", Id = "keys" };
        string cardJson = JsonSerializer.Serialize(card);
        string deviceJson = JsonSerializer.Serialize(device);
        SlotCardProfile? cardAgain = JsonSerializer.Deserialize<SlotCardProfile>(cardJson);
        MotherboardDeviceEntry? deviceAgain = JsonSerializer.Deserialize<MotherboardDeviceEntry>(deviceJson);
        SlotCardProfile? omitted = JsonSerializer.Deserialize<SlotCardProfile>("""{"slot":4,"type":"pocketwatch"}""");

        Assert.Multiple(() =>
        {
            Assert.That(cardJson, Does.Contain("\"id\":\"driveport\"").Or.Contain("\"id\": \"driveport\""));
            Assert.That(cardAgain!.Id, Is.EqualTo("driveport"));
            Assert.That(deviceAgain!.Id, Is.EqualTo("keys"));
            Assert.That(deviceAgain.Name, Is.EqualTo("Keyboard"));
            Assert.That(omitted!.Id, Is.Null);
        });
    }

    private sealed class BusFunctionAddress : ControllerAddress
    {
        public BusFunctionAddress(string text)
        {
            Text = text;
        }

        public string Text { get; }

        public override string Display => Text;

        public override string PhraseLabel => Text;

        public override string SentenceLabel => Text;

        public override bool Equals(ControllerAddress? other)
            => other is BusFunctionAddress bus && bus.Text == Text;

        public override int GetHashCode() => HashCode.Combine(typeof(BusFunctionAddress), Text);
    }

    private sealed class BusFunctionForm : IControllerAddressForm
    {
        public string Name => "bus-function";

        public ControllerAddressParseAttempt TryParse(string left)
        {
            if (left.Length < 5 || left[1] != ':' || !left.Contains('.', StringComparison.Ordinal))
            {
                return ControllerAddressParseAttempt.Unrecognized;
            }

            return ControllerAddressParseAttempt.Parsed(new BusFunctionAddress(left));
        }
    }
}