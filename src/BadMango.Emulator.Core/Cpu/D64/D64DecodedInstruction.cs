// <copyright file="D64DecodedInstruction.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// One decoded D64 instruction, including the cached handler and operands.
/// </summary>
public readonly struct D64DecodedInstruction
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64DecodedInstruction"/> struct.
    /// </summary>
    /// <param name="handler">The cached handler.</param>
    /// <param name="opcode">The opcode number.</param>
    /// <param name="form">The form number.</param>
    /// <param name="rd">The <c>Rd</c> field.</param>
    /// <param name="rs">The <c>Rs</c> field.</param>
    /// <param name="length">The instruction length in bytes.</param>
    /// <param name="payload">The payload value, sign-extended or zero-extended as the form requires.</param>
    /// <param name="indexRegister">The form-3 index register.</param>
    /// <param name="scale">The form-3 scale, 1, 2, 4 or 8.</param>
    /// <param name="faultingPc">The <c>PC</c> of this instruction.</param>
    /// <param name="nextPc">The <c>PC</c> of the following instruction.</param>
    public D64DecodedInstruction(
        D64OpcodeDispatch handler,
        byte opcode,
        byte form,
        byte rd,
        byte rs,
        byte length,
        ulong payload,
        byte indexRegister,
        byte scale,
        ulong faultingPc,
        ulong nextPc)
    {
        Handler = handler;
        Opcode = opcode;
        Form = form;
        Rd = rd;
        Rs = rs;
        Length = length;
        Payload = payload;
        IndexRegister = indexRegister;
        Scale = scale;
        FaultingPc = faultingPc;
        NextPc = nextPc;
    }

    /// <summary>Gets the cached handler.</summary>
    public D64OpcodeDispatch Handler { get; }

    /// <summary>Gets the opcode number.</summary>
    public byte Opcode { get; }

    /// <summary>Gets the form number.</summary>
    public byte Form { get; }

    /// <summary>Gets the <c>Rd</c> field.</summary>
    public byte Rd { get; }

    /// <summary>Gets the <c>Rs</c> field.</summary>
    public byte Rs { get; }

    /// <summary>Gets the instruction length in bytes.</summary>
    public byte Length { get; }

    /// <summary>Gets the payload value.</summary>
    public ulong Payload { get; }

    /// <summary>Gets the form-3 index register.</summary>
    public byte IndexRegister { get; }

    /// <summary>Gets the form-3 scale.</summary>
    public byte Scale { get; }

    /// <summary>Gets the faulting <c>PC</c>.</summary>
    public ulong FaultingPc { get; }

    /// <summary>Gets the following instruction <c>PC</c>.</summary>
    public ulong NextPc { get; }
}