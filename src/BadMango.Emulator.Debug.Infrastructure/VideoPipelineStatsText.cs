// <copyright file="VideoPipelineStatsText.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure;

using System.Globalization;

using BadMango.Emulator.Devices;

/// <summary>
/// Formats <see cref="VideoPipelineStats"/> as the <c>Name: value</c> lines used by
/// <c>video stats</c> and the status monitor.
/// </summary>
public static class VideoPipelineStatsText
{
    /// <summary>
    /// Formats every counter, in declaration order.
    /// </summary>
    /// <param name="stats">The snapshot to format.</param>
    /// <returns>One line per counter.</returns>
    public static IReadOnlyList<string> Format(VideoPipelineStats stats) =>
    [
        Line("FramesCaptured", stats.FramesCaptured),
        Line("SwitchEvents", stats.SwitchEvents),
        Line("SwitchLogOverflows", stats.SwitchLogOverflows),
        Line("Scans", stats.Scans),
        Line("SignalsGenerated", stats.SignalsGenerated),
        Line("FramesProvided", stats.FramesProvided),
        Line("CacheHits", stats.CacheHits),
        Line("CaptureErrors", stats.CaptureErrors),
        Line("ScanErrors", stats.ScanErrors),
        Line("SignalErrors", stats.SignalErrors),
        Line("ProvideErrors", stats.ProvideErrors),
        Line("SubscriberErrors", stats.SubscriberErrors),
        Line("LeasesOutstanding", stats.LeasesOutstanding),
        Line("PoolExhausted", stats.PoolExhausted),
        Line("RecorderDroppedFrames", stats.RecorderDroppedFrames),
        Line("LatestSequence", stats.LatestSequence),
    ];

    private static string Line(string name, long value) =>
        string.Create(CultureInfo.InvariantCulture, $"{name}: {value}");

    private static string Line(string name, ulong value) =>
        string.Create(CultureInfo.InvariantCulture, $"{name}: {value}");
}