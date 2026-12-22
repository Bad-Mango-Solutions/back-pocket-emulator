// <copyright file="Composite560OutTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Diagnostics;
using System.Runtime.CompilerServices;

/// <summary>
/// Tests composite dot generation, the burst copy, the no-aux fallback, and generation cost.
/// </summary>
[TestFixture]
public sealed class Composite560OutTests
{
    private const int GlyphRows = 8;
    private static volatile byte signalSink;

    /// <summary>
    /// The signal is 192 lines of 560 dots packed LSB-first into 9 words, with the tail clear.
    /// </summary>
    [Test]
    public void Signal_PacksDotsLsbFirst_AndClearsTheTail()
    {
        var signal = new Composite560Signal();
        Assert.Multiple(() =>
        {
            Assert.That(signal.DotsPerLine, Is.EqualTo(Composite560Signal.ActiveDotsPerLine));
            Assert.That(signal.DotsPerLine, Is.EqualTo(560));
            Assert.That(signal.Lines, Is.EqualTo(ScannerAddress.DisplayLines));
            Assert.That(signal.StrideWords, Is.EqualTo(Composite560Signal.WordsPerLine));
            Assert.That(signal.StrideWords, Is.EqualTo(9));
            Assert.That(1 << Composite560Signal.WordShift, Is.EqualTo(Composite560Signal.BitsPerWord));
            Assert.That(signal.Dots.Length, Is.EqualTo(ScannerAddress.DisplayLines * signal.StrideWords));
            Assert.That(signal.LineFlags.Length, Is.EqualTo(ScannerAddress.DisplayLines));
            Assert.That(signal.Sequence, Is.Zero);
            Assert.That(signal.Cycle, Is.Zero);
        });

        var scan = new ScanFrame();
        scan.Fetches.Fill(new ScanFetch(0x7F, 0, false, ScanMode.Text40));
        new Composite560Out().GenerateSignal(scan, signal);

        int storedBits = signal.StrideWords * Composite560Signal.BitsPerWord;
        Assert.Multiple(() =>
        {
            Assert.That(Dot(signal, 0, 0), Is.True);
            Assert.That(Dot(signal, 0, signal.DotsPerLine - 1), Is.True);
            Assert.That(Dot(signal, ScannerAddress.DisplayLines - 1, 0), Is.True);
            for (int bit = signal.DotsPerLine; bit < storedBits; bit++)
            {
                Assert.That(StoredBit(signal, 0, bit), Is.False, $"tail bit {bit}");
                Assert.That(StoredBit(signal, ScannerAddress.DisplayLines - 1, bit), Is.False, $"last line tail bit {bit}");
            }
        });

        byte[] bytes = signal.GetDotBytes().ToArray();
        ulong firstWord = signal.Dots.Span[0];
        Assert.Multiple(() =>
        {
            Assert.That(bytes.Length, Is.EqualTo(signal.Dots.Length * sizeof(ulong)));
            Assert.That(bytes[0], Is.EqualTo((byte)firstWord));
            Assert.That(bytes[1], Is.EqualTo((byte)(firstWord >> 8)));
            Assert.That(bytes[0], Is.EqualTo(0xFF));
        });
    }

    /// <summary>
    /// A second generation replaces every dot, and null arguments are rejected.
    /// </summary>
    [Test]
    public void GenerateSignal_ReplacesEveryDot_AndRejectsNull()
    {
        var output = new Composite560Out();
        var scan = new ScanFrame();
        scan.Fetches.Fill(new ScanFetch(0x7F, 0, false, ScanMode.Text40));
        scan.LineFlagBuffer.Fill(ScanlineFlags.ColorBurst);
        var signal = new Composite560Signal();
        output.GenerateSignal(scan, signal);
        ulong[] first = signal.Dots.ToArray();
        output.GenerateSignal(scan, signal);

        Assert.That(signal.Dots.ToArray(), Is.EqualTo(first));

        scan.Fetches.Clear();
        scan.LineFlagBuffer.Clear();
        output.GenerateSignal(scan, signal);
        Assert.Multiple(() =>
        {
            Assert.That(signal.Dots.ToArray(), Is.All.Zero);
            Assert.That(signal.LineFlags.ToArray(), Is.All.EqualTo(ScanlineFlags.None));
        });

        Assert.Throws<ArgumentNullException>(() => output.GenerateSignal(null!, signal));
        Assert.Throws<ArgumentNullException>(() => output.GenerateSignal(scan, null!));
    }

