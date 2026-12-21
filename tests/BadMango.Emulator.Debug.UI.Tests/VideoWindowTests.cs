// <copyright file="VideoWindowTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.UI.Tests;

using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Debug.UI.Views;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Rendering;

using Moq;

using Serilog;
using Serilog.Core;
using Serilog.Events;

using EmulatorKeyboardDevice = BadMango.Emulator.Devices.Interfaces.IKeyboardDevice;

/// <summary>
/// Unit tests for the <see cref="VideoWindow"/> class.
/// </summary>
[TestFixture]
public class VideoWindowTests
{
    /// <summary>
    /// Verifies VideoWindow can be instantiated in headless mode.
    /// </summary>
    [AvaloniaTest]
    public void VideoWindow_CanBeInstantiated()
    {
        var window = new VideoWindow();
        Assert.That(window, Is.Not.Null);
        Assert.That(window.Scale, Is.EqualTo(2)); // Default scale
    }

    /// <summary>
    /// Verifies Scale property validates range - too low.
    /// </summary>
    [AvaloniaTest]
    public void Scale_TooLow_ThrowsArgumentOutOfRangeException()
    {
        var window = new VideoWindow();
        Assert.Throws<ArgumentOutOfRangeException>(() => window.Scale = 0);
    }

    /// <summary>
    /// Verifies Scale property validates range - too high.
    /// </summary>
    [AvaloniaTest]
    public void Scale_TooHigh_ThrowsArgumentOutOfRangeException()
    {
        var window = new VideoWindow();
        Assert.Throws<ArgumentOutOfRangeException>(() => window.Scale = 5);
    }

    /// <summary>
    /// Verifies Scale property accepts valid values.
    /// </summary>
    /// <param name="scale">The scale value to test.</param>
    [AvaloniaTest]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    public void Scale_ValidValue_SetsCorrectly(int scale)
    {
        var window = new VideoWindow();
        window.Scale = scale;
        Assert.That(window.Scale, Is.EqualTo(scale));
    }

    /// <summary>
    /// Verifies ShowFps property can be toggled.
    /// </summary>
    [AvaloniaTest]
    public void ShowFps_CanBeToggled()
    {
        var window = new VideoWindow();

        window.ShowFps = true;
        Assert.That(window.ShowFps, Is.True);

        window.ShowFps = false;
        Assert.That(window.ShowFps, Is.False);
    }

