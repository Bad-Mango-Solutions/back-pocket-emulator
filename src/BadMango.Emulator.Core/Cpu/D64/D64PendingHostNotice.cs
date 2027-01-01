// <copyright file="D64PendingHostNotice.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Host notice captured during dispatch and delivered after the hypervisor lock is released.
/// </summary>
internal sealed class D64PendingHostNotice
{
    /// <summary>Gets or sets the notice kind.</summary>
    public D64PendingHostNoticeKind Kind { get; set; }

    /// <summary>Gets or sets the partition index.</summary>
    public int PartitionIndex { get; set; }

    /// <summary>Gets or sets the timer id.</summary>
    public int TimerId { get; set; }

    /// <summary>Gets or sets the notice code.</summary>
    public ulong NoticeCode { get; set; }

    /// <summary>Gets or sets the exit reason.</summary>
    public ushort? ExitReason { get; set; }

    /// <summary>Gets or sets the faulting <c>PC</c>.</summary>
    public ulong? FaultingPc { get; set; }

    /// <summary>Gets or sets the host-failure address.</summary>
    public ulong FaultAddress { get; set; }

    /// <summary>Gets or sets the host-failure status.</summary>
    public ulong FaultStatus { get; set; }
}