// <copyright file="D64InstructionDefinition.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Immutable metadata for one D64 opcode, including every legal form.
/// </summary>
public sealed class D64InstructionDefinition
{
    private readonly D64FormDefinition[] forms;

    /// <summary>
    /// Initializes a new instance of the <see cref="D64InstructionDefinition"/> class.
    /// </summary>
    /// <param name="mnemonic">The instruction mnemonic.</param>
    /// <param name="opcode">The opcode number, 0–63.</param>
    /// <param name="privilege">The minimum privilege required to execute the instruction.</param>
    /// <param name="forms">The legal forms of the opcode.</param>
    public D64InstructionDefinition(
        string mnemonic,
        byte opcode,
        PrivilegeLevel privilege,
        D64FormDefinition[] forms)
    {
        ArgumentException.ThrowIfNullOrEmpty(mnemonic);
        ArgumentNullException.ThrowIfNull(forms);
        Mnemonic = mnemonic;
        Opcode = opcode;
        Privilege = privilege;
        this.forms = [.. forms];
        byte mask = 0;
        foreach (D64FormDefinition form in this.forms)
        {
            mask |= (byte)(1 << form.Form);
        }

        LegalFormsMask = mask;
    }

    /// <summary>Gets the instruction mnemonic.</summary>
    public string Mnemonic { get; }

    /// <summary>Gets the opcode number.</summary>
    public byte Opcode { get; }

    /// <summary>Gets the minimum privilege required to execute the instruction.</summary>
    public PrivilegeLevel Privilege { get; }

    /// <summary>Gets a bit mask of legal forms, where bit <c>n</c> is form <c>n</c>.</summary>
    public byte LegalFormsMask { get; }

    /// <summary>Gets the legal forms of this opcode.</summary>
    public ReadOnlySpan<D64FormDefinition> Forms => forms;

    /// <summary>
    /// Determines whether the supplied form is legal for this opcode.
    /// </summary>
    /// <param name="form">The form number.</param>
    /// <returns><see langword="true"/> when the form is legal.</returns>
    public bool IsLegalForm(byte form) => form < 4 && (LegalFormsMask & (1 << form)) != 0;

    /// <summary>
    /// Tries to get the metadata for one legal form.
    /// </summary>
    /// <param name="form">The form number.</param>
    /// <param name="definition">The form metadata when found.</param>
    /// <returns><see langword="true"/> when the form is legal.</returns>
    public bool TryGetForm(byte form, out D64FormDefinition definition)
    {
        foreach (D64FormDefinition candidate in forms)
        {
            if (candidate.Form == form)
            {
                definition = candidate;
                return true;
            }
        }

        definition = default;
        return false;
    }
}