// <copyright file="D64InstructionDefinition.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using BadMango.Emulator.Core;

/// <summary>
/// Immutable metadata for one D64 opcode and its legal forms.
/// </summary>
public sealed class D64InstructionDefinition
{
    private readonly D64FormMetadata?[] formsByNumber;

    /// <summary>
    /// Initializes a new instance of the <see cref="D64InstructionDefinition"/> class.
    /// </summary>
    /// <param name="mnemonic">The instruction mnemonic.</param>
    /// <param name="opcode">The opcode, 0–63.</param>
    /// <param name="privilege">The minimum privilege required to execute the instruction.</param>
    /// <param name="forms">The legal forms, in form-number order.</param>
    public D64InstructionDefinition(
        string mnemonic,
        byte opcode,
        PrivilegeLevel privilege,
        IReadOnlyList<D64FormMetadata> forms)
    {
        ArgumentException.ThrowIfNullOrEmpty(mnemonic);
        ArgumentNullException.ThrowIfNull(forms);

        Mnemonic = mnemonic;
        Opcode = opcode;
        Privilege = privilege;
        D64FormMetadata[] snapshot = [.. forms];
        Forms = snapshot;
        formsByNumber = new D64FormMetadata?[4];
        D64LegalForms legalForms = D64LegalForms.None;
        foreach (D64FormMetadata form in snapshot)
        {
            formsByNumber[form.Form] = form;
            legalForms |= (D64LegalForms)(1 << form.Form);
        }

        LegalForms = legalForms;
    }

    /// <summary>Gets the instruction mnemonic.</summary>
    public string Mnemonic { get; }

    /// <summary>Gets the opcode, 0–63.</summary>
    public byte Opcode { get; }

    /// <summary>Gets the legal forms as a flags mask.</summary>
    public D64LegalForms LegalForms { get; }

    /// <summary>Gets the minimum privilege required to execute the instruction.</summary>
    public PrivilegeLevel Privilege { get; }

    /// <summary>Gets the legal forms.</summary>
    public IReadOnlyList<D64FormMetadata> Forms { get; }

    /// <summary>
    /// Attempts to get metadata for a form number.
    /// </summary>
    /// <param name="form">The form number, 0–3.</param>
    /// <param name="metadata">The form metadata when the form is legal.</param>
    /// <returns><see langword="true"/> when the form is legal.</returns>
    public bool TryGetForm(byte form, out D64FormMetadata metadata)
    {
        if (form < formsByNumber.Length && formsByNumber[form] is D64FormMetadata found)
        {
            metadata = found;
            return true;
        }

        metadata = null!;
        return false;
    }
}