    /// <summary>
    /// Forty-column text doubles seven glyph dots, bit 6 first, and ignores auxiliary bits.
    /// </summary>
    [Test]
    public void Text40_DoublesGlyphDots_Bit6First_AndIgnoresAux()
    {
        Composite560Signal signal = GenerateFetch(0, new ScanFetch(0x40, 0x01, false, ScanMode.Text40));
        Composite560Signal low = GenerateFetch(0, new ScanFetch(0x01, 0x7F, false, ScanMode.Text40));
        Composite560Signal both = GenerateFetch(0, new ScanFetch(0x55, 0x2A, false, ScanMode.Text40));

        Assert.Multiple(() =>
        {
            AssertDots(signal, 0, 0, "11000000000000");
            AssertDots(low, 0, 0, "00000000000011");
            AssertDots(both, 0, 0, "11001100110011");
        });
    }

    /// <summary>
    /// Eighty-column text emits seven auxiliary dots, then seven main dots, bit 6 first.
    /// </summary>
    [Test]
    public void Text80_InterleavesAuxThenMain_Bit6First()
    {
        Composite560Signal signal = GenerateFetch(0, new ScanFetch(0x55, 0x2A, false, ScanMode.Text80));
        Composite560Signal edges = GenerateFetch(4, new ScanFetch(0x01, 0x40, false, ScanMode.Text80));
        int origin = 4 * Composite560Signal.DotsPerFetch;

        Assert.Multiple(() =>
        {
            AssertDots(signal, 0, 0, "01010101010101");
            AssertDots(edges, 0, origin, "10000000000001");
            Assert.That(Dot(edges, 0, origin - 1), Is.False);
            Assert.That(Dot(edges, 0, origin + Composite560Signal.DotsPerFetch), Is.False);
            Assert.That(StoredBit(edges, 0, 63), Is.False);
            Assert.That(StoredBit(edges, 0, 64), Is.False);
        });
    }

    /// <summary>
    /// Hi-res doubles bits 0–6. Bit 7 delays by one dot and repeats the previous fetch's last dot.
    /// The delay stays on the line.
    /// </summary>
    [Test]
    public void HiRes_DelaysOnBit7_AndCarriesTheLastDot()
    {
        Composite560Signal plain = Generate(
            (0, 0, new ScanFetch(0x01, 0, false, ScanMode.HiRes)),
            (0, 1, new ScanFetch(0x40, 0, false, ScanMode.HiRes)));
        Composite560Signal delayed = Generate(
            (0, 0, new ScanFetch(0x40, 0, false, ScanMode.HiRes)),
            (0, 1, new ScanFetch(0x00, 0, true, ScanMode.HiRes)),
            (0, 2, new ScanFetch(0x40, 0, true, ScanMode.HiRes)),
            (0, 3, new ScanFetch(0x00, 0, true, ScanMode.HiRes)));
        Composite560Signal columnZero = GenerateFetch(0, new ScanFetch(0x01, 0, true, ScanMode.HiRes));

        var crossing = new ScanFrame();
        SetFetch(crossing, 0, ScannerAddress.FetchesPerLine - 1, new ScanFetch(0x01, 0, false, ScanMode.Text40));
        SetFetch(crossing, 1, 0, new ScanFetch(0x01, 0, true, ScanMode.HiRes));
        Composite560Signal nextLine = Generate(crossing);
        int last = Composite560Signal.ActiveDotsPerLine;

        Assert.Multiple(() =>
        {
            AssertDots(plain, 0, 0, "11000000000000");
            AssertDots(plain, 0, Composite560Signal.DotsPerFetch, "00000000000011");
            AssertDots(columnZero, 0, 0, "01100000000000");
            AssertDots(delayed, 0, 0, "00000000000011");
            AssertDots(delayed, 0, Composite560Signal.DotsPerFetch, "10000000000000");
            AssertDots(delayed, 0, 2 * Composite560Signal.DotsPerFetch, "00000000000001");
            AssertDots(delayed, 0, 3 * Composite560Signal.DotsPerFetch, "10000000000000");
            Assert.That(Dot(nextLine, 0, last - 2), Is.True);
            Assert.That(Dot(nextLine, 0, last - 1), Is.True);
            AssertDots(nextLine, 1, 0, "01100000000000");
        });
    }

