// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Buffers.Binary;
using System.IO.Compression;

namespace Express8Net;

/// <summary>Settings of <see cref="Spectrogram"/>.</summary>
public sealed record SpectrogramOptions
{
    /// <summary>Lower end of the picture in Hz. One pixel is 3.125 Hz.</summary>
    public double LowFrequency { get; init; } = 0;
    /// <summary>Upper end of the picture in Hz, up to 6000.</summary>
    public double HighFrequency { get; init; } = 4000;
    /// <summary>Level of the darkest colour, in dB relative to the noise.</summary>
    public double Darkest { get; init; } = -8;
    /// <summary>Level of the brightest colour, in dB relative to the noise.</summary>
    public double Brightest { get; init; } = 24;
    /// <summary>Height in pixels of each 0.04 s, 1 to 8.</summary>
    public int RowPixels { get; init; } = 2;
    /// <summary>Even out level changes over time, such as noise bursts.</summary>
    public bool EvenOut { get; init; }
    /// <summary>Draw a box around each signal.</summary>
    public bool Boxes { get; init; } = true;
    /// <summary>Draw a label with the index and the text of each message.</summary>
    public bool Labels { get; init; } = true;
    /// <summary>Draw the frequency scale.</summary>
    public bool Ruler { get; init; } = true;
    /// <summary>Draw the match with the sync tones at the bottom.</summary>
    public bool SyncCurve { get; init; } = true;
    /// <summary>Value at the top of that curve.</summary>
    public double SyncMaximum { get; init; } = 6;
    /// <summary>Height of that curve in pixels.</summary>
    public int SyncHeight { get; init; } = 90;
}

/// <summary>Levels of one column of a spectrogram, as power.</summary>
/// <param name="Frequency">In Hz.</param>
/// <param name="Noise">Noise level.</param>
/// <param name="Mean">Mean over time.</param>
/// <param name="Maximum">Maximum over time.</param>
public readonly record struct SpectrogramLevel(double Frequency, double Noise, double Mean, double Maximum);

/// <summary>A picture of a recording like the waterfall of WSJT-X: frequency from left to right, time from top to bottom,
/// with a box and a label for each message.</summary>
public sealed unsafe class Spectrogram
{
    private readonly byte[] _pixels;

    private Spectrogram(int width, int height, SpectrogramLevel[] levels)
    {
        (Width, Height, Levels) = (width, height, levels);
        _pixels = new byte[width*height];
    }

    /// <summary>Width in pixels.</summary>
    public int Width { get; }
    /// <summary>Height in pixels.</summary>
    public int Height { get; }
    /// <summary>The numbers of the colours, row by row.</summary>
    public ReadOnlySpan<byte> Pixels => _pixels;
    /// <summary>Red, green and blue of each of the 256 colours.</summary>
    public static ReadOnlySpan<byte> Palette => _palette;
    /// <summary>The levels of each column.</summary>
    public IReadOnlyList<SpectrogramLevel> Levels { get; }

    // ---- palette ---------------------------------------------------------------------------

    // a gradient from navy over blue, grey and yellow to red: position, red, green, blue
    private static readonly double[][] _gradient = [[0, 0, 0, 36], [0.18, 8, 16, 150], [0.38, 22, 36, 210], [0.55, 70, 110, 205],
        [0.66, 170, 185, 190], [0.76, 236, 232, 120], [0.86, 255, 224, 40], [0.94, 255, 150, 10], [1, 214, 26, 20]];
    private static readonly byte[] _palette = MakePalette();

    private static byte[] MakePalette()
    {
        var palette = new byte[3*PaletteSize];
        for (int i = 0; i < GradientSize; i++)
        {
            double t = i/(GradientSize - 1.0);
            int k = Math.Clamp(Array.FindIndex(_gradient, point => t <= point[0]), 1, _gradient.Length - 1);
            double[] a = _gradient[k - 1], b = _gradient[k];
            for (int j = 0; j < 3; j++) palette[3*i + j] = (byte)(a[j + 1] + (t - a[0])/(b[0] - a[0])*(b[j + 1] - a[j + 1]) + 0.5);
        }
        void Set(int colour, byte red, byte green, byte blue) => ((byte[])[red, green, blue]).CopyTo(palette, 3*colour);
        Set(ColTick, 190, 190, 190);
        Set(ColText, 255, 255, 255);
        Set(ColTextBack, 12, 12, 28);
        Set(ColBox, 255, 0, 255);
        Set(ColSync, 255, 255, 255);
        Set(ColThreshold, 140, 140, 150);
        return palette;
    }

