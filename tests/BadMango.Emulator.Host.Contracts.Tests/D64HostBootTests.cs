// <copyright file="D64HostBootTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts.Tests;

using System.Text;

using BadMango.Emulator.Assembler;
using BadMango.Emulator.Core;
using BadMango.Emulator.Emulation.Cpu;
using BadMango.Emulator.Systems;
using BadMango.Unit.Components;

using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Boots the D64 hypervisor firmware and checks loader failure paths.
/// </summary>
[TestFixture]
[CancelAfter(20000)]
public class D64HostBootTests
{
    /// <summary>
    /// Rebuilding the firmware source produces the committed image bytes.
    /// </summary>
    [Test]
    public void RebuiltFirmwareImage_MatchesCommittedBytes()
    {
        string root = RepositoryRoot.Locate();
        string sourcePath = Path.Join(root, "firmware", "d64", "hypervisor.asm");
        string imagePath = Path.Join(root, "src", "BadMango.Emulator.Devices", "Resources", "d64-hypervisor.fw");
        string sourceText = File.ReadAllText(sourcePath);
        D64AssemblyResult assembled = D64Assembler.Assemble(sourceText, sourcePath, new D64FileSourceReader());
        Assert.That(assembled.Succeeded, Is.True, string.Join('\n', assembled.Diagnostics));
        byte[] rebuilt = D64FirmwareImagePacker.Pack(assembled.Payload);
        byte[] committed = File.ReadAllBytes(imagePath);
        Assert.That(rebuilt, Is.EqualTo(committed));
    }

    /// <summary>
    /// The committed image boots in D64 mode and reaches <c>ReportReady</c>.
    /// </summary>
    [Test]
    public void Boot_CommittedImage_ReportsReadyInD64Mode()
    {
        using D64Host host = CreateHost(new D64EmbeddedFirmwareImageSource());
        host.Boot();
        Assert.That(host.WaitForBoot(TimeSpan.FromSeconds(2)), Is.True);
        Assert.That(host.Failure, Is.EqualTo(D64FirmwareLoadFailure.None));
        Assert.That(host.IsReady, Is.True);
    }

    /// <summary>
    /// A missing image reports failure and leaves the host usable.
    /// </summary>
    [Test]
    public void Boot_MissingImage_ReportsFailureAndLeavesHostUsable()
    {
        using D64Host host = CreateHost(new ArrayImageSource(null));
        host.Boot();
        Assert.That(host.WaitForBoot(TimeSpan.FromSeconds(2)), Is.True);
        Assert.That(host.IsReady, Is.False);
        Assert.That(host.Failure, Is.EqualTo(D64FirmwareLoadFailure.MissingImage));
        host.Boot();
        Assert.That(host.BootCompleted, Is.True);
    }