    /// <summary>
    /// Lo-res repeats the selected nibble in phase with absolute x. The high nibble starts at row 4.
    /// </summary>
    [Test]
    public void LoRes_PhaseLocksTheNibbleToX()
    {
        Composite560Signal low = Generate(
            (0, 0, new ScanFetch(0x01, 0, false, ScanMode.LoRes)),
            (0, 1, new ScanFetch(0x01, 0, false, ScanMode.LoRes)),
            (0, 2, new ScanFetch(0x08, 0, false, ScanMode.LoRes)));
        Composite560Signal rows = Generate(
            (0, 0, new ScanFetch(0x10, 0, false, ScanMode.LoRes)),
            (3, 0, new ScanFetch(0x10, 0, false, ScanMode.LoRes)),
            (4, 0, new ScanFetch(0x10, 0, false, ScanMode.LoRes)),
            (7, 0, new ScanFetch(0x10, 0, false, ScanMode.LoRes)),
            (8, 0, new ScanFetch(0x10, 0, false, ScanMode.LoRes)));

        Assert.Multiple(() =>
        {
            AssertDots(low, 0, 0, "10001000100010");
            AssertDots(low, 0, Composite560Signal.DotsPerFetch, "00100010001000");
            AssertDots(low, 0, 2 * Composite560Signal.DotsPerFetch, "00010001000100");
            AssertDots(rows, 0, 0, "00000000000000");
            AssertDots(rows, 3, 0, "00000000000000");
            AssertDots(rows, 4, 0, "10001000100010");
            AssertDots(rows, 7, 0, "10001000100010");
            AssertDots(rows, 8, 0, "00000000000000");
        });
    }

    /// <summary>
    /// Double lo-res places seven auxiliary dots before seven main dots.
    /// The auxiliary nibble is rotated one bit left, so the same nibble matches on both halves.
    /// </summary>
    [Test]
    public void DoubleLoRes_RotatesAuxLeft_AndMatchesTheSameNibble()
    {
        Composite560Signal same = Generate(
            (0, 0, new ScanFetch(0x01, 0x01, false, ScanMode.DoubleLoRes)),
            (0, 1, new ScanFetch(0x01, 0x01, false, ScanMode.DoubleLoRes)));
        Composite560Signal high = Generate(
            (0, 0, new ScanFetch(0x10, 0x10, false, ScanMode.DoubleLoRes)),
            (4, 0, new ScanFetch(0x10, 0x10, false, ScanMode.DoubleLoRes)),
            (7, 0, new ScanFetch(0x10, 0x10, false, ScanMode.DoubleLoRes)),
            (8, 0, new ScanFetch(0x10, 0x10, false, ScanMode.DoubleLoRes)));

        Assert.Multiple(() =>
        {
            AssertDots(same, 0, 0, "01000100100010");
            AssertDots(same, 0, Composite560Signal.DotsPerFetch, "00010000001000");
            Assert.That(Half(same, 0, 0), Is.EqualTo(Half(same, 0, GroupDots())));
            Assert.That(Half(same, 0, Composite560Signal.DotsPerFetch), Is.EqualTo(Half(same, 0, Composite560Signal.DotsPerFetch + GroupDots())));
            AssertDots(high, 0, 0, "00000000000000");
            AssertDots(high, 4, 0, "01000100100010");
            AssertDots(high, 7, 0, "01000100100010");
            AssertDots(high, 8, 0, "00000000000000");
        });
    }

    /// <summary>
    /// Double hi-res emits auxiliary bits 0–6, then main bits 0–6. Bit 7 does not delay the dots.
    /// </summary>
    [Test]
    public void DoubleHiRes_InterleavesAuxThenMain_AndIgnoresBit7()
    {
        Composite560Signal plain = GenerateFetch(0, new ScanFetch(0x40, 0x01, false, ScanMode.DoubleHiRes));
        Composite560Signal delayed = GenerateFetch(0, new ScanFetch(0x40, 0x01, true, ScanMode.DoubleHiRes));

        Assert.Multiple(() =>
        {
            AssertDots(plain, 0, 0, "10000000000001");
            AssertDots(delayed, 0, 0, "10000000000001");
        });
    }

