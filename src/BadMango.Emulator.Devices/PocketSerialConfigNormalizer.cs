// <copyright file="PocketSerialConfigNormalizer.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Text.Json;

using BadMango.Emulator.Core.Configuration;

using Serilog;

/// <summary>
/// Parses and normalizes PocketSerial profile configuration.
/// </summary>
internal static class PocketSerialConfigNormalizer
{
    /// <summary>
    /// Reads a PocketSerial card <c>config</c> object.
    /// </summary>
    /// <param name="cardConfig">
    /// The <c>devices.slots.cards[].config</c> object, or <see langword="null"/> when the profile omits it.
    /// </param>
    /// <param name="logger">
    /// Optional logger for a config object that cannot be read. Null and non-object values are not logged.
    /// </param>
    /// <returns>
    /// The parsed configuration. A null, non-object, or unreadable value keeps the defaults.
    /// </returns>
    public static PocketSerialConfig FromProfileConfig(JsonElement? cardConfig, ILogger? logger = null)
    {
        if (cardConfig is not { ValueKind: JsonValueKind.Object } element)
        {
            return new PocketSerialConfig();
        }

        try
        {
            PocketSerialConfig parsed = element.Deserialize<PocketSerialConfig>() ?? new();
            if (!element.TryGetProperty("cable", out _))
            {
                parsed.Cable = string.Empty;
            }

            return parsed;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            logger?.Warning(
                ex,
                "PocketSerial card config could not be read. Using the default serial settings.");
            return new PocketSerialConfig();
        }
    }

