// <copyright file="DrivePortCard.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Text.Json;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Storage.Media;

using Serilog;

/// <summary>
/// Empty shell for the DrivePort slot card.
/// </summary>
/// <remarks>
/// This card currently stores validated profile unit declarations only.
/// Unit routing, firmware, and IWM data-path behavior are implemented in a later slice.
/// </remarks>
[DeviceType("driveport")]
public sealed class DrivePortCard : ISlotCard, IProfileStorageCard, IProfileIdentified
{
    private readonly Dictionary<int, ConfiguredUnit> units = new();
    private string? profileId;
    private int slotNumber;

    /// <summary>
    /// Initializes a new instance of the <see cref="DrivePortCard"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    public DrivePortCard(ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
    }

    /// <inheritdoc />
    public string Name => "DrivePort";

    /// <inheritdoc />
    public string DeviceType => "DrivePort";

    /// <inheritdoc />
    public PeripheralKind Kind => PeripheralKind.SlotCard;

    /// <inheritdoc />
    public int SlotNumber
    {
        get => slotNumber;
        set => slotNumber = value;
    }

    /// <inheritdoc />
    public string? ProfileId
    {
        get => profileId;
        set => profileId = value;
    }

    /// <inheritdoc />
    public SlotIOHandlers? IOHandlers => null;

    /// <inheritdoc />
    public IBusTarget? ROMRegion => null;

    /// <inheritdoc />
    public IBusTarget? ExpansionROMRegion => null;

    /// <summary>
    /// Creates a driveport card from profile configuration.
    /// </summary>
    /// <param name="cardConfig">The card configuration object.</param>
    /// <param name="logger">The logger.</param>
    /// <returns>The configured card.</returns>
    public static DrivePortCard FromProfileConfig(JsonElement? cardConfig, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _ = cardConfig;
        return new DrivePortCard(logger);
    }

    /// <inheritdoc />
    public void AddUnit(DriveDeclaration declaration, IBlockMedia? media, string? imagePath)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        units[declaration.Unit] = new ConfiguredUnit(declaration, media, imagePath);
    }

    /// <inheritdoc />
    public void Initialize(IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
    }

    /// <inheritdoc />
    public void Reset()
    {
    }

    /// <inheritdoc />
    public void OnExpansionROMSelected()
    {
    }

    /// <inheritdoc />
    public void OnExpansionROMDeselected()
    {
    }

    private sealed record ConfiguredUnit(DriveDeclaration Declaration, IBlockMedia? Media, string? ImagePath);
}