    /// <summary>
    /// A fetch's own mode selects its dots, including a change at column 20 and a carry into hi-res.
    /// </summary>
    [Test]
    public void MidLineModeChange_FollowsEachFetch()
    {
        Composite560Signal signal = Generate(
            (0, 0, new ScanFetch(0x01, 0, false, ScanMode.Text40)),
            (0, 1, new ScanFetch(0x00, 0, true, ScanMode.HiRes)),
            (0, 2, new ScanFetch(0x01, 0, false, ScanMode.LoRes)),
            (0, 3, new ScanFetch(0x02, 0x01, true, ScanMode.DoubleHiRes)),
            (0, 4, new ScanFetch(0x01, 0x40, false, ScanMode.Text80)),
            (0, 5, new ScanFetch(0x01, 0x01, false, ScanMode.DoubleLoRes)),
            (0, 19, new ScanFetch(0x01, 0, false, ScanMode.LoRes)),
            (0, 20, new ScanFetch(0x40, 0x7F, false, ScanMode.Text40)));

        Assert.Multiple(() =>
        {
            AssertDots(signal, 0, At(0), "00000000000011");
            AssertDots(signal, 0, At(1), "10000000000000");
            AssertDots(signal, 0, At(2), "10001000100010");
            AssertDots(signal, 0, At(3), "10000000100000");
            AssertDots(signal, 0, At(4), "10000000000001");
            AssertDots(signal, 0, At(5), "00010000001000");
            AssertDots(signal, 0, At(19), "00100010001000");
            AssertDots(signal, 0, At(20), "11000000000000");
        });
    }

    /// <summary>
    /// The signal copies the scan's line flags. Mixed text rows keep burst and gain the text flag.
    /// A mid-frame TEXT flip moves both bits on the following line. The flags are not recomputed
    /// from the fetch mode.
    /// </summary>
    [Test]
    public void BurstGate_CopiesTheScan_IncludingMixedRowsAndAMidFrameFlip()
    {
        var handBuilt = new ScanFrame();
        FillLine(handBuilt, 0, new ScanFetch(0x40, 0, false, ScanMode.Text40));
        FillLine(handBuilt, 1, new ScanFetch(0x01, 0, false, ScanMode.HiRes));
        handBuilt.LineFlagBuffer[0] = ScanlineFlags.ColorBurst;
        handBuilt.LineFlagBuffer[1] = ScanlineFlags.None;
        Composite560Signal copied = Generate(handBuilt);

        DisplaySwitchState graphics = DisplaySwitchState.Default.With(DisplaySwitch.Text, false);
        DisplaySwitchState mixed = graphics.With(DisplaySwitch.HiRes, true).With(DisplaySwitch.Mixed, true);
        Composite560Signal text = Generate(Scan(CreateFrame(DisplaySwitchState.Default)));
        Composite560Signal picture = Generate(Scan(CreateFrame(graphics)));
        Composite560Signal mixedSignal = Generate(Scan(CreateFrame(
            mixed,
            fill: state =>
            {
                ushort hiresAddress = ScannerAddress.ComputeFetch(159, 0, mixed);
                ushort textAddress = ScannerAddress.ComputeFetch(160, 0, mixed);
                state.MainBuffer[hiresAddress - Pocket2CapturedState.BaseAddress] = 0x02;
                state.MainBuffer[textAddress - Pocket2CapturedState.BaseAddress] = 0xC1;
                SetGlyph(state.GlyphBuffer, 0xC1, 0x40);
            })));
        Composite560Signal flipped = Generate(Scan(CreateFrame(
            DisplaySwitchState.Default,
            [new DisplaySwitchEvent(FetchCycle(100, 0), DisplaySwitch.Text, false)])));
        Composite560Signal flippedInBlanking = Generate(Scan(CreateFrame(
            DisplaySwitchState.Default,
            [new DisplaySwitchEvent(BurstCycle(100), DisplaySwitch.Text, false)])));

        Assert.Multiple(() =>
        {
            Assert.That(copied.LineFlags.Span[0], Is.EqualTo(ScanlineFlags.ColorBurst));
            Assert.That(copied.LineFlags.Span[1], Is.EqualTo(ScanlineFlags.None));
            Assert.That(text.LineFlags.ToArray(), Is.All.EqualTo(ScanlineFlags.Text));
            Assert.That(picture.LineFlags.ToArray(), Is.All.EqualTo(ScanlineFlags.ColorBurst | ScanlineFlags.LoRes));
            AssertDots(mixedSignal, 159, 0, "00110000000000");
            AssertDots(mixedSignal, 160, 0, "11000000000000");
            Assert.That(flipped.LineFlags.Span[100], Is.EqualTo(ScanlineFlags.Text));
            Assert.That(flipped.LineFlags.Span[101], Is.EqualTo(ScanlineFlags.ColorBurst | ScanlineFlags.LoRes));
            Assert.That(flippedInBlanking.LineFlags.Span[99], Is.EqualTo(ScanlineFlags.Text));
            Assert.That(flippedInBlanking.LineFlags.Span[100], Is.EqualTo(ScanlineFlags.ColorBurst | ScanlineFlags.LoRes));
            for (int y = 0; y < 160; y++)
            {
                Assert.That(mixedSignal.LineFlags.Span[y], Is.EqualTo(ScanlineFlags.ColorBurst), $"mixed {y}");
            }

            for (int y = 160; y < ScannerAddress.DisplayLines; y++)
            {
                Assert.That(
                    mixedSignal.LineFlags.Span[y],
                    Is.EqualTo(ScanlineFlags.ColorBurst | ScanlineFlags.Text),
                    $"mixed {y}");
            }
        });

        for (int y = 0; y < ScannerAddress.DisplayLines; y++)
        {
            ScanlineFlags expected = y > 100 ? ScanlineFlags.ColorBurst | ScanlineFlags.LoRes : ScanlineFlags.Text;
            Assert.That(flipped.LineFlags.Span[y], Is.EqualTo(expected), $"line {y}");
        }
    }

