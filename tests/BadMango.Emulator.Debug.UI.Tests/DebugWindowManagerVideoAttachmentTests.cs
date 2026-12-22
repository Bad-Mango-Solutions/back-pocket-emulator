// <copyright file="DebugWindowManagerVideoAttachmentTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using System.Reflection;

using Avalonia.Headless.NUnit;
using Avalonia.Threading;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Debug.UI.Services;
using BadMango.Emulator.Debug.UI.Views;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// Tests video window machine attachment through DebugWindowManager context application paths.
/// </summary>
[TestFixture]
public class DebugWindowManagerVideoAttachmentTests
{
    private const ushort TextPage1 = 0x0400;
    private const ushort TextPage1Last = 0x07FF;
    private const byte ScreenCodeA = 0xC1;
    private const byte ScreenCodeB = 0xC2;
    private const int CanonicalWidth = 560;
    private const int CanonicalHeight = 384;

    private static readonly DebugWindowManager WindowManager = new();

    private static MethodInfo CreateVideoWindowMethod =>
        typeof(DebugWindowManager).GetMethod(
            "CreateVideoWindow",
            BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static MethodInfo ApplyContextToWindowMethod =>
        typeof(DebugWindowManager).GetMethod(
            "ApplyContextToWindow",
            BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// Verifies CreateVideoWindow attaches the machine provided by VideoWindowContext.
    /// </summary>
    [AvaloniaTest]
    public void CreateVideoWindow_WithMachineInContext_PresentsFrame()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillTextPage(machine, ScreenCodeA);
        var context = new VideoWindowContext { Machine = machine };
        var window = (VideoWindow)CreateVideoWindowMethod.Invoke(WindowManager, [context])!;
        Dispatcher.UIThread.RunJobs();

        AssertPresented(window, machine);
    }

    /// <summary>
    /// Verifies CreateVideoWindow attaches the machine when context is a direct IMachine
    /// (the same context form used by BootCommand auto-open).
    /// </summary>
    [AvaloniaTest]
    public void CreateVideoWindow_WithDirectMachineContext_PresentsFrame()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillTextPage(machine, ScreenCodeA);
        var window = (VideoWindow)CreateVideoWindowMethod.Invoke(WindowManager, [machine])!;
        Dispatcher.UIThread.RunJobs();

        AssertPresented(window, machine);
    }

