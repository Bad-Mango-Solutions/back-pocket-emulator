// <copyright file="ITcpSerialSessionOwner.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Transport callbacks used by <see cref="TcpSerialSessionManager"/> for admission and notifications.
/// </summary>
internal interface ITcpSerialSessionOwner
{
    /// <summary>
    /// Returns whether a new session may start. Runs under the transport <c>gate</c>.
    /// </summary>
    /// <returns><see langword="true"/> when the transport admits the session.</returns>
    bool CanBeginSession();

    /// <summary>
    /// Runs under the transport <c>gate</c> before <see cref="CanBeginSession"/>.
    /// </summary>
    void OnSessionBeginning();

    /// <summary>
    /// Runs under the transport <c>gate</c> after the session is created.
    /// </summary>
    void OnSessionBegan();

    /// <summary>
    /// Runs under the transport <c>gate</c> when the current session is cleared.
    /// </summary>
    void OnSessionClosed();

    /// <summary>
    /// Announces that the session is up. Runs outside the transport <c>gate</c>.
    /// </summary>
    void AnnounceSessionUp();

    /// <summary>
    /// Announces that the session disconnected. Runs outside the transport <c>gate</c>.
    /// </summary>
    void AnnounceDisconnect();

    /// <summary>
    /// Returns whether a close should announce a disconnect.
    /// </summary>
    /// <param name="notifyDisconnect">The close request's disconnect flag.</param>
    /// <returns><see langword="true"/> when the owner should announce.</returns>
    bool ShouldAnnounceDisconnect(bool notifyDisconnect);
}