// <copyright file="PocketSerialTcpSettings.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Net;

using BadMango.Emulator.Core.Configuration;

using Serilog;

/// <summary>
/// Shared TCP bind, port, mode, and CR-filter defaults for PocketSerial transports.
/// </summary>
internal static class PocketSerialTcpSettings
{
    /// <summary>
    /// Default bind address when the profile omits <c>transport.bind</c>.
    /// </summary>
    public const string DefaultBind = "127.0.0.1";

    /// <summary>
    /// Default TCP port when the profile omits <c>transport.port</c>.
    /// </summary>
    public const int DefaultPort = 6502;

    /// <summary>
    /// Parses a bind or remote host address, falling back to loopback when the value is invalid.
    /// </summary>
    /// <param name="bind">The configured address.</param>
    /// <param name="logger">Logger for invalid-address diagnostics.</param>
    /// <returns>The parsed address.</returns>
    public static IPAddress ParseAddress(string? bind, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        string value = string.IsNullOrWhiteSpace(bind) ? DefaultBind : bind.Trim();
        if (IPAddress.TryParse(value, out IPAddress? address))
        {
            return address;
        }

        logger.Warning(
            "PocketSerial TCP address {Bind} is invalid. Using {DefaultBind}.",
            value,
            DefaultBind);
        return IPAddress.Parse(DefaultBind);
    }

    /// <summary>
    /// Resolves a listen or client port. Port <c>0</c> is accepted so tests can bind ephemerally.
    /// </summary>
    /// <param name="port">The configured port.</param>
    /// <param name="logger">Logger for out-of-range diagnostics.</param>
    /// <returns>The resolved port.</returns>
    public static int ResolvePort(int? port, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        if (port is null)
        {
            return DefaultPort;
        }

        if (port is >= 0 and <= 65535)
        {
            return port.Value;
        }

        logger.Warning(
            "PocketSerial TCP port {Port} is out of range. Using {DefaultPort}.",
            port,
            DefaultPort);
        return DefaultPort;
    }

    /// <summary>
    /// Resolves <c>raw</c> versus <c>telnet</c>. An omitted mode selects telnet.
    /// </summary>
    /// <param name="mode">The configured mode.</param>
    /// <param name="logger">Logger for unknown-mode diagnostics.</param>
    /// <returns><see langword="true"/> when telnet handling is enabled.</returns>
    public static bool ResolveTelnetMode(string? mode, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        if (string.IsNullOrWhiteSpace(mode) || string.Equals(mode, "telnet", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(mode, "raw", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        logger.Warning("PocketSerial TCP mode {Mode} is unknown. Using telnet.", mode);
        return true;
    }

    /// <summary>
    /// Resolves the NUL-after-CR filter. Telnet defaults to on; raw defaults to off.
    /// </summary>
    /// <param name="transport">The transport configuration.</param>
    /// <param name="telnetMode">Whether telnet mode is active.</param>
    /// <returns>Whether NUL after CR is stripped.</returns>
    public static bool ResolveStripNullAfterCr(
        PocketSerialConfig.PocketSerialTransportConfig transport,
        bool telnetMode)
    {
        ArgumentNullException.ThrowIfNull(transport);
        return transport.StripNullAfterCr ?? telnetMode;
    }

    /// <summary>
    /// Resolves the LF-after-CR filter. Telnet defaults to on; raw defaults to off.
    /// </summary>
    /// <param name="transport">The transport configuration.</param>
    /// <param name="telnetMode">Whether telnet mode is active.</param>
    /// <returns>Whether LF after CR is stripped.</returns>
    public static bool ResolveStripLfAfterCr(
        PocketSerialConfig.PocketSerialTransportConfig transport,
        bool telnetMode)
    {
        ArgumentNullException.ThrowIfNull(transport);
        return transport.StripLfAfterCr ?? telnetMode;
    }

    /// <summary>
    /// Parses a <c>host:port</c> dial target.
    /// </summary>
    /// <param name="target">The dial string.</param>
    /// <param name="host">The parsed host.</param>
    /// <param name="port">The parsed port.</param>
    /// <returns><see langword="true"/> when both host and port are present and valid.</returns>
    public static bool TryParseHostPort(string? target, out string host, out int port)
    {
        host = string.Empty;
        port = 0;
        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        string value = target.Trim();
        int separator = value.LastIndexOf(':');
        if (separator <= 0 || separator == value.Length - 1)
        {
            return false;
        }

        host = value[..separator].Trim();
        if (host.Length == 0
            || !int.TryParse(value[(separator + 1)..].Trim(), out port)
            || port is < 1 or > 65535)
        {
            host = string.Empty;
            port = 0;
            return false;
        }

        return true;
    }
}