    /// <summary>
    /// Inverse, flash, NOFLASH, ALTCHAR, and the captured glyph table show up in the dots.
    /// </summary>
    [Test]
    public void GlyphRules_AppearInTheDots()
    {
        const byte flashing = 0x41;
        const byte glyph = 0x0F;
        Composite560Signal shown = Generate(Scan(GlyphFrame(flashing, glyph, flashOn: true, noFlash: false, altChar: false)));
        Composite560Signal hidden = Generate(Scan(GlyphFrame(flashing, glyph, flashOn: false, noFlash: false, altChar: false)));
        Composite560Signal suppressed = Generate(Scan(GlyphFrame(flashing, glyph, flashOn: true, noFlash: true, altChar: false)));
        Composite560Signal wide = Generate(Scan(GlyphFrame(
            flashing,
            glyph,
            flashOn: true,
            noFlash: false,
            altChar: false,
            column80: true,
            hasAux: true)));

        const byte code = 0xC1;
        Composite560Signal primary = Generate(Scan(AltFrame(code, primaryBits: 0x11, alternateBits: 0x22, altChar: false)));
        Composite560Signal alternate = Generate(Scan(AltFrame(code, primaryBits: 0x11, alternateBits: 0x22, altChar: true)));
        Composite560Signal normal = Generate(Scan(GlyphFrame(0xC1, 0x55, flashOn: false, noFlash: false, altChar: false)));
        Composite560Signal inverse = Generate(Scan(GlyphFrame(0x01, 0x2A, flashOn: false, noFlash: false, altChar: false)));

        Assert.Multiple(() =>
        {
            AssertDots(shown, 0, 0, "11111100000000");
            AssertDots(hidden, 0, 0, "00000011111111");
            AssertDots(suppressed, 0, 0, "00000011111111");
            AssertDots(wide, 0, 0, "11100001110000");
            AssertDots(primary, 0, 0, "00001100000011");
            AssertDots(alternate, 0, 0, "00110000001100");
            AssertDots(normal, 0, 0, "11001100110011");
            AssertDots(inverse, 0, 0, "00110011001100");
        });
    }

