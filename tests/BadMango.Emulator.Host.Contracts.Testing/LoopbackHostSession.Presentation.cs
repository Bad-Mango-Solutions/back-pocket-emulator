// <copyright file="LoopbackHostSession.Presentation.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts.Testing;

using System.Diagnostics;

using BadMango.Emulator.Host.Contracts;

/// <content>
/// Presentation-plane members of <see cref="LoopbackHostSession"/>.
/// </content>
public sealed partial class LoopbackHostSession
{
    /// <inheritdoc />
    public IPresentationSubscription Subscribe(MachineId machineId, string windowId, HostMonitorChoice? monitor = null)
    {
        LoopbackMachine machine = Find(machineId);
        return Subscribe(machineId, windowId, DefaultOutput(machine).Name, monitor, options: null);
    }

    /// <inheritdoc />
    public IPresentationSubscription Subscribe(
        MachineId machineId,
        string windowId,
        string outputName,
        HostMonitorChoice? monitor = null,
        HostProviderOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(windowId);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputName);
        LoopbackMachine machine = Find(machineId);
        HostVideoOutputInfo output = FindOutput(machine, outputName);
        HostMonitorChoice choice = monitor ?? HostPresentationPairing.DefaultMonitor(output.Kind);
        HostProviderOptions resolved = HostPresentationPairing.RequireOptions(output.Kind, choice, options);

