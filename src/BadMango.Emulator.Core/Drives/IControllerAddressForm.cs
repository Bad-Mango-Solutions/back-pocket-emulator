// <copyright file="IControllerAddressForm.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

/// <summary>
/// Parses one form of the text to the left of a profile unit.
/// </summary>
/// <remarks>
/// <see cref="DriveAddressParser"/> asks each registered form in order. The first form that
/// parses or rejects the text wins. A form that does not recognize the text returns
/// <see cref="ControllerAddressParseAttempt.Unrecognized"/> so a later form can try.
/// Insert a new form ahead of <see cref="ProfileAliasAddressForm"/> when its spelling could
/// otherwise be read as an alias. Callers of the parser never branch on the form.
/// </remarks>
public interface IControllerAddressForm
{
    /// <summary>
    /// Gets the diagnostic name of this form.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Interprets <paramref name="left"/>, the text before the trailing profile unit.
    /// </summary>
    /// <param name="left">The controller-address text. The unit has already been split off.</param>
    /// <returns>Unrecognized, a parsed address, or a rejection that stops the parser.</returns>
    ControllerAddressParseAttempt TryParse(string left);
}