    /// <summary>
    /// Without auxiliary memory the scanner records 40-column text, and generation follows that mode.
    /// </summary>
    [Test]
    public void Text80WithoutAux_GeneratesFortyColumnDots()
    {
        const byte glyph = 0x55;
        DisplaySwitchState text80 = DisplaySwitchState.Default.With(DisplaySwitch.Col80, true);
        CapturedFrame<Pocket2CapturedState> wide = CreateFrame(
            text80,
            hasAux: false,
            fill: state =>
            {
                state.MainBuffer[0] = 0xC1;
                state.AuxBuffer[0] = 0xC2;
                SetGlyph(state.GlyphBuffer, 0xC1, glyph);
                SetGlyph(state.GlyphBuffer, 0xC2, 0x2A);
            });
        CapturedFrame<Pocket2CapturedState> narrow = CreateFrame(
            DisplaySwitchState.Default,
            hasAux: false,
            fill: state =>
            {
                state.MainBuffer[0] = 0xC1;
                SetGlyph(state.GlyphBuffer, 0xC1, glyph);
            });

        ScanFrame wideScan = Scan(wide);
        Composite560Signal fallback = Generate(wideScan);
        Composite560Signal text40 = Generate(Scan(narrow));

        Assert.Multiple(() =>
        {
            Assert.That(wideScan.Line(0)[0].Mode, Is.EqualTo(ScanMode.Text40));
            Assert.That(wideScan.Line(0)[0].AuxBits, Is.Zero);
            AssertDots(fallback, 0, 0, "11001100110011");
            Assert.That(fallback.Dots.ToArray(), Is.EqualTo(text40.Dots.ToArray()));
            Assert.That(fallback.LineFlags.ToArray(), Is.EqualTo(text40.LineFlags.ToArray()));
        });
    }

    /// <summary>
    /// Signal generation allocates nothing over 1,000 iterations after warm-up.
    /// </summary>
    [Test]
    public void GenerateSignal_AllocatesZeroBytes_For1000IterationsAfterWarmup()
    {
        ScanFrame scan = CreateExerciseScan();
        var output = new Composite560Out();
        var destination = new Composite560Signal();
        for (int i = 0; i < 32; i++)
        {
            output.GenerateSignal(scan, destination);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            output.GenerateSignal(scan, destination);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        signalSink = (byte)destination.DotBuffer[0];
        Assert.That(allocated, Is.Zero);
    }

    /// <summary>
    /// Measures one generation and enforces the 40 µs budget in the perf category.
    /// </summary>
    /// <remarks>
    /// Under default tiered compilation the timed loop stays in tier-0 code. This probe re-runs
    /// itself in a child process with <c>DOTNET_TieredCompilation=0</c>, matching the scan probe.
    /// The child warms generation for a quarter second, then reports the median of several batches.
    /// </remarks>
    [Test]
    [Category("Perf")]
    [Explicit("Non-CI perf probe for signal generation cost.")]
    public void GenerateSignal_PerCallCost_IsAtMostFortyMicroseconds()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") != "0")
        {
            RunOptimizedProbe();
            return;
        }

        ScanFrame scan = CreateExerciseScan();
        var output = new Composite560Out();
        var destination = new Composite560Signal();
        const int batch = 64;
        const int measuredBatches = 11;

        long warmupStart = Stopwatch.GetTimestamp();
        long warmupTicks = Stopwatch.Frequency / 4;
        while (Stopwatch.GetTimestamp() - warmupStart < warmupTicks)
        {
            _ = TimeGenerateBatch(output, scan, destination, batch);
        }

        var samples = new double[measuredBatches];
        for (int call = 0; call < measuredBatches; call++)
        {
            long ticks = TimeGenerateBatch(output, scan, destination, batch);
            samples[call] = ticks * (1_000_000d / Stopwatch.Frequency) / batch;
        }

        Array.Sort(samples);
        double median = samples[measuredBatches / 2];
        string report =
            $"Signal generation cost: {median:F2} µs/call (median of {measuredBatches} optimized batches; min {samples[0]:F2}, max {samples[measuredBatches - 1]:F2}; sink {signalSink:X2})";
        Console.WriteLine(report);
        TestContext.Out.WriteLine(report);
        Assert.That(median, Is.LessThanOrEqualTo(40d));
    }

