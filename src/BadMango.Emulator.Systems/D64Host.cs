// <copyright file="D64Host.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Systems;

using System.Buffers.Binary;
using System.Globalization;

using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Emulation.Cpu;

using Serilog;

/// <summary>
/// DI singleton that owns the Milestone 1 firmware region and boots the D64 hypervisor firmware.
/// </summary>
/// <remarks>
/// The host never creates, starts, stops or destroys a partition on its own. It brings up the
/// firmware and reports whether <c>ReportReady</c> was reached.
/// </remarks>
public sealed class D64Host : IDisposable
{
    private readonly Lock bootLock = new();
    private readonly ILogger logger;
    private readonly ID64FirmwareImageSource imageSource;
    private readonly ID64RootTimebase rootTimebase;
    private readonly ManualResetEventSlim bootCompleted = new(false);
    private readonly ManualResetEventSlim firmwareWake = new(false);
    private D64FirmwareMemory? memory;
    private D64Hypervisor? hypervisor;
    private CpuD64? cpu;
    private Thread? timerThread;
    private CancellationTokenSource? timerStop;
    private bool bootStarted;
    private bool disposed;
    private long firmwareStepCount;

    /// <summary>
    /// Initializes a new instance of the <see cref="D64Host"/> class.
    /// </summary>
    /// <param name="hostLogger">The host logger.</param>
    /// <param name="firmwareImageSource">The firmware image source.</param>
    /// <param name="timebase">The root timebase used by the hypervisor.</param>
    public D64Host(
        ILogger hostLogger,
        ID64FirmwareImageSource firmwareImageSource,
        ID64RootTimebase timebase)
    {
        ArgumentNullException.ThrowIfNull(hostLogger);
        ArgumentNullException.ThrowIfNull(firmwareImageSource);
        ArgumentNullException.ThrowIfNull(timebase);
        logger = hostLogger.ForContext<D64Host>();
        imageSource = firmwareImageSource;
        rootTimebase = timebase;
    }

    /// <summary>Gets a value indicating whether firmware reported ready.</summary>
    public bool IsReady { get; private set; }

    /// <summary>Gets a value indicating whether the host firmware failed after boot or during boot.</summary>
    public bool IsHostFailed { get; private set; }

    /// <summary>Gets the named boot or load failure, or <see cref="D64FirmwareLoadFailure.None"/>.</summary>
    public D64FirmwareLoadFailure Failure { get; private set; }

    /// <summary>Gets a value indicating whether a boot attempt has finished.</summary>
    public bool BootCompleted => bootCompleted.IsSet;

    /// <summary>Gets the number of firmware <c>Step</c> calls issued by the timer thread.</summary>
    public long FirmwareStepCount => Interlocked.Read(ref firmwareStepCount);

    /// <summary>Gets a value indicating whether firmware fetch is halted.</summary>
    public bool IsFirmwareHalted => cpu?.IsHalted == true;

    /// <summary>Gets a value indicating whether the firmware timer thread is still running.</summary>
    public bool IsFirmwareThreadAlive => timerThread?.IsAlive == true;

    /// <summary>
    /// Loads the firmware image and boots it in D64 mode. Failures are reported and do not throw.
    /// </summary>
    public void Boot()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        lock (bootLock)
        {
            if (bootStarted)
            {
                return;
            }

            bootStarted = true;
        }

