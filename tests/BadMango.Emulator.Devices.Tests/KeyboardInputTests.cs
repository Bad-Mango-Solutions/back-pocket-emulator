// <copyright file="KeyboardInputTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;

/// <summary>
/// Unit tests for <see cref="KeyboardInput"/> with a fake scheduler and dispatcher.
/// </summary>
[TestFixture]
public sealed class KeyboardInputTests
{
    private const double CpuClockHz = 1_020_484d;
    private const ulong HoldCycles = 51_024;
    private const ulong GapCycles = 10_204;
    private const ulong PollCycles = 1_020;

    /// <summary>
    /// Verifies that keys posted from a background thread are applied only after the dispatcher
    /// runs, in FIFO order, and on the dispatcher thread.
    /// </summary>
    [Test]
    public void KeyEvents_FromBackgroundThread_ApplyInsideDispatcherInFifoOrder()
    {
        var sink = new FakeSink();
        var scheduler = new ManualScheduler();
        var dispatcher = new QueueDispatcher();
        var input = new KeyboardInput(sink, scheduler, dispatcher, CpuClockHz);
        int backgroundThread = 0;

        var worker = new Thread(() =>
        {
            backgroundThread = Environment.CurrentManagedThreadId;
            input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
            input.KeyDown(KeyboardKey.B, KeyboardModifiers.None);
        });
        worker.Start();
        Assert.That(worker.Join(TimeSpan.FromSeconds(5)), Is.True);

        Assert.That(sink.Calls, Is.Empty, "Nothing is applied on the background thread");

        dispatcher.Run();
        Assert.That(sink.Calls, Is.Empty, "The drain only schedules DeferredWork");

        scheduler.DispatchDue();

        Assert.Multiple(() =>
        {
            Assert.That(sink.Calls.Select(call => call.Key).ToArray(), Is.EqualTo(new[] { KeyboardKey.A, KeyboardKey.B }));
            Assert.That(sink.Calls.All(call => call.ThreadId == dispatcher.ThreadId), Is.True);
            Assert.That(sink.Calls.All(call => call.ThreadId != backgroundThread), Is.True);
            Assert.That(input.Journal.Select(entry => entry.Event.Kind).ToArray(), Is.EqualTo(new[] { InputEventKind.KeyDown, InputEventKind.KeyDown }));
        });
    }

    /// <summary>
    /// Verifies that a repeated key-down without a key-up is ignored.
    /// </summary>
    [Test]
    public void KeyDown_RepeatedWithoutKeyUp_IsIgnored()
    {
        var harness = Create();

        harness.Input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
        harness.Input.KeyDown(KeyboardKey.A, KeyboardModifiers.Shift);
        harness.Scheduler.DispatchDue();

        Assert.Multiple(() =>
        {
            Assert.That(harness.Sink.Calls, Has.Count.EqualTo(1));
            Assert.That(harness.Sink.Calls[0].Modifiers, Is.EqualTo(KeyboardModifiers.None));
            Assert.That(harness.Input.Journal, Has.Count.EqualTo(1));
        });
    }