    // ---- drawing ---------------------------------------------------------------------------

    /// <summary>Fills a rectangle, both corners included, as far as it is in the picture.</summary>
    private void Fill(int x0, int y0, int x1, int y1, int colour)
    {
        (x0, x1) = (Math.Max(x0, 0), Math.Min(x1, Width - 1));
        if (x0 > x1) return;
        for (int y = Math.Max(y0, 0); y <= Math.Min(y1, Height - 1); y++) _pixels.AsSpan(y*Width + x0, x1 - x0 + 1).Fill((byte)colour);
    }

    private void Write(int x, int y, string text, int colour)
    {
        for (int n = 0; n < text.Length; n++)
        {
            int[] glyph = Font.Glyph(text[n]);
            for (int i = 0; i < glyph.Length; i++)
            {
                int at = x + n*GlyphAdvance + i;
                for (int j = 0; j < GlyphHeight; j++) if ((glyph[i] >> j & 1) != 0) Fill(at, y + j, at, y + j, colour);
            }
        }
    }

    // ---- levels ----------------------------------------------------------------------------

    private static float Nth(ReadOnlySpan<float> values, int n)
    {
        float[] sorted = values.ToArray();
        Array.Sort(sorted);
        return sorted[n];
    }

    /// <summary>Noise level of each bin. A signal lasts 12.6 of the 15 s, so the lowest tenth of the values of a bin are
    /// from the gap between transmissions. The power of noise is distributed exponentially, so that its mean follows from
    /// the 10th percentile.</summary>
    private static double[] NoiseLevels(float[] power, int rows, int width)
    {
        var total = new float[rows];
        for (int r = 0; r < rows; r++) foreach (float v in power.AsSpan(r*width, width)) total[r] += v;
        // recordings can have parts of digital silence, which are no measure of the noise
        double least = Nth(total, rows - 1 - (rows >> 1))*SilentRow;
        int[] used = [.. Enumerable.Range(0, rows).Where(r => total[r] > least)];
        if (used.Length < MinRows) used = [.. Enumerable.Range(0, rows)];
        int rank = Math.Max(used.Length/NoiseQuantile, 1);
        var column = new float[used.Length];
        var levels = new double[width];
        for (int x = 0; x < width; x++)
        {
            for (int i = 0; i < used.Length; i++) column[i] = power[used[i]*width + x];
            levels[x] = Math.Max(Nth(column, rank), TinyPower)*P10ToMean;
        }
        return levels;
    }

    /// <summary>The first and last sample to use: without the digital silence at both ends and half a window more, because
    /// a hard cut spreads over all frequencies.</summary>
    private static (int First, int Last) UsedSamples(ReadOnlySpan<float> samples)
    {
        int first = samples.IndexOfAnyExcept(0f), last = samples.LastIndexOfAnyExcept(0f);
        return first < 0 || last - first + 1 < 4*SpecFft ? (0, samples.Length - 1) : (first + SpecBins, last - SpecBins);
    }

    private static int Round(double x) => (int)Math.Floor(x + 0.5);

    /// <summary>Draws a recording.</summary>
    /// <param name="samples">12000 samples per second.</param>
    /// <param name="messages">Messages to mark, as from <see cref="Ft8Decoder"/>. The label is their index and text.</param>
    /// <param name="sync"><see cref="Ft8Decoder.Sync"/>, for the curve at the bottom.</param>
    /// <param name="options">Settings.</param>
    /// <returns>The picture, or null if there is nothing to draw.</returns>
    public static Spectrogram? Draw(ReadOnlySpan<short> samples, IReadOnlyList<Ft8Message>? messages = null, SyncCurve? sync = null,
        SpectrogramOptions? options = null)
    {
        var audio = new float[samples.Length];
        for (int i = 0; i < audio.Length; i++) audio[i] = samples[i];
        return DrawAudio(audio, messages ?? [], sync, options ?? new());
    }

    /// <summary>Draws a recording with samples from -1 to 1.</summary>
    /// <inheritdoc cref="Draw(ReadOnlySpan{short}, IReadOnlyList{Ft8Message}?, SyncCurve?, SpectrogramOptions?)"/>
    public static Spectrogram? Draw(ReadOnlySpan<float> samples, IReadOnlyList<Ft8Message>? messages = null, SyncCurve? sync = null,
        SpectrogramOptions? options = null)
    {
        var audio = new float[samples.Length];
        for (int i = 0; i < audio.Length; i++) audio[i] = samples[i]*SampleMax;
        return DrawAudio(audio, messages ?? [], sync, options ?? new());
    }

