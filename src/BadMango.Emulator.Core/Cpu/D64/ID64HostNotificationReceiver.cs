// <copyright file="ID64HostNotificationReceiver.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// C# host receiver for firmware notices, timer notices and host-failure reports.
/// </summary>
public interface ID64HostNotificationReceiver
{
    /// <summary>
    /// Reports one partition notice.
    /// </summary>
    /// <param name="partitionIndex">The partition index.</param>
    /// <param name="exitReason">The latest exit reason, or <see langword="null"/> when the partition has no exit frame.</param>
    /// <param name="faultingPc">The faulting <c>PC</c>, or <see langword="null"/> when the partition has no exit frame.</param>
    void ReportNotice(int partitionIndex, ushort? exitReason, ulong? faultingPc);

    /// <summary>
    /// Reports one timer notice.
    /// </summary>
    /// <param name="timerId">The timer id, 1–16.</param>
    /// <param name="partitionIndex">The partition index, or 0 when the timer has no partition.</param>
    /// <param name="noticeCode">The notice code.</param>
    void ReportTimerNotice(int timerId, int partitionIndex, ulong noticeCode);

    /// <summary>
    /// Reports that the host firmware failed.
    /// </summary>
    /// <param name="faultAddress">The <c>FAR</c> value.</param>
    /// <param name="faultStatus">The <c>FSC</c> value.</param>
    void ReportHostFailure(ulong faultAddress, ulong faultStatus);
}