// <copyright file="KeyboardMachineTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Tests;

using System.Text;
using System.Text.Json;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Signaling;
using BadMango.Emulator.Debug.Infrastructure;
using BadMango.Emulator.Devices;
using BadMango.Emulator.Devices.Interfaces;
using BadMango.Emulator.Systems;

/// <summary>
/// End-to-end keyboard tests on a real Apple IIe Enhanced machine (<c>pocket2e-a2-enh</c> profile).
/// </summary>
/// <remarks>
/// Input tests run a 6502 polling loop in RAM that waits for <c>$C000</c> bit 7, clears the strobe
/// through <c>$C010</c>, and stores each character to a RAM buffer, the way firmware reads the
/// keyboard. The tests drive input only through <see cref="IKeyboardInput"/>. They never call
/// <c>KeyDown(byte)</c> or poke <c>$C000</c>.
/// </remarks>
[TestFixture]
public sealed class KeyboardMachineTests
{
    private const string ProfileName = "pocket2e-a2-enh";
    private const ushort KeyboardDataAddress = 0xC000;
    private const ushort KeyboardStrobeAddress = 0xC010;
    private const ushort PollLoopAddress = 0x6000;
    private const ushort IdleLoopAddress = 0x6080;
    private const ushort BufferCountAddress = 0x60FF;
    private const ushort BufferAddress = 0x6100;

    /// <summary>
    /// Emulated cycles per millisecond at about 1.02 MHz.
    /// </summary>
    private const ulong CyclesPerMillisecond = 1020;

    /// <summary>
    /// How long a host key is held in the host-key tests (20 ms).
    /// </summary>
    private const ulong HoldCycles = 20 * CyclesPerMillisecond;

    /// <summary>
    /// The gap after releasing a host key in the host-key tests (10 ms).
    /// </summary>
    private const ulong GapCycles = 10 * CyclesPerMillisecond;

    /// <summary>
    /// Vertical blanks before the first auto-repeat. Midpoint of the 32–48 scan range.
    /// </summary>
    private const int AutoRepeatDelayVBlanks = 40;

    /// <summary>
    /// Vertical blanks between auto-repeat strobes.
    /// </summary>
    private const int AutoRepeatIntervalVBlanks = 4;

    /// <summary>
    /// The Apple ROM images the <c>pocket2e-a2-enh</c> profile loads. They are not
    /// redistributable, so they are not in the repository; supply them under <c>roms/</c>.
    /// </summary>
    private static readonly string[] RequiredRomFiles =
    [
        "a2-enh-system.rom",
        "a2-enh-monitor.rom",
        "a2-enh-expansion.rom",
        "a2-diskii-p6.rom",
    ];

    private static string RepositoryRoot { get; } = LocateRepositoryRoot();

    /// <summary>
    /// Verifies keyboard data/strobe behavior through real soft-switch reads and writes.
    /// </summary>
    [Test]
    public void KeyboardSoftSwitches_KeyDownAndStrobeClear_BehaveOnMachineBus()
    {
        var machine = CreateMachine();
        IKeyboardInput input = RequireInput(machine);

        input.KeyDown(KeyboardKey.A, KeyboardModifiers.Shift);
        machine.Scheduler.DispatchDue();
        byte keyData = machine.Cpu.Read8(KeyboardDataAddress);
        byte keyDownBeforeRelease = machine.Cpu.Read8(KeyboardStrobeAddress);
        byte keyDataAfterReadClear = machine.Cpu.Read8(KeyboardDataAddress);

        input.KeyUp(KeyboardKey.A, KeyboardModifiers.None);
        machine.Scheduler.DispatchDue();
        byte keyDownAfterRelease = machine.Cpu.Read8(KeyboardStrobeAddress);

        input.KeyDown(KeyboardKey.B, KeyboardModifiers.Shift);
        machine.Scheduler.DispatchDue();
        machine.Cpu.Write8(KeyboardStrobeAddress, 0x00);
        byte keyDataAfterWriteClear = machine.Cpu.Read8(KeyboardDataAddress);

        Assert.Multiple(() =>
        {
            Assert.That(keyData, Is.EqualTo((byte)('A' | 0x80)));
            Assert.That(keyDownBeforeRelease, Is.EqualTo((byte)('A' | 0x80)), "$C010 is AKD plus the latched ASCII");
            Assert.That(keyDataAfterReadClear, Is.EqualTo((byte)'A'));
            Assert.That(keyDownAfterRelease, Is.EqualTo((byte)'A'), "Releasing the key clears AKD and leaves the ASCII");
            Assert.That(keyDataAfterWriteClear, Is.EqualTo((byte)'B'));
        });
    }

