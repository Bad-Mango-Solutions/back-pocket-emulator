// <copyright file="VideoStreamIdentity.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts;

/// <summary>
/// Machine and output identity written into every <c>BPEVSTR1</c> packet.
/// </summary>
/// <param name="MachineId">Opaque machine id. UTF-8 length 1 through 256.</param>
/// <param name="OutputName">Output name. UTF-8 length 1 through 64.</param>
/// <param name="OutputIndex">0-based index among that machine's live outputs.</param>
public readonly record struct VideoStreamIdentity(
    string MachineId,
    string OutputName,
    ushort OutputIndex);