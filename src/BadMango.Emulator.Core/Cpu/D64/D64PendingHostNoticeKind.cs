// <copyright file="D64PendingHostNoticeKind.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Kind of host notice delivered after an <c>HVCALL</c>.
/// </summary>
internal enum D64PendingHostNoticeKind
{
    /// <summary>A partition notice.</summary>
    Partition,

    /// <summary>A timer notice.</summary>
    Timer,

    /// <summary>A host-failure notice.</summary>
    HostFailure,
}