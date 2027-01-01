// <copyright file="D64HvCallError.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Firmware <c>HVCALL</c> error codes from instruction-set §3.1.
/// </summary>
public enum D64HvCallError : ulong
{
    /// <summary>The call succeeded.</summary>
    None = 0,

    /// <summary><c>R0</c> is not a defined service.</summary>
    BadService = 1,

    /// <summary><c>R1</c> is not a defined operation of that service.</summary>
    BadOperation = 2,

    /// <summary>The grant for that operation is absent.</summary>
    CapabilityDenied = 3,

    /// <summary>An argument is out of range, a pointer is unusable, or a reserved field is nonzero.</summary>
    BadArgument = 4,

    /// <summary>The named partition, unit, slot or path does not exist.</summary>
    NotFound = 5,

    /// <summary>The target is in a state that rejects the operation.</summary>
    Busy = 6,

    /// <summary>The host operation failed after the arguments were accepted.</summary>
    Failed = 7,
}