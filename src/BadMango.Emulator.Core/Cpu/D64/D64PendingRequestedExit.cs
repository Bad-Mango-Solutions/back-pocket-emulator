// <copyright file="D64PendingRequestedExit.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// One requested guest exit recorded by <see cref="CpuD64.RequestExit"/>.
/// </summary>
/// <param name="Reason">The requested exit reason.</param>
/// <param name="AttemptedOperation">The attempted-operation value supplied with the request.</param>
internal sealed record D64PendingRequestedExit(D64ExitReason Reason, ulong AttemptedOperation);