// <copyright file="ProfileAliasAddressForm.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

/// <summary>
/// Parses a profile <c>id</c> alias such as <c>driveport</c>.
/// </summary>
/// <remarks>
/// Text that contains <c>:</c> is not an alias. A future form whose spelling includes a colon,
/// such as <c>bus:device.function</c>, can claim that text when it is registered before this form.
/// The parser splits the profile unit on the last colon, so the left side may itself contain colons.
/// </remarks>
public sealed class ProfileAliasAddressForm : IControllerAddressForm
{
    /// <inheritdoc />
    public string Name => "profile-alias";

    /// <inheritdoc />
    public ControllerAddressParseAttempt TryParse(string left)
    {
        ArgumentNullException.ThrowIfNull(left);
        if (left.Length == 0 || left.Contains(':', StringComparison.Ordinal))
        {
            return ControllerAddressParseAttempt.Unrecognized;
        }

        try
        {
            return ControllerAddressParseAttempt.Parsed(new ProfileAliasAddress(left));
        }
        catch (ArgumentException ex)
        {
            return ControllerAddressParseAttempt.Invalid(ex.Message);
        }
    }
}