    /// <summary>
    /// Re-runs this probe in a child process compiled with tiered compilation off.
    /// </summary>
    private static void RunOptimizedProbe()
    {
        string assemblyPath = typeof(Composite560OutTests).Assembly.Location;
        const string filter =
            "FullyQualifiedName=BadMango.Emulator.Devices.Tests.Composite560OutTests.GenerateSignal_PerCallCost_IsAtMostFortyMicroseconds";
        var start = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("test");
        start.ArgumentList.Add(assemblyPath);
        start.ArgumentList.Add("--filter");
        start.ArgumentList.Add(filter);
        start.ArgumentList.Add("--nologo");
        start.ArgumentList.Add("--logger");
        start.ArgumentList.Add("console;verbosity=detailed");
        start.Environment["DOTNET_TieredCompilation"] = "0";

        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException("Failed to start the optimized signal probe.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("Optimized signal probe did not finish within 120 seconds.");
        }

        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        TestContext.Out.WriteLine(stdout);
        if (stderr.Length > 0)
        {
            TestContext.Out.WriteLine(stderr);
        }

        Assert.That(process.ExitCode, Is.Zero, stdout + stderr);
    }

    /// <summary>
    /// Times one batch of generations. The sink read keeps the write from being removed.
    /// </summary>
    /// <param name="output">The generator under test.</param>
    /// <param name="scan">The scan to replay.</param>
    /// <param name="destination">The reused signal.</param>
    /// <param name="count">How many generations to time.</param>
    /// <returns>Elapsed timestamp ticks.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long TimeGenerateBatch(Composite560Out output, ScanFrame scan, Composite560Signal destination, int count)
    {
        byte sink = 0;
        long started = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            output.GenerateSignal(scan, destination);
            sink ^= (byte)destination.DotBuffer[0];
        }

