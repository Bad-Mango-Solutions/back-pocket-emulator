// <copyright file="D64HostLoggingTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts.Tests;

using System.Buffers.Binary;
using System.Globalization;

using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Systems;
using BadMango.Unit.Components;

using Serilog;

/// <summary>
/// D64 host boot and shutdown log lines.
/// </summary>
[TestFixture]
[CancelAfter(20000)]
public sealed class D64HostLoggingTests
{
    /// <summary>
    /// The committed embedded image logs the header format, length, CRC and <c>source=embedded</c>.
    /// </summary>
    [Test]
    public void Boot_CommittedImage_LogsFirmwareMachineAndServices()
    {
        byte[] image = ReadCommittedImage();
        ushort formatVersion = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(8));
        uint payloadCrc = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(28));
        var sink = new CollectingLogSink(CultureInfo.InvariantCulture);
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        using D64Host host = new(logger, new D64EmbeddedFirmwareImageSource(), new D64StopwatchRootTimebase());

        host.Boot();
        Assert.That(host.WaitForBoot(TimeSpan.FromSeconds(2)), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(host.IsReady, Is.True);
            Assert.That(sink.Contains(D64LogFormat.FirmwareLoadedLine(formatVersion, image.Length, payloadCrc, "embedded")), Is.True, string.Join(Environment.NewLine, sink.Messages));
            Assert.That(sink.Contains("hypervisor machine: cpu=D64 cores=1 ram=1MiB storage=none"), Is.True, string.Join(Environment.NewLine, sink.Messages));
            Assert.That(sink.Contains("hypervisor services: services=[10:PartitionMemory,11:PartitionControl,12:HostControl] devices=[12:Timer=D64StopwatchRootTimebase]"), Is.True, string.Join(Environment.NewLine, sink.Messages));
        });
    }

    /// <summary>
    /// A file-described image source logs <c>path:</c> and the absolute path.
    /// </summary>
    [Test]
    public void Boot_FileSource_LogsPathSource()
    {
        byte[] image = ReadCommittedImage();
        var sink = new CollectingLogSink(CultureInfo.InvariantCulture);
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        using D64Host host = new(logger, new ArrayImageSource(image, "path:/tmp/test.fw"), new D64StopwatchRootTimebase());

        host.Boot();
        Assert.That(host.WaitForBoot(TimeSpan.FromSeconds(2)), Is.True);
        Assert.That(sink.Contains("source=path:/tmp/test.fw"), Is.True, string.Join(Environment.NewLine, sink.Messages));
    }

    /// <summary>
    /// Missing and corrupt images log only the existing boot failure.
    /// </summary>
    /// <param name="corrupt">Whether the image is present but corrupt.</param>
    [TestCase(false)]
    [TestCase(true)]
    public void Boot_MissingOrCorruptImage_LogsFailureWithoutBootSummary(bool corrupt)
    {
        byte[]? image = corrupt ? ReadCommittedImage() : null;
        if (image is not null)
        {
            image[^1] ^= 0xFF;
        }

        var sink = new CollectingLogSink(CultureInfo.InvariantCulture);
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var host = new D64Host(logger, new ArrayImageSource(image), new D64StopwatchRootTimebase());
        host.Boot();
        Assert.That(host.WaitForBoot(TimeSpan.FromSeconds(2)), Is.True);
        host.Dispose();
        host.Dispose();

        Assert.Multiple(() =>
        {
            Assert.That(sink.Contains("D64 firmware boot failed"), Is.True, string.Join(Environment.NewLine, sink.Messages));
            Assert.That(sink.Contains("hypervisor firmware loaded"), Is.False, string.Join(Environment.NewLine, sink.Messages));
            Assert.That(sink.Contains("hypervisor machine:"), Is.False, string.Join(Environment.NewLine, sink.Messages));
            Assert.That(sink.Contains("hypervisor services:"), Is.False, string.Join(Environment.NewLine, sink.Messages));
            Assert.That(sink.Contains("hypervisor ready"), Is.False, string.Join(Environment.NewLine, sink.Messages));
            Assert.That(sink.Messages.Count(message => message.Contains("hypervisor shutdown complete partitionsStopped=0", StringComparison.Ordinal)), Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Repeated boot and repeated disposal do not duplicate boot or shutdown lines.
    /// </summary>
    [Test]
    public void BootAndDispose_Repeated_DoNotDuplicateLines()
    {
        var sink = new CollectingLogSink(CultureInfo.InvariantCulture);
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var host = new D64Host(logger, new D64EmbeddedFirmwareImageSource(), new D64StopwatchRootTimebase());
        host.Boot();
        Assert.That(host.WaitForBoot(TimeSpan.FromSeconds(2)), Is.True);
        host.Boot();
        host.Dispose();
        host.Dispose();

        Assert.Multiple(() =>
        {
            Assert.That(sink.Messages.Count(message => message.Contains("hypervisor firmware loaded", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(sink.Messages.Count(message => message.Contains("hypervisor machine:", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(sink.Messages.Count(message => message.Contains("hypervisor services:", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(sink.Messages.Count(message => message.Contains("hypervisor shutdown complete partitionsStopped=0", StringComparison.Ordinal)), Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Disposing a host that never booted logs nothing.
    /// </summary>
    [Test]
    public void Dispose_WithoutBoot_LogsNothing()
    {
        var sink = new CollectingLogSink(CultureInfo.InvariantCulture);
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var host = new D64Host(logger, new D64EmbeddedFirmwareImageSource(), new D64StopwatchRootTimebase());
        host.Dispose();
        Assert.That(sink.Messages, Is.Empty);
    }

    private static byte[] ReadCommittedImage()
    {
        string path = Path.Join(
            RepositoryRoot.Locate(),
            "src",
            "BadMango.Emulator.Devices",
            "Resources",
            "d64-hypervisor.fw");
        return File.ReadAllBytes(path);
    }

    private sealed class ArrayImageSource : ID64FirmwareImageSource
    {
        private readonly byte[]? storedImage;

        public ArrayImageSource(byte[]? image, string sourceDescription = "embedded")
        {
            storedImage = image;
            SourceDescription = sourceDescription;
        }

        public string SourceDescription { get; }

        public bool TryRead(out byte[] image)
        {
            if (storedImage is null)
            {
                image = [];
                return false;
            }

            image = storedImage;
            return true;
        }
    }
}