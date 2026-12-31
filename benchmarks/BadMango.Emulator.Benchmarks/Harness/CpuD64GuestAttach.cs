// <copyright file="CpuD64GuestAttach.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Benchmarks.Harness;

using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Attaches an existing 65C02 to a <see cref="CpuD64"/> 65C02 state for gate variants.
/// </summary>
internal static class CpuD64GuestAttach
{
    /// <summary>
    /// Wraps <paramref name="cpu"/> as a <see cref="CpuD64"/> 65C02 state and returns the same CPU instance.
    /// </summary>
    /// <param name="cpu">The 65C02 created by an existing fixture.</param>
    /// <returns>The host that owns the wrapped state. The caller keeps it alive for the benchmark.</returns>
    public static CpuD64 Wrap(Cpu65C02 cpu)
    {
        var host = new CpuD64(new D64FirmwareMemory());
        host.WrapCpu65C02(cpu);
        return host;
    }
}