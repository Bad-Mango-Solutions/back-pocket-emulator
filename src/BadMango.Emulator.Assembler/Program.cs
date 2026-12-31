// <copyright file="Program.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

/// <summary>
/// Process entry point for <c>d64asm</c>.
/// </summary>
public static class Program
{
    /// <summary>
    /// Runs the assembler.
    /// </summary>
    /// <param name="args">The command-line arguments.</param>
    /// <returns>The process exit code.</returns>
    public static int Main(string[] args)
    {
        return D64AsmCli.Run(args, Console.Error);
    }
}