// <copyright file="EmuHostOptionsTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server.Tests;

using Serilog.Events;

/// <summary>
/// Unit tests for <see cref="EmuHostOptions"/>.
/// </summary>
[TestFixture]
public sealed class EmuHostOptionsTests
{
    /// <summary>
    /// Empty arguments produce the defaults.
    /// </summary>
    [Test]
    public void TryParse_EmptyArgs_ReturnsDefaults()
    {
        bool parsed = EmuHostOptions.TryParse([], out EmuHostOptions? options, out string? error);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(error, Is.Null);
            Assert.That(options, Is.Not.Null);
            Assert.That(options!.ShowHelp, Is.False);
            Assert.That(options.ShowVersion, Is.False);
            Assert.That(options.Daemon, Is.False);
            Assert.That(options.DumpAssemblies, Is.False);
            Assert.That(options.LogLevel, Is.EqualTo(LogEventLevel.Information));
            Assert.That(options.Mode, Is.EqualTo("attached"));
        });
    }

    /// <summary>
    /// <c>--help</c> and <c>-h</c> set <see cref="EmuHostOptions.ShowHelp"/>.
    /// </summary>
    /// <param name="flag">The help flag.</param>
    [TestCase("--help")]
    [TestCase("-h")]
    [TestCase("--HELP")]
    public void TryParse_Help_SetsShowHelp(string flag)
    {
        bool parsed = EmuHostOptions.TryParse([flag], out EmuHostOptions? options, out string? error);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(error, Is.Null);
            Assert.That(options!.ShowHelp, Is.True);
        });
    }

    /// <summary>
    /// <c>--version</c> sets <see cref="EmuHostOptions.ShowVersion"/>.
    /// </summary>
    [Test]
    public void TryParse_Version_SetsShowVersion()
    {
        bool parsed = EmuHostOptions.TryParse(["--version"], out EmuHostOptions? options, out string? error);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(error, Is.Null);
            Assert.That(options!.ShowVersion, Is.True);
        });
    }

    /// <summary>
    /// <c>--daemon</c> is recorded and reports daemon mode.
    /// </summary>
    [Test]
    public void TryParse_Daemon_IsRecorded()
    {
        bool parsed = EmuHostOptions.TryParse(["--daemon"], out EmuHostOptions? options, out string? error);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(error, Is.Null);
            Assert.That(options!.Daemon, Is.True);
            Assert.That(options.Mode, Is.EqualTo("daemon"));
        });
    }

    /// <summary>
    /// Each allowed <c>--log-level</c> value is stored.
    /// </summary>
    /// <param name="value">The log-level text.</param>
    /// <param name="expected">The parsed Serilog level.</param>
    [TestCase("Verbose", LogEventLevel.Verbose)]
    [TestCase("Debug", LogEventLevel.Debug)]
    [TestCase("Information", LogEventLevel.Information)]
    [TestCase("Warning", LogEventLevel.Warning)]
    [TestCase("Error", LogEventLevel.Error)]
    [TestCase("debug", LogEventLevel.Debug)]
    public void TryParse_LogLevel_IsStored(string value, LogEventLevel expected)
    {
        bool parsed = EmuHostOptions.TryParse(["--log-level", value], out EmuHostOptions? options, out string? error);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(error, Is.Null);
            Assert.That(options!.LogLevel, Is.EqualTo(expected));
        });
    }

    /// <summary>
    /// <c>--log-level=Warning</c> accepts an inline value.
    /// </summary>
    [Test]
    public void TryParse_LogLevelInline_IsStored()
    {
        bool parsed = EmuHostOptions.TryParse(["--log-level=Warning"], out EmuHostOptions? options, out string? error);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(error, Is.Null);
            Assert.That(options!.LogLevel, Is.EqualTo(LogEventLevel.Warning));
        });
    }

    /// <summary>
    /// <c>--dump-assemblies</c> is recorded.
    /// </summary>
    [Test]
    public void TryParse_DumpAssemblies_IsRecorded()
    {
        bool parsed = EmuHostOptions.TryParse(["--dump-assemblies"], out EmuHostOptions? options, out string? error);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(error, Is.Null);
            Assert.That(options!.DumpAssemblies, Is.True);
        });
    }

    /// <summary>
    /// Combined options are all recorded.
    /// </summary>
    [Test]
    public void TryParse_CombinedOptions_ParsesAll()
    {
        bool parsed = EmuHostOptions.TryParse(
            ["--daemon", "--log-level", "Debug", "--dump-assemblies"],
            out EmuHostOptions? options,
            out string? error);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(error, Is.Null);
            Assert.That(options!.Daemon, Is.True);
            Assert.That(options.LogLevel, Is.EqualTo(LogEventLevel.Debug));
            Assert.That(options.DumpAssemblies, Is.True);
            Assert.That(options.Mode, Is.EqualTo("daemon"));
        });
    }

    /// <summary>
    /// An unknown option is a usage error.
    /// </summary>
    [Test]
    public void TryParse_UnknownOption_IsUsageError()
    {
        bool parsed = EmuHostOptions.TryParse(["--bogus"], out _, out string? error);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.False);
            Assert.That(error, Does.Contain("unknown option"));
        });
    }

    /// <summary>
    /// A missing or invalid log level is a usage error.
    /// </summary>
    [Test]
    public void TryParse_InvalidLogLevel_IsUsageError()
    {
        AssertUsage(["--log-level"], "missing value");
        AssertUsage(["--log-level", "Nope"], "invalid --log-level");
    }

    private static void AssertUsage(string[] args, string expected)
    {
        bool parsed = EmuHostOptions.TryParse(args, out _, out string? error);
        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.False);
            Assert.That(error, Does.Contain(expected));
        });
    }
}