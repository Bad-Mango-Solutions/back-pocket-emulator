// <copyright file="D64NullHostNotificationReceiver.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Host notification receiver that discards every report.
/// </summary>
public sealed class D64NullHostNotificationReceiver : ID64HostNotificationReceiver
{
    private D64NullHostNotificationReceiver()
    {
    }

    /// <summary>
    /// Gets the shared instance used when a host does not inject a receiver.
    /// </summary>
    public static D64NullHostNotificationReceiver Instance { get; } = new();

    /// <inheritdoc />
    public void ReportNotice(int partitionIndex, ushort? exitReason, ulong? faultingPc)
    {
        _ = partitionIndex;
        _ = exitReason;
        _ = faultingPc;
    }

    /// <inheritdoc />
    public void ReportTimerNotice(int timerId, int partitionIndex, ulong noticeCode)
    {
        _ = timerId;
        _ = partitionIndex;
        _ = noticeCode;
    }

    /// <inheritdoc />
    public void ReportHostFailure(ulong faultAddress, ulong faultStatus)
    {
        _ = faultAddress;
        _ = faultStatus;
    }
}