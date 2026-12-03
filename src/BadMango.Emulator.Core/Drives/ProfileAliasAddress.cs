// <copyright file="ProfileAliasAddress.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

using System.Globalization;

/// <summary>
/// Addresses a disk controller by the optional profile <c>id</c> alias.
/// </summary>
/// <remarks>
/// Comparison ignores case. An alias that is only digits is rejected: the command parser
/// treats an integer left-hand side as a logical slot.
/// </remarks>
public sealed class ProfileAliasAddress : ControllerAddress
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ProfileAliasAddress"/> class.
    /// </summary>
    /// <param name="alias">The profile id, such as <c>driveport</c>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="alias"/> is empty, contains whitespace or a colon, or is an integer.</exception>
    public ProfileAliasAddress(string alias)
    {
        Alias = Validate(alias);
    }

    /// <summary>
    /// Gets the profile id, in the casing supplied at registration.
    /// </summary>
    public string Alias { get; }

    /// <inheritdoc />
    public override string Display => Alias;

    /// <inheritdoc />
    public override string PhraseLabel => Alias;

    /// <inheritdoc />
    public override string SentenceLabel => Alias;

    /// <summary>
    /// Checks an alias and returns it when it can be used as a controller address.
    /// </summary>
    /// <param name="alias">The candidate profile id.</param>
    /// <returns>The accepted alias.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="alias"/> cannot be an alias.</exception>
    public static string Validate(string alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
        {
            throw new ArgumentException("A controller alias is required.", nameof(alias));
        }

        if (alias.AsSpan().ContainsAny(" \t\r\n:"))
        {
            throw new ArgumentException(
                $"Controller alias '{alias}' cannot contain whitespace or ':'.",
                nameof(alias));
        }

        if (int.TryParse(alias, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            throw new ArgumentException(
                $"Profile id '{alias}' cannot be a controller alias because integer addresses are logical slots.",
                nameof(alias));
        }

        return alias;
    }

    /// <inheritdoc />
    public override bool Equals(ControllerAddress? other)
        => other is ProfileAliasAddress alias
           && string.Equals(alias.Alias, Alias, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override int GetHashCode()
        => HashCode.Combine(typeof(ProfileAliasAddress), StringComparer.OrdinalIgnoreCase.GetHashCode(Alias));
}