    /// <summary>
    /// Verifies the exact cycle spacing of a two-character <see cref="KeyboardInput.TypeText"/> at 1,020,484 Hz.
    /// </summary>
    [Test]
    public void TypeText_AB_SchedulesHoldAndGapAtExactCycles()
    {
        var harness = Create();
        TypeTextReceipt receipt = harness.Input.TypeText("AB", new TypeTextOptions { HoldMs = 50 });

        Assert.Multiple(() =>
        {
            Assert.That(receipt.Accepted, Is.EqualTo(2));
            Assert.That(harness.Input.IsTyping, Is.True);
            Assert.That(harness.Sink.Calls, Is.Empty);
        });

        harness.Scheduler.DispatchDue();
        harness.Scheduler.Advance(HoldCycles);
        harness.Scheduler.Advance(GapCycles);

        JournalEntry[] typed = harness.Input.Journal.Where(entry => entry.Event.Kind is InputEventKind.TypedKeyDown or InputEventKind.TypedKeyUp).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(typed.Select(entry => (entry.Cycle.Value, entry.Event.Kind, entry.Event.Key)).ToArray(), Is.EqualTo(new (ulong, InputEventKind, KeyboardKey)[]
            {
                (0, InputEventKind.TypedKeyDown, KeyboardKey.A),
                (HoldCycles, InputEventKind.TypedKeyUp, KeyboardKey.A),
                (HoldCycles + GapCycles, InputEventKind.TypedKeyDown, KeyboardKey.B),
            }));
        });

        harness.Scheduler.Advance(HoldCycles);
        Assert.That(harness.Input.IsTyping, Is.False);
    }

    /// <summary>
    /// Verifies that the next key waits while the strobe is set, and that clearing it does not start the key.
    /// </summary>
    [Test]
    public void TypeText_WaitForConsumption_DoesNotStartNextKeyWhenStrobeClears()
    {
        var harness = Create();
        harness.Input.TypeText("AB", new TypeTextOptions { HoldMs = 50, WaitForConsumption = true, StrobeWaitPollMs = 1 });
        harness.Scheduler.DispatchDue();
        harness.Scheduler.Advance(HoldCycles);

        harness.Sink.Ready = false;
        harness.Scheduler.Advance(GapCycles);
        int callsWhileBlocked = harness.Sink.Calls.Count;

        harness.Sink.Ready = true;
        int callsAfterClear = harness.Sink.Calls.Count;

        Assert.That(callsAfterClear, Is.EqualTo(callsWhileBlocked), "Clearing the strobe does not start the next key");
        Assert.That(harness.Sink.Calls.Any(call => call.Key == KeyboardKey.B && call.Down), Is.False);

        harness.Scheduler.Advance(PollCycles);

        Assert.That(harness.Sink.Calls.Any(call => call.Key == KeyboardKey.B && call.Down), Is.True);
    }

    /// <summary>
    /// Verifies that <see cref="KeyboardInput.CancelTyping"/> drops the queue, releases the typed key,
    /// and ignores events from the cancelled generation.
    /// </summary>
    [Test]
    public void CancelTyping_DropsQueueReleasesKeyAndIgnoresStaleEvents()
    {
        var harness = Create();
        harness.Input.TypeText("AB", new TypeTextOptions { HoldMs = 50 });
        harness.Scheduler.DispatchDue();
        Assume.That(harness.Sink.Held, Is.EqualTo(KeyboardKey.A));

        harness.Input.CancelTyping();
        harness.Scheduler.DispatchDue();
        harness.Scheduler.Advance(1_000_000);

        Assert.Multiple(() =>
        {
            Assert.That(harness.Sink.Held, Is.Null);
            Assert.That(harness.Input.IsTyping, Is.False);
            Assert.That(harness.Sink.Calls.Any(call => call.Key == KeyboardKey.B), Is.False);
            Assert.That(harness.Input.Journal.Any(entry => entry.Event.Kind == InputEventKind.CancelTyping), Is.True);
        });
    }

    /// <summary>
    /// Verifies that RESET does not record <see cref="InputEventKind.CancelTyping"/> when nothing is being typed.
    /// </summary>
    [Test]
    public void Reset_WhenNotTyping_DoesNotJournalCancelTyping()
    {
        var harness = Create();
        harness.Input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
        harness.Scheduler.DispatchDue();
        int countBeforeReset = harness.Input.Journal.Count;

        harness.Input.OnResetAsserted(harness.Scheduler.Now);

        Assert.Multiple(() =>
        {
            Assert.That(harness.Input.Journal.Count, Is.EqualTo(countBeforeReset));
            Assert.That(harness.Input.Journal.Any(entry => entry.Event.Kind == InputEventKind.CancelTyping), Is.False);
        });
    }

    /// <summary>
    /// Verifies that RESET drops queued text, releases the typed key, and stale timers do not fire.
    /// </summary>
    [Test]
    public void Reset_DropsQueueReleasesKeyAndIgnoresStaleEvents()
    {
        var harness = Create();
        harness.Input.TypeText("AB", new TypeTextOptions { HoldMs = 50 });
        harness.Scheduler.DispatchDue();
        Assume.That(harness.Sink.Held, Is.EqualTo(KeyboardKey.A));

        harness.Input.OnResetAsserted(harness.Scheduler.Now);
        harness.Scheduler.Advance(1_000_000);

        Assert.Multiple(() =>
        {
            Assert.That(harness.Sink.Held, Is.Null);
            Assert.That(harness.Input.IsTyping, Is.False);
            Assert.That(harness.Sink.Calls.Any(call => call.Key == KeyboardKey.B), Is.False);
            Assert.That(harness.Input.Journal.Any(entry => entry.Event.Kind == InputEventKind.CancelTyping), Is.True);
        });
    }

    /// <summary>
    /// Verifies that CR+LF is one Return and that an uppercase letter is typed with Shift.
    /// </summary>
    [Test]
    public void TypeText_CrLfIsOneReturn_AndUppercaseUsesShift()
    {
        var harness = Create();
        TypeTextReceipt newlines = harness.Input.TypeText("\r\n");
        TypeTextReceipt upper = harness.Input.TypeText("A");
        harness.Scheduler.DispatchDue();
        harness.Scheduler.Advance(HoldCycles);
        harness.Scheduler.Advance(GapCycles);

        JournalEntry[] downs = harness.Input.Journal.Where(entry => entry.Event.Kind == InputEventKind.TypedKeyDown).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(newlines.Accepted, Is.EqualTo(1));
            Assert.That(upper.Accepted, Is.EqualTo(1));
            Assert.That(downs, Has.Length.EqualTo(2));
            Assert.That(downs[0].Event.Key, Is.EqualTo(KeyboardKey.Return));
            Assert.That(downs[0].Event.Modifiers, Is.EqualTo(KeyboardModifiers.None));
            Assert.That(downs[1].Event.Key, Is.EqualTo(KeyboardKey.A));
            Assert.That(downs[1].Event.Modifiers, Is.EqualTo(KeyboardModifiers.Shift));
        });
    }

    /// <summary>
    /// Verifies Skip, Replace, and Reject receipts, including that Reject queues nothing.
    /// </summary>
    [Test]
    public void TypeText_UnmappablePolicies_ProduceReceipts()
    {
        const char Unmappable = '\u2603';

        var skip = Create();
        TypeTextReceipt skipped = skip.Input.TypeText($"A{Unmappable}B", new TypeTextOptions { Unmappable = UnmappableCharacterPolicy.Skip });
        RunTyping(skip.Scheduler);

        var replace = Create();
        TypeTextReceipt replaced = replace.Input.TypeText($"A{Unmappable}", new TypeTextOptions
        {
            Unmappable = UnmappableCharacterPolicy.Replace,
            ReplacementChar = '?',
        });
        RunTyping(replace.Scheduler);

        var reject = Create();
        TypeTextReceipt rejected = reject.Input.TypeText($"A{Unmappable}B", new TypeTextOptions { Unmappable = UnmappableCharacterPolicy.Reject });
        reject.Scheduler.DispatchDue();
        reject.Scheduler.Advance(1_000_000);

        Assert.Multiple(() =>
        {
            Assert.That(skipped.Accepted, Is.EqualTo(2));
            Assert.That(skipped.Rejected, Is.False);
            Assert.That(skipped.Skipped, Is.EqualTo(new[] { Unmappable }));
            Assert.That(skip.Sink.Calls.Where(call => call.Down).Select(call => call.Key).ToArray(), Is.EqualTo(new[] { KeyboardKey.A, KeyboardKey.B }));

            Assert.That(replaced.Accepted, Is.EqualTo(2));
            Assert.That(replaced.Rejected, Is.False);
            Assert.That(replaced.Skipped, Is.Empty);
            Assert.That(replace.Sink.Calls.Where(call => call.Down).Select(call => call.Key).ToArray(), Is.EqualTo(new[] { KeyboardKey.A, KeyboardKey.Slash }));
            Assert.That(replace.Sink.Calls.First(call => call.Key == KeyboardKey.Slash).Modifiers, Is.EqualTo(KeyboardModifiers.Shift));

            Assert.That(rejected.Accepted, Is.EqualTo(0));
            Assert.That(rejected.Rejected, Is.True);
            Assert.That(rejected.Skipped, Is.EqualTo(new[] { Unmappable }));
            Assert.That(reject.Sink.Calls, Is.Empty);
            Assert.That(reject.Input.IsTyping, Is.False);
        });
    }

    /// <summary>
    /// Verifies that typing restores the live modifier snapshot when it finishes.
    /// </summary>
    [Test]
    public void TypeText_RestoresLiveModifierSnapshot()
    {
        var harness = Create();
        harness.Input.KeyDown(KeyboardKey.LeftOption, KeyboardModifiers.OpenApple);
        harness.Scheduler.DispatchDue();
        Assume.That(harness.Sink.Modifiers, Is.EqualTo(KeyboardModifiers.OpenApple));

        harness.Input.TypeText("A", new TypeTextOptions { HoldMs = 50 });
        harness.Scheduler.DispatchDue();
        Assume.That(harness.Sink.Modifiers, Is.EqualTo(KeyboardModifiers.Shift));

        harness.Scheduler.Advance(HoldCycles);

        Assert.Multiple(() =>
        {
            Assert.That(harness.Sink.Held, Is.Null);
            Assert.That(harness.Sink.Modifiers, Is.EqualTo(KeyboardModifiers.OpenApple));
            Assert.That(harness.Input.IsTyping, Is.False);
        });
    }

    /// <summary>
    /// Verifies that <see cref="TypeTextOptions.ReturnDelayMs"/> is added to the gap after Return.
    /// </summary>
    [Test]
    public void TypeText_ReturnDelay_ExtendsGapAfterReturn()
    {
        var harness = Create();
        harness.Input.TypeText("\rA", new TypeTextOptions { HoldMs = 50, ReturnDelayMs = 10 });
        harness.Scheduler.DispatchDue();
        harness.Scheduler.Advance(HoldCycles);
        harness.Scheduler.Advance(GapCycles);

        int downsBeforeExtra = harness.Input.Journal.Count(entry => entry.Event.Kind == InputEventKind.TypedKeyDown);
        harness.Scheduler.Advance(GapCycles);
        JournalEntry next = harness.Input.Journal.Last(entry => entry.Event.Kind == InputEventKind.TypedKeyDown);

        Assert.Multiple(() =>
        {
            Assert.That(downsBeforeExtra, Is.EqualTo(1));
            Assert.That(next.Event.Key, Is.EqualTo(KeyboardKey.A));
            Assert.That(next.Cycle.Value, Is.EqualTo(HoldCycles + (GapCycles * 2)));
        });
    }

    /// <summary>
    /// Verifies that <see cref="TypeTextOptions.ForceUppercase"/> types lowercase letters with Shift.
    /// </summary>
    [Test]
    public void TypeText_ForceUppercase_TypesLettersWithShift()
    {
        var harness = Create();
        harness.Input.TypeText("ab", new TypeTextOptions { ForceUppercase = true });
        RunTyping(harness.Scheduler);

        InputEvent[] downs = harness.Input.Journal.Select(entry => entry.Event).Where(evt => evt.Kind == InputEventKind.TypedKeyDown).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(downs[0].Key, Is.EqualTo(KeyboardKey.A));
            Assert.That(downs[0].Modifiers, Is.EqualTo(KeyboardModifiers.Shift));
            Assert.That(downs[1].Key, Is.EqualTo(KeyboardKey.B));
            Assert.That(downs[1].Modifiers, Is.EqualTo(KeyboardModifiers.Shift));
        });
    }

    /// <summary>
    /// Verifies that a CPU clock of zero is rejected. A zero clock turns every delay into 0 cycles,
    /// and a strobe wait then reschedules on the current cycle forever.
    /// </summary>
    [Test]
    public void Constructor_ZeroClock_Throws()
    {
        var sink = new FakeSink();
        var scheduler = new ManualScheduler();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new KeyboardInput(sink, scheduler, new InlineDispatcher(), cpuClockHz: 0));
    }

    /// <summary>
    /// Verifies that a strobe-wait poll of 0 milliseconds is rejected before any timer is scheduled.
    /// </summary>
    [Test]
    public void TypeText_ZeroStrobeWaitPoll_Throws()
    {
        var harness = Create();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            harness.Input.TypeText("A", new TypeTextOptions { WaitForConsumption = true, StrobeWaitPollMs = 0 }));
    }

    /// <summary>
    /// Verifies that a positive delay is at least one cycle, even when the clock would round it to zero.
    /// </summary>
    [Test]
    public void TypeText_TinyClock_HoldsKeyForAtLeastOneCycle()
    {
        var sink = new FakeSink();
        var scheduler = new ManualScheduler();
        var input = new KeyboardInput(sink, scheduler, new InlineDispatcher(), cpuClockHz: 1);

        input.TypeText("A", new TypeTextOptions { HoldMs = 1, WaitForConsumption = false });
        scheduler.DispatchDue();

        Assert.That(sink.Held, Is.EqualTo(KeyboardKey.A), "A 1 ms hold at 1 Hz must not release in the same cycle");

        scheduler.Advance(1);

        Assert.That(sink.Held, Is.Null);
    }

    /// <summary>
    /// Verifies that a rapid live burst is delivered in order when the guest polls
    /// <c>$C000</c> and clears the strobe through <c>$C010</c>.
    /// </summary>
    [Test]
    public void LiveKeys_RapidBurst_GuestPollingDeliversEveryKeyInOrder()
    {
        var harness = CreateKeyboard();
        KeyboardKey[] keys = [KeyboardKey.A, KeyboardKey.B, KeyboardKey.C, KeyboardKey.D];

        foreach (KeyboardKey key in keys)
        {
            harness.Input.KeyDown(key, KeyboardModifiers.None);
            harness.Input.KeyUp(key, KeyboardModifiers.None);
        }

        harness.Scheduler.DispatchDue();

        var received = new List<byte>();
        for (int i = 0; i < keys.Length; i++)
        {
            Assert.That(harness.Keyboard.KeyData & 0x80, Is.Not.Zero, $"Key {keys[i]} must latch before the guest reads it");
            received.Add((byte)(ReadC000(harness) & 0x7F));
            _ = ReadC010(harness);
            harness.Scheduler.Advance(PollCycles);
        }

        Assert.Multiple(() =>
        {
            Assert.That(received, Is.EqualTo(new byte[] { (byte)'a', (byte)'b', (byte)'c', (byte)'d' }));
            Assert.That(harness.Input.Journal.Count(entry => entry.Event.Kind == InputEventKind.KeyDown), Is.EqualTo(keys.Length));
            Assert.That(harness.Keyboard.HasKeyDown, Is.False);
        });
    }

    /// <summary>
    /// Verifies that a later live key-down does not overwrite an unread <c>$C000</c> strobe.
    /// </summary>
    [Test]
    public void LiveKeys_UnreadStrobe_DoesNotOverwriteLatchedKey()
    {
        var harness = CreateKeyboard();
        harness.Input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
        harness.Input.KeyDown(KeyboardKey.B, KeyboardModifiers.None);
        harness.Scheduler.DispatchDue();

        byte first = ReadC000(harness);
        harness.Scheduler.Advance(PollCycles);
        byte stillFirst = ReadC000(harness);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo((byte)('a' | 0x80)));
            Assert.That(stillFirst, Is.EqualTo((byte)('a' | 0x80)), "B must wait while A's strobe is unread");
            Assert.That(harness.Input.Journal.Count(entry => entry.Event.Kind == InputEventKind.KeyDown), Is.EqualTo(1));
        });

        _ = ReadC010(harness);
        harness.Scheduler.Advance(PollCycles);

        Assert.That(ReadC000(harness), Is.EqualTo((byte)('b' | 0x80)));
    }

    /// <summary>
    /// Verifies that modifier and Reset key-downs apply immediately while a character strobe
    /// is unread, because they do not overwrite the <c>$C000</c> latch.
    /// </summary>
    [Test]
    public void LiveKeys_UnreadStrobe_ModifierAndResetApplyImmediately()
    {
        var harness = CreateKeyboard();
        harness.Input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
        harness.Scheduler.DispatchDue();
        Assume.That(ReadC000(harness), Is.EqualTo((byte)('a' | 0x80)));

        harness.Input.KeyDown(KeyboardKey.LeftShift, KeyboardModifiers.Shift);
        harness.Input.KeyDown(KeyboardKey.Reset, KeyboardModifiers.Control);
        harness.Scheduler.DispatchDue();

        Assert.Multiple(() =>
        {
            Assert.That(ReadC000(harness), Is.EqualTo((byte)('a' | 0x80)), "The unread A latch stays in place");
            Assert.That(harness.Keyboard.Modifiers, Is.EqualTo(KeyboardModifiers.Control));
            Assert.That(harness.Input.Journal.Any(entry => entry.Event.Kind == InputEventKind.KeyDown && entry.Event.Key == KeyboardKey.LeftShift), Is.True);
            Assert.That(harness.Input.Journal.Any(entry => entry.Event.Kind == InputEventKind.KeyDown && entry.Event.Key == KeyboardKey.Reset), Is.True);
        });
    }

    /// <summary>
    /// Verifies that a guest that never reads <c>$C000</c>/<c>$C010</c> does not wedge the
    /// live queue: after the bounded wait the next key is applied, and extra key-downs
    /// past the FIFO cap are dropped.
    /// </summary>
    [Test]
    public void LiveKeys_GuestNotPolling_BoundedWaitAndQueueCap()
    {
        var harness = CreateKeyboard();
        harness.Input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
        harness.Input.KeyDown(KeyboardKey.B, KeyboardModifiers.None);
        harness.Scheduler.DispatchDue();

        Assert.That(ReadC000(harness), Is.EqualTo((byte)('a' | 0x80)));

        ulong maxWaitCycles = MillisecondsToCycles(KeyboardInput.LiveStrobeWaitMaxMs);
        harness.Scheduler.Advance(maxWaitCycles - 1);
        Assert.That(ReadC000(harness) & 0x7F, Is.EqualTo((byte)'a'), "B must still wait before the max-wait bound");

        harness.Scheduler.Advance(1);
        Assert.That(ReadC000(harness), Is.EqualTo((byte)('b' | 0x80)), "After the bound, B overwrites the unread latch");

        var capped = CreateKeyboard();
        for (int i = 0; i < KeyboardInput.MaxPendingEvents; i++)
        {
            capped.Input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
        }

        for (int i = 0; i < 8; i++)
        {
            capped.Input.KeyDown(KeyboardKey.B, KeyboardModifiers.None);
        }

        capped.Input.KeyUp(KeyboardKey.A, KeyboardModifiers.None);
        capped.Scheduler.DispatchDue();
        capped.Scheduler.Advance(MillisecondsToCycles(KeyboardInput.LiveStrobeWaitMaxMs) * (ulong)(KeyboardInput.MaxPendingEvents + 2));

        Assert.Multiple(() =>
        {
            Assert.That(capped.Input.Journal.Count(entry => entry.Event.Kind == InputEventKind.KeyDown && entry.Event.Key == KeyboardKey.A), Is.EqualTo(1));
            Assert.That(capped.Input.Journal.Any(entry => entry.Event.Kind == InputEventKind.KeyDown && entry.Event.Key == KeyboardKey.B), Is.False, "Key-downs past the FIFO cap are dropped");
            Assert.That(capped.Input.Journal.Count(entry => entry.Event.Kind == InputEventKind.KeyUp && entry.Event.Key == KeyboardKey.A), Is.EqualTo(1), "A key-up still enqueues when the FIFO is at its cap");
        });
    }

    /// <summary>
    /// Verifies that alternating live down/up pairs cannot grow the pending FIFO without bound
    /// while the machine has not yet applied the queue.
    /// </summary>
    [Test]
    public void LiveKeys_AlternatingDownUp_DoesNotGrowQueueWithoutBound()
    {
        var harness = CreateKeyboard();
        for (int i = 0; i < 200; i++)
        {
            harness.Input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
            harness.Input.KeyUp(KeyboardKey.A, KeyboardModifiers.None);
            Assert.That(harness.Input.PendingCount, Is.LessThanOrEqualTo(KeyboardInput.MaxPendingEventsHard));
        }

        Assert.That(harness.Input.PendingCount, Is.LessThanOrEqualTo(KeyboardInput.MaxPendingEventsHard));

        harness.Scheduler.DispatchDue();
        harness.Scheduler.Advance(MillisecondsToCycles(KeyboardInput.LiveStrobeWaitMaxMs) * 4);

        Assert.That(harness.Keyboard.HasKeyDown, Is.False, "The final release must still reach the keyboard");
    }

    /// <summary>
    /// Verifies live key-down, key-up, and <c>$C010</c> AKD ordering, including a second key
    /// pressed while the first is still held.
    /// </summary>
    [Test]
    public void LiveKeys_DownUpAndAkd_FollowHeldKeyOrder()
    {
        var harness = CreateKeyboard();
        harness.Input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
        harness.Scheduler.DispatchDue();

        byte heldA = ReadC010(harness);
        Assert.That(heldA, Is.EqualTo((byte)('a' | 0x80)), "AKD and ASCII while A is down");

        harness.Input.KeyDown(KeyboardKey.LeftShift, KeyboardModifiers.Shift);
        harness.Input.KeyDown(KeyboardKey.B, KeyboardModifiers.Shift);
        harness.Scheduler.DispatchDue();
        harness.Scheduler.Advance(PollCycles);

        Assert.Multiple(() =>
        {
            Assert.That(ReadC000(harness), Is.EqualTo((byte)('B' | 0x80)));
            Assert.That(harness.Keyboard.HasKeyDown, Is.True);
            Assert.That(harness.Keyboard.Modifiers, Is.EqualTo(KeyboardModifiers.Shift));
        });

        harness.Input.KeyUp(KeyboardKey.A, KeyboardModifiers.Shift);
        harness.Scheduler.DispatchDue();
        Assert.That(harness.Keyboard.HasKeyDown, Is.True, "B is still held");

        harness.Input.KeyUp(KeyboardKey.B, KeyboardModifiers.Shift);
        harness.Input.KeyUp(KeyboardKey.LeftShift, KeyboardModifiers.None);
        harness.Scheduler.DispatchDue();

        byte released = ReadC010(harness);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Keyboard.HasKeyDown, Is.False);
            Assert.That(released & 0x80, Is.Zero, "AKD drops after the last matrix key is released");
            Assert.That(harness.Keyboard.Modifiers, Is.EqualTo(KeyboardModifiers.None));
        });
    }

    /// <summary>
    /// Verifies that host auto-repeat is ignored, and that a later press after a missed
    /// key-up is delivered once the host-clock recovery gap has elapsed.
    /// </summary>
    [Test]
    public void LiveKeys_MissedKeyUp_RecoversAfterHostClockGap()
    {
        long hostMs = 0;
        var keyboard = new AppleIIeKeyboard();
        var io = new IOPageDispatcher();
        keyboard.RegisterHandlers(io);
        var scheduler = new ManualScheduler();
        var input = new KeyboardInput(keyboard, scheduler, new InlineDispatcher(), CpuClockHz, () => hostMs);

        input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
        scheduler.DispatchDue();
        Assume.That(keyboard.KeyData, Is.EqualTo((byte)('a' | 0x80)));

        hostMs = 40;
        input.KeyDown(KeyboardKey.A, KeyboardModifiers.Shift);
        scheduler.DispatchDue();
        Assert.That(input.Journal.Count(entry => entry.Event.Kind == InputEventKind.KeyDown), Is.EqualTo(1), "A short-gap repeat is ignored");

        _ = io.Read(0x10, CreateBusAccess());
        hostMs = 40 + KeyboardInput.MissedKeyUpRecoveryMs;
        input.KeyDown(KeyboardKey.A, KeyboardModifiers.None);
        scheduler.DispatchDue();
        scheduler.Advance(PollCycles);

        Assert.Multiple(() =>
        {
            Assert.That(input.Journal.Count(entry => entry.Event.Kind == InputEventKind.KeyDown), Is.EqualTo(2));
            Assert.That(input.Journal.Count(entry => entry.Event.Kind == InputEventKind.KeyUp), Is.EqualTo(1), "Recovery synthesizes the missed key-up");
            Assert.That(keyboard.KeyData, Is.EqualTo((byte)('a' | 0x80)));
            Assert.That(keyboard.HasKeyDown, Is.True);
        });

        input.KeyUp(KeyboardKey.A, KeyboardModifiers.None);
        scheduler.DispatchDue();
        Assert.That(keyboard.HasKeyDown, Is.False);
    }

    /// <summary>
    /// Verifies that a null dispatcher still applies the batch through deferred work.
    /// </summary>
    [Test]
    public void KeyDown_NullDispatcher_AppliesThroughDeferredWork()
    {
        var sink = new FakeSink();
        var scheduler = new ManualScheduler();
        var input = new KeyboardInput(sink, scheduler, dispatcher: null, CpuClockHz);

        input.KeyDown(KeyboardKey.C, KeyboardModifiers.Control);
        Assert.That(sink.Calls, Is.Empty);

        scheduler.DispatchDue();

        Assert.Multiple(() =>
        {
            Assert.That(sink.Calls, Has.Count.EqualTo(1));
            Assert.That(sink.Calls[0].Key, Is.EqualTo(KeyboardKey.C));
            Assert.That(sink.Calls[0].Modifiers, Is.EqualTo(KeyboardModifiers.Control));
        });
    }

    private static void RunTyping(ManualScheduler scheduler)
    {
        scheduler.DispatchDue();
        scheduler.Advance(2_000_000);
    }

    private static (KeyboardInput Input, FakeSink Sink, ManualScheduler Scheduler) Create()
    {
        var sink = new FakeSink();
        var scheduler = new ManualScheduler();
        var input = new KeyboardInput(sink, scheduler, new InlineDispatcher(), CpuClockHz);
        return (input, sink, scheduler);
    }

    private static (KeyboardInput Input, AppleIIeKeyboard Keyboard, IOPageDispatcher Io, ManualScheduler Scheduler) CreateKeyboard()
    {
        var keyboard = new AppleIIeKeyboard { AutoRepeat = false };
        var io = new IOPageDispatcher();
        keyboard.RegisterHandlers(io);
        var scheduler = new ManualScheduler();
        var input = new KeyboardInput(keyboard, scheduler, new InlineDispatcher(), CpuClockHz);
        return (input, keyboard, io, scheduler);
    }

    private static byte ReadC000((KeyboardInput Input, AppleIIeKeyboard Keyboard, IOPageDispatcher Io, ManualScheduler Scheduler) harness) =>
        harness.Io.Read(0x00, CreateBusAccess());

    private static byte ReadC010((KeyboardInput Input, AppleIIeKeyboard Keyboard, IOPageDispatcher Io, ManualScheduler Scheduler) harness) =>
        harness.Io.Read(0x10, CreateBusAccess());

    private static BusAccess CreateBusAccess() =>
        new(
            Address: 0xC000,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);

    private static ulong MillisecondsToCycles(int milliseconds)
    {
        long cycles = (long)(milliseconds * CpuClockHz / 1000.0);
        return cycles < 1 ? 1UL : (ulong)cycles;
    }

    private sealed class FakeSink : IHostKeyboardSink
    {
        public List<Call> Calls { get; } = [];

        public KeyboardModifiers Modifiers { get; private set; }

        public KeyboardKey? Held { get; private set; }

        public bool Ready { get; set; } = true;

        public bool IsReadyForTypedKey => Ready;

        public bool LatchesHostKeyDown(KeyboardKey key, KeyboardModifiers keyModifiers) => CountsAsHeld(key);

        public void OnHostKeyDown(KeyboardKey key, KeyboardModifiers modifiers)
        {
            Calls.Add(new Call(key, modifiers, true, Environment.CurrentManagedThreadId));
            Modifiers = modifiers;
            if (CountsAsHeld(key))
            {
                Held = key;
            }
        }

        public void OnHostKeyUp(KeyboardKey key, KeyboardModifiers modifiers)
        {
            Calls.Add(new Call(key, modifiers, false, Environment.CurrentManagedThreadId));
            Modifiers = modifiers;
            if (Held == key)
            {
                Held = null;
            }
        }

        public bool TryGetKeystroke(char c, out HostKeystroke keystroke)
        {
            if (c is >= 'a' and <= 'z')
            {
                keystroke = new HostKeystroke(KeyboardKey.A + (c - 'a'), KeyboardModifiers.None);
                return true;
            }

            if (c is >= 'A' and <= 'Z')
            {
                keystroke = new HostKeystroke(KeyboardKey.A + (c - 'A'), KeyboardModifiers.Shift);
                return true;
            }

            if (c == '?')
            {
                keystroke = new HostKeystroke(KeyboardKey.Slash, KeyboardModifiers.Shift);
                return true;
            }

            keystroke = default;
            return false;
        }

        public void ReleaseAllTypedKeys()
        {
            Calls.Add(new Call(KeyboardKey.None, Modifiers, false, Environment.CurrentManagedThreadId));
        }

        private bool CountsAsHeld(KeyboardKey key) =>
            key is (>= KeyboardKey.A and <= KeyboardKey.Z)
                or KeyboardKey.Slash
                or KeyboardKey.Return
                or KeyboardKey.Tab
                or KeyboardKey.Backspace;

        public readonly record struct Call(KeyboardKey Key, KeyboardModifiers Modifiers, bool Down, int ThreadId);
    }

    private sealed class InlineDispatcher : IMachineDispatcher
    {
        public bool IsOnMachineThread => true;

        public void Post(Action action) => action();
    }

    private sealed class QueueDispatcher : IMachineDispatcher
    {
        private readonly Queue<Action> actions = new();

        public bool IsOnMachineThread => false;

        public int ThreadId { get; private set; }

        public void Post(Action action) => actions.Enqueue(action);

        public void Run()
        {
            ThreadId = Environment.CurrentManagedThreadId;
            while (actions.Count > 0)
            {
                actions.Dequeue()();
            }
        }
    }

    private sealed class ManualScheduler : IScheduler
    {
        private readonly List<Scheduled> events = [];
        private ulong now;
        private ulong nextId = 1;

        public Cycle Now => now;

        public int PendingEventCount => events.Count(evt => !evt.Consumed);

        public EventHandle ScheduleAt(Cycle due, ScheduledEventKind kind, int priority, Action<IEventContext> callback, object? tag = null)
        {
            ArgumentNullException.ThrowIfNull(callback);
            var handle = new EventHandle(nextId++);
            events.Add(new Scheduled(handle, due, kind, priority, callback));
            return handle;
        }

        public EventHandle ScheduleAfter(Cycle delta, ScheduledEventKind kind, int priority, Action<IEventContext> callback, object? tag = null) =>
            ScheduleAt(now + delta, kind, priority, callback, tag);

        public bool Cancel(EventHandle handle)
        {
            Scheduled? match = events.FirstOrDefault(evt => evt.Handle == handle && !evt.Consumed);
            if (match is null)
            {
                return false;
            }

            match.Consumed = true;
            return true;
        }

        public void Advance(Cycle delta)
        {
            if (delta == 0)
            {
                return;
            }

            ulong target = now + delta;
            DispatchUntil(target);
            now = target;
        }

        public void DispatchDue() => DispatchUntil(now);

        public Cycle? PeekNextDue()
        {
            Scheduled? next = FindNext(ulong.MaxValue);
            return next is null ? null : next.Due;
        }

        public bool JumpToNextEventAndDispatch()
        {
            Scheduled? next = FindNext(ulong.MaxValue);
            if (next is null)
            {
                return false;
            }

            if (next.Due > now)
            {
                now = next.Due;
            }

            DispatchUntil(now);
            return true;
        }

        public void FlushPending(bool keepDeferredWork = true)
        {
            foreach (Scheduled evt in events)
            {
                if (!evt.Consumed
                    && (!keepDeferredWork || evt.Kind != ScheduledEventKind.DeferredWork))
                {
                    evt.Consumed = true;
                }
            }
        }

        public void Reset()
        {
            events.Clear();
            now = 0;
        }

        private void DispatchUntil(ulong target)
        {
            while (FindNext(target) is Scheduled next)
            {
                next.Consumed = true;
                if (next.Due > now)
                {
                    now = next.Due;
                }

                next.Callback(null!);
            }
        }

        private Scheduled? FindNext(ulong target)
        {
            Scheduled? next = null;
            foreach (Scheduled evt in events)
            {
                if (evt.Consumed || evt.Due > target)
                {
                    continue;
                }

                if (next is null
                    || evt.Due < next.Due
                    || (evt.Due == next.Due && evt.Priority < next.Priority)
                    || (evt.Due == next.Due && evt.Priority == next.Priority && evt.Handle.Id < next.Handle.Id))
                {
                    next = evt;
                }
            }

            return next;
        }

        private sealed class Scheduled(EventHandle handle, ulong due, ScheduledEventKind kind, int priority, Action<IEventContext> callback)
        {
            public EventHandle Handle { get; } = handle;

            public ulong Due { get; } = due;

            public ScheduledEventKind Kind { get; } = kind;

            public int Priority { get; } = priority;

            public Action<IEventContext> Callback { get; } = callback;

            public bool Consumed { get; set; }
        }
    }
}