// <copyright file="PocketSerialConfig.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Configuration;

using System.Text.Json.Serialization;

/// <summary>
/// Configuration for a PocketSerial slot card.
/// </summary>
/// <remarks>
/// Keys and defaults follow the PocketSerial serial-port specification §11.
/// Later stories read DIP, jumper, cable, firmware, and pacing settings from
/// this object. The card factory resolves <c>transport.kind</c> onto
/// <c>ISerialTransport</c>. Unknown kinds fall back to <c>local-ready</c>.
/// </remarks>
public sealed class PocketSerialConfig
{
    /// <summary>
    /// Default <see cref="ExternalBaud"/> when the profile omits the key.
    /// </summary>
    public const int DefaultExternalBaud = 9600;

    /// <summary>
    /// Default receive FIFO capacity in bytes.
    /// </summary>
    public const int DefaultReceiveBufferBytes = 2048;

    /// <summary>
    /// Default inbound ring pulse in milliseconds of emulated time.
    /// </summary>
    public const int DefaultRingPulseMs = 250;

    /// <summary>
    /// Default TCP bind address for listener transports.
    /// </summary>
    public const string DefaultBind = "127.0.0.1";

    /// <summary>
    /// Default TCP port for listener, client, and Hayes transports.
    /// </summary>
    public const int DefaultTcpPort = 6502;

    /// <summary>
    /// Default TCP listener client cap.
    /// </summary>
    public const int DefaultMaxClients = 1;

    /// <summary>
    /// Gets or sets the firmware mode: <c>stub</c>, <c>user-rom</c>, or <c>traps</c>.
    /// </summary>
    [JsonPropertyName("firmware")]
    public string Firmware { get; set; } = "stub";

    /// <summary>
    /// Gets or sets the optional user-supplied slot ROM name or path.
    /// </summary>
    [JsonPropertyName("rom")]
    public string? Rom { get; set; }

    /// <summary>
    /// Gets or sets the optional user-supplied expansion ROM name or path.
    /// </summary>
    [JsonPropertyName("expansionRom")]
    public string? ExpansionRom { get; set; }

    /// <summary>
    /// Gets or sets the jumper block position: <c>modem</c> or <c>terminal</c>.
    /// </summary>
    [JsonPropertyName("jumper")]
    public string Jumper { get; set; } = "modem";

