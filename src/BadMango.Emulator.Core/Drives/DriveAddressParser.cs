// <copyright file="DriveAddressParser.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

using System.Globalization;

/// <summary>
/// Parses <c>&lt;address&gt;:&lt;unit&gt;</c> into an opaque controller address and a profile unit id.
/// </summary>
/// <remarks>
/// <para>
/// The unit is the trailing colon plus a positive integer (the profile unit id, not a SmartPort
/// unit number). The left side is offered to <see cref="IControllerAddressForm"/> implementations
/// in order. <see cref="DefaultForms"/> accepts a logical slot (<c>6:1</c>) and a profile alias
/// (<c>driveport:1</c>).
/// </para>
/// <para>
/// Splitting the unit on the last colon leaves room for a form whose own spelling contains
/// colons. Register that form ahead of <see cref="ProfileAliasAddressForm"/>. Callers keep
/// passing the parsed <see cref="ControllerAddress"/> through and do not branch on the form.
/// </para>
/// </remarks>
public static class DriveAddressParser
{
    /// <summary>
    /// Gets the logical-slot form followed by the profile-alias form.
    /// </summary>
    public static IReadOnlyList<IControllerAddressForm> DefaultForms { get; } =
    [
        new LogicalSlotAddressForm(),
        new ProfileAliasAddressForm(),
    ];

    /// <summary>
    /// Parses <paramref name="token"/> with <see cref="DefaultForms"/>.
    /// </summary>
    /// <param name="token">The command token, such as <c>6:1</c> or <c>driveport:1</c>.</param>
    /// <param name="address">The controller address when parsing succeeds.</param>
    /// <param name="unit">The 1-based profile unit id when parsing succeeds.</param>
    /// <param name="error">The error message when parsing fails.</param>
    /// <returns><see langword="true"/> when both the address and the unit were read.</returns>
    public static bool TryParse(string? token, out ControllerAddress? address, out int unit, out string? error)
        => TryParse(token, DefaultForms, out address, out unit, out error);

    /// <summary>
    /// Parses <paramref name="token"/> with the supplied forms.
    /// </summary>
    /// <param name="token">The command token.</param>
    /// <param name="forms">Address forms, first match wins.</param>
    /// <param name="address">The controller address when parsing succeeds.</param>
    /// <param name="unit">The 1-based profile unit id when parsing succeeds.</param>
    /// <param name="error">The error message when parsing fails.</param>
    /// <returns><see langword="true"/> when both the address and the unit were read.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="forms"/> is <see langword="null"/>.</exception>
    public static bool TryParse(
        string? token,
        IReadOnlyList<IControllerAddressForm> forms,
        out ControllerAddress? address,
        out int unit,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(forms);
        address = null;
        unit = 0;
        error = null;

        if (string.IsNullOrWhiteSpace(token))
        {
            error = "Expected '<slot>:<unit>' or '<alias>:<unit>' (e.g. '6:1' or 'driveport:1').";
            return false;
        }

        int colon = token.LastIndexOf(':');
        if (colon <= 0 || colon == token.Length - 1)
        {
            error = $"Expected '<slot>:<unit>' or '<alias>:<unit>' (e.g. '6:1' or 'driveport:1'); got '{token}'.";
            return false;
        }

        string left = token[..colon];
        string unitPart = token[(colon + 1)..];
        if (!int.TryParse(unitPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out unit) || unit < 1)
        {
            unit = 0;
            error = $"Drive must be a positive integer; got '{unitPart}'.";
            return false;
        }

        foreach (IControllerAddressForm form in forms)
        {
            ControllerAddressParseAttempt attempt = form.TryParse(left);
            if (!attempt.IsRecognized)
            {
                continue;
            }

            if (attempt.Address is ControllerAddress parsed)
            {
                address = parsed;
                return true;
            }

            unit = 0;
            error = attempt.Error ?? $"Invalid disk controller address '{left}'.";
            return false;
        }

        unit = 0;
        error = $"Unknown disk controller address '{left}'.";
        return false;
    }
}