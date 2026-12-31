// <copyright file="CpuD64.Cpu65C02.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using BadMango.Emulator.Bus.Interfaces;

/// <content>
/// 65C02 guest-state factory, tracking and debug snapshot.
/// </content>
public sealed partial class CpuD64
{
    /// <summary>
    /// Creates a 65C02 state that owns a new <see cref="Cpu65C02"/> constructed from <paramref name="context"/>.
    /// </summary>
    /// <param name="context">The event context supplied to the new 65C02.</param>
    /// <returns>The created 65C02 state.</returns>
    /// <exception cref="ObjectDisposedException">Thrown when the CPU has been disposed.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
    internal D64Cpu65C02 CreateCpu65C02State(IEventContext context)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(context);
        return AttachCpu65C02(new Cpu65C02(context));
    }

    /// <summary>
    /// Attaches an existing <see cref="Cpu65C02"/> unchanged.
    /// </summary>
    /// <param name="cpu">The 65C02 to attach.</param>
    /// <returns>The 65C02 state that owns <paramref name="cpu"/>.</returns>
    /// <exception cref="ObjectDisposedException">Thrown when the CPU has been disposed.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="cpu"/> is null.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="cpu"/> is already attached to this host.</exception>
    internal D64Cpu65C02 WrapCpu65C02(Cpu65C02 cpu)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(cpu);
        return AttachCpu65C02(cpu);
    }

    /// <summary>
    /// Captures a side-effect-free snapshot of a 65C02 state.
    /// </summary>
    /// <param name="state">The 65C02 state to snapshot.</param>
    /// <returns>The snapshot: mode 2, <c>PC</c>, and registers <c>A</c>, <c>X</c>, <c>Y</c>, <c>S</c> and <c>P</c>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="state"/> is null.</exception>
    internal D64Cpu65C02Snapshot CaptureCpu65C02Snapshot(D64Cpu65C02 state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.CaptureSnapshot();
    }

    private D64Cpu65C02 AttachCpu65C02(Cpu65C02 cpu)
    {
        foreach (D64Cpu65C02 existing in cpu65C02States)
        {
            if (ReferenceEquals(existing.Cpu, cpu))
            {
                throw new ArgumentException("The 65C02 is already attached to this CpuD64.", nameof(cpu));
            }
        }

        var state = new D64Cpu65C02(cpu);
        cpu65C02States.Add(state);
        return state;
    }
}