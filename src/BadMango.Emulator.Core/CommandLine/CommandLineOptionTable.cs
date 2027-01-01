// <copyright file="CommandLineOptionTable.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.CommandLine;

/// <summary>
/// Case-insensitive table of command-line flags and value options.
/// </summary>
/// <remarks>
/// Host executables share this matcher so <c>--flag</c>, <c>--option value</c>, and
/// <c>--option=value</c> are recognized the same way. Option names are compared with
/// <see cref="Comparison"/>.
/// </remarks>
public sealed class CommandLineOptionTable
{
    /// <summary>
    /// Comparison used for every startup option name.
    /// </summary>
    public const StringComparison Comparison = StringComparison.OrdinalIgnoreCase;

    /// <summary>
    /// Initializes a new instance of the <see cref="CommandLineOptionTable"/> class.
    /// </summary>
    /// <param name="flagNames">Flags that take no value, including leading dashes.</param>
    /// <param name="valueNames">Options that take a value, including leading dashes.</param>
    /// <param name="numericValueNames">Value options whose argument may start with <c>-</c>.</param>
    public CommandLineOptionTable(
        IReadOnlyList<string> flagNames,
        IReadOnlyList<string> valueNames,
        IReadOnlyList<string>? numericValueNames = null)
    {
        ArgumentNullException.ThrowIfNull(flagNames);
        ArgumentNullException.ThrowIfNull(valueNames);
        this.FlagNames = [.. flagNames];
        this.ValueNames = [.. valueNames];
        this.NumericValueNames = numericValueNames is null ? [] : [.. numericValueNames];
    }

    /// <summary>
    /// Gets the flags that take no value.
    /// </summary>
    private string[] FlagNames { get; }

    /// <summary>
    /// Gets the options that take a value.
    /// </summary>
    private string[] ValueNames { get; }

    /// <summary>
    /// Gets the value options whose argument may start with <c>-</c>.
    /// </summary>
    private string[] NumericValueNames { get; }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="arg"/> matches <paramref name="name"/>.
    /// </summary>
    /// <param name="arg">One process argument or canonical option name.</param>
    /// <param name="name">The canonical option name.</param>
    /// <returns><see langword="true"/> when the names match.</returns>
    public static bool IsName(string arg, string name)
    {
        ArgumentNullException.ThrowIfNull(arg);
        ArgumentNullException.ThrowIfNull(name);
        return arg.Equals(name, Comparison);
    }

    /// <summary>
    /// Reads the value for a matched option.
    /// </summary>
    /// <param name="args">The process arguments.</param>
    /// <param name="index">The current argument index; advanced when the value is the next argument.</param>
    /// <param name="name">The canonical option name.</param>
    /// <param name="inline">The inline value, or <see langword="null"/>.</param>
    /// <param name="numeric">When <see langword="true"/>, a following token that starts with <c>-</c> is accepted.</param>
    /// <param name="value">The option value when the method returns <see langword="true"/>.</param>
    /// <param name="error">The usage error when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when a value was read.</returns>
    public static bool TryTakeValue(
        string[] args,
        ref int index,
        string name,
        string? inline,
        bool numeric,
        out string? value,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentException.ThrowIfNullOrEmpty(name);
        error = null;
        if (inline is not null)
        {
            value = inline;
            return true;
        }

        if (index + 1 >= args.Length)
        {
            value = null;
            error = $"error: missing value for {name}.";
            return false;
        }

        string next = args[index + 1];
        if (!numeric && next.StartsWith('-'))
        {
            value = null;
            error = $"error: missing value for {name}.";
            return false;
        }

        index++;
        value = next;
        return true;
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="arg"/> is a flag that takes no value.
    /// </summary>
    /// <param name="arg">One process argument.</param>
    /// <returns><see langword="true"/> when the argument is a known flag.</returns>
    public bool IsFlag(string arg)
    {
        ArgumentNullException.ThrowIfNull(arg);
        foreach (string name in this.FlagNames)
        {
            if (arg.Equals(name, Comparison))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="arg"/> is a value option, with or without <c>=</c>.
    /// </summary>
    /// <param name="arg">One process argument.</param>
    /// <returns><see langword="true"/> when the argument is a known value option.</returns>
    public bool IsValueOption(string arg)
    {
        ArgumentNullException.ThrowIfNull(arg);
        return this.TryMatchValueOption(arg, out _, out _);
    }

    /// <summary>
    /// Matches a value option and reports whether the value is inline.
    /// </summary>
    /// <param name="arg">One process argument.</param>
    /// <param name="name">The canonical option name, including the leading dashes.</param>
    /// <param name="inlineValue">The text after <c>=</c>, or <see langword="null"/> when the value is a separate argument.</param>
    /// <returns><see langword="true"/> when <paramref name="arg"/> is a known value option.</returns>
    public bool TryMatchValueOption(string arg, out string name, out string? inlineValue)
    {
        ArgumentNullException.ThrowIfNull(arg);
        foreach (string candidate in this.ValueNames)
        {
            if (arg.Equals(candidate, Comparison))
            {
                name = candidate;
                inlineValue = null;
                return true;
            }

            string prefix = candidate + "=";
            if (arg.StartsWith(prefix, Comparison))
            {
                name = candidate;
                inlineValue = arg[prefix.Length..];
                return true;
            }
        }

        name = string.Empty;
        inlineValue = null;
        return false;
    }

    /// <summary>
    /// Returns <see langword="true"/> when the option reads a number rather than free text.
    /// </summary>
    /// <param name="name">The canonical option name.</param>
    /// <returns><see langword="true"/> when a leading <c>-</c> is allowed in the value.</returns>
    public bool IsNumericValue(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (string candidate in this.NumericValueNames)
        {
            if (name.Equals(candidate, Comparison))
            {
                return true;
            }
        }

        return false;
    }
}