    /// <summary>
    /// Verifies that debugger reads of <c>$C010</c> do not clear the keyboard strobe.
    /// </summary>
    [Test]
    public void KeyboardSoftSwitches_DebugReadC010_DoesNotClearStrobe()
    {
        var machine = CreateMachine();
        IKeyboardInput input = RequireInput(machine);

        input.KeyDown(KeyboardKey.A, KeyboardModifiers.Shift);
        machine.Scheduler.DispatchDue();
        byte keyDataBeforeDebugRead = machine.Cpu.Read8(KeyboardDataAddress);
        byte keyDownDebugRead = DebugPeek(machine.Bus, KeyboardStrobeAddress);
        byte keyDataAfterDebugRead = machine.Cpu.Read8(KeyboardDataAddress);
        byte keyDownNormalRead = machine.Cpu.Read8(KeyboardStrobeAddress);
        byte keyDataAfterNormalRead = machine.Cpu.Read8(KeyboardDataAddress);

        Assert.Multiple(() =>
        {
            Assert.That(keyDataBeforeDebugRead, Is.EqualTo((byte)('A' | 0x80)));
            Assert.That(keyDownDebugRead, Is.EqualTo((byte)('A' | 0x80)));
            Assert.That(keyDataAfterDebugRead, Is.EqualTo((byte)('A' | 0x80)));
            Assert.That(keyDownNormalRead, Is.EqualTo((byte)('A' | 0x80)));
            Assert.That(keyDataAfterNormalRead, Is.EqualTo((byte)'A'));
        });
    }

    /// <summary>
    /// Verifies that <see cref="IKeyboardInput.TypeText"/> delivers <c>Hello, World!</c> to a
    /// polling loop in order, with nothing dropped or doubled, and that every key is released
    /// (<see cref="IKeyboardDevice.HasKeyDown"/> observably false) before the next one goes down.
    /// </summary>
    [Test]
    public void TypeText_HelloWorld_PollingLoopReceivesEveryCharacterWithKeyUpBetween()
    {
        const string Text = "Hello, World!";
        var machine = CreateMachine();
        var keyboard = machine.GetComponent<AppleIIeKeyboard>()!;
        InstallPollingLoop(machine);

        RequireInput(machine).TypeText(Text);

        int keyPresses = 0;
        int releasesSeenBetweenPresses = 0;
        bool wasDown = false;
        ulong end = machine.Now.Value + 4_000_000;
        while ((BufferCount(machine) < Text.Length || keyboard.HasKeyDown) && machine.Now.Value < end)
        {
            machine.Cpu.Step();
            bool isDown = keyboard.HasKeyDown;
            if (isDown && !wasDown)
            {
                keyPresses++;
            }
            else if (!isDown && wasDown)
            {
                releasesSeenBetweenPresses++;
            }

            wasDown = isDown;
        }

        StepFor(machine, 100_000);

        Assert.Multiple(() =>
        {
            Assert.That(ReadBuffer(machine), Is.EqualTo(Text));
            Assert.That(keyPresses, Is.EqualTo(Text.Length), "Each character must be its own key press; HasKeyDown must go false between characters");
            Assert.That(releasesSeenBetweenPresses, Is.EqualTo(Text.Length), "Each typed key must be released");
            Assert.That(keyboard.HasKeyDown, Is.False, "No key should remain down after typing");
            Assert.That(keyboard.KeyData & 0x80, Is.Zero, "No pending strobe should remain after typing");
        });
    }

    /// <summary>
    /// Verifies that typing waits for software to consume a key instead of overwriting it, and that
    /// the queued keys arrive once a program starts reading the keyboard.
    /// </summary>
    [Test]
    public void TypeText_ProgramNotReadingYet_KeepsTypeAheadUntilItReads()
    {
        var machine = CreateMachine();
        var keyboard = machine.GetComponent<AppleIIeKeyboard>()!;
        InstallPollingLoop(machine);
        InstallIdleLoop(machine);

        RequireInput(machine).TypeText("AB", new TypeTextOptions { HoldMs = 2 });
        StepFor(machine, 100_000);
        byte latchedWhileIdle = keyboard.KeyData;

        machine.Cpu.SetPC(PollLoopAddress);
        bool received = StepUntil(machine, () => BufferCount(machine) == 2, maxCycles: 200_000);

        Assert.Multiple(() =>
        {
            Assert.That(latchedWhileIdle, Is.EqualTo((byte)('A' | 0x80)), "The first key stays latched until software reads it");
            Assert.That(received, Is.True, "The second key must arrive after the program reads the first");
            Assert.That(ReadBuffer(machine), Is.EqualTo("AB"));
        });
    }

    /// <summary>
    /// Verifies the host-key path: Shift+H, I, Shift+1 through the keyboard's translator give
    /// <c>Hi!</c> in the polling loop's buffer.
    /// </summary>
    [Test]
    public void KeyboardKeys_ShiftH_I_Shift1_TypesHiBang()
    {
        var machine = CreateMachine();
        InstallPollingLoop(machine);

        PressKeyboardKey(machine, KeyboardKey.H, KeyboardModifiers.Shift);
        PressKeyboardKey(machine, KeyboardKey.I, KeyboardModifiers.None);
        PressKeyboardKey(machine, KeyboardKey.D1, KeyboardModifiers.Shift);

        Assert.That(ReadBuffer(machine), Is.EqualTo("Hi!"));
    }