    /// <summary>
    /// Verifies reattaching to a new machine unsubscribes from the old output and avoids duplicate subscriptions.
    /// </summary>
    [AvaloniaTest]
    public void ApplyContextToWindow_ReattachMachine_UnsubscribesOldAndAvoidsDuplicates()
    {
        using Pocket2eVideoMachine fixtureA = Pocket2eVideoMachine.Create();
        using Pocket2eVideoMachine fixtureB = Pocket2eVideoMachine.Create();
        IMachine machineA = fixtureA.Machine;
        IMachine machineB = fixtureB.Machine;
        Pocket2eVideoMachine.PowerOn(machineA);
        Pocket2eVideoMachine.PowerOn(machineB);
        FillTextPage(machineA, ScreenCodeA);
        FillTextPage(machineB, ScreenCodeB);

        var window = (VideoWindow)CreateVideoWindowMethod.Invoke(WindowManager, [machineA])!;
        IVideoOutput outputA = machineA.GetComponents<IVideoOutput>().Single();
        IVideoOutput outputB = machineB.GetComponents<IVideoOutput>().Single();
        Assert.That(CountFrameReadyHandlers(outputA), Is.EqualTo(1));

        ApplyContextToWindowMethod.Invoke(null, [window, machineB]);
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(CountFrameReadyHandlers(outputA), Is.EqualTo(0));
            Assert.That(CountFrameReadyHandlers(outputB), Is.EqualTo(1));
        });

        ApplyContextToWindowMethod.Invoke(null, [window, machineB]);
        Assert.That(CountFrameReadyHandlers(outputB), Is.EqualTo(1), "Reattaching same machine must not duplicate handlers.");
    }

    /// <summary>
    /// Verifies ForceRefresh after reattachment renders the new machine's memory.
    /// </summary>
    [AvaloniaTest]
    public void ApplyContextToWindow_ForceRefreshAfterReattach_RendersNewMachineMemory()
    {
        using Pocket2eVideoMachine fixtureA = Pocket2eVideoMachine.Create();
        using Pocket2eVideoMachine fixtureB = Pocket2eVideoMachine.Create();
        IMachine machineA = fixtureA.Machine;
        IMachine machineB = fixtureB.Machine;
        Pocket2eVideoMachine.PowerOn(machineA);
        Pocket2eVideoMachine.PowerOn(machineB);
        FillTextPage(machineA, ScreenCodeA);
        FillTextPage(machineB, ScreenCodeB);

        var window = (VideoWindow)CreateVideoWindowMethod.Invoke(
            WindowManager,
            [new VideoWindowContext { Machine = machineA }])!;
        ulong firstSequence = window.LastPresentedSequence;
        Assert.That(window.IsDisplayBlank, Is.False);

        ApplyContextToWindowMethod.Invoke(
            null,
            [window, new VideoWindowContext { Machine = machineB, ForceRefresh = true }]);
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            AssertPresented(window, machineB);
            Assert.That(window.LastPresentedSequence, Is.EqualTo(machineB.GetComponents<IVideoOutput>().Single().LatestSequence));
            Assert.That(firstSequence, Is.GreaterThan(0UL));
        });
    }

    /// <summary>
    /// Verifies VideoWindowContext color mode selects the matching monitor.
    /// </summary>
    [AvaloniaTest]
    public void ApplyContextToWindow_ColorMode_SelectsMatchingMonitor()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        var window = (VideoWindow)CreateVideoWindowMethod.Invoke(
            WindowManager,
            [new VideoWindowContext { Machine = machine, ColorMode = "amberscale" }])!;

        Assert.That(window.SelectedMonitorId, Is.EqualTo("amberscale"));
    }

    /// <summary>
    /// Verifies VideoWindowContext NTSC settings apply independently.
    /// </summary>
    [AvaloniaTest]
    public void ApplyContextToWindow_NtscOptions_ApplyNamedSettingOnly()
    {
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create();
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        var window = (VideoWindow)CreateVideoWindowMethod.Invoke(
            WindowManager,
            [new VideoWindowContext { Machine = machine }])!;

        ApplyContextToWindowMethod.Invoke(
            null,
            [window, new VideoWindowContext { NtscDecoder = NtscDecoder.FourDotWindow }]);
        Assert.Multiple(() =>
        {
            Assert.That(window.NtscDecoder, Is.EqualTo(NtscDecoder.FourDotWindow));
            Assert.That(window.NtscMonochromeTextLines, Is.True);
            Assert.That(window.NtscCrispLoRes, Is.True);
        });
    }

    private static void FillTextPage(IMachine machine, byte value)
    {
        for (ushort address = TextPage1; address <= TextPage1Last; address++)
        {
            var access = new BusAccess(
                Address: address,
                Value: 0,
                WidthBits: 8,
                Mode: BusAccessMode.Atomic,
                EmulationFlag: true,
                Intent: AccessIntent.DebugWrite,
                SourceId: 1,
                Cycle: (ulong)machine.Scheduler.Now,
                Flags: AccessFlags.None);
            machine.Bus.Write8(access, value);
        }
    }

    private static int CountFrameReadyHandlers(IVideoOutput output)
    {
        FieldInfo? field = output.GetType().GetField(
            "frameReadyHandlers",
            BindingFlags.Instance | BindingFlags.NonPublic);
        return field?.GetValue(output) is Array handlers ? handlers.Length : 0;
    }

    private static void AssertPresented(VideoWindow window, IMachine machine)
    {
        IVideoOutput output = machine.GetComponents<IVideoOutput>().Single();
        Assert.That(window.PresentedWidth, Is.EqualTo(CanonicalWidth));
        Assert.That(window.PresentedHeight, Is.EqualTo(CanonicalHeight));
        Assert.That(window.IsDisplayBlank, Is.False);
        Assert.That(window.LastPresentedSequence, Is.EqualTo(output.LatestSequence));
        Assert.That(window.LastPresentedSequence, Is.GreaterThan(0UL));
    }
}