    /// <summary>
    /// Applies §11 defaults and fallbacks to <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The configuration to normalize. The instance is mutated.</param>
    /// <param name="logger">Optional logger for fallback warnings.</param>
    /// <returns><paramref name="source"/> after normalization.</returns>
    public static PocketSerialConfig Normalize(PocketSerialConfig source, ILogger? logger)
    {
        source.Dip ??= new PocketSerialConfig.PocketSerialDipConfig();
        source.Dip.Sw1 ??= new PocketSerialConfig.PocketSerialDipSw1Config();
        source.Dip.Sw2 ??= new PocketSerialConfig.PocketSerialDipSw2Config();
        source.Transport ??= new PocketSerialConfig.PocketSerialTransportConfig();
        source.Loopback ??= new PocketSerialConfig.PocketSerialLoopbackConfig();
        if (source.ExternalBaud < 1)
        {
            WarnFallback(logger, "externalBaud", source.ExternalBaud, PocketSerialConfig.DefaultExternalBaud);
            source.ExternalBaud = PocketSerialConfig.DefaultExternalBaud;
        }

        if (source.ReceiveBufferBytes < 1)
        {
            WarnFallback(logger, "receiveBufferBytes", source.ReceiveBufferBytes, PocketSerialConfig.DefaultReceiveBufferBytes);
            source.ReceiveBufferBytes = PocketSerialConfig.DefaultReceiveBufferBytes;
        }

        if (source.RingPulseMs < 1)
        {
            WarnFallback(logger, "ringPulseMs", source.RingPulseMs, PocketSerialConfig.DefaultRingPulseMs);
            source.RingPulseMs = PocketSerialConfig.DefaultRingPulseMs;
        }

        source.Firmware = NormalizeChoice(
            logger,
            "firmware",
            source.Firmware,
            "stub",
            "stub",
            "user-rom",
            "traps");
        if (string.Equals(source.Firmware, "user-rom", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(source.Rom))
        {
            logger?.Warning(
                "PocketSerial firmware user-rom requires rom. Using the generated stub.");
            source.Firmware = "stub";
        }

        source.Jumper = NormalizeChoice(logger, "jumper", source.Jumper, "modem", "modem", "terminal");
        if (!string.IsNullOrWhiteSpace(source.Cable) && !PocketSerialCable.IsKnown(source.Cable))
        {
            logger?.Warning(
                "PocketSerial cable {Cable} is unknown. Using the transport default cable.",
                source.Cable);
            source.Cable = string.Empty;
        }

        source.Cable = PocketSerialCable.Resolve(source);
        source.LinePolicy = NormalizeChoice(
            logger,
            "linePolicy",
            source.LinePolicy,
            "transport-default",
            "transport-default",
            "hold-carrier",
            "follow-session",
            "pulse-carrier");
        source.Dip.Sw1.Mode = NormalizeChoice(
            logger,
            "dip.sw1.mode",
            source.Dip.Sw1.Mode,
            "communications",
            "communications",
            "printer",
            "sic-p8",
            "sic-p8a",
            "p8",
            "p8a");
        source.Dip.Sw1.DcdSource = NormalizeChoice(
            logger,
            "dip.sw1.dcdSource",
            source.Dip.Sw1.DcdSource,
            "dcd",
            "dcd",
            "scts");
        if (!IsSupportedDipBaud(source.Dip.Sw1.Baud))
        {
            WarnFallback(logger, "dip.sw1.baud", source.Dip.Sw1.Baud, PocketSerialConfig.DefaultExternalBaud);
            source.Dip.Sw1.Baud = PocketSerialConfig.DefaultExternalBaud;
        }

        if (source.Dip.Sw2.StopBits is not 1 and not 2)
        {
            WarnFallback(logger, "dip.sw2.stopBits", source.Dip.Sw2.StopBits, 1);
            source.Dip.Sw2.StopBits = 1;
        }

        if (source.Dip.Sw2.LineWidth is not 40 and not 72 and not 80 and not 132)
        {
            WarnFallback(logger, "dip.sw2.lineWidth", source.Dip.Sw2.LineWidth, 80);
            source.Dip.Sw2.LineWidth = 80;
        }

        if (source.Transport.HostBaud is int hostBaud && hostBaud < 1)
        {
            WarnFallback(logger, "transport.hostBaud", hostBaud, 0);
            source.Transport.HostBaud = null;
        }

        if (string.IsNullOrWhiteSpace(source.Transport.Kind))
        {
            source.Transport.Kind = "local-ready";
        }

        ApplyTransportDefaults(source.Transport, logger);
        return source;
    }

    /// <summary>
    /// Applies transport-kind defaults to <paramref name="transport"/>.
    /// </summary>
    /// <param name="transport">The transport configuration.</param>
    /// <param name="logger">Optional logger for fallback warnings.</param>
    public static void ApplyTransportDefaults(
        PocketSerialConfig.PocketSerialTransportConfig transport,
        ILogger? logger)
    {
        if (!string.IsNullOrWhiteSpace(transport.Mode)
            && !IsChoice(transport.Mode, "raw", "telnet"))
        {
            logger?.Warning(
                "PocketSerial transport mode {Mode} is unknown. Using the transport default.",
                transport.Mode);
            transport.Mode = null;
        }

        if (transport.Port is int port && (port < 0 || port > 65535))
        {
            WarnFallback(logger, "transport.port", port, PocketSerialConfig.DefaultTcpPort);
            transport.Port = PocketSerialConfig.DefaultTcpPort;
        }

        if (transport.ListenPort is int listenPort && (listenPort < 0 || listenPort > 65535))
        {
            WarnFallback(logger, "transport.listenPort", listenPort, PocketSerialConfig.DefaultTcpPort);
            transport.ListenPort = PocketSerialConfig.DefaultTcpPort;
        }

        if (transport.MaxClients is int maxClients && maxClients < 1)
        {
            WarnFallback(logger, "transport.maxClients", maxClients, PocketSerialConfig.DefaultMaxClients);
            transport.MaxClients = PocketSerialConfig.DefaultMaxClients;
        }

        bool listener = string.Equals(transport.Kind, "tcp-listener", StringComparison.OrdinalIgnoreCase);
        bool client = string.Equals(transport.Kind, "tcp-client", StringComparison.OrdinalIgnoreCase);
        bool hayes = string.Equals(transport.Kind, "hayes", StringComparison.OrdinalIgnoreCase);
        if (listener && string.IsNullOrWhiteSpace(transport.Bind))
        {
            transport.Bind = PocketSerialConfig.DefaultBind;
        }

        if ((listener || client) && transport.Port is null)
        {
            transport.Port = PocketSerialConfig.DefaultTcpPort;
        }

        if (listener || client || hayes)
        {
            bool rawMode = string.Equals(transport.Mode, "raw", StringComparison.OrdinalIgnoreCase);
            transport.StripNullAfterCr ??= !rawMode;
            transport.StripLfAfterCr ??= !rawMode;
        }

        if (listener)
        {
            transport.MaxClients ??= PocketSerialConfig.DefaultMaxClients;
        }

        if (listener || client || hayes)
        {
            transport.DtrHangup ??= true;
            transport.HonorRts ??= true;
        }

        if (string.Equals(transport.Kind, "host-serial", StringComparison.OrdinalIgnoreCase))
        {
            transport.HonorRts ??= true;
        }

        if (hayes && transport.ListenPort is null)
        {
            transport.ListenPort = PocketSerialConfig.DefaultTcpPort;
        }
    }

    /// <summary>
    /// Returns <paramref name="value"/> when it matches an allowed choice, otherwise <paramref name="fallback"/>.
    /// </summary>
    /// <param name="logger">Optional logger for unknown values.</param>
    /// <param name="key">The configuration key.</param>
    /// <param name="value">The configured value.</param>
    /// <param name="fallback">The fallback value.</param>
    /// <param name="allowed">The allowed choices.</param>
    /// <returns>The normalized choice.</returns>
    public static string NormalizeChoice(
        ILogger? logger,
        string key,
        string? value,
        string fallback,
        params string[] allowed)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        if (IsChoice(value, allowed))
        {
            return value;
        }

        logger?.Warning(
            "PocketSerial {Key} {Value} is unknown. Using {Fallback}.",
            key,
            value,
            fallback);
        return fallback;
    }

    /// <summary>
    /// Returns whether <paramref name="value"/> matches one of <paramref name="allowed"/>.
    /// </summary>
    /// <param name="value">The configured value.</param>
    /// <param name="allowed">The allowed choices.</param>
    /// <returns><see langword="true"/> when the value is allowed.</returns>
    public static bool IsChoice(string value, params string[] allowed)
    {
        foreach (string choice in allowed)
        {
            if (string.Equals(value, choice, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns whether <paramref name="baud"/> is a supported DIP baud rate.
    /// </summary>
    /// <param name="baud">The baud rate.</param>
    /// <returns><see langword="true"/> when the baud is supported.</returns>
    public static bool IsSupportedDipBaud(int baud)
        => baud is 50 or 75 or 109 or 110 or 134 or 135 or 150 or 300 or 600
            or 1200 or 1800 or 2400 or 3600 or 4800 or 7200 or 9600 or 19200;

    /// <summary>
    /// Logs a fallback warning for an invalid configuration value.
    /// </summary>
    /// <param name="logger">Optional logger.</param>
    /// <param name="key">The configuration key.</param>
    /// <param name="value">The invalid value.</param>
    /// <param name="fallback">The fallback value.</param>
    public static void WarnFallback(ILogger? logger, string key, object value, object fallback)
        => logger?.Warning(
            "PocketSerial {Key} {Value} is invalid. Using {Fallback}.",
            key,
            value,
            fallback);
}