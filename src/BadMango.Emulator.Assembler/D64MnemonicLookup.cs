// <copyright file="D64MnemonicLookup.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Looks up shared D64 instruction definitions by mnemonic.
/// </summary>
internal static class D64MnemonicLookup
{
    /// <summary>
    /// Attempts to get every definition that uses a mnemonic.
    /// </summary>
    /// <param name="mnemonic">The mnemonic, matched without regard to case.</param>
    /// <param name="definitions">The matching definitions in opcode order.</param>
    /// <returns><see langword="true"/> when at least one definition uses the mnemonic.</returns>
    public static bool TryGetByMnemonic(string mnemonic, out IReadOnlyList<D64InstructionDefinition> definitions)
    {
        List<D64InstructionDefinition> matches = [];
        for (int opcode = 0; opcode < D64InstructionDefinitions.OpcodeCount; opcode++)
        {
            if (D64InstructionDefinitions.TryGet((byte)opcode, out D64InstructionDefinition definition)
                && definition.Mnemonic.Equals(mnemonic, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(definition);
            }
        }

        definitions = matches;
        return matches.Count > 0;
    }
}