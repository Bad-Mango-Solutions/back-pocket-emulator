// <copyright file="D64HostServiceCollectionExtensions.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host;

using BadMango.Emulator.Emulation.Cpu;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

/// <summary>
/// Registers the D64 host singleton and its boot hosted service.
/// </summary>
public static class D64HostServiceCollectionExtensions
{
    /// <summary>
    /// Adds the D64 host, firmware image source, root timebase and boot hosted service.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same service collection.</returns>
    public static IServiceCollection AddD64Host(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ID64FirmwareImageSource, D64EmbeddedFirmwareImageSource>();
        services.TryAddSingleton<ID64RootTimebase, D64StopwatchRootTimebase>();
        services.TryAddSingleton<D64Host>();
        services.AddHostedService<D64HostBootHostedService>();
        return services;
    }
}