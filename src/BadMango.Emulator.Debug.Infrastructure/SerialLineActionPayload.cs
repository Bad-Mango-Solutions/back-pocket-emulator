// <copyright file="SerialLineActionPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// Result of <c>serial set-line</c>, <c>serial pulse</c>, or <c>serial release-lines</c>.
/// </summary>
/// <param name="Slot">The slot whose modem-side lines changed.</param>
/// <param name="Action"><c>set-line</c>, <c>pulse</c>, or <c>release-lines</c>.</param>
/// <param name="Line">The modem-side line name, or <see langword="null"/> for release.</param>
/// <param name="Asserted">The forced level, or <see langword="null"/> when not applicable.</param>
/// <param name="Milliseconds">The pulse length, or <see langword="null"/> when not applicable.</param>
/// <param name="Lines">The line snapshot after the action.</param>
public sealed record SerialLineActionPayload(
    int Slot,
    string Action,
    string? Line,
    bool? Asserted,
    int? Milliseconds,
    SerialCardLinesPayload Lines);