// <copyright file="D64AsmCli.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

using System.Text;

/// <summary>
/// Command-line entry for <c>d64asm</c>.
/// </summary>
public static class D64AsmCli
{
    /// <summary>
    /// Runs the assembler command line.
    /// </summary>
    /// <param name="args">The command-line arguments.</param>
    /// <param name="error">The standard-error writer.</param>
    /// <returns>0 on success and 1 on any source, argument or I/O error.</returns>
    public static int Run(string[] args, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(error);

        if (!TryParseArguments(args, error, out string inputPath, out string outputPath, out string symbolPath))
        {
            return 1;
        }

        string sourceText;
        try
        {
            sourceText = File.ReadAllText(inputPath, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            error.WriteLine(ex.Message);
            return 1;
        }

        D64AssemblyResult result = D64Assembler.Assemble(sourceText, inputPath, new D64FileSourceReader());
        if (!result.Succeeded)
        {
            foreach (D64Diagnostic diagnostic in result.Diagnostics)
            {
                error.WriteLine(diagnostic.ToString());
            }

            return 1;
        }

        try
        {
            D64OutputWriter.WriteFiles(outputPath, result.Payload, symbolPath, result.SymbolBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error.WriteLine(ex.Message);
            return 1;
        }

        return 0;
    }

    private static bool TryParseArguments(
        string[] args,
        TextWriter error,
        out string inputPath,
        out string outputPath,
        out string symbolPath)
    {
        inputPath = string.Empty;
        outputPath = string.Empty;
        symbolPath = string.Empty;
        string? symbolsOption = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "-o")
            {
                if (i + 1 >= args.Length)
                {
                    error.WriteLine("Missing output path after -o.");
                    return false;
                }

                outputPath = args[++i];
                continue;
            }

            if (arg == "--symbols")
            {
                if (i + 1 >= args.Length)
                {
                    error.WriteLine("Missing symbol path after --symbols.");
                    return false;
                }

                symbolsOption = args[++i];
                continue;
            }

            if (arg.StartsWith('-'))
            {
                error.WriteLine($"Unknown argument '{arg}'.");
                return false;
            }

            if (inputPath.Length != 0)
            {
                error.WriteLine("Unexpected extra argument.");
                return false;
            }

            inputPath = arg;
        }

        if (inputPath.Length == 0 || outputPath.Length == 0)
        {
            error.WriteLine("Usage: d64asm <input> -o <output.bin> [--symbols <output.sym>]");
            return false;
        }

        symbolPath = symbolsOption ?? Path.ChangeExtension(outputPath, ".sym");
        if (string.IsNullOrWhiteSpace(outputPath) || string.IsNullOrWhiteSpace(symbolPath))
        {
            error.WriteLine("Output paths must be nonempty.");
            return false;
        }

        string payloadFullPath = Path.GetFullPath(outputPath);
        string symbolFullPath = Path.GetFullPath(symbolPath);
        if (string.Equals(payloadFullPath, symbolFullPath, StringComparison.Ordinal))
        {
            error.WriteLine("The payload and symbol output paths must be distinct.");
            return false;
        }

        return true;
    }
}