    /// <summary>
    /// Verifies that a rapid live burst queued before the guest runs is delivered in order
    /// once the polling loop reads <c>$C000</c> and clears the strobe through <c>$C010</c>.
    /// </summary>
    [Test]
    public void KeyboardKeys_RapidLiveBurst_PollingLoopReceivesEveryKeyInOrder()
    {
        (IMachine machine, _) = CreateAutoRepeatMachine(autoRepeat: false);
        InstallPollingLoop(machine);
        IKeyboardInput input = RequireInput(machine);

        input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
        input.KeyUp(KeyboardKey.A, KeyboardModifiers.None);
        input.KeyDown(KeyboardKey.B, KeyboardModifiers.None);
        input.KeyUp(KeyboardKey.B, KeyboardModifiers.None);
        input.KeyDown(KeyboardKey.C, KeyboardModifiers.None);
        input.KeyUp(KeyboardKey.C, KeyboardModifiers.None);
        machine.Scheduler.DispatchDue();

        bool received = StepUntil(machine, () => BufferCount(machine) == 3, maxCycles: 200_000);

        Assert.Multiple(() =>
        {
            Assert.That(received, Is.True, "The polling loop must observe every live key in the burst");
            Assert.That(ReadBuffer(machine), Is.EqualTo("abc"));
        });
    }

    /// <summary>
    /// Verifies Caps Lock through the host-key path: letters are uppercase, Shift with Caps Lock
    /// gives lowercase (current PC-style rule), and digits ignore Caps Lock.
    /// </summary>
    [Test]
    public void KeyboardKeys_CapsLock_UppercasesLettersOnly()
    {
        var machine = CreateMachine();
        InstallPollingLoop(machine);

        PressKeyboardKey(machine, KeyboardKey.H, KeyboardModifiers.CapsLock);
        PressKeyboardKey(machine, KeyboardKey.I, KeyboardModifiers.CapsLock);
        PressKeyboardKey(machine, KeyboardKey.D1, KeyboardModifiers.CapsLock);
        PressKeyboardKey(machine, KeyboardKey.D1, KeyboardModifiers.CapsLock | KeyboardModifiers.Shift);
        PressKeyboardKey(machine, KeyboardKey.X, KeyboardModifiers.CapsLock | KeyboardModifiers.Shift);

        Assert.That(ReadBuffer(machine), Is.EqualTo("HI1!x"));
    }

    /// <summary>
    /// Verifies control codes through the host-key path: Ctrl+G, Ctrl+Shift+G, Ctrl+@ and Ctrl+[.
    /// </summary>
    [Test]
    public void KeyboardKeys_Control_DeliversControlCodes()
    {
        var machine = CreateMachine();
        InstallPollingLoop(machine);

        PressKeyboardKey(machine, KeyboardKey.G, KeyboardModifiers.Control);
        PressKeyboardKey(machine, KeyboardKey.G, KeyboardModifiers.Control | KeyboardModifiers.Shift);
        PressKeyboardKey(machine, KeyboardKey.D2, KeyboardModifiers.Control | KeyboardModifiers.Shift);
        PressKeyboardKey(machine, KeyboardKey.OpenBracket, KeyboardModifiers.Control);

        Assert.That(ReadBufferBytes(machine), Is.EqualTo(new byte[] { 0x07, 0x07, 0x00, 0x1B }));
    }

    /// <summary>
    /// Verifies that holding Open Apple and Closed Apple does not change the codes the polling loop
    /// receives, while both still show up on the pushbutton soft switches.
    /// </summary>
    [Test]
    public void KeyboardKeys_AppleKeysHeld_DoNotChangeCodes()
    {
        var machine = CreateMachine();
        InstallPollingLoop(machine);
        var apples = KeyboardModifiers.OpenApple | KeyboardModifiers.ClosedApple;

        PressKeyboardKey(machine, KeyboardKey.A, KeyboardModifiers.OpenApple);
        PressKeyboardKey(machine, KeyboardKey.A, KeyboardModifiers.ClosedApple | KeyboardModifiers.Shift);
        PressKeyboardKey(machine, KeyboardKey.D1, apples | KeyboardModifiers.Shift);
        IKeyboardInput input = RequireInput(machine);
        input.KeyDown(KeyboardKey.LeftOption, apples);
        machine.Scheduler.DispatchDue();
        byte pb0 = machine.Cpu.Read8(0xC061);
        byte pb1 = machine.Cpu.Read8(0xC062);

        Assert.Multiple(() =>
        {
            Assert.That(ReadBuffer(machine), Is.EqualTo("aA!"));
            Assert.That(pb0, Is.EqualTo(0x80), "Open Apple is visible at $C061");
            Assert.That(pb1, Is.EqualTo(0x80), "Closed Apple is visible at $C062");
        });
    }

