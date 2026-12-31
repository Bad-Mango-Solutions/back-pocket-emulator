// <copyright file="D64FormMetadata.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Lengths, payload widths and live register fields for one legal form of a D64 opcode.
/// </summary>
public sealed class D64FormMetadata
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64FormMetadata"/> class.
    /// </summary>
    /// <param name="form">The form number, 0–3.</param>
    /// <param name="usedRegisterFields">The live first-unit register fields.</param>
    /// <param name="d64Length">The instruction length in bytes when the decoding mode is D64.</param>
    /// <param name="d32Length">The instruction length in bytes when the decoding mode is D32, or 0 when the form is illegal in D32.</param>
    /// <param name="d64PayloadWidth">The payload width in bytes when the decoding mode is D64.</param>
    /// <param name="d32PayloadWidth">The payload width in bytes when the decoding mode is D32, or 0 when the form is illegal in D32.</param>
    /// <param name="isLegalInD32">Whether the form is legal when the decoding mode is D32.</param>
    public D64FormMetadata(
        byte form,
        D64UsedRegisterFields usedRegisterFields,
        byte d64Length,
        byte d32Length,
        byte d64PayloadWidth,
        byte d32PayloadWidth,
        bool isLegalInD32)
    {
        Form = form;
        UsedRegisterFields = usedRegisterFields;
        D64Length = d64Length;
        D32Length = d32Length;
        D64PayloadWidth = d64PayloadWidth;
        D32PayloadWidth = d32PayloadWidth;
        IsLegalInD32 = isLegalInD32;
    }

    /// <summary>Gets the form number, 0–3.</summary>
    public byte Form { get; }

    /// <summary>Gets the live first-unit register fields.</summary>
    public D64UsedRegisterFields UsedRegisterFields { get; }

    /// <summary>Gets the instruction length in bytes when the decoding mode is D64.</summary>
    public byte D64Length { get; }

    /// <summary>Gets the instruction length in bytes when the decoding mode is D32, or 0 when the form is illegal in D32.</summary>
    public byte D32Length { get; }

    /// <summary>Gets the payload width in bytes when the decoding mode is D64.</summary>
    public byte D64PayloadWidth { get; }

    /// <summary>Gets the payload width in bytes when the decoding mode is D32, or 0 when the form is illegal in D32.</summary>
    public byte D32PayloadWidth { get; }

    /// <summary>Gets a value indicating whether the form is legal when the decoding mode is D32.</summary>
    public bool IsLegalInD32 { get; }

    /// <summary>
    /// Gets the instruction length for the supplied decoding mode.
    /// </summary>
    /// <param name="decodingMode">The decoding mode.</param>
    /// <returns>The instruction length in bytes.</returns>
    /// <exception cref="InvalidOperationException">The form is illegal in <paramref name="decodingMode"/>.</exception>
    public int GetLength(D64DecodingMode decodingMode)
    {
        return decodingMode == D64DecodingMode.D32
            ? IsLegalInD32 ? D32Length : throw new InvalidOperationException("The form is illegal when the decoding mode is D32.")
            : D64Length;
    }

    /// <summary>
    /// Gets the payload width for the supplied decoding mode.
    /// </summary>
    /// <param name="decodingMode">The decoding mode.</param>
    /// <returns>The payload width in bytes.</returns>
    /// <exception cref="InvalidOperationException">The form is illegal in <paramref name="decodingMode"/>.</exception>
    public int GetPayloadWidth(D64DecodingMode decodingMode)
    {
        return decodingMode == D64DecodingMode.D32
            ? IsLegalInD32 ? D32PayloadWidth : throw new InvalidOperationException("The form is illegal when the decoding mode is D32.")
            : D64PayloadWidth;
    }
}