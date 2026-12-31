// <copyright file="D64FirmwareEventContext.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Firmware event context set by every firmware vector entry.
/// </summary>
/// <param name="VectorIndex">The host vector index.</param>
/// <param name="PartitionIndex">The partition index, or 0 when the entry has no partition.</param>
/// <param name="TimerId">The timer id, or 0 when the entry is not a timer event.</param>
internal readonly record struct D64FirmwareEventContext(int VectorIndex, int PartitionIndex, int TimerId);