        lock (machine.Gate)
        {
            EnsureLive(machine);
            if (machine.Subscriptions.Exists(subscription => subscription.WindowId == windowId))
            {
                throw new ArgumentException($"Window '{windowId}' is already subscribed.", nameof(windowId));
            }

            LoopbackSubscription subscription = new(this, machine, windowId, output, choice, resolved);
            machine.Subscriptions.Add(subscription);
            return subscription;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<HostVideoOutputInfo> ListOutputs(MachineId machineId)
    {
        LoopbackMachine machine = Find(machineId);
        lock (machine.Gate)
        {
            EnsureLive(machine);
            return machine.Outputs;
        }
    }

    /// <inheritdoc />
    public HostScreenText GetScreenText(MachineId machineId)
    {
        HostScreenText screen = new(40, 24, string.Empty, false, false, false);
        Update(machineId, machine => screen = machine.Screen);
        return screen;
    }

    /// <inheritdoc />
    public HostVideoState GetVideoState(MachineId machineId)
    {
        HostVideoState state = new(HostVideoKind.Composite, true, false, false, false, false, false);
        Update(machineId, machine => state = machine.Video);
        return state;
    }

    /// <inheritdoc />
    public void PublishFrame(MachineId machineId, HostPresentationSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        Update(machineId, machine =>
        {
            ValidateSample(machine, sample);
            string outputName = ResolveSampleOutput(machine, sample).Name;
            long now = Stopwatch.GetTimestamp();
            machine.TimingByOutput.TryGetValue(outputName, out LoopbackOutputTiming timing);
            double? fps = timing.FramesPerSecond;
            if (timing.LastTimestamp != 0)
            {
                double seconds = (now - timing.LastTimestamp) / (double)Stopwatch.Frequency;
                if (seconds > 0)
                {
                    fps = 1.0 / seconds;
                }
            }

            machine.TimingByOutput[outputName] = new LoopbackOutputTiming(now, fps, sample.Sequence, sample.Cycle);
            machine.LatestByOutput[outputName] = sample;
        });
    }

    /// <inheritdoc />
    public void PublishAudio(MachineId machineId, HostAudioBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        Update(machineId, machine =>
        {
            ValidateBlock(machine.AudioFormat, block);
            foreach (LoopbackSubscription subscription in machine.Subscriptions)
            {
                if (!subscription.IsDisposed)
                {
                    subscription.Enqueue(block);
                }
            }
        });
    }

    /// <inheritdoc />
    public void SetAudioFormat(MachineId machineId, HostAudioFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        ValidateFormat(format);
        Update(machineId, machine =>
        {
            machine.AudioFormat = format;
            foreach (LoopbackSubscription subscription in machine.Subscriptions)
            {
                subscription.ClearAudio();
            }
        });
    }

    /// <inheritdoc />
    public void SetScreenText(MachineId machineId, HostScreenText screen)
    {
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentNullException.ThrowIfNull(screen.Text);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(screen.Columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(screen.Rows);
        Update(machineId, machine => machine.Screen = screen);
    }

    /// <inheritdoc />
    public void SetOutputs(MachineId machineId, IReadOnlyList<HostVideoOutputInfo> outputs)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        if (outputs.Count == 0)
        {
            throw new ArgumentException("A machine needs at least one live output.", nameof(outputs));
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var copy = new HostVideoOutputInfo[outputs.Count];
        for (int i = 0; i < outputs.Count; i++)
        {
            HostVideoOutputInfo output = outputs[i];
            ArgumentNullException.ThrowIfNull(output);
            ArgumentException.ThrowIfNullOrWhiteSpace(output.Name);
            if (!names.Add(output.Name))
            {
                throw new ArgumentException($"Output '{output.Name}' is listed twice.", nameof(outputs));
            }

            copy[i] = output;
        }

        Update(machineId, machine => machine.Outputs = copy);
    }

    /// <inheritdoc />
    public void SetVideoState(MachineId machineId, HostVideoState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Update(machineId, machine =>
        {
            if (state.Output != machine.OutputKind)
            {
                throw new InvalidOperationException("The video state output does not match the machine.");
            }

            machine.Video = state;
        });
    }

    /// <summary>
    /// Sets one window's monitor when the choice matches the output.
    /// </summary>
    /// <param name="subscription">The window.</param>
    /// <param name="monitor">The choice.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults of <paramref name="monitor"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="monitor"/> is not defined.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the choice does not match the output.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when the subscription is disposed.</exception>
    internal void ChangeMonitor(LoopbackSubscription subscription, HostMonitorChoice monitor, HostProviderOptions? options)
    {
        HostProviderOptions resolved = HostPresentationPairing.RequireOptions(subscription.OutputKind, monitor, options);
        lock (subscription.Machine.Gate)
        {
            EnsureSubscription(subscription);
            subscription.ApplyMonitor(monitor, resolved);
        }
    }

    /// <summary>
    /// Reads the latest sample without removing it.
    /// </summary>
    /// <param name="subscription">The window.</param>
    /// <param name="sample">The sample, or <see langword="null"/> when none has been published.</param>
    /// <returns><see langword="true"/> when a sample is available.</returns>
    internal bool ReadLatest(LoopbackSubscription subscription, out HostPresentationSample? sample)
    {
        lock (subscription.Machine.Gate)
        {
            if (subscription.IsDisposed || subscription.Machine.Removed)
            {
                sample = null;
                return false;
            }

            return subscription.Machine.LatestByOutput.TryGetValue(subscription.OutputName, out sample);
        }
    }

    /// <summary>
    /// Takes the next audio block for one window.
    /// </summary>
    /// <param name="subscription">The window.</param>
    /// <param name="block">The block, or <see langword="null"/> when the queue is empty.</param>
    /// <returns><see langword="true"/> when a block was waiting.</returns>
    internal bool ReadAudio(LoopbackSubscription subscription, out HostAudioBlock? block)
    {
        lock (subscription.Machine.Gate)
        {
            if (subscription.IsDisposed || subscription.Machine.Removed)
            {
                block = null;
                return false;
            }

            return subscription.TryDequeue(out block);
        }
    }

    /// <summary>
    /// Reads the line-out format.
    /// </summary>
    /// <param name="subscription">The window.</param>
    /// <returns>The format.</returns>
    /// <exception cref="ObjectDisposedException">Thrown when the subscription is disposed.</exception>
    internal HostAudioFormat ReadAudioFormat(LoopbackSubscription subscription)
    {
        lock (subscription.Machine.Gate)
        {
            EnsureSubscription(subscription);
            return subscription.Machine.AudioFormat;
        }
    }

    /// <summary>
    /// Reads the frame timing.
    /// </summary>
    /// <param name="subscription">The window.</param>
    /// <returns>The timing. The default when the subscription is disposed.</returns>
    internal HostPresentationTiming ReadTiming(LoopbackSubscription subscription)
    {
        lock (subscription.Machine.Gate)
        {
            if (subscription.IsDisposed || subscription.Machine.Removed)
            {
                return default;
            }

            LoopbackMachine machine = subscription.Machine;
            if (!machine.TimingByOutput.TryGetValue(subscription.OutputName, out LoopbackOutputTiming timing))
            {
                return default;
            }

            return new HostPresentationTiming(timing.FramesPerSecond, timing.LastSequence, timing.LastCycle);
        }
    }

    /// <summary>
    /// Drops a subscription from its machine.
    /// </summary>
    /// <param name="subscription">The window.</param>
    internal void RemoveSubscription(LoopbackSubscription subscription)
    {
        lock (subscription.Machine.Gate)
        {
            if (subscription.IsDisposed)
            {
                return;
            }

            subscription.MarkDisposed();
            subscription.Machine.Subscriptions.Remove(subscription);
        }
    }

    private static HostVideoOutputInfo DefaultOutput(LoopbackMachine machine) => machine.Outputs[0];

    private static HostVideoOutputInfo FindOutput(LoopbackMachine machine, string outputName)
    {
        foreach (HostVideoOutputInfo output in machine.Outputs)
        {
            if (string.Equals(output.Name, outputName, StringComparison.Ordinal))
            {
                return output;
            }
        }

        throw new InvalidOperationException($"Output '{outputName}' is not live on this machine.");
    }

    private static HostVideoOutputInfo ResolveSampleOutput(LoopbackMachine machine, HostPresentationSample sample)
    {
        string name = string.IsNullOrWhiteSpace(sample.OutputName)
            ? HostPresentationPairing.DefaultOutputName(sample.Kind)
            : sample.OutputName;
        foreach (HostVideoOutputInfo output in machine.Outputs)
        {
            if (string.Equals(output.Name, name, StringComparison.Ordinal))
            {
                return output;
            }
        }

        if (string.Equals(sample.OutputName, HostPresentationDefaults.CompositeOutputName, StringComparison.Ordinal))
        {
            foreach (HostVideoOutputInfo output in machine.Outputs)
            {
                if (output.Kind == sample.Kind)
                {
                    return output;
                }
            }
        }

        throw new InvalidOperationException("The sample output does not match the machine.");
    }

    private static void ValidateSample(LoopbackMachine machine, HostPresentationSample sample)
    {
        if (!Enum.IsDefined(sample.Kind))
        {
            throw new InvalidOperationException("The sample output does not match the machine.");
        }

        HostVideoOutputInfo output = ResolveSampleOutput(machine, sample);
        if (sample.Kind != output.Kind)
        {
            throw new InvalidOperationException("The sample output does not match the machine.");
        }

        if (sample.Frame is null && sample.Signal is null && sample.RgbSignal is null)
        {
            throw new InvalidOperationException("A sample needs a raw signal, a decoded frame, or both.");
        }

        if (sample.Kind == HostVideoKind.Rgb)
        {
            if (sample.Frame is null || sample.Signal is not null)
            {
                throw new InvalidOperationException("An RGB sample is a finished BGRA frame and has no composite signal.");
            }

            ValidateFrame(sample.Frame);
            if (sample.RgbSignal is not null)
            {
                ValidateRgb(sample.RgbSignal);
            }

            return;
        }

        if (sample.RgbSignal is not null)
        {
            throw new InvalidOperationException("A composite sample has no RGB signal.");
        }

        if (sample.Frame is null && sample.Signal is null)
        {
            throw new InvalidOperationException("A composite sample needs a raw signal, a decoded frame, or both.");
        }

        if (sample.Frame is not null)
        {
            ValidateFrame(sample.Frame);
        }

        if (sample.Signal is not null)
        {
            ValidateSignal(sample.Signal);
        }
    }

    private static void ValidateFrame(HostBgraFrame frame)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frame.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frame.Height);
        if (frame.StrideBytes < (frame.Width * 4))
        {
            throw new ArgumentException("The frame stride is shorter than the width.", nameof(frame));
        }

        if (frame.Bgra.Length < (frame.StrideBytes * frame.Height))
        {
            throw new ArgumentException("The frame buffer is shorter than stride times height.", nameof(frame));
        }
    }

