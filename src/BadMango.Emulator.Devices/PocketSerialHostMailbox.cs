// <copyright file="PocketSerialHostMailbox.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Ingress mailbox that accepts host posts from transport threads and publishes receive backpressure.
/// </summary>
internal sealed class PocketSerialHostMailbox
{
    private readonly Lock mailboxGate = new();
    private readonly Queue<PocketSerialHostWork> pendingHostWork = new();
    private readonly int receiveBufferBytes;
    private int receiveOccupancy;
    private bool receiveBackpressure;
    private bool receiveSenderWaiting;
    private bool drainPosted;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialHostMailbox"/> class.
    /// </summary>
    /// <param name="receiveBufferBytes">The receive occupancy cap.</param>
    public PocketSerialHostMailbox(int receiveBufferBytes)
    {
        this.receiveBufferBytes = receiveBufferBytes;
    }

    /// <summary>
    /// Raised when FIFO-full backpressure changes. The argument is the new accept state.
    /// </summary>
    public event Action<bool>? ReceiveBackpressureChanged;

    /// <summary>
    /// Gets the receive occupancy, including posts still awaiting drain.
    /// </summary>
    public int Occupancy
    {
        get
        {
            lock (mailboxGate)
            {
                return receiveOccupancy;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether pending host work remains.
    /// </summary>
    public bool HasPendingWork
    {
        get
        {
            lock (mailboxGate)
            {
                return pendingHostWork.Count > 0;
            }
        }
    }

    /// <summary>
    /// Returns whether the card can accept another received byte.
    /// </summary>
    /// <returns><see langword="true"/> when occupancy is below the cap.</returns>
    public bool ReceiveCanAccept()
    {
        lock (mailboxGate)
        {
            bool canAccept = receiveOccupancy < receiveBufferBytes;
            if (!canAccept)
            {
                receiveSenderWaiting = true;
            }

            return canAccept;
        }
    }

    /// <summary>
    /// Returns whether occupancy is at the receive cap. This read does not set waiting flags.
    /// </summary>
    /// <returns><see langword="true"/> when the buffer is full.</returns>
    public bool ReceiveFifoFull()
    {
        lock (mailboxGate)
        {
            return receiveOccupancy >= receiveBufferBytes;
        }
    }

    /// <summary>
    /// Accepts one received byte into the mailbox when occupancy allows it.
    /// </summary>
    /// <param name="received">The received byte.</param>
    /// <returns><see langword="true"/> when the byte was queued.</returns>
    public bool TryAcceptReceive(SerialReceivedByte received)
    {
        lock (mailboxGate)
        {
            if (receiveOccupancy >= receiveBufferBytes)
            {
                receiveSenderWaiting = true;
                return false;
            }

            pendingHostWork.Enqueue(new PocketSerialHostWork(
                PocketSerialHostWorkKind.Receive,
                Received: received));
            receiveOccupancy++;
            return true;
        }
    }

    /// <summary>
    /// Enqueues non-receive host work.
    /// </summary>
    /// <param name="work">The work item.</param>
    public void Enqueue(PocketSerialHostWork work)
    {
        lock (mailboxGate)
        {
            pendingHostWork.Enqueue(work);
        }
    }

    /// <summary>
    /// Marks a drain as posted when one is not already outstanding.
    /// </summary>
    /// <returns><see langword="true"/> when the caller should post the drain.</returns>
    public bool TryMarkDrainPosted()
    {
        lock (mailboxGate)
        {
            if (drainPosted)
            {
                return false;
            }

            drainPosted = true;
            return true;
        }
    }

    /// <summary>
    /// Clears the drain-posted flag.
    /// </summary>
    public void ClearDrainPosted()
    {
        lock (mailboxGate)
        {
            drainPosted = false;
        }
    }

    /// <summary>
    /// Takes the pending host work and clears the drain-posted flag.
    /// </summary>
    /// <returns>The work items in posting order.</returns>
    public List<PocketSerialHostWork> TakePendingWork()
    {
        lock (mailboxGate)
        {
            drainPosted = false;
            List<PocketSerialHostWork> work = [.. pendingHostWork];
            pendingHostWork.Clear();
            return work;
        }
    }

    /// <summary>
    /// Decrements occupancy by <paramref name="count"/>.
    /// </summary>
    /// <param name="count">The number of bytes that left the receive path.</param>
    public void ReleaseOccupancy(int count)
    {
        if (count <= 0)
        {
            return;
        }

        lock (mailboxGate)
        {
            receiveOccupancy = Math.Max(0, receiveOccupancy - count);
        }
    }

    /// <summary>
    /// Increments occupancy when a receive byte is requeued onto the FIFO.
    /// </summary>
    public void IncrementOccupancy()
    {
        lock (mailboxGate)
        {
            receiveOccupancy++;
        }
    }

    /// <summary>
    /// Clears mailbox state for power-on reset.
    /// </summary>
    public void Reset()
    {
        lock (mailboxGate)
        {
            pendingHostWork.Clear();
            receiveOccupancy = 0;
            drainPosted = false;
        }
    }

    /// <summary>
    /// Copies pending receive bytes that have not yet drained onto the FIFO.
    /// </summary>
    /// <returns>The pending receive values in arrival order.</returns>
    public byte[] SnapshotPendingReceives()
    {
        lock (mailboxGate)
        {
            int pendingReceives = 0;
            foreach (PocketSerialHostWork work in pendingHostWork)
            {
                if (work.Kind == PocketSerialHostWorkKind.Receive)
                {
                    pendingReceives++;
                }
            }

            byte[] snapshot = new byte[pendingReceives];
            int index = 0;
            foreach (PocketSerialHostWork work in pendingHostWork)
            {
                if (work.Kind == PocketSerialHostWorkKind.Receive)
                {
                    snapshot[index++] = work.Received.Value;
                }
            }

            return snapshot;
        }
    }

    /// <summary>
    /// Publishes backpressure after occupancy or waiting-sender state changes.
    /// </summary>
    public void PublishIfChanged()
    {
        bool raiseFalse = false;
        bool raiseTrue = false;
        lock (mailboxGate)
        {
            bool full = receiveOccupancy >= receiveBufferBytes;
            if (full && !receiveBackpressure)
            {
                receiveBackpressure = true;
                raiseFalse = true;
            }
            else if (!full && (receiveBackpressure || receiveSenderWaiting))
            {
                receiveBackpressure = false;
                receiveSenderWaiting = false;
                raiseTrue = true;
            }
        }

        if (raiseFalse)
        {
            ReceiveBackpressureChanged?.Invoke(false);
        }

        if (raiseTrue)
        {
            ReceiveBackpressureChanged?.Invoke(true);
        }
    }
}