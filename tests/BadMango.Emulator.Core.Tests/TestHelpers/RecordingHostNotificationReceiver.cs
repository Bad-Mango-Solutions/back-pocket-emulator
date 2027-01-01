// <copyright file="RecordingHostNotificationReceiver.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests.TestHelpers;

using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Records host notifications for <c>HVCALL</c> tests.
/// </summary>
internal sealed class RecordingHostNotificationReceiver : ID64HostNotificationReceiver
{
    /// <summary>Gets the partition notices.</summary>
    public List<(int PartitionIndex, ushort? ExitReason, ulong? FaultingPc)> Notices { get; } = [];

    /// <summary>Gets the timer notices.</summary>
    public List<(int TimerId, int PartitionIndex, ulong NoticeCode)> TimerNotices { get; } = [];

    /// <summary>Gets the host-failure reports.</summary>
    public List<(ulong Far, ulong Fsc)> Failures { get; } = [];

    /// <summary>Gets or sets a value indicating whether the next notice throws.</summary>
    public bool ThrowOnNotice { get; set; }

    /// <summary>Gets or sets a probe that reports whether the hypervisor lock is held.</summary>
    public Func<bool>? LockHeldProbe { get; set; }

    /// <summary>Gets a value indicating whether a notice arrived while the hypervisor lock was held.</summary>
    public bool LockWasHeld { get; private set; }

    /// <inheritdoc />
    public void ReportNotice(int partitionIndex, ushort? exitReason, ulong? faultingPc)
    {
        if (LockHeldProbe?.Invoke() == true)
        {
            LockWasHeld = true;
        }

        if (ThrowOnNotice)
        {
            throw new InvalidOperationException("notice receiver failed");
        }

        Notices.Add((partitionIndex, exitReason, faultingPc));
    }

    /// <inheritdoc />
    public void ReportTimerNotice(int timerId, int partitionIndex, ulong noticeCode) =>
        TimerNotices.Add((timerId, partitionIndex, noticeCode));

    /// <inheritdoc />
    public void ReportHostFailure(ulong faultAddress, ulong faultStatus) =>
        Failures.Add((faultAddress, faultStatus));
}