    private static void ValidateSignal(HostCompositeSignal signal)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(signal.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(signal.Height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(signal.StrideWords);
        int dotsBytes = checked(signal.Height * signal.StrideWords * 8);
        if (signal.Dots.Length != dotsBytes)
        {
            throw new ArgumentException("The composite dots length must equal height times stride words times 8.", nameof(signal));
        }

        if (signal.LineFlags.Length < signal.Height)
        {
            throw new ArgumentException("The line flags are shorter than the height.", nameof(signal));
        }
    }

    private static void ValidateRgb(HostRgbSignal signal)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(signal.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(signal.Height);
        if (signal.Stride < signal.Width)
        {
            throw new ArgumentException("The RGB stride is shorter than the width.", nameof(signal));
        }

        if (signal.Bgra.Length < checked(signal.Stride * signal.Height * 4))
        {
            throw new ArgumentException("The RGB buffer is shorter than stride times height.", nameof(signal));
        }
    }

    private static void ValidateFormat(HostAudioFormat format)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(format.SampleRateHz);
        if (format.ChannelCount is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(format), format.ChannelCount, "Channel count must be 1 or 2.");
        }

        if (format.BitsPerSample is not (8 or 16))
        {
            throw new ArgumentOutOfRangeException(nameof(format), format.BitsPerSample, "Bits per sample must be 8 or 16.");
        }

        if (format.BitsPerSample == 16 && (!format.Signed || !format.LittleEndian))
        {
            throw new ArgumentOutOfRangeException(nameof(format), "16-bit PCM is signed little-endian.");
        }
    }

    private static void ValidateBlock(HostAudioFormat format, HostAudioBlock block)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(block.SampleCount);
        int expected = block.SampleCount * format.ChannelCount * (format.BitsPerSample / 8);
        if (block.Pcm.Length != expected)
        {
            throw new ArgumentException("The PCM length does not match the format.", nameof(block));
        }
    }
}