    /// <summary>
    /// A nonzero reserved header byte reports <see cref="D64FirmwareLoadFailure.ReservedHeaderBytes"/>,
    /// starts no firmware thread, and logs one error.
    /// </summary>
    [Test]
    public void Boot_NonzeroReservedHeaderByte_ReportsFailureWithoutStartingFirmwareThread()
    {
        byte[] image = D64CommittedFirmwareImage.Read();
        image[13] = 1;
        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        using D64Host host = new(logger, new ArrayImageSource(image), new D64StopwatchRootTimebase());
        host.Boot();
        Assert.That(host.WaitForBoot(TimeSpan.FromSeconds(2)), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(host.Failure, Is.EqualTo(D64FirmwareLoadFailure.ReservedHeaderBytes));
            Assert.That(host.IsReady, Is.False);
            Assert.That(host.IsFirmwareThreadAlive, Is.False);
            Assert.That(sink.Messages, Has.Count.EqualTo(1));
            Assert.That(sink.Messages[0], Does.Contain("ReservedHeaderBytes"));
        });
    }

    /// <summary>
    /// A corrupt image reports failure and leaves the host usable.
    /// </summary>
    [Test]
    public void Boot_CorruptImage_ReportsFailureAndLeavesHostUsable()
    {
        byte[] image = D64CommittedFirmwareImage.Read();
        image[^1] ^= 0xFF;
        using D64Host host = CreateHost(new ArrayImageSource(image));
        host.Boot();
        Assert.That(host.WaitForBoot(TimeSpan.FromSeconds(2)), Is.True);
        Assert.That(host.IsReady, Is.False);
        Assert.That(host.Failure, Is.EqualTo(D64FirmwareLoadFailure.CrcMismatch));
    }

    /// <summary>
    /// Firmware that halts without <c>ReportReady</c> is a reported boot failure.
    /// </summary>
    [Test]
    public void Boot_NonBootingImage_ReportsFailureAndLeavesHostUsable()
    {
        byte[] payload = AssemblePayload(
            """
            .CPU "D64"
            .QUAD ResetHandler
            .QUAD ResetHandler
            .QUAD ResetHandler
            .QUAD ResetHandler
            .QUAD ResetHandler
            .QUAD ResetHandler
            .QUAD ResetHandler
            .QUAD ResetHandler
            ResetHandler:
                    HALT
            """);
        byte[] image = D64FirmwareImagePacker.Pack(payload);
        using D64Host host = CreateHost(new ArrayImageSource(image));
        host.Boot();
        Assert.That(host.WaitForBoot(TimeSpan.FromSeconds(2)), Is.True);
        Assert.That(host.IsReady, Is.False);
        Assert.That(host.Failure, Is.EqualTo(D64FirmwareLoadFailure.NoReportReady));
    }

    /// <summary>
    /// Halted firmware with no armed timers does not step again until it is woken.
    /// </summary>
    [Test]
    public void HaltedFirmware_WithNoTimers_DoesNotStepUntilWoken()
    {
        using D64Host host = CreateHost(new D64EmbeddedFirmwareImageSource());
        host.Boot();
        Assert.That(host.WaitForBoot(TimeSpan.FromSeconds(2)), Is.True);
        Assert.That(host.IsReady, Is.True);
        Assert.That(SpinUntil(() => host.IsFirmwareHalted, TimeSpan.FromSeconds(2)), Is.True);

        long haltedSteps = host.FirmwareStepCount;
        Thread.Sleep(50);
        Assert.That(host.IsFirmwareHalted, Is.True);
        Assert.That(host.FirmwareStepCount, Is.EqualTo(haltedSteps));

        host.RequestHostService();
        Assert.That(SpinUntil(() => host.FirmwareStepCount > haltedSteps, TimeSpan.FromSeconds(2)), Is.True);
    }

    /// <summary>
    /// A 30-day armed timer does not throw on the halted firmware thread.
    /// </summary>
    [Test]
    public void HaltedFirmware_ThirtyDayTimer_StaysAliveAndWakesNormally()
    {
        byte[] payload = AssemblePayload(
            """
            .CPU "D64"
            .QUAD ResetHandler
            .QUAD ResetHandler
            .QUAD ResetHandler
            .QUAD ResetHandler
            .QUAD ResetHandler
            .QUAD ResetHandler
            .QUAD ResetHandler
            .QUAD ResetHandler
            ResetHandler:
                    MOVI32  R0, #12
                    MOVI32  R1, #0
                    HVCALL
                    MOVI32  R0, #12
                    MOVI32  R1, #1
                    HVCALL
                    MOV     R3, R1
                    MOVI64  R4, #2592000000000000
                    ADD     R3, R4
                    MOVI32  R0, #12
                    MOVI32  R1, #2
                    MOVI32  R2, #1
                    HVCALL
            IdleLoop:
                    HALT
                    B       IdleLoop
            """);
        byte[] image = D64FirmwareImagePacker.Pack(payload);
        using D64Host host = CreateHost(new ArrayImageSource(image));
        host.Boot();
        Assert.That(host.WaitForBoot(TimeSpan.FromSeconds(2)), Is.True);
        Assert.That(host.IsReady, Is.True);
        Assert.That(SpinUntil(() => host.IsFirmwareHalted, TimeSpan.FromSeconds(2)), Is.True);
        Assert.That(host.IsFirmwareThreadAlive, Is.True);
        Assert.That(host.IsHostFailed, Is.False);

        long haltedSteps = host.FirmwareStepCount;
        Thread.Sleep(50);
        Assert.That(host.IsFirmwareThreadAlive, Is.True);
        Assert.That(host.IsFirmwareHalted, Is.True);
        Assert.That(host.FirmwareStepCount, Is.EqualTo(haltedSteps));

        host.RequestHostService();
        Assert.That(SpinUntil(() => host.FirmwareStepCount > haltedSteps, TimeSpan.FromSeconds(2)), Is.True);
        Assert.That(host.IsFirmwareThreadAlive, Is.True);
        Assert.That(host.IsHostFailed, Is.False);
    }

    /// <summary>
    /// A firmware fault after <c>ReportReady</c> is reported and leaves the host usable.
    /// </summary>
    [Test]
    public void Boot_FaultAfterReady_ReportsFailureAndLeavesHostUsable()
    {
        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        using D64Host host = new(logger, new D64EmbeddedFirmwareImageSource(), new D64StopwatchRootTimebase());
        host.Boot();
        Assert.That(host.WaitForBoot(TimeSpan.FromSeconds(2)), Is.True);
        Assert.That(host.IsReady, Is.True);

        host.QueueFirmwareNmi();
        Assert.That(SpinUntil(() => host.IsHostFailed, TimeSpan.FromSeconds(2)), Is.True);
        Assert.That(host.BootCompleted, Is.True);
        Assert.That(sink.Messages, Has.Some.Contains("stopped after ReportReady").Or.Some.Contains("firmware thread failed"));
    }

    /// <summary>
    /// CRC-32/ISO-HDLC matches the firmware-design check value.
    /// </summary>
    [Test]
    public void Crc32_AsciiCheckValue_MatchesIsoHdlc()
    {
        uint crc = Crc32.Compute(Encoding.ASCII.GetBytes("123456789"));
        Assert.That(crc, Is.EqualTo(0xCBF43926));
    }

    private static D64Host CreateHost(ID64FirmwareImageSource imageSource)
    {
        ILogger logger = new LoggerConfiguration().CreateLogger();
        return new D64Host(logger, imageSource, new D64StopwatchRootTimebase());
    }

    private static byte[] AssemblePayload(string source)
    {
        D64AssemblyResult assembled = D64Assembler.Assemble(source, "nonboot.asm", new D64FileSourceReader());
        Assert.That(assembled.Succeeded, Is.True, string.Join('\n', assembled.Diagnostics));
        return assembled.Payload;
    }

    private static bool SpinUntil(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(10);
        }

        return condition();
    }

    private sealed class ArrayImageSource : ID64FirmwareImageSource
    {
        private readonly byte[]? storedImage;

        public ArrayImageSource(byte[]? image)
        {
            storedImage = image;
        }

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

    private sealed class CollectingSink : ILogEventSink
    {
        public List<string> Messages { get; } = [];

        public void Emit(LogEvent logEvent) => Messages.Add(logEvent.RenderMessage());
    }
}