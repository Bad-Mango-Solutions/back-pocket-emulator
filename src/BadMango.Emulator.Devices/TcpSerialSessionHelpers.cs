// <copyright file="TcpSerialSessionHelpers.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Net.Sockets;

using Serilog;

/// <summary>
/// Shared TCP socket close and worker-join helpers for PocketSerial transports.
/// </summary>
internal static class TcpSerialSessionHelpers
{
    /// <summary>
    /// Closes <paramref name="tcpClient"/> and continues teardown after a close failure.
    /// </summary>
    /// <param name="tcpClient">The client to close, or <see langword="null"/>.</param>
    public static void CloseSocket(TcpClient? tcpClient)
    {
        if (tcpClient is null)
        {
            return;
        }

        try
        {
            tcpClient.Close();
        }
        catch (SocketException)
        {
            // Teardown continues after a close failure.
        }
        catch (ObjectDisposedException)
        {
            // Teardown continues after a close failure.
        }
        catch (IOException)
        {
            // Teardown continues after a close failure.
        }
    }

    /// <summary>
    /// Returns whether <paramref name="client"/> has closed the peer socket.
    /// </summary>
    /// <param name="client">The connected client.</param>
    /// <returns><see langword="true"/> when the peer is closed.</returns>
    public static bool PeerClosed(TcpClient client)
    {
        try
        {
            Socket? socket = client.Client;
            return socket is null
                || (socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0);
        }
        catch (SocketException)
        {
            return true;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
        catch (NullReferenceException)
        {
            // Dispose can null Client between the read and Poll.
            return true;
        }
    }

    /// <summary>
    /// Joins <paramref name="thread"/> for up to two seconds.
    /// </summary>
    /// <param name="thread">The worker to join, or <see langword="null"/>.</param>
    /// <param name="logger">Logger for a worker that does not exit promptly.</param>
    /// <param name="warning">The warning template. It receives the thread name.</param>
    public static void JoinThread(Thread? thread, ILogger logger, string warning)
    {
        if (thread is null || thread == Thread.CurrentThread)
        {
            return;
        }

        if (!thread.Join(TimeSpan.FromSeconds(2)))
        {
            logger.Warning(warning, thread.Name);
        }
    }
}