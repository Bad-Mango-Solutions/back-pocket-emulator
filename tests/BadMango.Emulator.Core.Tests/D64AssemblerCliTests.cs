// <copyright file="D64AssemblerCliTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Assembler;

/// <summary>
/// Command-line tests for <c>d64asm</c>.
/// </summary>
[TestFixture]
public class D64AssemblerCliTests
{
    private string directory = null!;

    /// <summary>
    /// Creates a unique temporary directory for the test.
    /// </summary>
    [SetUp]
    public void SetUp()
    {
        directory = Path.Join(Path.GetTempPath(), "d64asm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    /// <summary>
    /// Deletes only the temporary directory created by the test.
    /// </summary>
    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// A successful assembly writes the payload and default symbol file.
    /// </summary>
    [Test]
    public void Success_WritesPayloadAndDefaultSymbolFile()
    {
        string input = Path.Join(directory, "in.asm");
        string output = Path.Join(directory, "out.bin");
        File.WriteAllText(input, ".CPU \"D64\"\nNOP\n");
        using StringWriter error = new();
        int exit = D64AsmCli.Run([input, "-o", output], error);
        Assert.That(exit, Is.EqualTo(0), error.ToString());
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(new byte[] { 0x00, 0x00 }));
        Assert.That(File.Exists(Path.ChangeExtension(output, ".sym")), Is.True);
    }

    /// <summary>
    /// Source errors leave existing output files unchanged and exit 1.
    /// </summary>
    /// <param name="source">The invalid source.</param>
    [TestCase(".CPU \"D64\"\nMOVI32 R0, #MISSING\n")]
    [TestCase(".CPU \"D64\"\nFOO:\nFOO:\n")]
    [TestCase(".CPU \"D64\"\nMOVI32 R0, #4294967296\n")]
    [TestCase(".CPU \"D64\"\nBNE *+1\n")]
    [TestCase(".CPU \"D64\"\nNOP\n.ORG $1000\n")]
    [TestCase(".CPU \"D64\"\nSTART FOOBAR\n")]
    [TestCase(".CPU \"D64\"\nLD8 A, [D+X*3]\n")]
    [TestCase(".CPU \"D64\"\nMOVE [R4+R1], [R5], R6\n")]
    [TestCase(".CPU \"D64\"\nBNE $1001\n")]
    [TestCase(".CPU \"D64\"\nLD8 A, [D+X+$80000000]\n")]
    [TestCase(".CPU \"D64\"\nLEA R4, [$1000]\n")]
    [TestCase(".CPU \"D64\"\nMOVE [R4], [R5], R4\n")]
    [TestCase(".CPU \"D64\"\nFILL [R4], R4, R6\n")]
    public void SourceError_LeavesExistingOutputsUnchanged(string source)
    {
        string input = Path.Join(directory, "in.asm");
        string output = Path.Join(directory, "out.bin");
        string symbols = Path.Join(directory, "out.sym");
        File.WriteAllText(input, source);
        File.WriteAllBytes(output, [0x11, 0x22]);
        File.WriteAllText(symbols, "keep");
        using StringWriter error = new();
        int exit = D64AsmCli.Run([input, "-o", output], error);
        Assert.That(exit, Is.EqualTo(1));
        Assert.That(error.ToString(), Does.Contain(": error:"));
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(new byte[] { 0x11, 0x22 }));
        Assert.That(File.ReadAllText(symbols), Is.EqualTo("keep"));
    }

    /// <summary>
    /// An error inside an included file is reported and leaves outputs unchanged.
    /// </summary>
    [Test]
    public void IncludedFileError_LeavesExistingOutputsUnchanged()
    {
        string input = Path.Join(directory, "in.asm");
        string include = Path.Join(directory, "part.inc");
        string output = Path.Join(directory, "out.bin");
        File.WriteAllText(input, ".CPU \"D64\"\n.INCLUDE \"part.inc\"\n");
        File.WriteAllText(include, "START FOOBAR\n");
        File.WriteAllBytes(output, [0x33]);
        using StringWriter error = new();
        int exit = D64AsmCli.Run([input, "-o", output], error);
        Assert.That(exit, Is.EqualTo(1));
        Assert.That(error.ToString(), Does.Contain("part.inc"));
        Assert.That(File.ReadAllBytes(output), Is.EqualTo(new byte[] { 0x33 }));
    }

    /// <summary>
    /// Coincident payload and symbol paths exit 1 without writing.
    /// </summary>
    [Test]
    public void CoincidentOutputPaths_ExitOne()
    {
        string input = Path.Join(directory, "in.asm");
        string output = Path.Join(directory, "out.sym");
        File.WriteAllText(input, ".CPU \"D64\"\nNOP\n");
        using StringWriter error = new();
        int exit = D64AsmCli.Run([input, "-o", output], error);
        Assert.That(exit, Is.EqualTo(1));
        Assert.That(File.Exists(output), Is.False);
    }

    /// <summary>
    /// Missing arguments exit 1.
    /// </summary>
    [Test]
    public void MissingOutput_ExitsOne()
    {
        using StringWriter error = new();
        int exit = D64AsmCli.Run(["in.asm"], error);
        Assert.That(exit, Is.EqualTo(1));
    }
}