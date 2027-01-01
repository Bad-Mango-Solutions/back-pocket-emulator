// <copyright file="D64Host.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host;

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
    private D64FirmwareMemory? memory;
    private D64Hypervisor? hypervisor;
    private CpuD64? cpu;
    private Thread? timerThread;
    private CancellationTokenSource? timerStop;
    private bool bootStarted;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="D64Host"/> class.
    /// </summary>
    /// <param name="logger">The host logger.</param>
    /// <param name="imageSource">The firmware image source.</param>
    /// <param name="rootTimebase">The root timebase used by the hypervisor.</param>
    public D64Host(
        ILogger logger,
        ID64FirmwareImageSource imageSource,
        ID64RootTimebase rootTimebase)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(imageSource);
        ArgumentNullException.ThrowIfNull(rootTimebase);
        this.logger = logger.ForContext<D64Host>();
        this.imageSource = imageSource;
        this.rootTimebase = rootTimebase;
    }

    /// <summary>Gets a value indicating whether firmware reported ready.</summary>
    public bool IsReady { get; private set; }

    /// <summary>Gets the named boot or load failure, or <see cref="D64FirmwareLoadFailure.None"/>.</summary>
    public D64FirmwareLoadFailure Failure { get; private set; }

    /// <summary>Gets a value indicating whether a boot attempt has finished.</summary>
    public bool BootCompleted => bootCompleted.IsSet;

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
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            Fail(D64FirmwareLoadFailure.NoReportReady, ex);
        }
    }

    /// <summary>
    /// Waits until boot succeeds or fails.
    /// </summary>
    /// <param name="timeout">The maximum wait.</param>
    /// <returns><see langword="true"/> when boot completed within the timeout.</returns>
    public bool WaitForBoot(TimeSpan timeout) => bootCompleted.Wait(timeout);

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        StopTimerThread();
        cpu?.Dispose();
        hypervisor?.Dispose();
        bootCompleted.Dispose();
        timerStop?.Dispose();
    }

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
                else if (executingCpu.IsFailed || executingHypervisor.IsHostFailed)
                {
                    return;
                }

                if (step.State == CpuRunState.Halted)
                {
                    stop.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(1));
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            if (!bootCompleted.IsSet)
            {
                Fail(D64FirmwareLoadFailure.NoReportReady, ex);
            }
        }
    }

    private void Fail(D64FirmwareLoadFailure failure, Exception? exception = null)
    {
        IsReady = false;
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

    private void StopTimerThread()
    {
        try
        {
            timerStop?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Dispose can race with a late boot-thread exit.
        }

        if (timerThread is not null && timerThread != Thread.CurrentThread)
        {
            timerThread.Join(TimeSpan.FromSeconds(2));
        }
    }
}