    /// <summary>
    /// Verifies that <see cref="KeyboardKey.Reset"/> asserts RESET via <see cref="IKeyboardInput"/>
    /// and requires a matching key-up to release it.
    /// </summary>
    [Test]
    public void KeyboardKeys_ResetKeyWithControl_AssertsAndReleasesResetSignal()
    {
        var machine = CreateMachine();
        IKeyboardInput input = RequireInput(machine);

        input.KeyDown(KeyboardKey.Reset, KeyboardModifiers.Control);
        machine.Scheduler.DispatchDue();
        bool assertedAfterDown = machine.Signals.IsAsserted(SignalLine.Reset);

        input.KeyUp(KeyboardKey.Reset, KeyboardModifiers.Control);
        machine.Scheduler.DispatchDue();
        bool assertedAfterUp = machine.Signals.IsAsserted(SignalLine.Reset);

        Assert.Multiple(() =>
        {
            Assert.That(assertedAfterDown, Is.True);
            Assert.That(assertedAfterUp, Is.False);
        });
    }

    /// <summary>
    /// Verifies that <see cref="KeyboardKey.Reset"/> without Control does nothing when
    /// <see cref="IResetSource.RequireControlForReset"/> is enabled.
    /// </summary>
    [Test]
    public void KeyboardKeys_ResetKeyWithoutControl_DoesNotAssertOrLatch()
    {
        var machine = CreateMachine();
        IKeyboardInput input = RequireInput(machine);
        var keyboard = machine.GetComponent<IKeyboardDevice>()!;
        keyboard.RequireControlForReset = true;
        byte keyDataBefore = machine.Cpu.Read8(KeyboardDataAddress);
        byte keyDownBefore = machine.Cpu.Read8(KeyboardStrobeAddress);

        input.KeyDown(KeyboardKey.Reset, KeyboardModifiers.None);
        machine.Scheduler.DispatchDue();
        bool asserted = machine.Signals.IsAsserted(SignalLine.Reset);
        byte keyDataAfter = machine.Cpu.Read8(KeyboardDataAddress);
        byte keyDownAfter = machine.Cpu.Read8(KeyboardStrobeAddress);
        input.KeyUp(KeyboardKey.Reset, KeyboardModifiers.None);
        machine.Scheduler.DispatchDue();

        Assert.Multiple(() =>
        {
            Assert.That(asserted, Is.False);
            Assert.That(keyDataAfter, Is.EqualTo(keyDataBefore));
            Assert.That(keyDownAfter, Is.EqualTo(keyDownBefore));
        });
    }

    /// <summary>
    /// Verifies that <see cref="KeyboardKey.Reset"/> with Control asserts RESET without latching
    /// keyboard data or AKD.
    /// </summary>
    [Test]
    public void KeyboardKeys_ResetKeyWithControl_DoesNotLatchStrobeOrAkd()
    {
        var machine = CreateMachine();
        IKeyboardInput input = RequireInput(machine);
        byte keyDataBefore = machine.Cpu.Read8(KeyboardDataAddress);
        byte keyDownBefore = machine.Cpu.Read8(KeyboardStrobeAddress);

        input.KeyDown(KeyboardKey.Reset, KeyboardModifiers.Control);
        machine.Scheduler.DispatchDue();
        bool asserted = machine.Signals.IsAsserted(SignalLine.Reset);
        byte keyDataAfter = machine.Cpu.Read8(KeyboardDataAddress);
        byte keyDownAfter = machine.Cpu.Read8(KeyboardStrobeAddress);

        input.KeyUp(KeyboardKey.Reset, KeyboardModifiers.Control);
        machine.Scheduler.DispatchDue();

        Assert.Multiple(() =>
        {
            Assert.That(asserted, Is.True);
            Assert.That(keyDataAfter, Is.EqualTo(keyDataBefore));
            Assert.That(keyDownAfter, Is.EqualTo(keyDownBefore));
        });
    }

    /// <summary>
    /// Verifies that Reset held with an Apple-key modifier sets that pushbutton, and that
    /// <see cref="IKeyboardInput.KeyUp"/> clears it. Open Apple is bit 7 of <c>$C061</c>;
    /// Closed Apple is bit 7 of <c>$C062</c>.
    /// </summary>
    [Test]
    public void KeyboardKeys_ResetWithAppleModifiers_SetsPushbuttonWhileHeld()
    {
        var machine = CreateMachine();
        IKeyboardInput input = RequireInput(machine);

        input.KeyDown(KeyboardKey.Reset, KeyboardModifiers.Control | KeyboardModifiers.OpenApple);
        machine.Scheduler.DispatchDue();
        byte openAppleWhileHeld = machine.Cpu.Read8(0xC061);

        input.KeyUp(KeyboardKey.Reset, KeyboardModifiers.None);
        machine.Scheduler.DispatchDue();
        byte openAppleAfterRelease = machine.Cpu.Read8(0xC061);

        input.KeyDown(KeyboardKey.Reset, KeyboardModifiers.Control | KeyboardModifiers.ClosedApple);
        machine.Scheduler.DispatchDue();
        byte closedAppleWhileHeld = machine.Cpu.Read8(0xC062);

        input.KeyUp(KeyboardKey.Reset, KeyboardModifiers.None);
        machine.Scheduler.DispatchDue();
        byte closedAppleAfterRelease = machine.Cpu.Read8(0xC062);

        Assert.Multiple(() =>
        {
            Assert.That(openAppleWhileHeld, Is.EqualTo(0x80), "Open Apple is visible at $C061 while Reset is held");
            Assert.That(openAppleAfterRelease, Is.EqualTo(0x00), "Open Apple clears after KeyUp");
            Assert.That(closedAppleWhileHeld, Is.EqualTo(0x80), "Closed Apple is visible at $C062 while Reset is held");
            Assert.That(closedAppleAfterRelease, Is.EqualTo(0x00), "Closed Apple clears after KeyUp");
        });
    }