    private static Spectrogram? DrawAudio(float[] audio, IReadOnlyList<Ft8Message> messages, SyncCurve? sync, SpectrogramOptions options)
    {
        int rowPixels = Math.Clamp(options.RowPixels, 1, RowPixelsMax);
        int low = Math.Max(Round(options.LowFrequency/SpecDf), 0), high = Math.Min(Round(options.HighFrequency/SpecDf), SpecBins), width = high - low;
        var (first, last) = UsedSamples(audio);
        int rows = last - first + 1 < SpecFft ? 0 : (last - first + 1 - SpecFft)/SpecStep + 1;
        if (width <= 0 || rows < 2) return null;

        var power = new float[rows*width];
        double[] window = Tables.NuttallWindow(SpecFft);
        Memory<float> x = new(SpecFft + 2), line = new(SpecBins);
        for (int r = 0; r < rows; r++)
        {
            float sum = 0;
            for (int i = 0; i < SpecFft; i++) sum += x.At[i] = (float)(audio[first + r*SpecStep + i]*window[i]);
            Fft.PowerSpectrum(x.At, line.At, SpecBins, 1);
            for (int i = 0; i < width; i++) power[r*width + i] = low + i == 0 ? sum*sum : line.At[low + i - 1];
        }
        GC.KeepAlive(x);
        GC.KeepAlive(line);

        double[] noise = NoiseLevels(power, rows, width);
        var levels = new SpectrogramLevel[width];
        for (int i = 0; i < width; i++)
        {
            double sum = 0, max = 0;
            for (int r = 0; r < rows; r++) { float v = power[r*width + i]; sum += v; max = Math.Max(max, v); }
            levels[i] = new((low + i)*(double)SpecDf, noise[i], sum/rows, max);
        }

        int bottom = rows*rowPixels;
        var picture = new Spectrogram(width, bottom + (options.Ruler ? RulerHeight : 0), levels);
        double span = options.Brightest - options.Darkest > 0 ? options.Brightest - options.Darkest : 1;
        var db = new float[width];
        for (int r = 0; r < rows; r++)
        {
            for (int i = 0; i < width; i++) db[i] = (float)(10*Math.Log10(Math.Max(power[r*width + i], TinyPower)/noise[i]));
            double offset = options.EvenOut ? Nth(db, width >> 1) + MedianDb : 0;
            Span<byte> row = picture._pixels.AsSpan(r*rowPixels*width, width);
            for (int i = 0; i < width; i++) row[i] = (byte)(Math.Clamp((db[i] - offset - options.Darkest)/span, 0, 1)*(GradientSize - 1) + 0.5);
            for (int k = 1; k < rowPixels; k++) row.CopyTo(picture._pixels.AsSpan((r*rowPixels + k)*width));
        }
        if (options.Ruler) picture.DrawRuler(bottom, low);
        int RowAt(double time) => (int)((time*SampleRate - first)/SpecStep + 0.5)*rowPixels;
        picture.DrawMessages(bottom, low, messages, options, RowAt, rowPixels);
        if (options.SyncCurve && sync is not null) picture.DrawSync(bottom, low, sync, options);
        return picture;
    }

    private void DrawRuler(int bottom, int low)
    {
        Fill(0, bottom, Width - 1, Height - 1, ColRuler);
        for (int hz = 0; hz <= RulerEnd; hz += Tick)
        {
            int x = Round(hz/SpecDf) - low;
            bool labelled = hz%TickLabel == 0;
            if (x < 0 || x >= Width) continue;
            Fill(x, bottom, x, bottom + (labelled ? TickLenLabel : TickLen) - 1, ColTick);
            if (!labelled) continue;
            string text = $"{hz}";
            int size = text.Length*GlyphAdvance;
            Write(Math.Min(Math.Max(x - ((size - 1) >> 1), 0), Width - size), bottom + RulerTextY, text, ColTick);
        }
    }

