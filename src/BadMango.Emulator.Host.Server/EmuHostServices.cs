// <copyright file="EmuHostServices.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server;

using BadMango.Emulator.Systems;

using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Composition root for emuhost services.
/// </summary>
/// <remarks>
/// This method is the only service-registration entry point used by <see cref="EmuHostApplication"/>.
/// It registers the D64 host and boots the hypervisor firmware at startup.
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
        services.AddD64Host();
        services.AddHostedService<D64HostBootHostedService>();
    }
}