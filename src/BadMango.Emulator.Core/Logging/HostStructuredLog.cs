// <copyright file="HostStructuredLog.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Logging;

using System.Globalization;
using System.Text;

using Serilog;
using Serilog.Events;

/// <summary>
/// Writes host log lines as structured Serilog events with one property per field.
/// Rendered text stays <c>prefix key=value</c> without quotes.
/// </summary>
public static class HostStructuredLog
{
    /// <summary>
    /// Writes an Information event whose rendered text is <paramref name="prefix"/> plus ordered fields.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="prefix">The line prefix, such as <c>emuhost started</c>.</param>
    /// <param name="fields">The ordered fields. Keys become Serilog property names.</param>
    public static void Information(ILogger logger, string prefix, params (string Key, string Value)[] fields)
    {
        Write(logger, LogEventLevel.Information, prefix, fields);
    }

    /// <summary>
    /// Writes a Warning event whose rendered text is <paramref name="prefix"/> plus ordered fields.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="prefix">The line prefix.</param>
    /// <param name="fields">The ordered fields. Keys become Serilog property names.</param>
    public static void Warning(ILogger logger, string prefix, params (string Key, string Value)[] fields)
    {
        Write(logger, LogEventLevel.Warning, prefix, fields);
    }

    /// <summary>
    /// Formats an integer with invariant culture.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The invariant decimal text.</returns>
    public static string FormatInt(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static void Write(ILogger logger, LogEventLevel level, string prefix, (string Key, string Value)[] fields)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        ArgumentNullException.ThrowIfNull(fields);

        var template = new StringBuilder(prefix);
        var values = new object[fields.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            (string key, string value) = fields[i];
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(value);
            template.Append(' ');
            template.Append(key);
            template.Append("={");
            template.Append(key);
            template.Append(":l}");
            values[i] = value;
        }

        logger.Write(level, template.ToString(), values);
    }
}