    private void DrawMessages(int bottom, int low, IReadOnlyList<Ft8Message> messages, SpectrogramOptions options, Func<double, int> rowAt, int rowPixels)
    {
        int signalWidth = Round(Constants.Tones*Baud/SpecDf), signalHeight = (int)(SignalSamples/(double)SpecStep + 0.5)*rowPixels;
        var places = new List<(string Text, int X, int Y)>();
        for (int i = 0; i < messages.Count; i++)
        {
            string text = $"{i} {messages[i].Text}";
            int x = Round(messages[i].Frequency/SpecDf) - low;
            if (x < 0 || x >= Width) continue;
            places.Add((text.Length > LabelChars ? text[..LabelChars].TrimEnd() : text, x, Math.Clamp(rowAt(messages[i].TimeOffset + NominalStart), 0, bottom - 1)));
        }
        if (options.Boxes)
        {
            foreach (var (_, x, y) in places)
            {
                int x0 = Math.Max(x - 1, 0), x1 = Math.Min(x + signalWidth, Width - 1), y0 = Math.Max(y - 1, 0), y1 = Math.Min(y + signalHeight, bottom - 1);
                Fill(x0, y0, x1, y0, ColBox);
                Fill(x0, y1, x1, y1, ColBox);
                Fill(x0, y0, x0, y1, ColBox);
                Fill(x1, y0, x1, y1, ColBox);
            }
        }
        if (!options.Labels) return;
        int next = 0;                                         // labels are staggered so that they do not cover each other
        foreach (var (text, x, y) in places)
        {
            int top = Math.Max(y, next), size = text.Length*GlyphAdvance;
            next = top + LabelStep;
            if (top < 1 || top + GlyphHeight >= bottom) continue;
            int left = x + signalWidth + LabelGap;
            string shown = text;
            if (left + size + 1 >= Width) left = Width - size - 2;
            if (left < 1)
            {
                left = 1;
                if (size > Width - 3) shown = text[..Math.Min(Math.Max((Width - 3)/GlyphAdvance, 0), text.Length)];
            }
            Fill(left - 1, top - 1, left + shown.Length*GlyphAdvance, Math.Min(top + GlyphHeight, bottom - 1), ColTextBack);
            Write(left, top, shown, ColText);
        }
    }

    /// <summary>The match with the sync tones at each frequency, and the threshold for candidates.</summary>
    private void DrawSync(int bottom, int low, SyncCurve sync, SpectrogramOptions options)
    {
        if (options.SyncHeight <= SyncMinHeight) return;
        int height = Math.Min(options.SyncHeight, bottom >> 1), floor = bottom - 1, top = floor - height;
        double full = options.SyncMaximum > SyncMinScale ? options.SyncMaximum : new SpectrogramOptions().SyncMaximum;
        foreach (ref byte pixel in _pixels.AsSpan(top*Width, (bottom - top)*Width)) pixel /= SyncDim;
        int HeightOf(double v) => floor - (int)(v/full*height + 0.5);
        int line = HeightOf(sync.Threshold), before = -1;
        for (int x = 0; x < Width && line >= top; x += SyncDash)
        {
            int i = x + low - sync.FirstBin;
            if (i >= 0 && i < sync.Match.Length) Fill(x, line, x, line, ColThreshold);          // only where it was searched
        }
        for (int x = 0; x < Width; x++)
        {
            int i = x + low - sync.FirstBin;
            if (i < 0 || i >= sync.Match.Length || float.IsNaN(sync.Match[i])) { before = -1; continue; }
            int y = Math.Max(HeightOf(Math.Clamp(sync.Match[i], 0, full)), top);
            if (before < 0) before = y;
            Fill(x, Math.Min(y, before), x, Math.Max(y, before), ColSync);
            before = y;
        }
    }

    // ---- PNG -------------------------------------------------------------------------------

    private const uint CrcReversed = 0xedb88320;
    private const byte BitDepth = 8, ColorPalette = 3;

    /// <summary>The picture as a PNG file.</summary>
    public byte[] ToPng()
    {
        using var file = new MemoryStream();
        file.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, Width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], Height);
        (header[8], header[9]) = (BitDepth, ColorPalette);
        using var data = new MemoryStream();
        using (var zip = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (int y = 0; y < Height; y++)
            {
                zip.WriteByte(0);                             // no filter
                zip.Write(_pixels, y*Width, Width);
            }
        }
        WriteChunk(file, "IHDR"u8, header);
        WriteChunk(file, "PLTE"u8, _palette);
        WriteChunk(file, "IDAT"u8, data.ToArray());
        WriteChunk(file, "IEND"u8, []);
        return file.ToArray();
    }

    private static void WriteChunk(MemoryStream file, ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        file.Write(number);
        file.Write(name);
        file.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc(Crc(uint.MaxValue, name), data));
        file.Write(number);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? CrcReversed ^ crc >> 1 : crc >> 1;
        }
        return crc;
    }
}