        long elapsed = Stopwatch.GetTimestamp() - started;
        signalSink = sink;
        return elapsed;
    }

    private static ScanFrame CreateExerciseScan()
    {
        var scan = new ScanFrame();
        ScanMode[] modes =
        [
            ScanMode.Text40,
            ScanMode.Text80,
            ScanMode.LoRes,
            ScanMode.DoubleLoRes,
            ScanMode.HiRes,
            ScanMode.DoubleHiRes,
        ];
        Span<ScanFetch> fetches = scan.Fetches;
        for (int i = 0; i < fetches.Length; i++)
        {
            ScanMode mode = modes[i % modes.Length];
            fetches[i] = new ScanFetch((byte)((i * 17) + 3), (byte)(i * 9), mode == ScanMode.HiRes && (i & 1) == 0, mode);
        }

        Span<ScanlineFlags> flags = scan.LineFlagBuffer;
        for (int y = 0; y < flags.Length; y++)
        {
            flags[y] = (y & 1) == 0 ? ScanlineFlags.ColorBurst : ScanlineFlags.None;
        }

        return scan;
    }

    private static int At(int column) => column * Composite560Signal.DotsPerFetch;

    private static int GroupDots() => Composite560Signal.DotsPerFetch / 2;

    private static string Half(Composite560Signal signal, int y, int x)
    {
        int count = GroupDots();
        var text = new char[count];
        for (int i = 0; i < count; i++)
        {
            text[i] = Dot(signal, y, x + i) ? '1' : '0';
        }

        return new string(text);
    }

    private static void AssertDots(Composite560Signal signal, int y, int x, string expected)
    {
        Assert.That(expected.Length, Is.EqualTo(Composite560Signal.DotsPerFetch));
        for (int i = 0; i < expected.Length; i++)
        {
            bool on = Dot(signal, y, x + i);
            bool want = expected[i] == '1';
            Assert.That(on, Is.EqualTo(want), $"y {y} dot {x + i} expected {expected}");
        }
    }

    private static bool Dot(Composite560Signal signal, int y, int x) =>
        StoredBit(signal, y, x);

    private static bool StoredBit(Composite560Signal signal, int y, int bit)
    {
        int word = (y * signal.StrideWords) + (bit >> Composite560Signal.WordShift);
        return ((signal.Dots.Span[word] >> (bit & Composite560Signal.WordMask)) & 1UL) != 0;
    }

    private static Composite560Signal GenerateFetch(int column, ScanFetch fetch)
    {
        var scan = new ScanFrame();
        SetFetch(scan, 0, column, fetch);
        return Generate(scan);
    }

    private static Composite560Signal Generate(params (int Y, int Column, ScanFetch Fetch)[] fetches)
    {
        var scan = new ScanFrame();
        foreach ((int y, int column, ScanFetch fetch) in fetches)
        {
            SetFetch(scan, y, column, fetch);
        }

        return Generate(scan);
    }

    private static Composite560Signal Generate(ScanFrame scan)
    {
        var signal = new Composite560Signal();
        new Composite560Out().GenerateSignal(scan, signal);
        return signal;
    }

    private static void FillLine(ScanFrame scan, int y, ScanFetch fetch)
    {
        int row = y * ScannerAddress.FetchesPerLine;
        Span<ScanFetch> fetches = scan.Fetches;
        for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
        {
            fetches[row + column] = fetch;
        }
    }

    private static void SetFetch(ScanFrame scan, int y, int column, ScanFetch fetch) =>
        scan.Fetches[(y * ScannerAddress.FetchesPerLine) + column] = fetch;

    private static ScanFrame Scan(CapturedFrame<Pocket2CapturedState> frame)
    {
        var destination = new ScanFrame();
        new Pocket2VideoScanner().Scan(frame, destination);
        return destination;
    }

    private static CapturedFrame<Pocket2CapturedState> GlyphFrame(
        byte charCode,
        byte bits,
        bool flashOn,
        bool noFlash,
        bool altChar,
        bool column80 = false,
        bool hasAux = false)
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.NoFlash1, noFlash)
            .With(DisplaySwitch.NoFlash2, noFlash)
            .With(DisplaySwitch.AltCharSet, altChar)
            .With(DisplaySwitch.Col80, column80);
        return CreateFrame(
            start,
            hasAux: hasAux,
            flashOn: flashOn,
            fill: state =>
            {
                state.MainBuffer[0] = charCode;
                state.AuxBuffer[0] = charCode;
                SetGlyph(state.GlyphBuffer, charCode, bits, altChar);
            });
    }

    private static CapturedFrame<Pocket2CapturedState> AltFrame(byte charCode, byte primaryBits, byte alternateBits, bool altChar)
    {
        DisplaySwitchState start = DisplaySwitchState.Default
            .With(DisplaySwitch.NoFlash2, false)
            .With(DisplaySwitch.AltCharSet, altChar);
        return CreateFrame(
            start,
            fill: state =>
            {
                state.MainBuffer[0] = charCode;
                SetGlyph(state.GlyphBuffer, charCode, primaryBits, altChar: false);
                SetGlyph(state.GlyphBuffer, charCode, alternateBits, altChar: true);
            });
    }

    private static void SetGlyph(Span<byte> glyphs, byte charCode, byte bits, bool altChar = false)
    {
        int bank = altChar ? CharacterDevice.CharacterSetSize : 0;
        for (int row = 0; row < GlyphRows; row++)
        {
            glyphs[bank + (charCode * GlyphRows) + row] = bits;
        }
    }

    private static CapturedFrame<Pocket2CapturedState> CreateFrame(
        DisplaySwitchState start,
        DisplaySwitchEvent[]? events = null,
        bool hasAux = false,
        bool flashOn = false,
        Action<Pocket2CapturedState>? fill = null)
    {
        DisplaySwitchEvent[] log = events ?? [];
        var slot = new DisplaySwitchLogSlot(Math.Max(log.Length, 1));
        slot.Reset(start);
        slot.CapturedState.HasAux = hasAux;
        slot.CapturedState.FlashOn = flashOn;
        fill?.Invoke(slot.CapturedState);
        return new CapturedFrame<Pocket2CapturedState>(
            1,
            1,
            0,
            slot.CapturedState,
            log,
            log.Length,
            false);
    }

    private static uint FetchCycle(int y, int column) =>
        (uint)((ScannerAddress.VBlankLines + y) * ScannerAddress.CyclesPerLine)
        + (uint)ScannerAddress.HorizontalBlankCycles
        + (uint)column;

    private static uint BurstCycle(int y) =>
        (uint)((ScannerAddress.VBlankLines + y) * ScannerAddress.CyclesPerLine)
        + (uint)ScannerAddress.ColorBurstCycle;
}