// <copyright file="GateCli.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Gate;

/// <summary>
/// Dispatches <c>gate record</c> and <c>gate compare</c>.
/// </summary>
public static class GateCli
{
    /// <summary>
    /// Runs the gate subcommand in <paramref name="args"/>.
    /// </summary>
    /// <param name="args">The process arguments, including the leading <c>gate</c> token.</param>
    /// <returns>The gate exit code.</returns>
    public static int Run(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        try
        {
            if (args.Length >= 2 && string.Equals(args[1], "record", StringComparison.Ordinal))
            {
                return Record(args);
            }

            if (args.Length >= 2 && string.Equals(args[1], "compare", StringComparison.Ordinal))
            {
                return Compare(args);
            }

            throw new InvalidOperationException("Usage: gate record <output.json> | gate compare <reference.json> <candidate.json> <baseline|cpu|partition>");
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    private static int Record(string[] args)
    {
        if (args.Length != 3)
        {
            throw new InvalidOperationException("Usage: gate record <output.json>");
        }

        GateRecorder.Record(args[2]);
        return 0;
    }

    private static int Compare(string[] args)
    {
        if (args.Length != 5)
        {
            throw new InvalidOperationException(
                "Usage: gate compare <reference.json> <candidate.json> <baseline|cpu|partition>");
        }

        string stage = args[4];
        GateDocument reference = GateFile.Load(args[2]);
        GateDocument candidate = GateFile.Load(args[3]);
        string? expectedCommit = null;
        if (stage is "cpu" or "partition")
        {
            string baselinePath = Path.Join(Environment.CurrentDirectory, GateConstants.BaselineRelativePath);
            expectedCommit = GateFile.Load(baselinePath).Commit;
        }

        GateCompareResult result = GateComparer.Compare(
            reference,
            candidate,
            stage,
            expectedCommit,
            typeof(GateCli).Assembly);
        Console.Out.Write(result.Report);
        return result.ExitCode;
    }
}