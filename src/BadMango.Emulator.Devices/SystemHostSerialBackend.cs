// <copyright file="SystemHostSerialBackend.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Runtime.InteropServices;

using BadMango.Emulator.Devices.Interfaces;

using Serilog;

/// <summary>
/// Production host-serial backend that opens <c>System.IO.Ports</c> devices and POSIX PTYs.
/// </summary>
public sealed class SystemHostSerialBackend : IHostSerialBackend
{
    private readonly ILogger? logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SystemHostSerialBackend"/> class.
    /// </summary>
    /// <param name="logger">Optional logger for native-handle diagnostics.</param>
    public SystemHostSerialBackend(ILogger? logger = null)
    {
        this.logger = logger;
    }

    /// <summary>
    /// Gets a shared backend. The instance is immutable.
    /// </summary>
    public static SystemHostSerialBackend Shared { get; } = new();

    /// <inheritdoc />
    public HostSerialCapabilities Capabilities => HostSerialSupport.Query();

    /// <inheritdoc />
    public string PlatformName
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                return "Windows";
            }

            if (OperatingSystem.IsMacOS())
            {
                return "macOS";
            }

            if (OperatingSystem.IsLinux())
            {
                return "Linux";
            }

            return RuntimeInformation.OSDescription;
        }
    }

    /// <inheritdoc />
    public IHostSerialConnection OpenExisting(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new SerialPortHostSerialConnection(path, logger);
    }

    /// <inheritdoc />
    public IHostSerialConnection CreatePty()
    {
        if (!Capabilities.SupportsCreatedPty)
        {
            throw new PlatformNotSupportedException(
                $"Creating a PTY is not supported on {PlatformName}.");
        }

        return new PtyHostSerialConnection();
    }
}