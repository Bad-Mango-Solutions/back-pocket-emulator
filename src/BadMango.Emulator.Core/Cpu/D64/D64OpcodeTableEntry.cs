// <copyright file="D64OpcodeTableEntry.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// One compiled D64 dispatch-table entry.
/// </summary>
internal sealed class D64OpcodeTableEntry
{
    /// <summary>
    /// Initializes a new instance of the <see cref="D64OpcodeTableEntry"/> class.
    /// </summary>
    /// <param name="handler">The cached handler.</param>
    /// <param name="definition">The opcode definition, or <see langword="null"/> when the opcode is undefined.</param>
    public D64OpcodeTableEntry(D64OpcodeDispatch handler, D64InstructionDefinition? definition)
    {
        Handler = handler;
        Definition = definition;
        LegalFormsMask = definition?.LegalFormsMask ?? 0;
    }

    /// <summary>Gets or sets the cached handler. Later stories replace this when they install a handler.</summary>
    public D64OpcodeDispatch Handler { get; set; }

    /// <summary>Gets the opcode definition, or <see langword="null"/> when the opcode is undefined.</summary>
    public D64InstructionDefinition? Definition { get; }

    /// <summary>Gets the legal-form mask.</summary>
    public byte LegalFormsMask { get; }
}