    /// <summary>
    /// Verifies that <see cref="KeyboardKey.Power"/> is ignored on the IIe keyboard path.
    /// </summary>
    [Test]
    public void KeyboardKeys_PowerKey_IsIgnored()
    {
        var machine = CreateMachine();
        IKeyboardInput input = RequireInput(machine);
        byte keyDataBefore = machine.Cpu.Read8(KeyboardDataAddress);
        byte keyDownBefore = machine.Cpu.Read8(KeyboardStrobeAddress);

        input.KeyDown(KeyboardKey.Power, KeyboardModifiers.None);
        machine.Scheduler.DispatchDue();
        bool asserted = machine.Signals.IsAsserted(SignalLine.Reset);
        byte keyDataAfter = machine.Cpu.Read8(KeyboardDataAddress);
        byte keyDownAfter = machine.Cpu.Read8(KeyboardStrobeAddress);
        input.KeyUp(KeyboardKey.Power, KeyboardModifiers.None);
        machine.Scheduler.DispatchDue();

        Assert.Multiple(() =>
        {
            Assert.That(asserted, Is.False);
            Assert.That(keyDataAfter, Is.EqualTo(keyDataBefore));
            Assert.That(keyDownAfter, Is.EqualTo(keyDownBefore));
        });
    }

    /// <summary>
    /// Verifies that a power reset forgets keys the input layer still considers held, so the same
    /// key can go down again. A soft reset leaves that memory in place.
    /// </summary>
    [Test]
    public void HardReset_ClearsLiveHeldKeys_SoftResetDoesNot()
    {
        var machine = CreateMachine();
        IKeyboardInput input = RequireInput(machine);

        input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
        machine.Scheduler.DispatchDue();
        int downs = CountKeyDowns(input);

        machine.Reset();
        input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
        machine.Scheduler.DispatchDue();
        Assert.That(CountKeyDowns(input), Is.EqualTo(downs), "A soft reset keeps the live key down, so the repeat is ignored");

        machine.Reset(hardReset: true);
        input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
        machine.Scheduler.DispatchDue();

        Assert.That(CountKeyDowns(input), Is.EqualTo(downs + 1), "A power reset clears the held-key memory");
    }

    /// <summary>
    /// Verifies that an unthrottled machine (<see cref="IMachine.ClockSpeedHz"/> is 0) still types
    /// on the profile CPU clock. With no profile, that default is 1 MHz, so a 50 ms hold is 50,000 cycles.
    /// </summary>
    [Test]
    public void UnthrottledMachine_TypeTextUsesProfileCpuClockNotThrottle()
    {
        var keyboard = new AppleIIeKeyboard();
        IMachine machine = new MachineBuilder()
            .AsPocket2e()
            .WithStubRom()
            .AddMotherboardDevice(keyboard)
            .RegisterKeyboardInputFactory()
            .Build();
        IKeyboardInput input = machine.GetComponent<IKeyboardInput>()!;

        input.TypeText("A", new TypeTextOptions { HoldMs = 50, WaitForConsumption = false });
        machine.Scheduler.DispatchDue();

        Assert.Multiple(() =>
        {
            Assert.That(machine.ClockSpeedHz, Is.Zero, "The builder default leaves throttling off");
            Assert.That(keyboard.HasKeyDown, Is.True, "The key must still be down after the drain");
        });

        machine.Scheduler.Advance(49_999);
        Assert.That(keyboard.HasKeyDown, Is.True, "49,999 cycles is short of a 50 ms hold at 1 MHz");

        machine.Scheduler.Advance(1);
        Assert.That(keyboard.HasKeyDown, Is.False, "The key releases at 50,000 cycles");
    }

    /// <summary>
    /// Verifies that two machines in one process keep separate keyboard input. Typing into one
    /// leaves the other's <c>$C000</c> unchanged.
    /// </summary>
    [Test]
    public void TwoMachines_TypeTextOnOne_LeavesTheOtherKeyboardUnchanged()
    {
        var first = CreateMachine();
        var second = CreateMachine();
        IKeyboardInput firstInput = RequireInput(first);
        IKeyboardInput secondInput = RequireInput(second);
        var secondKeyboard = second.GetComponent<AppleIIeKeyboard>()!;
        byte secondBefore = second.Cpu.Read8(KeyboardDataAddress);
        int secondJournalCount = secondInput.Journal.Count;

        firstInput.TypeText("Z");
        StepFor(first, 200_000);

        Assert.Multiple(() =>
        {
            Assert.That(secondInput, Is.Not.SameAs(firstInput));
            Assert.That(first.Cpu.Read8(KeyboardDataAddress) & 0x7F, Is.EqualTo((byte)'Z'));
            Assert.That(second.Cpu.Read8(KeyboardDataAddress), Is.EqualTo(secondBefore));
            Assert.That(secondKeyboard.KeyData, Is.EqualTo(secondBefore));
            Assert.That(secondInput.IsTyping, Is.False);
            Assert.That(secondInput.Journal, Has.Count.EqualTo(secondJournalCount));
        });
    }

