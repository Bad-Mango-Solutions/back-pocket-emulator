// <copyright file="VideoProfileDefaultsParser.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering;

using System.Text.Json;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Reads <c>defaultOutput</c> and <c>defaultMonitor</c> from the first enabled video device.
/// </summary>
/// <remarks>
/// Comparison of output names and provider ids is ordinal, matching
/// <see cref="FrameProviders.TryGet{TSignal}"/>. A leftover <c>colorMode</c> key is ignored.
/// Disabled video entries are skipped, matching motherboard device configuration.
/// </remarks>
internal static class VideoProfileDefaultsParser
{
    /// <summary>
    /// Motherboard device type for the video circuit.
    /// </summary>
    internal const string VideoDeviceType = "video";

    /// <summary>
    /// Profile key for the default output name.
    /// </summary>
    internal const string DefaultOutputKey = "defaultOutput";

    /// <summary>
    /// Profile key for the default monitor id.
    /// </summary>
    internal const string DefaultMonitorKey = "defaultMonitor";

    /// <summary>
    /// Composite output name. Matches <c>Composite560Out.Name</c>.
    /// </summary>
    internal const string CompositeOutput = "composite";

    /// <summary>
    /// RGB output name. Usable when the profile enables the RGB card.
    /// </summary>
    internal const string RgbOutput = "rgb";

    /// <summary>
    /// Motherboard device type for the optional RGB card.
    /// </summary>
    internal const string RgbCardDeviceType = "rgb-card";

    /// <summary>
    /// Default monitor for a composite output.
    /// </summary>
    internal const string NtscMonitor = "ntsc";

    /// <summary>
    /// Default monitor for an RGB output, and the RGB provider id.
    /// </summary>
    internal const string RgbMonitor = "rgb";

    /// <summary>
    /// Resolves defaults from <paramref name="profile"/> when it declares an enabled video device.
    /// </summary>
    /// <param name="profile">The profile the machine was built from.</param>
    /// <returns>
    /// The resolved pair, or <see langword="null"/> when the profile has no enabled
    /// <c>video</c> motherboard device.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="profile"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a present key is not a string, names an unknown output or monitor,
    /// names a monitor that is incompatible with the output, or names <c>rgb</c> when
    /// the profile has no enabled RGB card.
    /// </exception>
    internal static VideoProfileDefaults? TryResolve(MachineProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        MotherboardDeviceEntry? video = FindFirstEnabledVideo(profile);
        return video is null ? null : ResolveConfig(profile, video.Config);
    }

    /// <summary>
    /// Resolves defaults for a machine that already has a video device.
    /// </summary>
    /// <param name="profile">The profile the machine was built from.</param>
    /// <returns>The resolved pair. A missing video entry or config uses composite and ntsc.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="profile"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a present key is not a string, names an unknown output or monitor,
    /// names a monitor that is incompatible with the output, or names <c>rgb</c> when
    /// the profile has no enabled RGB card.
    /// </exception>
    internal static VideoProfileDefaults Resolve(MachineProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return TryResolve(profile) ?? new VideoProfileDefaults(CompositeOutput, NtscMonitor);
    }

    private static MotherboardDeviceEntry? FindFirstEnabledVideo(MachineProfile profile)
    {
        if (profile.Devices?.Motherboard is not { } motherboard)
        {
            return null;
        }

        return motherboard.FirstOrDefault(entry =>
            entry.Enabled
            && string.Equals(entry.Type, VideoDeviceType, StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasEnabledRgbCard(MachineProfile profile)
    {
        if (profile.Devices?.Motherboard is not { } motherboard)
        {
            return false;
        }

        return motherboard.Any(entry =>
            entry.Enabled
            && string.Equals(entry.Type, RgbCardDeviceType, StringComparison.OrdinalIgnoreCase));
    }

    private static VideoProfileDefaults ResolveConfig(MachineProfile profile, JsonElement? config)
    {
        string output = ReadOptionalString(config, DefaultOutputKey) ?? CompositeOutput;
        if (!IsKnownOutput(output))
        {
            throw InvalidValue(DefaultOutputKey, output);
        }

        if (string.Equals(output, RgbOutput, StringComparison.Ordinal) && !HasEnabledRgbCard(profile))
        {
            throw new InvalidOperationException(
                $"Video config '{DefaultOutputKey}' value '{RgbOutput}' requires an enabled '{RgbCardDeviceType}' motherboard device.");
        }

        string? monitorValue = ReadOptionalString(config, DefaultMonitorKey);
        string monitor = monitorValue ?? DefaultMonitorFor(output);
        if (!IsKnownMonitor(monitor))
        {
            throw InvalidValue(DefaultMonitorKey, monitor);
        }

        if (!IsCompatible(output, monitor))
        {
            throw new InvalidOperationException(
                $"Video config '{DefaultMonitorKey}' value '{monitor}' is not compatible with {DefaultOutputKey} '{output}'.");
        }

        return new VideoProfileDefaults(output, monitor);
    }

    private static string? ReadOptionalString(JsonElement? config, string key)
    {
        if (config is not { ValueKind: JsonValueKind.Object } element
            || !element.TryGetProperty(key, out JsonElement value))
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                $"Video config '{key}' value '{value.GetRawText()}' must be a string.");
        }

        return value.GetString()
            ?? throw new InvalidOperationException(
                $"Video config '{key}' value '{value.GetRawText()}' must be a string.");
    }

    private static bool IsKnownOutput(string output) =>
        string.Equals(output, CompositeOutput, StringComparison.Ordinal)
        || string.Equals(output, RgbOutput, StringComparison.Ordinal);

    private static string DefaultMonitorFor(string output) =>
        string.Equals(output, RgbOutput, StringComparison.Ordinal) ? RgbMonitor : NtscMonitor;

    private static bool IsKnownMonitor(string monitor) =>
        FrameProviders.TryGet(monitor, out IFrameProvider<ICompositeSignal>? _)
        || FrameProviders.TryGet(monitor, out IFrameProvider<IRgbSignal>? _);

    private static bool IsCompatible(string output, string monitor) =>
        string.Equals(output, CompositeOutput, StringComparison.Ordinal)
            ? FrameProviders.TryGet(monitor, out IFrameProvider<ICompositeSignal>? _)
            : FrameProviders.TryGet(monitor, out IFrameProvider<IRgbSignal>? _);

    private static InvalidOperationException InvalidValue(string key, string value) =>
        new($"Video config '{key}' has invalid value '{value}'.");
}