// <copyright file="ID64HostServiceBackend.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Backend for one defined catalog operation of services 1–8.
/// </summary>
public interface ID64HostServiceBackend
{
    /// <summary>
    /// Executes the operation after the dispatcher has accepted the arguments.
    /// </summary>
    /// <param name="call">The call arguments. Results are written back onto this instance.</param>
    /// <returns>The §3.1 error code. <see cref="D64HvCallError.None"/> is success.</returns>
    D64HvCallError Execute(D64HostServiceCall call);
}