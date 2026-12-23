// <copyright file="Pocket2VideoPipeline.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;

using Interfaces;

using Serilog;
using Serilog.Core;

/// <summary>
/// Builds and registers the Pocket2 video pipeline on a machine that has a <see cref="VideoDevice"/>.
/// </summary>
/// <remarks>
/// <para>
/// The hub, scanner, and capture-source types stay internal to this assembly. Callers in
/// <c>BadMango.Emulator.Rendering</c> use this entry point from a component factory.
/// A machine with no <see cref="VideoDevice"/> gets no pipeline, and this method returns
/// <see langword="null"/>.
/// </para>
/// <para>
/// The scanner and hub are added with <see cref="IEventContext.AddComponent{T}"/>. The hub
/// is also the machine's <see cref="IVideoDebugSwitchLog"/>. The returned
/// <see cref="Composite560Out"/> is left for the component factory to register, so
/// machine disposal disposes the hub and the output with the rest of the machine.
/// When the machine has an <see cref="IRgbCardDevice"/>, this method also registers
/// <see cref="RgbOut"/> on the same hub. Composite stays live beside it.
/// </para>
/// </remarks>
public static class Pocket2VideoPipeline
{
    /// <summary>
    /// Registers the Pocket2 scanner and hub when <paramref name="machine"/> has a video device.
    /// </summary>
    /// <param name="machine">The built machine. Must already contain its motherboard devices.</param>
    /// <returns>
    /// The composite output to register, or <see langword="null"/> when the machine has no
    /// <see cref="VideoDevice"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="machine"/> is <see langword="null"/>.</exception>
    public static Composite560Out? Register(IMachine machine)
    {
        ArgumentNullException.ThrowIfNull(machine);

        VideoDevice? video = machine.GetComponent<VideoDevice>();
        if (video is null)
        {
            return null;
        }

        var scanner = new Pocket2VideoScanner();
        var output = new Composite560Out();
        var hubOutput = new Composite560HubOutput(output);
        IHubOutput[] hubOutputs = [hubOutput];
        RgbOut? rgbOutput = null;
        if (machine.GetComponent<IRgbCardDevice>() is not null)
        {
            rgbOutput = new RgbOut();
            hubOutputs = [hubOutput, new RgbHubOutput(rgbOutput)];
        }

        ILogger logger = machine.GetComponent<MachineLogger>()?.Logger ?? Logger.None;
        var hub = new VideoPipelineHub<Pocket2CapturedState>(
            video,
            scanner,
            hubOutputs,
            logger,
            readMachineState: () => machine.State,
            machineDispatcher: machine);
        machine.AddComponent(scanner);
        machine.AddComponent(hub);
        if (rgbOutput is not null)
        {
            machine.AddComponent(rgbOutput);
        }

        return output;
    }
}