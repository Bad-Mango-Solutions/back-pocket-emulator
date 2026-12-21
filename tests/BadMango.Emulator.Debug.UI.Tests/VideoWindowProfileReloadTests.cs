// <copyright file="VideoWindowProfileReloadTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using System.Collections.Concurrent;
using System.Reflection;

using Avalonia.Headless.NUnit;
using Avalonia.Threading;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Debug.Infrastructure.Commands;
using BadMango.Emulator.Debug.UI.Services;
using BadMango.Emulator.Debug.UI.Views;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

/// <summary>
/// Profile reload reattaches an open video window through the command path.
/// </summary>
[TestFixture]
public sealed class VideoWindowProfileReloadTests
{
    private const ushort TextPage1 = 0x0400;
    private const ushort TextPage1Last = 0x07FF;
    private const byte ScreenCodeA = 0xC1;
    private const uint BlankPixel = DisplayColors.Black;
    private const int BasicRomBytes = 0x2800;

    /// <summary>
    /// <c>profile load</c> reattaches an open window to the new machine and keeps the monitor.
    /// </summary>
    [AvaloniaTest]
    public void ProfileLoad_WithOpenVideoWindow_ReattachesAndKeepsMonitor()
    {
        EnsureProfilesInBaseDirectory();
        EnsureBlankBasicRom();
        using Pocket2eVideoMachine fixture = Pocket2eVideoMachine.Create("pocket2e-lite.json");
        IMachine machine = fixture.Machine;
        Pocket2eVideoMachine.PowerOn(machine);
        FillTextPage(machine, ScreenCodeA);

        var dispatcher = new CommandDispatcher();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var context = new DebugContext(dispatcher, output, error);
        context.AttachMachine(machine);

        var windowManager = new DebugWindowManager(null, null, context);
        MethodInfo createVideoWindow = typeof(DebugWindowManager).GetMethod(
            "CreateVideoWindow",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var window = (VideoWindow)createVideoWindow.Invoke(windowManager, [machine])!;
        window.SelectMonitor("greenscale");
        IVideoOutput oldOutput = machine.GetComponents<IVideoOutput>().Single();

        FieldInfo openWindowsField = typeof(DebugWindowManager).GetField(
            "openWindows",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var openWindows = (ConcurrentDictionary<string, Avalonia.Controls.Window>)openWindowsField.GetValue(windowManager)!;
        openWindows["Video"] = window;

        var command = new ProfileCommand();
        CommandResult result = command.Execute(context, ["load", "pocket2e-lite"]);
        Dispatcher.UIThread.RunJobs();

        IMachine? reloaded = context.Machine;
        Assert.That(result.Success, Is.True, result.Message ?? output.ToString());
        Assert.That(reloaded, Is.Not.Null);
        Assert.That(reloaded, Is.Not.SameAs(machine));

        Pocket2eVideoMachine.PowerOn(reloaded!);
        FillTextPage(reloaded, ScreenCodeA);
        window.ForceRedraw();
        Dispatcher.UIThread.RunJobs();

        Assert.Multiple(() =>
        {
            Assert.That(window.SelectedOutputName, Is.EqualTo("composite"));
            Assert.That(window.SelectedMonitorId, Is.EqualTo("greenscale"));
            Assert.That(CountFrameReadyHandlers(oldOutput), Is.EqualTo(0));
            Assert.That(GetWindowPixels(window).Any(pixel => pixel != BlankPixel), Is.True);
            Assert.Throws<ObjectDisposedException>(() => machine.Run());
        });

        reloaded.Dispose();
        context.Dispose();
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

    private static uint[] GetWindowPixels(VideoWindow window)
    {
        FieldInfo field = typeof(VideoWindow).GetField(
            "pixelBuffer",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var buffer = (PixelBuffer)field.GetValue(window)!;
        return buffer.GetPixels().ToArray();
    }

    private static void EnsureBlankBasicRom()
    {
        string romsDirectory = Path.Join(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".backpocket",
            "roms");
        Directory.CreateDirectory(romsDirectory);
        string basicRom = Path.Join(romsDirectory, "basic.rom");
        if (!File.Exists(basicRom))
        {
            using var stream = new FileStream(basicRom, FileMode.Create, FileAccess.Write, FileShare.None);
            stream.SetLength(BasicRomBytes);
        }
    }

    private static void EnsureProfilesInBaseDirectory()
    {
        string destination = Path.Join(AppContext.BaseDirectory, "profiles");
        Directory.CreateDirectory(destination);
        string source = Path.Join(LocateRepositoryRoot(), "profiles");
        foreach (string file in Directory.EnumerateFiles(source, "*.json"))
        {
            string target = Path.Join(destination, Path.GetFileName(file));
            if (!File.Exists(target))
            {
                File.Copy(file, target);
            }
        }
    }

    private static string LocateRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Join(dir.FullName, "BackPocketEmulator.slnx"))
                && Directory.Exists(Path.Join(dir.FullName, "profiles")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException($"Could not locate the repository root from {AppContext.BaseDirectory}.");
    }
}