// <copyright file="RgbOut.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using Interfaces;

/// <summary>
/// Colors the shared scan the way the Video-7 RGB card does and emits finished BGRA.
/// </summary>
/// <remarks>
/// <para>
/// Each fetch becomes <see cref="RgbSignal.PixelsPerFetch"/> pixels. The mode on that fetch
/// decides the colors, so a switch that changes mode mid-line changes the pixels mid-line.
/// The palette lives in this output: color numbers index <see cref="Video7RgbColors"/>.
/// </para>
/// <para>
/// Text reads bit 6 as the leftmost dot. Graphics reads bit 0 as the leftmost dot.
/// Forty-column text and hi-res double each bit. Eighty-column text places seven auxiliary
/// dots before seven main dots. Double lo-res rotates the auxiliary nibble one bit left.
/// Six-color hi-res uses bit 7 as a palette select and does not delay the byte.
/// The default 6-color decode is selective fill.
/// </para>
/// <para>
/// Double hi-res uses the mode register on that fetch: 0 is 140×192 color, 1 is 160×192
/// color, 2 is mixed 560 mono and 140 color, and 3 is 560×192 monochrome. 140-mode and
/// mixed lines decode across the whole 560-dot line because 4-bit color pixels cross
/// byte and fetch boundaries. A mode-register change mid-pixel colors each dot with the
/// mode of the fetch that holds that dot.
/// </para>
/// <para>
/// <see cref="GenerateSignal"/> allocates nothing and keeps no per-frame state. After the
/// hub attaches this output, <see cref="IVideoSignalSource{TSignal}"/> acquires and
/// <see cref="RequestFrame"/> go through that hub.
/// </para>
/// </remarks>
public sealed class RgbOut : IVideoSignalSource<IRgbSignal>
{
    private const int NibbleBits = 4;
    private const int NibbleMask = (1 << NibbleBits) - 1;
    private const int GlyphDots = 7;
    private const int HiResColumns = ScannerAddress.FetchesPerLine * GlyphDots;
    private const int HiNibbleShift = 4;
    private const int DoubleHiResBytesPerLine = ScannerAddress.FetchesPerLine * 2;
    private const int ColorPixelDots = 4;
    private const byte Bit7Mask = 0x80;
    private const byte SevenBitMask = 0x7F;

    private Action<ulong>[] frameReadyHandlers = [];
    private VideoPipelineHub<Pocket2CapturedState>? hub;
    private IHubOutput? hubOutput;
    private bool outputDisposed;

    /// <inheritdoc />
    public event Action<ulong>? FrameReady
    {
        add
        {
            if (value is null || Volatile.Read(ref outputDisposed))
            {
                return;
            }

            Action<ulong>[] snapshot;
            Action<ulong>[] updated;
            do
            {
                snapshot = Volatile.Read(ref frameReadyHandlers);
                updated = new Action<ulong>[snapshot.Length + 1];
                snapshot.CopyTo(updated, 0);
                updated[^1] = value;
            }
            while (Interlocked.CompareExchange(ref frameReadyHandlers, updated, snapshot) != snapshot);
        }

        remove
        {
            if (value is null)
            {
                return;
            }

            Action<ulong>[] snapshot;
            Action<ulong>[] updated;
            do
            {
                snapshot = Volatile.Read(ref frameReadyHandlers);
                int index = Array.IndexOf(snapshot, value);
                if (index < 0)
                {
                    return;
                }

                updated = new Action<ulong>[snapshot.Length - 1];
                if (index > 0)
                {
                    Array.Copy(snapshot, updated, index);
                }

                int tail = snapshot.Length - index - 1;
                if (tail > 0)
                {
                    Array.Copy(snapshot, index + 1, updated, index, tail);
                }
            }
            while (Interlocked.CompareExchange(ref frameReadyHandlers, updated, snapshot) != snapshot);
        }
    }

    /// <inheritdoc />
    public string Name { get => "rgb"; }

    /// <inheritdoc />
    public Type SignalType { get => typeof(IRgbSignal); }

    /// <inheritdoc />
    public ulong LatestSequence { get => hub?.GetStats().LatestSequence ?? 0UL; }