    /// <summary>
    /// Gets or sets the cable wiring: <c>straight-modem</c>, <c>proline-ssc</c>, or <c>null-modem</c>.
    /// </summary>
    /// <remarks>
    /// An empty value selects the serial-port specification §6.5.5 default for the configured transport.
    /// </remarks>
    [JsonPropertyName("cable")]
    public string Cable { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the guest-visible baud used when the 6551 selects the 16× external clock.
    /// </summary>
    [JsonPropertyName("externalBaud")]
    public int ExternalBaud { get; set; } = DefaultExternalBaud;

    /// <summary>
    /// Gets or sets the receive FIFO capacity in bytes.
    /// </summary>
    [JsonPropertyName("receiveBufferBytes")]
    public int ReceiveBufferBytes { get; set; } = DefaultReceiveBufferBytes;

    /// <summary>
    /// Gets or sets the modem-side line policy.
    /// </summary>
    [JsonPropertyName("linePolicy")]
    public string LinePolicy { get; set; } = "transport-default";

    /// <summary>
    /// Gets or sets the inbound ring pulse length in milliseconds of emulated time.
    /// </summary>
    [JsonPropertyName("ringPulseMs")]
    public int RingPulseMs { get; set; } = DefaultRingPulseMs;

    /// <summary>
    /// Gets or sets the DIP-switch configuration.
    /// </summary>
    [JsonPropertyName("dip")]
    public PocketSerialDipConfig Dip { get; set; } = new();

    /// <summary>
    /// Gets or sets the transport configuration.
    /// </summary>
    [JsonPropertyName("transport")]
    public PocketSerialTransportConfig Transport { get; set; } = new();

    /// <summary>
    /// Gets or sets the loopback transport options.
    /// </summary>
    [JsonPropertyName("loopback")]
    public PocketSerialLoopbackConfig Loopback { get; set; } = new();

    /// <summary>
    /// Creates an independent copy of this configuration and its nested objects.
    /// </summary>
    /// <returns>A deep copy that a card can own without sharing mutable settings.</returns>
    public PocketSerialConfig Clone()
    {
        PocketSerialDipConfig dip = Dip ?? new PocketSerialDipConfig();
        PocketSerialDipSw1Config sw1 = dip.Sw1 ?? new PocketSerialDipSw1Config();
        PocketSerialDipSw2Config sw2 = dip.Sw2 ?? new PocketSerialDipSw2Config();
        PocketSerialTransportConfig transport = Transport ?? new PocketSerialTransportConfig();
        PocketSerialLoopbackConfig loopback = Loopback ?? new PocketSerialLoopbackConfig();
        return new PocketSerialConfig
        {
            Firmware = Firmware,
            Rom = Rom,
            ExpansionRom = ExpansionRom,
            Jumper = Jumper,
            Cable = Cable,
            ExternalBaud = ExternalBaud,
            ReceiveBufferBytes = ReceiveBufferBytes,
            LinePolicy = LinePolicy,
            RingPulseMs = RingPulseMs,
            Dip = new PocketSerialDipConfig
            {
                Sw1 = new PocketSerialDipSw1Config
                {
                    Baud = sw1.Baud,
                    Mode = sw1.Mode,
                    DcdSource = sw1.DcdSource,
                },
                Sw2 = new PocketSerialDipSw2Config
                {
                    StopBits = sw2.StopBits,
                    DelayAfterCr = sw2.DelayAfterCr,
                    LineWidth = sw2.LineWidth,
                    LfAfterCr = sw2.LfAfterCr,
                    Interrupts = sw2.Interrupts,
                    SctsForDcd = sw2.SctsForDcd,
                },
            },
            Transport = new PocketSerialTransportConfig
            {
                Kind = transport.Kind,
                Bind = transport.Bind,
                Port = transport.Port,
                Host = transport.Host,
                Mode = transport.Mode,
                StripNullAfterCr = transport.StripNullAfterCr,
                StripLfAfterCr = transport.StripLfAfterCr,
                MaxClients = transport.MaxClients,
                DtrHangup = transport.DtrHangup,
                HonorRts = transport.HonorRts,
                ListenPort = transport.ListenPort,
                DialTargets = transport.DialTargets is null
                    ? null
                    : new Dictionary<string, string>(transport.DialTargets, StringComparer.Ordinal),
                Path = transport.Path,
                HostBaud = transport.HostBaud,
            },
            Loopback = new PocketSerialLoopbackConfig
            {
                CrossLines = loopback.CrossLines,
            },
        };
    }

    /// <summary>
    /// DIP-switch configuration for a PocketSerial card.
    /// </summary>
    public sealed class PocketSerialDipConfig
    {
        /// <summary>
        /// Gets or sets SW1 (baud, firmware mode, DCD source).
        /// </summary>
        [JsonPropertyName("sw1")]
        public PocketSerialDipSw1Config Sw1 { get; set; } = new();

        /// <summary>
        /// Gets or sets SW2 (stop bits, delay, line width, LF, interrupts, SCTS).
        /// </summary>
        [JsonPropertyName("sw2")]
        public PocketSerialDipSw2Config Sw2 { get; set; } = new();
    }

    /// <summary>
    /// SW1 settings for a PocketSerial card.
    /// </summary>
    public sealed class PocketSerialDipSw1Config
    {
        /// <summary>
        /// Gets or sets the firmware default baud selected by SW1-1 through SW1-4.
        /// </summary>
        [JsonPropertyName("baud")]
        public int Baud { get; set; } = DefaultExternalBaud;

        /// <summary>
        /// Gets or sets the firmware mode selected by SW1-5 and SW1-6.
        /// </summary>
        [JsonPropertyName("mode")]
        public string Mode { get; set; } = "communications";

        /// <summary>
        /// Gets or sets the 6551 <c>/DCD</c> source selected with SW1-7: <c>dcd</c> or <c>scts</c>.
        /// </summary>
        [JsonPropertyName("dcdSource")]
        public string DcdSource { get; set; } = "dcd";
    }

    /// <summary>
    /// SW2 settings for a PocketSerial card.
    /// </summary>
    public sealed class PocketSerialDipSw2Config
    {
        /// <summary>
        /// Gets or sets the firmware default stop-bit count (1 or 2).
        /// </summary>
        [JsonPropertyName("stopBits")]
        public int StopBits { get; set; } = 1;

        /// <summary>
        /// Gets or sets a value indicating whether firmware delays after CR.
        /// </summary>
        [JsonPropertyName("delayAfterCr")]
        public bool DelayAfterCr { get; set; }

        /// <summary>
        /// Gets or sets the firmware line width in columns.
        /// </summary>
        [JsonPropertyName("lineWidth")]
        public int LineWidth { get; set; } = 80;

        /// <summary>
        /// Gets or sets a value indicating whether firmware emits LF after CR.
        /// </summary>
        [JsonPropertyName("lfAfterCr")]
        public bool LfAfterCr { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether SW2-6 connects ACIA IRQ to the bus.
        /// </summary>
        [JsonPropertyName("interrupts")]
        public bool Interrupts { get; set; } = true;

        /// <summary>
        /// Gets or sets a value indicating whether SW2-7 selects secondary CTS for <c>/DCD</c>.
        /// </summary>
        [JsonPropertyName("sctsForDcd")]
        public bool SctsForDcd { get; set; }
    }

    /// <summary>
    /// Transport configuration for a PocketSerial card.
    /// </summary>
    public sealed class PocketSerialTransportConfig
    {
        /// <summary>
        /// Gets or sets the transport kind.
        /// </summary>
        /// <remarks>
        /// Known values: <c>null</c>, <c>local-ready</c>, <c>loopback</c>, <c>tcp-listener</c>,
        /// <c>tcp-client</c>, <c>hayes</c>, <c>host-serial</c>, <c>printer-sink</c>.
        /// </remarks>
        [JsonPropertyName("kind")]
        public string Kind { get; set; } = "local-ready";

        /// <summary>
        /// Gets or sets the TCP bind address for listener transports.
        /// </summary>
        [JsonPropertyName("bind")]
        public string? Bind { get; set; }

        /// <summary>
        /// Gets or sets the TCP port for listener or client transports.
        /// </summary>
        [JsonPropertyName("port")]
        public int? Port { get; set; }

        /// <summary>
        /// Gets or sets the remote host for <c>tcp-client</c>.
        /// </summary>
        [JsonPropertyName("host")]
        public string? Host { get; set; }

        /// <summary>
        /// Gets or sets the stream mode: <c>raw</c> or <c>telnet</c>.
        /// </summary>
        [JsonPropertyName("mode")]
        public string? Mode { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether a NUL immediately after CR is dropped.
        /// </summary>
        [JsonPropertyName("stripNullAfterCr")]
        public bool? StripNullAfterCr { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether an LF immediately after CR is dropped.
        /// </summary>
        [JsonPropertyName("stripLfAfterCr")]
        public bool? StripLfAfterCr { get; set; }

        /// <summary>
        /// Gets or sets the maximum simultaneous TCP clients.
        /// </summary>
        [JsonPropertyName("maxClients")]
        public int? MaxClients { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether guest DTR drop hangs up a session.
        /// </summary>
        [JsonPropertyName("dtrHangup")]
        public bool? DtrHangup { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether guest RTS drop pauses inbound data.
        /// </summary>
        [JsonPropertyName("honorRts")]
        public bool? HonorRts { get; set; }

        /// <summary>
        /// Gets or sets the Hayes inbound listen port.
        /// </summary>
        [JsonPropertyName("listenPort")]
        public int? ListenPort { get; set; }

        /// <summary>
        /// Gets or sets named Hayes dial targets. Each value is a <c>host:port</c> string.
        /// </summary>
        [JsonPropertyName("dialTargets")]
        public Dictionary<string, string>? DialTargets { get; set; }

        /// <summary>
        /// Gets or sets the host serial device or PTY path.
        /// </summary>
        /// <remarks>
        /// Required for <c>host-serial</c>. The value <c>auto</c> creates a PTY on Linux and macOS.
        /// </remarks>
        [JsonPropertyName("path")]
        public string? Path { get; set; }

        /// <summary>
        /// Gets or sets an optional host baud rate that pins the host serial device.
        /// </summary>
        /// <remarks>
        /// When omitted, an existing serial device follows the guest ACIA baud rate.
        /// Other framing still follows the guest. A created PTY ignores this key.
        /// </remarks>
        [JsonPropertyName("hostBaud")]
        public int? HostBaud { get; set; }
    }

    /// <summary>
    /// Loopback transport options for a PocketSerial card.
    /// </summary>
    public sealed class PocketSerialLoopbackConfig
    {
        /// <summary>
        /// Gets or sets a value indicating whether loopback crosses control lines as a null-modem.
        /// </summary>
        [JsonPropertyName("crossLines")]
        public bool CrossLines { get; set; } = true;
    }
}