    /// <summary>
    /// Verifies that holding A for one second of emulated time yields the initial A plus the
    /// repeats predicted from the profile VBlank rate: a 40-blank delay, then one every 4 blanks.
    /// </summary>
    [Test]
    public void AutoRepeat_HoldAForOneSecond_MatchesProfileVBlankRate()
    {
        (IMachine machine, IVideoDevice video) = CreateAutoRepeatMachine(autoRepeat: true);
        InstallPollingLoop(machine);
        ulong clockHz = ReadProfileClockHz();
        int vblanks = 0;
        Action count = () => vblanks++;

        video.VBlankOccurred += count;
        RequireInput(machine).KeyDown(KeyboardKey.A, KeyboardModifiers.Shift);
        machine.Scheduler.DispatchDue();
        ulong start = machine.Now.Value;
        StepFor(machine, clockHz);
        video.VBlankOccurred -= count;

        int nominal = (int)(clockHz / VideoDevice.CyclesPerFrame);
        Assert.Multiple(() =>
        {
            Assert.That(machine.Now.Value - start, Is.GreaterThanOrEqualTo(clockHz));
            Assert.That(vblanks, Is.InRange(nominal - 1, nominal + 1), "The hold must cover about one second of vertical blanks");
            Assert.That(ReadBuffer(machine), Is.EqualTo(new string('A', ExpectedHeldKeyCount(vblanks))));
        });
    }

    /// <summary>
    /// Verifies that <c>autoRepeat: false</c> latches a held A once across one second of vertical blanks.
    /// </summary>
    [Test]
    public void AutoRepeat_Disabled_HoldAForOneSecond_LatchesOnce()
    {
        (IMachine machine, IVideoDevice video) = CreateAutoRepeatMachine(autoRepeat: false);
        InstallPollingLoop(machine);
        ulong clockHz = ReadProfileClockHz();
        int vblanks = 0;
        Action count = () => vblanks++;

        video.VBlankOccurred += count;
        RequireInput(machine).KeyDown(KeyboardKey.A, KeyboardModifiers.Shift);
        machine.Scheduler.DispatchDue();
        StepFor(machine, clockHz);
        video.VBlankOccurred -= count;

        Assert.Multiple(() =>
        {
            Assert.That(vblanks, Is.GreaterThan(AutoRepeatDelayVBlanks), "The hold must run past the repeat delay");
            Assert.That(ReadBuffer(machine), Is.EqualTo("A"));
        });
    }

    /// <summary>
    /// Verifies that pressing B while A is held restarts the auto-repeat delay. The B count over
    /// the following hold is the fresh 40-blank delay, not a continuation of A's timer.
    /// </summary>
    [Test]
    public void AutoRepeat_PressBWhileAHeld_RestartsDelay()
    {
        (IMachine machine, IVideoDevice video) = CreateAutoRepeatMachine(autoRepeat: true);
        InstallPollingLoop(machine);
        IKeyboardInput input = RequireInput(machine);
        ulong holdCycles = 50 * VideoDevice.CyclesPerFrame;

        int aVblanks = 0;
        Action countA = () => aVblanks++;
        video.VBlankOccurred += countA;
        input.KeyDown(KeyboardKey.A, KeyboardModifiers.Shift);
        machine.Scheduler.DispatchDue();
        StepFor(machine, holdCycles);
        video.VBlankOccurred -= countA;
        int aCount = BufferCount(machine);

        int bVblanks = 0;
        Action countB = () => bVblanks++;
        video.VBlankOccurred += countB;
        input.KeyDown(KeyboardKey.B, KeyboardModifiers.Shift);
        machine.Scheduler.DispatchDue();
        StepFor(machine, holdCycles);
        video.VBlankOccurred -= countB;

        string received = ReadBuffer(machine);
        string bText = received[aCount..];

        Assert.Multiple(() =>
        {
            Assert.That(aVblanks, Is.GreaterThan(AutoRepeatDelayVBlanks));
            Assert.That(received[..aCount], Is.EqualTo(new string('A', ExpectedHeldKeyCount(aVblanks))));
            Assert.That(bText, Is.EqualTo(new string('B', ExpectedHeldKeyCount(bVblanks))));
        });
    }