    /// <summary>
    /// Releases this output's <see cref="FrameReady"/> handlers.
    /// </summary>
    /// <remarks>
    /// Does not dispose the hub. The machine disposes the hub and the outputs separately.
    /// A second call does nothing. Later acquires return false.
    /// </remarks>
    public void Dispose()
    {
        Volatile.Write(ref outputDisposed, true);
        ReleaseFrameReadyHandlers();
    }

    /// <inheritdoc />
    public void RequestFrame()
    {
        if (Volatile.Read(ref outputDisposed))
        {
            return;
        }

        hub?.RequestFrame();
    }

    /// <inheritdoc />
    public VideoPipelineStats GetStats() => hub?.GetStats() ?? default;

    /// <inheritdoc />
    public TResult Accept<TResult>(IVideoOutputVisitor<TResult> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit<IRgbSignal>(this);
    }

    /// <inheritdoc />
    public bool TryAcquireLatestSignal(out SignalLease<IRgbSignal> signal)
    {
        if (Volatile.Read(ref outputDisposed) || hub is null || hubOutput is null)
        {
            signal = default;
            return false;
        }

        return hub.TryAcquireSignal(hubOutput, out signal);
    }

    /// <inheritdoc />
    public bool TryAcquireLatestFrame(IFrameProvider<IRgbSignal> provider, out VideoFrame frame)
    {
        if (Volatile.Read(ref outputDisposed) || hub is null || hubOutput is null)
        {
            frame = default;
            return false;
        }

        return hub.TryAcquireFrame(hubOutput, provider, out frame);
    }

    /// <summary>
    /// Connects this output to <paramref name="pipeline"/> and the hub's adapter for this output.
    /// </summary>
    /// <param name="pipeline">The hub that serves this output.</param>
    /// <param name="registeredOutput">The <see cref="IHubOutput"/> registered with <paramref name="pipeline"/>.</param>
    internal void Attach(VideoPipelineHub<Pocket2CapturedState> pipeline, IHubOutput registeredOutput)
    {
        hub = pipeline;
        hubOutput = registeredOutput;
    }

    /// <summary>
    /// Raises <see cref="FrameReady"/> for <paramref name="sequence"/>. Allocates nothing.
    /// </summary>
    /// <param name="sequence">The sequence that was just published.</param>
    internal void DispatchFrameReady(ulong sequence)
    {
        if (Volatile.Read(ref outputDisposed))
        {
            return;
        }

        Action<ulong>[] handlers = Volatile.Read(ref frameReadyHandlers);
        for (int i = 0; i < handlers.Length; i++)
        {
            try
            {
                handlers[i](sequence);
            }
            catch (Exception ex) when (!VideoPipelineExceptions.IsCritical(ex))
            {
                if (hub is null)
                {
                    throw;
                }

                hub.NoteFrameReadyFailure(ex, sequence);
            }
        }
    }

    /// <summary>
    /// Drops every <see cref="FrameReady"/> handler.
    /// </summary>
    internal void ReleaseFrameReadyHandlers() => Volatile.Write(ref frameReadyHandlers, []);

    /// <summary>
    /// Writes <paramref name="scan"/> into <paramref name="destination"/>.
    /// </summary>
    /// <param name="scan">The scan to read. It is not retained.</param>
    /// <param name="destination">The signal to fill. Reused across generations.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="scan"/> or <paramref name="destination"/> is <see langword="null"/>.
    /// </exception>
    internal void GenerateSignal(ScanFrame scan, RgbSignal destination)
    {
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(destination);

        Span<uint> pixels = destination.PixelBuffer;
        Span<byte> hiResBits = stackalloc byte[HiResColumns];
        Span<byte> hiResPalette = stackalloc byte[ScannerAddress.FetchesPerLine];
        Span<bool> sixColorFetches = stackalloc bool[ScannerAddress.FetchesPerLine];
        Span<bool> textFetches = stackalloc bool[ScannerAddress.FetchesPerLine];
        Span<byte> doubleHiResBits = stackalloc byte[RgbSignal.ActiveWidth];
        Span<bool> doubleHiResColorBytes = stackalloc bool[DoubleHiResBytesPerLine];
        Span<uint> doubleHiRes140 = stackalloc uint[RgbSignal.ActiveWidth];
        Span<uint> doubleHiResMixed = stackalloc uint[RgbSignal.ActiveWidth];
        for (int y = 0; y < ScannerAddress.DisplayLines; y++)
        {
            ReadOnlySpan<ScanFetch> line = scan.Line(y);
            int row = y * RgbSignal.ActiveWidth;
            bool sixColor = CollectSixColorLine(line, hiResBits, hiResPalette, sixColorFetches);
            CollectTextFetches(line, textFetches);
            destination.SetSixColorLine(y, sixColorFetches, hiResBits, hiResPalette);
            destination.SetTextFetches(y, textFetches);
            bool decodeLineWide = NeedsLineWideDoubleHiRes(line);
            if (decodeLineWide)
            {
                CollectDoubleHiResLine(line, doubleHiResBits, doubleHiResColorBytes);
                DecodeDoubleHiRes140(doubleHiResBits, doubleHiRes140);
                DecodeDoubleHiResMixed(doubleHiResBits, doubleHiResColorBytes, doubleHiResMixed);
            }

            for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
            {
                Span<uint> fetchPixels = pixels.Slice(
                    row + (column * RgbSignal.PixelsPerFetch),
                    RgbSignal.PixelsPerFetch);
                if (line[column].Mode == ScanMode.DoubleHiRes)
                {
                    ColorDoubleHiRes(line[column], column, doubleHiRes140, doubleHiResMixed, fetchPixels);
                    continue;
                }

                ColorFetch(
                    line[column],
                    y,
                    column,
                    sixColor,
                    hiResBits,
                    hiResPalette,
                    fetchPixels);
            }
        }
    }

