// <copyright file="MachineLogger.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Bus;

using Serilog;

/// <summary>
/// Non-disposable holder for the logger supplied to <see cref="MachineBuilder.WithLogger"/>.
/// </summary>
/// <remarks>
/// <para>
/// Devices resolve this component instead of <see cref="ILogger"/>. Serilog's
/// <see cref="ILogger"/> is <see cref="IDisposable"/>, and <see cref="Machine.Dispose"/>
/// disposes every disposable component. Registering the logger itself would dispose the
/// caller's sinks, or the shared <see cref="Serilog.Core.Logger.None"/> singleton.
/// </para>
/// <para>
/// The holder owns nothing. Disposing the machine leaves the logger open.
/// </para>
/// </remarks>
internal sealed class MachineLogger
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MachineLogger"/> class.
    /// </summary>
    /// <param name="logger">The logger devices should use. Not disposed with the machine.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="logger"/> is <see langword="null"/>.</exception>
    internal MachineLogger(ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        Logger = logger;
    }

    /// <summary>
    /// Gets the logger supplied to the machine builder, or <see cref="Serilog.Core.Logger.None"/> when none was supplied.
    /// </summary>
    internal ILogger Logger { get; }
}