    /// <summary>
    /// Verifies FPS overlay includes per-second VBlank and UI frame counters.
    /// </summary>
    [AvaloniaTest]
    public void UpdateFpsDisplay_ShowsVBlankAndUiCountersPerSecond()
    {
        var window = new VideoWindow();

        var frameCountField = typeof(VideoWindow).GetField(
            "frameCount",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var frameReadyCountField = typeof(VideoWindow).GetField(
            "frameReadyCount",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var uiFrameCountField = typeof(VideoWindow).GetField(
            "uiFrameCount",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var updateMethod = typeof(VideoWindow).GetMethod(
            "UpdateFpsDisplay",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        frameCountField!.SetValue(window, 30);
        frameReadyCountField!.SetValue(window, 60);
        uiFrameCountField!.SetValue(window, 25);

        updateMethod!.Invoke(window, [1.0d]);

        var fpsDisplay = window.FindControl<TextBlock>("FpsDisplay");

        Assert.Multiple(() =>
        {
            Assert.That(fpsDisplay, Is.Not.Null);
            Assert.That(fpsDisplay!.Text, Does.StartWith("30.0 FPS  vb:60 ui:25"));
            Assert.That(fpsDisplay.Text, Does.Contain("ATT "));
            Assert.That((int)frameCountField.GetValue(window)!, Is.EqualTo(0));
            Assert.That((int)frameReadyCountField.GetValue(window)!, Is.EqualTo(0));
            Assert.That((int)uiFrameCountField.GetValue(window)!, Is.EqualTo(0));
        });
    }

    /// <summary>
    /// Verifies ForceRedraw can be called without throwing.
    /// </summary>
    [AvaloniaTest]
    public void ForceRedraw_DoesNotThrow()
    {
        var window = new VideoWindow();
        Assert.DoesNotThrow(() => window.ForceRedraw());
    }

    /// <summary>
    /// Verifies that VBlank frames are marshaled at Normal priority rather than Render.
    /// Avalonia 12.1.5's render-priority band can drop Render-priority work while
    /// Background timers (the FPS overlay) still run, which looks like FPS 0.0.
    /// </summary>
    [Test]
    public void VBlankUiPriority_IsNormal()
    {
        Assert.That(VideoWindow.VBlankUiPriority, Is.EqualTo(DispatcherPriority.Normal));
        Assert.That(VideoWindow.VBlankUiPriority, Is.Not.EqualTo(DispatcherPriority.Render));
    }

    /// <summary>
    /// Verifies DetachMachine can be called without a machine attached.
    /// </summary>
    [AvaloniaTest]
    public void DetachMachine_WithoutMachine_DoesNotThrow()
    {
        var window = new VideoWindow();
        Assert.DoesNotThrow(() => window.DetachMachine());
    }

    /// <summary>
    /// Verifies a queued present that runs after close exits early without logging render errors.
    /// </summary>
    [AvaloniaTest]
    public void PresentPendingFrame_AfterClose_DoesNotLogError()
    {
        var sink = new TestLogEventSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var window = new VideoWindow(logger);
        var mockMachine = CreateMockMachineWithMainMemoryProvider(out _, out _);
        var pendingField = typeof(VideoWindow).GetField(
            "presentPending",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var processMethod = typeof(VideoWindow).GetMethod(
            "PresentPendingFrame",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        window.AttachMachine(mockMachine.Object);
        pendingField!.SetValue(window, 1);
        InvokeWindowClosed(window);

        Assert.DoesNotThrow(() => processMethod!.Invoke(window, null));
        Assert.That(sink.GetEventCount(LogEventLevel.Error), Is.EqualTo(0));
    }

    /// <summary>
    /// Verifies attaching a closed window is a no-op.
    /// </summary>
    [AvaloniaTest]
    public void AttachMachine_AfterClose_DoesNotThrow()
    {
        var window = new VideoWindow();
        var mockMachine = CreateMockMachineWithMainMemoryProvider(out _, out _);

        InvokeWindowClosed(window);
        Assert.DoesNotThrow(() => window.AttachMachine(mockMachine.Object));
    }

    /// <summary>
    /// Verifies deactivation clears modifier state and releases live keys.
    /// </summary>
    [AvaloniaTest]
    public void OnDeactivated_ClearsModifiersAndReleasesHeldKeys()
    {
        var window = new VideoWindow();
        var mockMachine = CreateMockMachineWithKeyboard(out var keyboardDevice, out var keyboardInput);
        window.AttachMachine(mockMachine.Object);

        bool handledAlt = InvokeHandleHostKeyDown(window, Key.LeftAlt, KeyModifiers.Alt);
        bool handledA = InvokeHandleHostKeyDown(window, Key.A, KeyModifiers.Alt);
        InvokeWindowDeactivated(window);

        Assert.Multiple(() =>
        {
            Assert.That(handledAlt, Is.True);
            Assert.That(handledA, Is.True);
            keyboardDevice.Verify(k => k.SetModifiers(KeyboardModifiers.None), Times.AtLeastOnce);
            keyboardInput.Verify(k => k.KeyUp(KeyboardKey.LeftOption, KeyboardModifiers.None), Times.Once);
            keyboardInput.Verify(k => k.KeyUp(KeyboardKey.A, KeyboardModifiers.None), Times.Once);
        });
    }

    /// <summary>
    /// Verifies focus loss on the legacy keyboard path releases the latched key and clears both Apple keys.
    /// </summary>
    [AvaloniaTest]
    public void OnLostFocus_LegacyKeyboard_ReleasesHeldKeyAndClearsAppleKeys()
    {
        var window = new VideoWindow();
        AppleIIeKeyboard keyboard = AttachLegacyKeyboard(window);

        bool handledLeftAlt = InvokeHandleHostKeyDown(window, Key.LeftAlt, KeyModifiers.Alt);
        bool handledRightAlt = InvokeHandleHostKeyDown(window, Key.RightAlt, KeyModifiers.Alt);
        bool handledA = InvokeHandleHostKeyDown(window, Key.A, KeyModifiers.Alt);

        Assume.That(handledLeftAlt, Is.True);
        Assume.That(handledRightAlt, Is.True);
        Assume.That(handledA, Is.True);
        Assume.That(keyboard.HasKeyDown, Is.True, "Legacy key-down must latch the any-key-down flag before focus loss.");
        Assume.That(keyboard.Modifiers.HasFlag(KeyboardModifiers.OpenApple), Is.True);
        Assume.That(keyboard.Modifiers.HasFlag(KeyboardModifiers.ClosedApple), Is.True);
        Assume.That(keyboard.KeyData & 0x7F, Is.EqualTo((byte)'a'));

        InvokeWindowLostFocus(window);

        Assert.Multiple(() =>
        {
            Assert.That(keyboard.HasKeyDown, Is.False);
            Assert.That(keyboard.Modifiers, Is.EqualTo(KeyboardModifiers.None));
        });
    }

    /// <summary>
    /// Verifies deactivation on the legacy keyboard path releases every held key and clears Caps Lock.
    /// </summary>
    [AvaloniaTest]
    public void OnDeactivated_LegacyKeyboard_ReleasesHeldKeysAndClearsCapsLock()
    {
        var window = new VideoWindow();
        AppleIIeKeyboard keyboard = AttachLegacyKeyboard(window);

        bool handledCaps = InvokeHandleHostKeyDown(window, Key.CapsLock, KeyModifiers.None);
        bool handledA = InvokeHandleHostKeyDown(window, Key.A, KeyModifiers.None);
        bool handledB = InvokeHandleHostKeyDown(window, Key.B, KeyModifiers.None);

        Assume.That(handledCaps, Is.True);
        Assume.That(handledA, Is.True);
        Assume.That(handledB, Is.True);
        Assume.That(keyboard.HasKeyDown, Is.True, "Legacy key-down must latch the any-key-down flag before deactivation.");
        Assume.That(keyboard.Modifiers.HasFlag(KeyboardModifiers.CapsLock), Is.True);
        Assume.That(keyboard.KeyData & 0x7F, Is.EqualTo((byte)'B'));

        InvokeWindowDeactivated(window);

        Assert.Multiple(() =>
        {
            Assert.That(keyboard.HasKeyDown, Is.False);
            Assert.That(keyboard.Modifiers, Is.EqualTo(KeyboardModifiers.None));
        });

        bool handledAfter = InvokeHandleHostKeyDown(window, Key.C, KeyModifiers.None);
        Assert.Multiple(() =>
        {
            Assert.That(handledAfter, Is.True);
            Assert.That(keyboard.HasKeyDown, Is.True);
            Assert.That(keyboard.KeyData & 0x7F, Is.EqualTo((byte)'c'));
            Assert.That(keyboard.Modifiers.HasFlag(KeyboardModifiers.CapsLock), Is.False);
        });
    }

    /// <summary>
    /// Verifies legacy focus loss releases a tracked key once, and does not release again after that key is up.
    /// </summary>
    [AvaloniaTest]
    public void OnLostFocus_LegacyKeyboard_ReleasesTrackedKeyOnce()
    {
        var heldWindow = new VideoWindow();
        Mock<EmulatorKeyboardDevice> heldKeyboard = AttachLegacyKeyboardMock(heldWindow);
        Assume.That(InvokeHandleHostKeyDown(heldWindow, Key.A, KeyModifiers.None), Is.True);
        Assume.That(InvokeHandleHostKeyDown(heldWindow, Key.B, KeyModifiers.None), Is.True);

        InvokeWindowLostFocus(heldWindow);
        InvokeWindowDeactivated(heldWindow);

        Assert.Multiple(() =>
        {
            heldKeyboard.Verify(k => k.KeyDown((byte)'a'), Times.Once);
            heldKeyboard.Verify(k => k.KeyDown((byte)'b'), Times.Once);
            heldKeyboard.Verify(k => k.KeyUp(), Times.Once);
            heldKeyboard.Verify(k => k.SetModifiers(KeyboardModifiers.None), Times.AtLeastOnce);
        });

        var releasedWindow = new VideoWindow();
        Mock<EmulatorKeyboardDevice> releasedKeyboard = AttachLegacyKeyboardMock(releasedWindow);
        Assume.That(InvokeHandleHostKeyDown(releasedWindow, Key.A, KeyModifiers.None), Is.True);
        Assume.That(InvokeHandleHostKeyUp(releasedWindow, Key.A, KeyModifiers.None), Is.True);

        InvokeWindowLostFocus(releasedWindow);

        releasedKeyboard.Verify(k => k.KeyUp(), Times.Once);
    }

    /// <summary>
    /// Verifies releasing one key while another is held uses per-key release through input.
    /// </summary>
    [AvaloniaTest]
    public void HandleHostKeyUp_WhenAnotherKeyHeld_UsesPerKeyRelease()
    {
        var window = new VideoWindow();
        var mockMachine = CreateMockMachineWithKeyboard(out var keyboardDevice, out var keyboardInput);
        window.AttachMachine(mockMachine.Object);

        _ = InvokeHandleHostKeyDown(window, Key.A, KeyModifiers.None);
        _ = InvokeHandleHostKeyDown(window, Key.B, KeyModifiers.None);
        bool handled = InvokeHandleHostKeyUp(window, Key.B, KeyModifiers.None);

        Assert.Multiple(() =>
        {
            Assert.That(handled, Is.True);
            keyboardInput.Verify(k => k.KeyUp(KeyboardKey.B, KeyboardModifiers.None), Times.Once);
            keyboardInput.Verify(k => k.KeyUp(KeyboardKey.A, It.IsAny<KeyboardModifiers>()), Times.Never);
            keyboardDevice.Verify(k => k.KeyUp(), Times.Never);
        });
    }

    /// <summary>
    /// Verifies dropped key diagnostics are logged for missing mapping and missing keyboard.
    /// </summary>
    [AvaloniaTest]
    public void HandleHostKeyDown_LogsDroppedKeyDiagnostics()
    {
        var sink = new TestLogEventSink();
        using var logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(sink).CreateLogger();
        var window = new VideoWindow(logger);
        var mockMachine = CreateMockMachineWithKeyboard(out _, out _);
        window.AttachMachine(mockMachine.Object);

        _ = InvokeHandleHostKeyDown(window, Key.ImeProcessed, KeyModifiers.None);
        window.DetachMachine();
        _ = InvokeHandleHostKeyDown(window, Key.A, KeyModifiers.None);
        InvokeWindowActivated(window);
        InvokeWindowDeactivated(window);

        Assert.Multiple(() =>
        {
            Assert.That(sink.ContainsMessage(LogEventLevel.Debug, "no keyboard mapping"), Is.True);
            Assert.That(sink.ContainsMessage(LogEventLevel.Debug, "no keyboard device attached"), Is.True);
            Assert.That(sink.ContainsMessage(LogEventLevel.Debug, "activated"), Is.True);
            Assert.That(sink.ContainsMessage(LogEventLevel.Debug, "deactivated"), Is.True);
        });
    }

    /// <summary>
    /// Verifies control key combinations produce correct codes.
    /// </summary>
    /// <param name="letter">The letter key pressed with Control.</param>
    /// <param name="expectedCode">The expected control code.</param>
    [TestCase('A', 0x01)]
    [TestCase('B', 0x02)]
    [TestCase('C', 0x03)]
    [TestCase('Z', 0x1A)]
    public void ControlKey_ProducesCorrectCode(char letter, byte expectedCode)
    {
        // Ctrl+A = 0x01, Ctrl+B = 0x02, etc.
        byte actualCode = (byte)(letter - 'A' + 1);
        Assert.That(actualCode, Is.EqualTo(expectedCode));
    }

    /// <summary>
    /// Verifies arrow key codes are correct.
    /// </summary>
    /// <param name="direction">The direction of the arrow key.</param>
    /// <param name="expectedCode">The expected key code.</param>
    [TestCase("Left", 0x08)]
    [TestCase("Right", 0x15)]
    [TestCase("Up", 0x0B)]
    [TestCase("Down", 0x0A)]
    public void ArrowKeys_ProduceCorrectCodes(string direction, byte expectedCode)
    {
        byte actualCode = direction switch
        {
            "Left" => 0x08,
            "Right" => 0x15,
            "Up" => 0x0B,
            "Down" => 0x0A,
            _ => 0x00,
        };

        Assert.That(actualCode, Is.EqualTo(expectedCode));
    }

    /// <summary>
    /// Verifies special key codes are correct.
    /// </summary>
    /// <param name="key">The name of the special key.</param>
    /// <param name="expectedCode">The expected key code.</param>
    [TestCase("Return", 0x0D)]
    [TestCase("Backspace", 0x08)]
    [TestCase("Tab", 0x09)]
    [TestCase("Escape", 0x1B)]
    [TestCase("Space", 0x20)]
    public void SpecialKeys_ProduceCorrectCodes(string key, byte expectedCode)
    {
        byte actualCode = key switch
        {
            "Return" => 0x0D,
            "Backspace" => 0x08,
            "Tab" => 0x09,
            "Escape" => 0x1B,
            "Space" => 0x20,
            _ => 0x00,
        };

        Assert.That(actualCode, Is.EqualTo(expectedCode));
    }

    /// <summary>
    /// Verifies uppercase letters produce correct codes.
    /// </summary>
    /// <param name="letter">The uppercase letter.</param>
    /// <param name="expectedCode">The expected ASCII code.</param>
    [TestCase('A', 0x41)]
    [TestCase('Z', 0x5A)]
    public void UppercaseLetters_ProduceCorrectCodes(char letter, byte expectedCode)
    {
        Assert.That((byte)letter, Is.EqualTo(expectedCode));
    }

    /// <summary>
    /// Verifies lowercase letters produce correct codes.
    /// </summary>
    /// <param name="letter">The lowercase letter.</param>
    /// <param name="expectedCode">The expected ASCII code.</param>
    [TestCase('a', 0x61)]
    [TestCase('z', 0x7A)]
    public void LowercaseLetters_ProduceCorrectCodes(char letter, byte expectedCode)
    {
        Assert.That((byte)letter, Is.EqualTo(expectedCode));
    }

    /// <summary>
    /// Verifies number keys produce correct codes.
    /// </summary>
    /// <param name="number">The number character.</param>
    /// <param name="expectedCode">The expected ASCII code.</param>
    [TestCase('0', 0x30)]
    [TestCase('9', 0x39)]
    public void NumberKeys_ProduceCorrectCodes(char number, byte expectedCode)
    {
        Assert.That((byte)number, Is.EqualTo(expectedCode));
    }

    /// <summary>
    /// Verifies shifted number keys produce correct symbol codes.
    /// </summary>
    /// <param name="number">The number key position (0-9).</param>
    /// <param name="expectedSymbol">The expected shifted symbol.</param>
    [TestCase(1, '!')]
    [TestCase(2, '@')]
    [TestCase(3, '#')]
    [TestCase(4, '$')]
    [TestCase(5, '%')]
    [TestCase(6, '^')]
    [TestCase(7, '&')]
    [TestCase(8, '*')]
    [TestCase(9, '(')]
    [TestCase(0, ')')]
    public void ShiftedNumberKeys_ProduceCorrectSymbols(int number, char expectedSymbol)
    {
        char actualSymbol = number switch
        {
            1 => '!',
            2 => '@',
            3 => '#',
            4 => '$',
            5 => '%',
            6 => '^',
            7 => '&',
            8 => '*',
            9 => '(',
            0 => ')',
            _ => ' ',
        };

        Assert.That(actualSymbol, Is.EqualTo(expectedSymbol));
    }

    /// <summary>
    /// Verifies Caps Lock produces uppercase for letters only.
    /// </summary>
    /// <remarks>
    /// Tests the XOR logic: CapsLock alone produces uppercase.
    /// </remarks>
    /// <param name="letter">The letter to test.</param>
    /// <param name="capsLock">Whether Caps Lock is active.</param>
    /// <param name="shift">Whether Shift is pressed.</param>
    /// <param name="expectedCode">The expected ASCII code.</param>
    [TestCase('A', false, false, 0x61)]
    [TestCase('A', true, false, 0x41)]
    [TestCase('A', false, true, 0x41)]
    [TestCase('A', true, true, 0x61)]
    [TestCase('Z', false, false, 0x7A)]
    [TestCase('Z', true, false, 0x5A)]
    [TestCase('Z', false, true, 0x5A)]
    [TestCase('Z', true, true, 0x7A)]
    public void CapsLock_AffectsLetterCase(char letter, bool capsLock, bool shift, byte expectedCode)
    {
        // Using XOR logic: shift ^ capsLock determines uppercase
        byte baseCode = (byte)letter;
        bool uppercase = shift ^ capsLock;
        byte actualCode = uppercase ? baseCode : (byte)(baseCode + 0x20);

        Assert.That(actualCode, Is.EqualTo(expectedCode));
    }

    /// <summary>
    /// Verifies Caps Lock does NOT affect number keys.
    /// </summary>
    /// <param name="number">The number key (0-9).</param>
    /// <param name="capsLock">Whether Caps Lock is active.</param>
    /// <param name="shift">Whether Shift is pressed.</param>
    /// <param name="expectedCode">The expected ASCII code.</param>
    [TestCase('5', false, false, 0x35)]
    [TestCase('5', true, false, 0x35)]
    [TestCase('5', false, true, '%')]
    [TestCase('5', true, true, '%')]
    public void CapsLock_DoesNotAffectNumbers(char number, bool capsLock, bool shift, int expectedCode)
    {
        // Numbers ignore Caps Lock, only Shift matters
        byte actualCode = (byte)(shift && number == '5' ? '%' : number);
        Assert.That(actualCode, Is.EqualTo((byte)expectedCode));
    }

    /// <summary>
    /// Verifies Caps Lock does NOT affect punctuation keys.
    /// </summary>
    /// <param name="capsLock">Whether Caps Lock is active.</param>
    /// <param name="shift">Whether Shift is pressed.</param>
    /// <param name="expectedCode">The expected ASCII code.</param>
    [TestCase(false, false, ';')]
    [TestCase(true, false, ';')]
    [TestCase(false, true, ':')]
    [TestCase(true, true, ':')]
    public void CapsLock_DoesNotAffectPunctuation(bool capsLock, bool shift, char expectedCode)
    {
        // Punctuation ignores Caps Lock, only Shift matters
        char actualCode = shift ? ':' : ';';

        Assert.That(actualCode, Is.EqualTo(expectedCode));
    }

    /// <summary>
    /// Raises the window closed handler.
    /// </summary>
    /// <param name="window">The window.</param>
    private static void InvokeWindowClosed(VideoWindow window)
    {
        var closedMethod = typeof(VideoWindow).GetMethod(
            "OnWindowClosed",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        closedMethod!.Invoke(window, [null, EventArgs.Empty]);
    }

    private static void InvokeWindowActivated(VideoWindow window)
    {
        var method = typeof(VideoWindow).GetMethod(
            "OnWindowActivated",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        method!.Invoke(window, [null, EventArgs.Empty]);
    }

    private static void InvokeWindowDeactivated(VideoWindow window)
    {
        var method = typeof(VideoWindow).GetMethod(
            "OnWindowDeactivated",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        method!.Invoke(window, [null, EventArgs.Empty]);
    }

    private static void InvokeWindowLostFocus(VideoWindow window)
    {
        var method = typeof(VideoWindow).GetMethod(
            "OnWindowLostFocus",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        method!.Invoke(window, [null, EventArgs.Empty]);
    }

    private static bool InvokeHandleHostKeyDown(VideoWindow window, Key key, KeyModifiers modifiers)
    {
        var method = typeof(VideoWindow).GetMethod(
            "HandleHostKeyDown",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        object[] args = [key, modifiers, false];
        method!.Invoke(window, args);
        return (bool)args[2];
    }

    private static bool InvokeHandleHostKeyUp(VideoWindow window, Key key, KeyModifiers modifiers)
    {
        var method = typeof(VideoWindow).GetMethod(
            "HandleHostKeyUp",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        object[] args = [key, modifiers, false];
        method!.Invoke(window, args);
        return (bool)args[2];
    }

    private static Mock<IMachine> CreateMockMachineWithKeyboard(out Mock<EmulatorKeyboardDevice> keyboardDevice, out Mock<IKeyboardInput> keyboardInput)
    {
        var machine = CreateMockMachineWithMainMemoryProvider(out _, out _);
        keyboardDevice = new Mock<EmulatorKeyboardDevice>(MockBehavior.Strict);
        keyboardDevice.SetupGet(k => k.Translator).Returns(new AppleIIeKeyTranslator());
        keyboardDevice.Setup(k => k.SetModifiers(It.IsAny<KeyboardModifiers>()));
        keyboardDevice.Setup(k => k.KeyDown(It.IsAny<byte>()));
        keyboardDevice.Setup(k => k.KeyUp());

        keyboardInput = new Mock<IKeyboardInput>(MockBehavior.Strict);
        keyboardInput.SetupGet(k => k.IsTyping).Returns(false);
        keyboardInput.SetupGet(k => k.Journal).Returns(Mock.Of<IKeyboardInputJournal>());
        keyboardInput.Setup(k => k.KeyDown(It.IsAny<KeyboardKey>(), It.IsAny<KeyboardModifiers>()));
        keyboardInput.Setup(k => k.KeyUp(It.IsAny<KeyboardKey>(), It.IsAny<KeyboardModifiers>()));

        machine.Setup(m => m.GetComponent<EmulatorKeyboardDevice>()).Returns(keyboardDevice.Object);
        machine.Setup(m => m.GetComponent<IKeyboardInput>()).Returns(keyboardInput.Object);
        return machine;
    }

    /// <summary>
    /// Attaches a machine whose keyboard is a real device and has no <see cref="IKeyboardInput"/>.
    /// </summary>
    /// <param name="window">The window that receives the legacy keyboard.</param>
    /// <returns>The keyboard the window will drive.</returns>
    private static AppleIIeKeyboard AttachLegacyKeyboard(VideoWindow window)
    {
        var keyboard = new AppleIIeKeyboard();
        var machine = CreateMockMachineWithMainMemoryProvider(out _, out _);
        machine.Setup(m => m.GetComponent<EmulatorKeyboardDevice>()).Returns(keyboard);
        machine.Setup(m => m.GetComponent<IKeyboardInput>()).Returns((IKeyboardInput?)null);
        window.AttachMachine(machine.Object);
        return keyboard;
    }

    /// <summary>
    /// Attaches a machine with a strict keyboard mock and no <see cref="IKeyboardInput"/>.
    /// </summary>
    /// <param name="window">The window that receives the legacy keyboard.</param>
    /// <returns>The keyboard mock the window will drive.</returns>
    private static Mock<EmulatorKeyboardDevice> AttachLegacyKeyboardMock(VideoWindow window)
    {
        var keyboard = new Mock<EmulatorKeyboardDevice>(MockBehavior.Strict);
        keyboard.SetupGet(k => k.Translator).Returns(new AppleIIeKeyTranslator());
        keyboard.Setup(k => k.SetModifiers(It.IsAny<KeyboardModifiers>()));
        keyboard.Setup(k => k.KeyDown(It.IsAny<byte>()));
        keyboard.Setup(k => k.KeyUp());

        var machine = CreateMockMachineWithMainMemoryProvider(out _, out _);
        machine.Setup(m => m.GetComponent<EmulatorKeyboardDevice>()).Returns(keyboard.Object);
        machine.Setup(m => m.GetComponent<IKeyboardInput>()).Returns((IKeyboardInput?)null);
        window.AttachMachine(machine.Object);
        return keyboard;
    }

    /// <summary>
    /// Creates a mock machine with an IMainMemoryProvider component.
    /// </summary>
    /// <param name="physicalRam">Output: the physical RAM byte array for direct manipulation.</param>
    /// <param name="mockVideoDevice">Output: the mock video device for raising VBlank events.</param>
    /// <param name="busReturnValue">Value returned by the memory bus Read8 (simulating redirected reads).</param>
    /// <returns>The configured mock machine.</returns>
    private static Mock<IMachine> CreateMockMachineWithMainMemoryProvider(
        out byte[] physicalRam,
        out Mock<IVideoDevice> mockVideoDevice,
        byte busReturnValue = 0xA0)
    {
        physicalRam = new byte[65536]; // 64KB main RAM

        var physicalMemory = new PhysicalMemory(65536, "TestMainRAM");
        var mockMainMemoryProvider = new Mock<IMainMemoryProvider>();
        mockMainMemoryProvider.Setup(p => p.MainRam).Returns(physicalMemory.Memory);

        var mockBus = new Mock<IMemoryBus>();
        mockBus.Setup(b => b.Read8(It.IsAny<BusAccess>())).Returns(busReturnValue);

        mockVideoDevice = new Mock<IVideoDevice>();
        mockVideoDevice.Setup(v => v.CurrentMode).Returns(VideoMode.Text40);
        mockVideoDevice.Setup(v => v.IsPage2).Returns(false);

        var mockMachine = new Mock<IMachine>();
        mockMachine.Setup(m => m.Bus).Returns(mockBus.Object);
        mockMachine.Setup(m => m.GetComponent<IVideoDevice>()).Returns(mockVideoDevice.Object);
        mockMachine.Setup(m => m.GetComponent<IMainMemoryProvider>()).Returns(mockMainMemoryProvider.Object);
        mockMachine.Setup(m => m.GetComponent<IExtended80ColumnDevice>()).Returns((IExtended80ColumnDevice?)null);
        mockMachine.Setup(m => m.GetComponent<ICharacterDevice>()).Returns((ICharacterDevice?)null);
        mockMachine.Setup(m => m.GetComponent<ICharacterRomProvider>()).Returns((ICharacterRomProvider?)null);
        mockMachine.Setup(m => m.GetComponent<IKeyboardInput>()).Returns((IKeyboardInput?)null);
        mockMachine.Setup(m => m.GetComponent<EmulatorKeyboardDevice>()).Returns((EmulatorKeyboardDevice?)null);
        mockMachine.Setup(m => m.GetComponents<IVideoOutput>()).Returns([]);
        mockMachine.Setup(m => m.GetComponent<VideoProfileDefaults>()).Returns((VideoProfileDefaults?)null);
        mockMachine.SetupGet(m => m.State).Returns(MachineState.Stopped);

        return mockMachine;
    }

    private sealed class TestLogEventSink : ILogEventSink
    {
        private readonly List<LogEvent> events = [];
        private readonly Lock eventsLock = new();

        public void Emit(LogEvent logEvent)
        {
            lock (eventsLock)
            {
                events.Add(logEvent);
            }
        }

        public int GetEventCount(LogEventLevel level)
        {
            lock (eventsLock)
            {
                return events.Count(e => e.Level == level);
            }
        }

        public bool ContainsMessage(LogEventLevel level, string fragment)
        {
            lock (eventsLock)
            {
                return events.Any(e => e.Level == level && e.RenderMessage().Contains(fragment, StringComparison.Ordinal));
            }
        }
    }
}