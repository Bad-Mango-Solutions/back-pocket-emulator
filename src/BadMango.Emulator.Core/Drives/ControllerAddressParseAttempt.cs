// <copyright file="ControllerAddressParseAttempt.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Core.Drives;

/// <summary>
/// The result of asking one <see cref="IControllerAddressForm"/> to read an address.
/// </summary>
public sealed class ControllerAddressParseAttempt
{
    private ControllerAddressParseAttempt(bool recognized, ControllerAddress? address, string? error)
    {
        IsRecognized = recognized;
        Address = address;
        Error = error;
    }

    /// <summary>
    /// Gets the attempt used when the text is not this form.
    /// </summary>
    public static ControllerAddressParseAttempt Unrecognized { get; } = new(recognized: false, address: null, error: null);

    /// <summary>
    /// Gets a value indicating whether this form claimed the text.
    /// </summary>
    /// <value><see langword="false"/> only for <see cref="Unrecognized"/>.</value>
    public bool IsRecognized { get; }

    /// <summary>
    /// Gets the parsed address when this attempt succeeded.
    /// </summary>
    public ControllerAddress? Address { get; }

    /// <summary>
    /// Gets the rejection message when this form claimed the text but it is invalid.
    /// </summary>
    public string? Error { get; }

    /// <summary>
    /// Creates a successful parse.
    /// </summary>
    /// <param name="address">The address this form produced.</param>
    /// <returns>A recognized attempt that carries <paramref name="address"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="address"/> is <see langword="null"/>.</exception>
    public static ControllerAddressParseAttempt Parsed(ControllerAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return new ControllerAddressParseAttempt(recognized: true, address, error: null);
    }

    /// <summary>
    /// Creates a rejection. The parser does not ask later forms.
    /// </summary>
    /// <param name="error">The message to surface.</param>
    /// <returns>A recognized attempt that failed.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="error"/> is empty.</exception>
    public static ControllerAddressParseAttempt Invalid(string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        return new ControllerAddressParseAttempt(recognized: true, address: null, error);
    }
}