    private static bool CollectSixColorLine(
        ReadOnlySpan<ScanFetch> line,
        Span<byte> bits,
        Span<byte> palette,
        Span<bool> sixColorFetches)
    {
        bits.Clear();
        palette.Clear();
        sixColorFetches.Clear();
        bool any = false;
        for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
        {
            ScanFetch fetch = line[column];
            if (fetch.Mode != ScanMode.HiRes || !fetch.An3On)
            {
                continue;
            }

            any = true;
            sixColorFetches[column] = true;
            palette[column] = fetch.Bit7 ? (byte)1 : (byte)0;
            int origin = column * GlyphDots;
            for (int bit = 0; bit < GlyphDots; bit++)
            {
                bits[origin + bit] = (byte)((fetch.MainBits >> bit) & 1);
            }
        }

        return any;
    }

    private static void CollectTextFetches(ReadOnlySpan<ScanFetch> line, Span<bool> textFetches)
    {
        for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
        {
            ScanMode mode = line[column].Mode;
            textFetches[column] = mode is ScanMode.Text40 or ScanMode.Text80;
        }
    }

    private static void ColorFetch(
        ScanFetch fetch,
        int y,
        int column,
        bool sixColorLine,
        ReadOnlySpan<byte> hiResBits,
        ReadOnlySpan<byte> hiResPalette,
        Span<uint> destination)
    {
        switch (fetch.Mode)
        {
            case ScanMode.Text40:
                ColorText40(fetch, destination);
                return;
            case ScanMode.Text80:
                ColorText80(fetch, destination);
                return;
            case ScanMode.LoRes:
                Fill(destination, Video7RgbColors.ToBgra(LoResNibble(fetch.MainBits, y)));
                return;
            case ScanMode.DoubleLoRes:
                ColorDoubleLoRes(fetch, y, destination);
                return;
            case ScanMode.HiRes:
                if (fetch.An3On)
                {
                    ColorSixColorHiRes(column, sixColorLine, hiResBits, hiResPalette, destination);
                    return;
                }

                ColorForegroundBackgroundHiRes(fetch, destination);
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(fetch), fetch.Mode, "The fetch mode is not an RGB mode.");
        }
    }

    private static void ColorText40(ScanFetch fetch, Span<uint> destination)
    {
        int foreground = fetch.An3On ? Video7RgbColors.TextSwitchColor : (fetch.AuxBits >> NibbleBits);
        int background = fetch.An3On ? 0 : (fetch.AuxBits & NibbleMask);
        ColorGlyph(fetch.MainBits, foreground, background, destination, doubled: true);
    }

    private static void ColorText80(ScanFetch fetch, Span<uint> destination)
    {
        ColorGlyph(fetch.AuxBits, Video7RgbColors.TextSwitchColor, 0, destination[..GlyphDots], doubled: false);
        ColorGlyph(fetch.MainBits, Video7RgbColors.TextSwitchColor, 0, destination[GlyphDots..], doubled: false);
    }

    private static void ColorGlyph(byte glyph, int foreground, int background, Span<uint> destination, bool doubled)
    {
        uint on = Video7RgbColors.ToBgra(foreground);
        uint off = Video7RgbColors.ToBgra(background);
        int width = doubled ? 2 : 1;
        for (int pair = 0; pair < GlyphDots; pair++)
        {
            uint color = ((glyph >> (GlyphDots - 1 - pair)) & 1) != 0 ? on : off;
            int origin = pair * width;
            destination[origin] = color;
            if (doubled)
            {
                destination[origin + 1] = color;
            }
        }
    }

    private static void ColorDoubleLoRes(ScanFetch fetch, int y, Span<uint> destination)
    {
        int shift = y & HiNibbleShift;
        int auxNibble = RotateNibbleLeft((fetch.AuxBits >> shift) & NibbleMask);
        int mainNibble = (fetch.MainBits >> shift) & NibbleMask;
        Fill(destination[..GlyphDots], Video7RgbColors.ToBgra(auxNibble));
        Fill(destination[GlyphDots..], Video7RgbColors.ToBgra(mainNibble));
    }

    private static void ColorSixColorHiRes(
        int column,
        bool sixColorLine,
        ReadOnlySpan<byte> bits,
        ReadOnlySpan<byte> palette,
        Span<uint> destination)
    {
        if (!sixColorLine)
        {
            Fill(destination, Video7RgbColors.Black);
            return;
        }

        int origin = column * GlyphDots;
        for (int bit = 0; bit < GlyphDots; bit++)
        {
            int x = origin + bit;
            uint color = Video7HiResDecoder.Pixel(
                Video7HiResDecode.SelectiveFill,
                x,
                bits,
                palette[column] != 0);
            int pixel = bit * 2;
            destination[pixel] = color;
            destination[pixel + 1] = color;
        }
    }

    private static void ColorForegroundBackgroundHiRes(ScanFetch fetch, Span<uint> destination)
    {
        uint foreground = Video7RgbColors.ToBgra(fetch.AuxBits >> NibbleBits);
        uint background = Video7RgbColors.ToBgra(fetch.AuxBits & NibbleMask);
        for (int bit = 0; bit < GlyphDots; bit++)
        {
            uint color = ((fetch.MainBits >> bit) & 1) != 0 ? foreground : background;
            int pixel = bit * 2;
            destination[pixel] = color;
            destination[pixel + 1] = color;
        }
    }

    private static bool NeedsLineWideDoubleHiRes(ReadOnlySpan<ScanFetch> line)
    {
        for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
        {
            ScanFetch fetch = line[column];
            if (fetch.Mode == ScanMode.DoubleHiRes && fetch.RgbMode is 0 or 2)
            {
                return true;
            }
        }

        return false;
    }

    private static void CollectDoubleHiResLine(
        ReadOnlySpan<ScanFetch> line,
        Span<byte> bits,
        Span<bool> colorBytes)
    {
        for (int column = 0; column < ScannerAddress.FetchesPerLine; column++)
        {
            ScanFetch fetch = line[column];
            int origin = column * RgbSignal.PixelsPerFetch;
            int auxByte = column * 2;
            bool doubleHiRes = fetch.Mode == ScanMode.DoubleHiRes;
            byte auxBits = doubleHiRes ? fetch.AuxBits : (byte)0;
            byte mainBits = doubleHiRes ? fetch.MainBits : (byte)0;
            colorBytes[auxByte] = doubleHiRes && (auxBits & Bit7Mask) != 0;
            colorBytes[auxByte + 1] = doubleHiRes && fetch.Bit7;
            for (int bit = 0; bit < GlyphDots; bit++)
            {
                bits[origin + bit] = (byte)((auxBits >> bit) & 1);
                bits[origin + GlyphDots + bit] = (byte)((mainBits >> bit) & 1);
            }
        }
    }

    private static void DecodeDoubleHiRes140(ReadOnlySpan<byte> bits, Span<uint> destination)
    {
        for (int pixel = 0; pixel < destination.Length; pixel += ColorPixelDots)
        {
            uint color = Video7RgbColors.ToBgra(RotateNibbleRight(Color140Value(bits, pixel)));
            destination[pixel] = color;
            destination[pixel + 1] = color;
            destination[pixel + 2] = color;
            destination[pixel + 3] = color;
        }
    }

    private static void DecodeDoubleHiResMixed(
        ReadOnlySpan<byte> bits,
        ReadOnlySpan<bool> colorBytes,
        Span<uint> destination)
    {
        uint lastMono = Video7RgbColors.Black;
        int bitPos = 0;
        while (bitPos < bits.Length)
        {
            int byteIndex = bitPos / GlyphDots;
            int byteEnd = (byteIndex + 1) * GlyphDots;
            if (colorBytes[byteIndex])
            {
                if ((bitPos & (ColorPixelDots - 1)) != 0)
                {
                    destination[bitPos] = lastMono;
                    bitPos++;
                    continue;
                }

                uint color = Video7RgbColors.ToBgra(RotateNibbleRight(Color140Value(bits, bitPos)));
                int painted = 0;
                while (painted < ColorPixelDots && bitPos + painted < bits.Length)
                {
                    int destByte = (bitPos + painted) / GlyphDots;
                    if (!colorBytes[destByte])
                    {
                        break;
                    }

                    destination[bitPos + painted] = color;
                    painted++;
                }

                bitPos += painted;
                continue;
            }

            while (bitPos < byteEnd)
            {
                lastMono = bits[bitPos] != 0 ? Video7RgbColors.White : Video7RgbColors.Black;
                destination[bitPos] = lastMono;
                bitPos++;
            }
        }
    }

    private static void ColorDoubleHiRes(
        ScanFetch fetch,
        int column,
        ReadOnlySpan<uint> color140,
        ReadOnlySpan<uint> mixed,
        Span<uint> destination)
    {
        int origin = column * RgbSignal.PixelsPerFetch;
        switch (fetch.RgbMode)
        {
            case 0:
                color140.Slice(origin, RgbSignal.PixelsPerFetch).CopyTo(destination);
                return;
            case 1:
                ColorDoubleHiRes160(fetch, destination);
                return;
            case 2:
                mixed.Slice(origin, RgbSignal.PixelsPerFetch).CopyTo(destination);
                return;
            default:
                ColorDoubleHiRes560(fetch, destination);
                return;
        }
    }

    private static void ColorDoubleHiRes160(ScanFetch fetch, Span<uint> destination)
    {
        Fill(destination[..ColorPixelDots], Video7RgbColors.ToBgra(fetch.AuxBits & NibbleMask));
        Fill(destination.Slice(ColorPixelDots, GlyphDots - ColorPixelDots), Video7RgbColors.ToBgra(fetch.AuxBits >> NibbleBits));
        Fill(destination.Slice(GlyphDots, ColorPixelDots), Video7RgbColors.ToBgra(fetch.MainBits & NibbleMask));
        int mainHigh = (fetch.MainBits >> NibbleBits) | (fetch.Bit7 ? 1 << (NibbleBits - 1) : 0);
        Fill(destination[(GlyphDots + ColorPixelDots)..], Video7RgbColors.ToBgra(mainHigh));
    }

    private static void ColorDoubleHiRes560(ScanFetch fetch, Span<uint> destination)
    {
        byte auxBits = (byte)(fetch.AuxBits & SevenBitMask);
        byte mainBits = (byte)(fetch.MainBits & SevenBitMask);
        for (int bit = 0; bit < GlyphDots; bit++)
        {
            destination[bit] = ((auxBits >> bit) & 1) != 0 ? Video7RgbColors.White : Video7RgbColors.Black;
            destination[GlyphDots + bit] = ((mainBits >> bit) & 1) != 0 ? Video7RgbColors.White : Video7RgbColors.Black;
        }
    }

    private static int Color140Value(ReadOnlySpan<byte> bits, int origin) =>
        bits[origin] | (bits[origin + 1] << 1) | (bits[origin + 2] << 2) | (bits[origin + 3] << 3);

    private static int LoResNibble(byte bits, int y) => (bits >> (y & HiNibbleShift)) & NibbleMask;

    private static int RotateNibbleLeft(int nibble) =>
        ((nibble << 1) | (nibble >> (NibbleBits - 1))) & NibbleMask;

    private static int RotateNibbleRight(int nibble) =>
        ((nibble >> 1) | ((nibble & 1) << (NibbleBits - 1))) & NibbleMask;

    private static void Fill(Span<uint> destination, uint color) => destination.Fill(color);
}