    /// <summary>
    /// Verifies that a $C010 read returns AKD in bit 7 and the latched ASCII in bits 0–6,
    /// both while the key is held and after it is released.
    /// </summary>
    [Test]
    public void C010Read_ReturnsAkdAndAscii_WhileHeldAndAfterRelease()
    {
        (IMachine machine, _) = CreateAutoRepeatMachine(autoRepeat: true);
        IKeyboardInput input = RequireInput(machine);

        input.KeyDown(KeyboardKey.A, KeyboardModifiers.Shift);
        machine.Scheduler.DispatchDue();
        byte held = machine.Cpu.Read8(KeyboardStrobeAddress);

        input.KeyUp(KeyboardKey.A, KeyboardModifiers.None);
        machine.Scheduler.DispatchDue();
        byte released = machine.Cpu.Read8(KeyboardStrobeAddress);

        Assert.Multiple(() =>
        {
            Assert.That(held, Is.EqualTo((byte)('A' | 0x80)));
            Assert.That(released, Is.EqualTo((byte)'A'));
        });
    }

    /// <summary>
    /// Verifies that a write to $C010–$C01F clears the strobe, and that the $C01A read
    /// (video text status) is unchanged.
    /// </summary>
    [Test]
    public void C010ThroughC01FWrite_ClearsStrobe_LeavesStatusReads()
    {
        (IMachine machine, _) = CreateAutoRepeatMachine(autoRepeat: true);
        IKeyboardInput input = RequireInput(machine);
        byte textStatus = machine.Cpu.Read8(0xC01A);

        for (ushort address = KeyboardStrobeAddress; address <= 0xC01F; address++)
        {
            input.KeyUp(KeyboardKey.A, KeyboardModifiers.None);
            machine.Scheduler.DispatchDue();
            input.KeyDown(KeyboardKey.A, KeyboardModifiers.Shift);
            machine.Scheduler.DispatchDue();
            Assert.That(machine.Cpu.Read8(KeyboardDataAddress) & 0x80, Is.Not.Zero, $"${address:X4} needs a strobe to clear");

            machine.Cpu.Write8(address, 0x00);
            Assert.That(machine.Cpu.Read8(KeyboardDataAddress) & 0x80, Is.Zero, $"Write to ${address:X4} should clear the strobe");
        }

        Assert.That(machine.Cpu.Read8(0xC01A), Is.EqualTo(textStatus), "$C01A stays the video text-status read");
    }