        try
        {
            StartBoot();
        }
        catch (Exception ex) when (D64ContainableException.IsContainable(ex))
        {
            // A crash is P0: boot reports the failure and leaves the process alive.
            Fail(D64FirmwareLoadFailure.NoReportReady, ex);
        }
    }

    /// <summary>
    /// Waits until boot succeeds or fails.
    /// </summary>
    /// <param name="timeout">The maximum wait.</param>
    /// <returns><see langword="true"/> when boot completed within the timeout.</returns>
    public bool WaitForBoot(TimeSpan timeout) => bootCompleted.Wait(timeout);

    /// <summary>
    /// Queues an unbound host-service wake and unblocks the halted firmware thread.
    /// </summary>
    public void RequestHostService()
    {
        CpuD64? executingCpu = cpu;
        if (executingCpu is null)
        {
            return;
        }

        executingCpu.Post(() => executingCpu.QueueFirmwareHostService(0));
        firmwareWake.Set();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        bool started;
        lock (bootLock)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            started = bootStarted;
        }

        bool firmwareExited = StopTimerThread();
        int partitionsStopped = hypervisor?.CountAttachedPartitions() ?? 0;
        cpu?.Dispose();
        hypervisor?.Dispose();
        bootCompleted.Dispose();
        firmwareWake.Dispose();
        timerStop?.Dispose();
        if (!started)
        {
            return;
        }

        if (!firmwareExited)
        {
            logger.Warning("{Line:l}", "hypervisor shutdown incomplete reason=firmware-thread-timeout");
            return;
        }

        logger.Information(
            "{Line:l}",
            string.Create(CultureInfo.InvariantCulture, $"hypervisor shutdown complete partitionsStopped={partitionsStopped}"));
    }

    /// <summary>
    /// Queues a firmware NMI so tests can inject a post-ready unexpected vector.
    /// </summary>
    internal void QueueFirmwareNmi()
    {
        CpuD64? executingCpu = cpu;
        if (executingCpu is null)
        {
            return;
        }

        executingCpu.Post(() => executingCpu.QueueFirmwareNmi());
        firmwareWake.Set();
    }

    private static string FormatService(ushort service) =>
        service.ToString(CultureInfo.InvariantCulture) + ":" + D64HostServiceCatalog.ServiceName(service);

    private void StartBoot()
    {
        if (!imageSource.TryRead(out byte[] image))
        {
            Fail(D64FirmwareLoadFailure.MissingImage);
            return;
        }

        if (!D64FirmwareImageLoader.TryLoad(image, out byte[] header, out byte[] payload, out D64FirmwareLoadFailure failure))
        {
            Fail(failure);
            return;
        }

        memory = new D64FirmwareMemory();
        memory.Load(payload);
        memory.WriteHeaderCopy(header);
        hypervisor = new D64Hypervisor(rootTimebase);
        cpu = new CpuD64(memory, hypervisor);
        cpu.Reset();
        if (cpu.MODE != D64Constants.ModeD64 || cpu.Privilege != PrivilegeLevel.Hypervisor)
        {
            Fail(D64FirmwareLoadFailure.NoReportReady);
            return;
        }

        LogBootSummary(image, header);
        timerStop = new CancellationTokenSource();
        timerThread = new Thread(RunTimerThread)
        {
            IsBackground = true,
            Name = "D64 firmware timer",
        };
        timerThread.Start();
    }

    private void RunTimerThread()
    {
        CpuD64 executingCpu = cpu!;
        D64Hypervisor executingHypervisor = hypervisor!;
        CancellationToken stop = timerStop!.Token;
        ulong bootStart = rootTimebase.NowNanoseconds;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                CpuStepResult step = executingCpu.Step();
                Interlocked.Increment(ref firmwareStepCount);
                if (!IsReady && executingHypervisor.IsReady)
                {
                    IsReady = true;
                    Failure = D64FirmwareLoadFailure.None;
                    bootCompleted.Set();
                }

                if (!bootCompleted.IsSet)
                {
                    bool boundExceeded = rootTimebase.NowNanoseconds - bootStart >= D64Constants.FirmwareBootBoundNanoseconds;
                    bool haltedWithoutReady = step.State == CpuRunState.Halted && !executingHypervisor.IsReady;
                    if (executingCpu.IsFailed || executingHypervisor.IsHostFailed || boundExceeded || haltedWithoutReady)
                    {
                        Fail(D64FirmwareLoadFailure.NoReportReady);
                        return;
                    }
                }
                else if (executingCpu.IsFailed || executingHypervisor.IsHostFailed || step.State == CpuRunState.Stopped)
                {
                    IsHostFailed = true;
                    logger.Error(
                        "D64 firmware stopped after ReportReady. Failed={Failed} HostFailed={HostFailed} State={State}.",
                        executingCpu.IsFailed,
                        executingHypervisor.IsHostFailed,
                        step.State);
                    return;
                }

                if (step.State == CpuRunState.Halted)
                {
                    WaitWhileHalted(executingHypervisor, stop);
                }
            }
        }
        catch (Exception ex) when (D64ContainableException.IsContainable(ex))
        {
            // A crash is P0: the firmware thread reports the failure and keeps the process alive.
            if (!bootCompleted.IsSet)
            {
                Fail(D64FirmwareLoadFailure.NoReportReady, ex);
            }
            else
            {
                IsHostFailed = true;
                logger.Error(ex, "D64 firmware thread failed after ReportReady.");
            }
        }
    }

    private void WaitWhileHalted(D64Hypervisor executingHypervisor, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            int timeoutMs = Timeout.Infinite;
            if (executingHypervisor.TryGetEarliestArmedDeadline(out ulong deadline))
            {
                ulong now = rootTimebase.NowNanoseconds;
                if (deadline <= now)
                {
                    firmwareWake.Reset();
                    return;
                }

                ulong remainingMs = ((deadline - now) + 999_999UL) / 1_000_000UL;
                timeoutMs = remainingMs > int.MaxValue ? int.MaxValue : (int)remainingMs;
            }

            try
            {
                if (firmwareWake.Wait(timeoutMs, stop))
                {
                    firmwareWake.Reset();
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                // Shutdown cancels the wait.
                return;
            }

            if (timeoutMs != int.MaxValue)
            {
                return;
            }
        }
    }

    private void Fail(D64FirmwareLoadFailure failure, Exception? exception = null)
    {
        IsReady = false;
        IsHostFailed = true;
        Failure = failure;
        if (exception is null)
        {
            logger.Error("D64 firmware boot failed: {Failure}.", failure);
        }
        else
        {
            logger.Error(exception, "D64 firmware boot failed: {Failure}.", failure);
        }

        bootCompleted.Set();
        StopTimerThread();
    }

    private void LogBootSummary(byte[] image, byte[] header)
    {
        ushort formatVersion = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8));
        uint payloadCrc = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(28));
        logger.Information(
            "{Line:l}",
            D64LogFormat.FirmwareLoadedLine(formatVersion, image.Length, payloadCrc, imageSource.SourceDescription));

        D64FirmwareMemory firmwareMemory = memory!;
        logger.Information(
            "{Line:l}",
            D64LogFormat.MachineLine(
            [
                new KeyValuePair<string, string>("cpu", "D64"),
                new KeyValuePair<string, string>("cores", "1"),
                new KeyValuePair<string, string>("ram", D64LogFormat.FormatByteSize(firmwareMemory.Size)),
                new KeyValuePair<string, string>("storage", "none"),
            ]));

        D64HostServiceCatalog catalog = hypervisor!.Catalog;
        var services = new List<string>
        {
            FormatService(10),
            FormatService(11),
            FormatService(12),
        };
        IReadOnlyList<D64HostServiceCatalog.RegisteredBackend> backends = catalog.EnumerateRegisteredBackends();
        var listedServices = new HashSet<ushort>();
        foreach (D64HostServiceCatalog.RegisteredBackend backend in backends)
        {
            if (listedServices.Add(backend.Service))
            {
                services.Add(FormatService(backend.Service));
            }
        }

        var devices = new List<string>
        {
            "12:Timer=" + rootTimebase.GetType().Name,
        };
        foreach (D64HostServiceCatalog.RegisteredBackend backend in backends)
        {
            devices.Add(
                backend.Service.ToString(CultureInfo.InvariantCulture)
                + ":"
                + backend.Operation.ToString(CultureInfo.InvariantCulture)
                + "="
                + backend.BackendType);
        }

        logger.Information("{Line:l}", D64LogFormat.ServicesLine(services, devices));
    }

    private bool StopTimerThread()
    {
        try
        {
            timerStop?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Dispose can race with a late boot-thread exit.
        }

        firmwareWake.Set();
        Thread? thread = timerThread;
        if (thread is null)
        {
            return true;
        }

        if (thread != Thread.CurrentThread)
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }

        return !thread.IsAlive;
    }
}