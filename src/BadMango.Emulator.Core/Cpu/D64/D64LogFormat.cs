// <copyright file="D64LogFormat.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using System.Globalization;
using System.Text;

/// <summary>
/// Formats D64 host log lines and byte sizes with invariant culture.
/// </summary>
public static class D64LogFormat
{
    private const long Kibibyte = 1024;
    private const long Mebibyte = 1024 * 1024;

    /// <summary>
    /// Formats a byte count as <c>NMiB</c>, otherwise <c>NKiB</c>, otherwise <c>NB</c>. Zero is <c>0B</c>.
    /// </summary>
    /// <param name="byteCount">The byte count.</param>
    /// <returns>The formatted size.</returns>
    public static string FormatByteSize(long byteCount)
    {
        if (byteCount == 0)
        {
            return "0B";
        }

        if (byteCount % Mebibyte == 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{byteCount / Mebibyte}MiB");
        }

        if (byteCount % Kibibyte == 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{byteCount / Kibibyte}KiB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{byteCount}B");
    }

    /// <summary>
    /// Builds the <c>hypervisor machine:</c> line from ordered <c>key=value</c> fields.
    /// Storage is always the last field.
    /// </summary>
    /// <param name="fields">The ordered machine fields, with storage last.</param>
    /// <returns>The machine log line.</returns>
    public static string MachineLine(IReadOnlyList<KeyValuePair<string, string>> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return "hypervisor machine: " + JoinFields(fields);
    }

    /// <summary>
    /// Builds the <c>hypervisor services:</c> line.
    /// </summary>
    /// <param name="services">The offered services as <c>id:name</c> entries.</param>
    /// <param name="devices">The device entries.</param>
    /// <returns>The services log line.</returns>
    public static string ServicesLine(IReadOnlyList<string> services, IReadOnlyList<string> devices)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(devices);
        return "hypervisor services: services=[" + string.Join(',', services) + "] devices=[" + string.Join(',', devices) + "]";
    }

    /// <summary>
    /// Builds the firmware-loaded line from the validated image header.
    /// </summary>
    /// <param name="formatVersion">The image format version.</param>
    /// <param name="sizeBytes">The complete image length, including the header.</param>
    /// <param name="payloadCrc">The payload CRC-32 from the header.</param>
    /// <param name="source">The firmware source description.</param>
    /// <returns>The firmware-loaded log line.</returns>
    public static string FirmwareLoadedLine(ushort formatVersion, int sizeBytes, uint payloadCrc, string source)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"hypervisor firmware loaded format={formatVersion} sizeBytes={sizeBytes} crc=0x{payloadCrc:X8} source={source}");
    }

    private static string JoinFields(IReadOnlyList<KeyValuePair<string, string>> fields)
    {
        var builder = new StringBuilder();
        for (int i = 0; i < fields.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(' ');
            }

            builder.Append(fields[i].Key);
            builder.Append('=');
            builder.Append(fields[i].Value);
        }

        return builder.ToString();
    }
}