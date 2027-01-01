// <copyright file="D64LogFormatTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// D64 log-line and byte-size formatting.
/// </summary>
[TestFixture]
public sealed class D64LogFormatTests
{
    /// <summary>
    /// Whole mebibytes, kibibytes, leftover bytes and zero use the shared size formatter.
    /// </summary>
    /// <param name="byteCount">The byte count.</param>
    /// <param name="expected">The formatted size.</param>
    [TestCase(0, "0B")]
    [TestCase(1, "1B")]
    [TestCase(1024, "1KiB")]
    [TestCase(2048, "2KiB")]
    [TestCase(1024 * 1024, "1MiB")]
    [TestCase((1024 * 1024) + 1, "1048577B")]
    public void FormatByteSize_UsesWholeUnits(long byteCount, string expected)
    {
        Assert.That(D64LogFormat.FormatByteSize(byteCount), Is.EqualTo(expected));
    }

    /// <summary>
    /// The machine line keeps storage as the last field.
    /// </summary>
    [Test]
    public void MachineLine_JoinsOrderedFields()
    {
        string line = D64LogFormat.MachineLine(
        [
            new KeyValuePair<string, string>("cpu", "D64"),
            new KeyValuePair<string, string>("cores", "1"),
            new KeyValuePair<string, string>("ram", "1MiB"),
            new KeyValuePair<string, string>("storage", "none"),
        ]);
        Assert.That(line, Is.EqualTo("hypervisor machine: cpu=D64 cores=1 ram=1MiB storage=none"));
    }
}