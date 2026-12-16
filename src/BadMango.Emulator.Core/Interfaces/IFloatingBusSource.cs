// <copyright file="IFloatingBusSource.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus.Interfaces;

/// <summary>
/// Provides the current floating-bus byte for a machine at a given cycle.
/// </summary>
public interface IFloatingBusSource
{
    /// <summary>
    /// Reads the floating-bus byte at the supplied cycle.
    /// </summary>
    /// <param name="cycle">The current scheduler cycle.</param>
    /// <returns>The undriven data-bus byte for that cycle.</returns>
    byte ReadFloatingBus(ulong cycle);
}