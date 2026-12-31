// <copyright file="D64OpcodeDispatch.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Cached dispatch target for one D64 opcode.
/// </summary>
/// <param name="cpu">The CPU instance providing state and firmware memory.</param>
/// <param name="instruction">The decoded instruction for this call.</param>
public delegate void D64OpcodeDispatch(CpuD64 cpu, in D64DecodedInstruction instruction);