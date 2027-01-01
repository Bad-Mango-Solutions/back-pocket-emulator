// <copyright file="EmuHostServices.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server;

using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Composition root for emuhost services.
/// </summary>
/// <remarks>
/// Later stories register the D64 host and related runtime services here.
/// This method is the only service-registration entry point used by <see cref="EmuHostApplication"/>.
/// </remarks>
public static class EmuHostServices
{
    /// <summary>
    /// Registers emuhost services.
    /// </summary>
    /// <param name="services">The host service collection.</param>
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
    }
}