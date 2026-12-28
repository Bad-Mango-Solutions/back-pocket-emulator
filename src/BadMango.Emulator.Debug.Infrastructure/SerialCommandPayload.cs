// <copyright file="SerialCommandPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// The <c>serial</c> command result envelope payload.
/// </summary>
/// <param name="Subcommand">The <c>serial</c> subcommand that produced this payload.</param>
/// <param name="Status">Status snapshots, when the subcommand is <c>status</c>.</param>
/// <param name="Lines">Line snapshots, when the subcommand is <c>lines</c>.</param>
/// <param name="Buffers">Buffer snapshots, when the subcommand is <c>buffers</c>.</param>
/// <param name="Inject">The inject receipt, when the subcommand is <c>inject</c>.</param>
/// <param name="LineAction">The line-action receipt, when the subcommand forces, pulses, or releases lines.</param>
/// <param name="Trace">Trace snapshots, when the subcommand is <c>trace</c>.</param>
public sealed record SerialCommandPayload(
    string Subcommand,
    IReadOnlyList<SerialCardStatusPayload>? Status = null,
    IReadOnlyList<SerialCardLinesPayload>? Lines = null,
    IReadOnlyList<SerialCardBuffersPayload>? Buffers = null,
    SerialInjectPayload? Inject = null,
    SerialLineActionPayload? LineAction = null,
    IReadOnlyList<SerialCardTracePayload>? Trace = null);