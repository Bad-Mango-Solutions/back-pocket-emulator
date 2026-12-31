// <copyright file="D64FormDefinition.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Immutable encoding metadata for one legal form of a D64 opcode.
/// </summary>
/// <param name="Form">Form number 0–3.</param>
/// <param name="RdRole">Role of the <c>Rd</c> field.</param>
/// <param name="RsRole">Role of the <c>Rs</c> field.</param>
/// <param name="D64Length">Instruction length in bytes when the decoding mode is D64.</param>
/// <param name="D32Length">Instruction length in bytes when the decoding mode is D32.</param>
/// <param name="D64PayloadWidth">Payload width in bytes when the decoding mode is D64.</param>
/// <param name="D32PayloadWidth">Payload width in bytes when the decoding mode is D32.</param>
/// <param name="D64PayloadSigned">Whether the D64 payload is sign-extended.</param>
/// <param name="D32PayloadSigned">Whether the D32 payload is sign-extended.</param>
/// <param name="D32Legal">Whether the form is legal when the decoding mode is D32.</param>
public readonly record struct D64FormDefinition(
    byte Form,
    D64RegisterFieldRole RdRole,
    D64RegisterFieldRole RsRole,
    byte D64Length,
    byte D32Length,
    byte D64PayloadWidth,
    byte D32PayloadWidth,
    bool D64PayloadSigned,
    bool D32PayloadSigned,
    bool D32Legal)
{
    /// <summary>
    /// Gets the instruction length for the supplied decoding mode.
    /// </summary>
    /// <param name="decodingMode">The decoding mode.</param>
    /// <returns>The instruction length in bytes.</returns>
    public int GetLength(D64DecodingMode decodingMode) =>
        decodingMode == D64DecodingMode.D32 ? D32Length : D64Length;

    /// <summary>
    /// Gets the payload width for the supplied decoding mode.
    /// </summary>
    /// <param name="decodingMode">The decoding mode.</param>
    /// <returns>The payload width in bytes.</returns>
    public int GetPayloadWidth(D64DecodingMode decodingMode) =>
        decodingMode == D64DecodingMode.D32 ? D32PayloadWidth : D64PayloadWidth;

    /// <summary>
    /// Gets a value indicating whether the payload is sign-extended in the supplied decoding mode.
    /// </summary>
    /// <param name="decodingMode">The decoding mode.</param>
    /// <returns><see langword="true"/> when the payload is signed.</returns>
    public bool IsPayloadSigned(D64DecodingMode decodingMode) =>
        decodingMode == D64DecodingMode.D32 ? D32PayloadSigned : D64PayloadSigned;
}