// <copyright file="FloatingBus.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

using System.Runtime.CompilerServices;

using Interfaces;

/// <summary>
/// Floating-bus helpers shared by bus and device read paths.
/// </summary>
public static class FloatingBus
{
    /// <summary>
    /// The fallback value used when a machine has no floating-bus source.
    /// </summary>
    public const byte DefaultValue = 0xFF;

    /// <summary>
    /// Reads the floating-bus byte from the supplied source, or returns <see cref="DefaultValue"/>.
    /// </summary>
    /// <param name="source">The machine floating-bus source, if present.</param>
    /// <param name="cycle">The current scheduler cycle.</param>
    /// <returns>The floating-bus byte for the cycle.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte Read(IFloatingBusSource? source, ulong cycle)
        => source?.ReadFloatingBus(cycle) ?? DefaultValue;
}