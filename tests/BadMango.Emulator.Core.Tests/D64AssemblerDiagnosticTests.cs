// <copyright file="D64AssemblerDiagnosticTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Assembler;

/// <summary>
/// Diagnostic tests for the D64 firmware assembler.
/// </summary>
[TestFixture]
public class D64AssemblerDiagnosticTests
{
    /// <summary>
    /// An undefined symbol reports file, line and column.
    /// </summary>
    [Test]
    public void UndefinedSymbol_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nMOVI32 R0, #MISSING\n", "test.asm", 2, 13, "Undefined symbol");
    }

    /// <summary>
    /// A duplicate symbol reports file, line and column.
    /// </summary>
    [Test]
    public void DuplicateSymbol_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nFOO:\nFOO:\nNOP\n", "test.asm", 3, 1, "Duplicate");
    }

    /// <summary>
    /// An out-of-range value reports file, line and column.
    /// </summary>
    [Test]
    public void OutOfRangeValue_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nMOVI32 R0, #4294967296\n", "test.asm", 2, 12, "out of range");
    }

    /// <summary>
    /// An odd branch target reports file, line and column.
    /// </summary>
    [Test]
    public void OddBranchTarget_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nBNE *+1\n", "test.asm", 2, 5, "even");
    }

    /// <summary>
    /// An overlapping .ORG reports file, line and column.
    /// </summary>
    [Test]
    public void OverlappingOrg_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nNOP\n.ORG $1000\n", "test.asm", 3, 6, ".ORG");
    }

    /// <summary>
    /// An unknown instruction reports file, line and column.
    /// </summary>
    [Test]
    public void UnknownInstruction_ReportsLocation()
    {
        AssertDiagnostic(".CPU \"D64\"\nSTART FOOBAR\n", "test.asm", 2, 7, "Unknown instruction");
    }

    /// <summary>
    /// An error inside an included file reports that file.
    /// </summary>
    [Test]
    public void IncludedFileError_ReportsIncludePath()
    {
        MemoryReader reader = new();
        reader.Add("part.inc", "NOP\nSTART FOOBAR\n");
        D64AssemblyResult result = D64Assembler.Assemble(".CPU \"D64\"\n.INCLUDE \"part.inc\"\n", "test.asm", reader);
        Assert.That(result.Succeeded, Is.False);
        Assert.That(result.Diagnostics[0].File, Does.Contain("part.inc"));
        Assert.That(result.Diagnostics[0].Line, Is.EqualTo(2));
        Assert.That(result.Diagnostics[0].Column, Is.EqualTo(7));
    }

    private static void AssertDiagnostic(string source, string file, int line, int column, string fragment)
    {
        D64AssemblyResult result = D64Assembler.Assemble(source, "test.asm", new MemoryReader());
        Assert.That(result.Succeeded, Is.False);
        Assert.That(result.Diagnostics, Is.Not.Empty);
        Assert.That(result.Diagnostics[0].File, Is.EqualTo(file));
        Assert.That(result.Diagnostics[0].Line, Is.EqualTo(line));
        Assert.That(result.Diagnostics[0].Column, Is.EqualTo(column));
        Assert.That(result.Diagnostics[0].Message, Does.Contain(fragment).IgnoreCase);
        Assert.That(result.Diagnostics[0].ToString(), Does.StartWith($"{file}:{line}:{column}: error:"));
    }

    private sealed class MemoryReader : ID64SourceReader
    {
        private readonly Dictionary<string, string> files = new(StringComparer.Ordinal);

        public void Add(string path, string text)
        {
            files[path] = text;
        }

        public bool TryRead(string path, out string sourceText)
        {
            if (files.TryGetValue(path, out string? text) || files.TryGetValue(Path.GetFileName(path), out text))
            {
                sourceText = text;
                return true;
            }

            sourceText = string.Empty;
            return false;
        }
    }
}