    /// <summary>
    /// Verifies that the pocket2e enhanced profile's keyboard <c>autoRepeat</c> value parses as true.
    /// </summary>
    [Test]
    public void ProfileKeyboardConfig_AutoRepeat_ParsesTrue()
    {
        string profilePath = Path.Join(RepositoryRoot, "profiles", ProfileName + ".json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(profilePath));
        JsonElement config = default;
        foreach (JsonElement device in document.RootElement.GetProperty("devices").GetProperty("motherboard").EnumerateArray())
        {
            if (device.GetProperty("type").GetString() == "keyboard")
            {
                config = device.GetProperty("config");
                break;
            }
        }

        var keyboard = new AppleIIeKeyboard { AutoRepeat = false };
        keyboard.ApplyProfileConfig(config);

        Assert.That(keyboard.AutoRepeat, Is.True);
    }

    private static void PressKeyboardKey(IMachine machine, KeyboardKey key, KeyboardModifiers modifiers)
    {
        IKeyboardInput input = RequireInput(machine);
        int countBefore = BufferCount(machine);
        input.KeyDown(key, modifiers);
        machine.Scheduler.DispatchDue();
        StepFor(machine, HoldCycles);
        input.KeyUp(key, KeyboardModifiers.None);
        machine.Scheduler.DispatchDue();
        StepFor(machine, GapCycles);

        Assert.That(BufferCount(machine), Is.EqualTo(countBefore + 1), $"The polling loop must receive exactly one character for {key}");
    }

    private static int CountKeyDowns(IKeyboardInput input) =>
        input.Journal.Count(entry => entry.Event.Kind == InputEventKind.KeyDown && entry.Event.Key == KeyboardKey.A);

    private static IKeyboardInput RequireInput(IMachine machine)
    {
        IKeyboardInput? input = machine.GetComponent<IKeyboardInput>();
        Assert.That(input, Is.Not.Null, "Each machine with a keyboard sink registers its own IKeyboardInput");
        return input!;
    }

    private static void InstallPollingLoop(IMachine machine)
    {
        byte lo = PollLoopAddress & 0xFF;
        byte hi = PollLoopAddress >> 8;
        Poke(
            machine,
            PollLoopAddress,
            [
                0xA2, 0x00,                                  // LDX #$00
                0xAD, 0x00, 0xC0,                            // poll: LDA $C000
                0x10, 0xFB,                                  //       BPL poll
                0x8D, 0x10, 0xC0,                            //       STA $C010   ; clear strobe
                0x29, 0x7F,                                  //       AND #$7F
                0x9D, BufferAddress & 0xFF, BufferAddress >> 8, //    STA buffer,X
                0xE8,                                        //       INX
                0x8E, BufferCountAddress & 0xFF, BufferCountAddress >> 8, // STX count
                0x4C, (byte)(lo + 2), hi,                    //       JMP poll
            ]);
        machine.Cpu.Poke8(BufferCountAddress, 0);
        machine.Cpu.SetPC(PollLoopAddress);
    }

    private static void InstallIdleLoop(IMachine machine)
    {
        // JMP IdleLoopAddress: a program that never reads the keyboard.
        Poke(machine, IdleLoopAddress, [0x4C, IdleLoopAddress & 0xFF, IdleLoopAddress >> 8]);
        machine.Cpu.SetPC(IdleLoopAddress);
    }

    private static int BufferCount(IMachine machine) => machine.Cpu.Peek8(BufferCountAddress);

    private static byte[] ReadBufferBytes(IMachine machine)
    {
        int count = BufferCount(machine);
        var bytes = new byte[count];
        for (int i = 0; i < count; i++)
        {
            bytes[i] = machine.Cpu.Peek8((uint)(BufferAddress + i));
        }

        return bytes;
    }

    private static string ReadBuffer(IMachine machine) => Encoding.ASCII.GetString(ReadBufferBytes(machine));

    /// <summary>
    /// One initial latch, plus a repeat on blank 40 and then every 4 blanks.
    /// </summary>
    /// <param name="vblanksWhileHeld">Vertical blanks observed while the key was down.</param>
    /// <returns>The number of times the polling loop should have stored the key.</returns>
    private static int ExpectedHeldKeyCount(int vblanksWhileHeld)
    {
        if (vblanksWhileHeld < AutoRepeatDelayVBlanks)
        {
            return 1;
        }

        int repeats = 1 + ((vblanksWhileHeld - AutoRepeatDelayVBlanks) / AutoRepeatIntervalVBlanks);
        return 1 + repeats;
    }

    private static ulong ReadProfileClockHz()
    {
        string profilePath = Path.Join(RepositoryRoot, "profiles", ProfileName + ".json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(profilePath));
        return document.RootElement.GetProperty("cpu").GetProperty("clockSpeed").GetUInt64();
    }

    private static (IMachine Machine, IVideoDevice Video) CreateAutoRepeatMachine(bool autoRepeat)
    {
        var keyboard = new AppleIIeKeyboard();
        if (!autoRepeat)
        {
            using JsonDocument config = JsonDocument.Parse("{\"autoRepeat\":false}");
            keyboard.ApplyProfileConfig(config.RootElement);
        }

        var video = new VideoDevice();
        IMachine machine = new MachineBuilder()
            .AsPocket2e()
            .WithStubRom()
            .AddMotherboardDevice(keyboard)
            .AddMotherboardDevice(video)
            .RegisterKeyboardInputFactory()
            .Build();

        if (machine.State == MachineState.Off)
        {
            machine.PowerOnAsync().GetAwaiter().GetResult();
        }

        return (machine, video);
    }

    private static IMachine CreateMachine()
    {
        IgnoreIfAppleRomsMissing();

        string profilePath = Path.Join(RepositoryRoot, "profiles", ProfileName + ".json");
        var loader = new MachineProfileLoader(Path.Join(RepositoryRoot, "profiles"));
        var profile = loader.LoadProfileFromFile(profilePath);
        var resolver = new ProfilePathResolver(libraryRoot: RepositoryRoot, profileFilePath: profilePath);
        var machine = MachineFactory.CreateMachine(profile, resolver);

        // Power on: a freshly built machine is Off, and the first power-on applies the
        // RAM pattern and the power-on reset.
        machine.PowerOnAsync().GetAwaiter().GetResult();
        return machine;
    }

    private static void Poke(IMachine machine, int address, byte[] bytes)
    {
        for (int i = 0; i < bytes.Length; i++)
        {
            machine.Cpu.Poke8((uint)(address + i), bytes[i]);
        }
    }

    private static void StepFor(IMachine machine, ulong cycles)
    {
        ulong end = machine.Now.Value + cycles;
        while (machine.Now.Value < end)
        {
            machine.Cpu.Step();
        }
    }

    private static bool StepUntil(IMachine machine, Func<bool> condition, ulong maxCycles)
    {
        ulong end = machine.Now.Value + maxCycles;
        while (!condition())
        {
            if (machine.Now.Value >= end)
            {
                return false;
            }

            machine.Cpu.Step();
        }

        return true;
    }

    private static byte DebugPeek(IMemoryBus bus, ushort address)
    {
        var access = new BusAccess(
            Address: address,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DebugRead,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.NoSideEffects);

        var result = bus.TryRead8(access);
        return result.Ok ? result.Value : (byte)0xFF;
    }

    /// <summary>
    /// Marks the current test as ignored when the user-supplied Apple ROM images are not
    /// present under <c>roms/</c> (for example in CI, where the ROMs are not available).
    /// </summary>
    private static void IgnoreIfAppleRomsMissing()
    {
        var missing = RequiredRomFiles
            .Where(name => !File.Exists(Path.Join(RepositoryRoot, "roms", name)))
            .ToArray();
        if (missing.Length > 0)
        {
            Assert.Ignore($"Apple ROMs not present (missing roms/{string.Join(", roms/", missing)}); supply them locally to run this test.");
        }
    }

    private static string LocateRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Join(dir.FullName, "BackPocketEmulator.slnx")) &&
                Directory.Exists(Path.Join(dir.FullName, "profiles")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException($"Could not locate the repository root from {AppContext.BaseDirectory}.");
    }
}