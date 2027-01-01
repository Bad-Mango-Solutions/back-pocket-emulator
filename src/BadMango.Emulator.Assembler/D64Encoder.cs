// <copyright file="D64Encoder.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

using System.Buffers.Binary;

using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Encodes D64 instructions from the shared definition table.
/// </summary>
internal static class D64Encoder
{
    /// <summary>
    /// Encodes the first opcode unit.
    /// </summary>
    /// <param name="opcode">The opcode.</param>
    /// <param name="form">The form.</param>
    /// <param name="rd">The Rd field.</param>
    /// <param name="rs">The Rs field.</param>
    /// <returns>The little-endian first unit.</returns>
    public static ushort EncodeUnit(byte opcode, byte form, byte rd, byte rs)
    {
        return (ushort)((opcode << 10) | (form << 8) | (rd << 4) | rs);
    }

    /// <summary>
    /// Writes a first unit to the payload.
    /// </summary>
    /// <param name="payload">The payload buffer.</param>
    /// <param name="opcode">The opcode.</param>
    /// <param name="form">The form.</param>
    /// <param name="rd">The Rd field.</param>
    /// <param name="rs">The Rs field.</param>
    public static void WriteUnit(List<byte> payload, byte opcode, byte form, byte rd, byte rs)
    {
        Span<byte> unit = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(unit, EncodeUnit(opcode, form, rd, rs));
        payload.Add(unit[0]);
        payload.Add(unit[1]);
    }

    /// <summary>
    /// Writes a payload integer of the supplied width.
    /// </summary>
    /// <param name="payload">The payload buffer.</param>
    /// <param name="value">The value.</param>
    /// <param name="width">The width in bytes.</param>
    public static void WritePayload(List<byte> payload, ulong value, int width)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        for (int i = 0; i < width; i++)
        {
            payload.Add(bytes[i]);
        }
    }

    /// <summary>
    /// Writes a form-3 index unit and signed displacement.
    /// </summary>
    /// <param name="payload">The payload buffer.</param>
    /// <param name="indexRegister">The index register, 0–15.</param>
    /// <param name="scaleLog2">The log2 of the scale, 0–3.</param>
    /// <param name="displacement">The signed 32-bit displacement.</param>
    public static void WriteIndexedPayload(List<byte> payload, byte indexRegister, byte scaleLog2, int displacement)
    {
        ushort indexUnit = (ushort)((scaleLog2 << 4) | indexRegister);
        WritePayload(payload, indexUnit, 2);
        WritePayload(payload, (ulong)(uint)displacement, 4);
    }

    /// <summary>
    /// Gets the D64 instruction length for a legal form.
    /// </summary>
    /// <param name="definition">The instruction definition.</param>
    /// <param name="form">The form.</param>
    /// <returns>The length in bytes.</returns>
    public static int GetD64Length(D64InstructionDefinition definition, byte form)
    {
        return definition.TryGetForm(form, out D64FormDefinition metadata)
            ? metadata.GetLength(D64DecodingMode.D64)
            : throw new InvalidOperationException("The form is not legal for this opcode.");
    }
}