// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Express8Net;

/// <summary>A decoded signal. Time: start in s from the beginning of the recording.</summary>
internal sealed record Signal(byte[] Bits, byte[] Tones, float Freq, float Time, float Snr, float Sync, int Errors, float Distance, int Ap);

/// <summary>A message that is partly known. Known: 1 for each known bit of the codeword.</summary>
internal sealed record Apriori(int Type, byte[] Bits, byte[] Known);

/// <summary>What all candidates of a pass share.</summary>
internal sealed record PassContext(Band Band, int Depth, Callsigns Calls, IReadOnlyList<Apriori>? Apriori, int QsoFreq);

/// <summary>Demodulates and decodes one candidate. Several threads do that at once: they only read what they share.</summary>
internal sealed unsafe class CandidateDecoder
{
    [ThreadStatic] private static CandidateDecoder? _mine;
    public static CandidateDecoder OfThread => _mine ??= new();

    private const int PowerSize = Symbols*Tones;

    private readonly Memory<float> _z = new(2*DownFft + 2*Lanes);
    private readonly Memory<float> _re = new(DownSamples + Lanes), _im = new(DownSamples + Lanes);
    private readonly Memory<float> _power = new(PowerSize);                  // of each tone of each symbol
    private readonly Memory<float> _ampR = new(PowerSize), _ampI = new(PowerSize);   // amplitudes, in the order of the bits they stand for
    private readonly Memory<float> _soft = new((LlrSets + 1)*BitPad);        // soft bits; the last set is for a-priori decoding
    private readonly Memory<byte> _known = new(LdpcN), _word = new(LdpcN);

    /// <summary>Returns the signal, or null.</summary>
    /// <param name="candidate">Where it is.</param>
    /// <param name="noise">Power of the noise in a bin of the sync search.</param>
    /// <param name="context">See there.</param>
    /// <param name="failure">Why there is none.</param>
    public Signal? Decode(in Candidate candidate, float noise, PassContext context, out Failure failure)
    {
        const float Step = 1f/DownRate;
        float freq = candidate.Freq;
        Downsample(context.Band, freq);
        int nominal = (int)MathF.Floor((candidate.Time + NominalStart)*DownRate + 0.5f), start = 0, offset = FreqOffsets/2;
        // time within +-50 ms, then frequency within +-2.5 Hz
        float most = 0;
        for (int i = nominal - TimeSearch; i <= nominal + TimeSearch; i++) if (SyncPower(i, FreqOffsets/2) is var s && s > most) (most, start) = (s, i);
        most = 0;
        for (int f = 0; f < FreqOffsets; f++) if (SyncPower(start, f) is var s && s > most) (most, offset) = (s, f);
        if (offset != FreqOffsets/2)
        {
            freq += (offset - FreqOffsets/2)*FreqStep;
            Downsample(context.Band, freq);
        }
        // time again, within +-20 ms
        most = float.MinValue;
        int centre = start;
        for (int i = centre - TimeRefine; i <= centre + TimeRefine; i++) if (SyncPower(i, FreqOffsets/2) is var s && s > most) (most, start) = (s, i);
        float time = (start - 1)*Step;

        int good = SyncSymbols(start);
        failure = Failure.Sync;
        if (good <= SyncReject) return null;
        SoftBits(start);
        failure = context.Apriori is null ? Failure.Decode : Failure.TryAgain;
        for (int pass = 0; pass < LlrSets + (context.Apriori?.Count ?? 0); pass++)
        {
            Apriori? extra = pass < LlrSets ? null : context.Apriori![pass - LlrSets];
            if (extra?.Type >= ApBothCalls && MathF.Abs(freq - context.QsoFreq) > ApWidth) continue;
            float* soft = _soft.At + (extra is null ? pass : LlrSets)*BitPad;
            if (extra is null) _known.Span.Clear();
            else InsertKnown(extra, soft);
            if (!LdpcDecoder.Decode(soft, _known.At, context.Depth, _word.At, out int errors, out float distance)) continue;
            byte[] bits = _word.Span[..MsgBits].ToArray();
            if (MessageText.Unpack(bits, context.Calls, learn: false) is null) continue;
            byte[] tones = LdpcCode.Tones(bits);
            float snr = SnrOf(tones, noise);
            failure = Failure.TryAgain;
            if (good <= SyncWeak && snr < SnrMin) return null;               // too weak to be believed
            return new(bits, tones, freq, time, MathF.Max(snr, SnrMin), candidate.Sync, errors, distance, extra?.Type ?? 0);
        }
        return null;
    }

    /// <summary>Cuts the band freq - 1.5 ... freq + 8.5 tones out of the spectrum of the recording, moves freq to zero
    /// and transforms back: 2812 samples, 200 per second.</summary>
    private void Downsample(Band band, float freq)
    {
        const float Df = (float)SampleRate/BandFft;
        static int Bin(float f) => (int)MathF.Floor(f/Df + 0.5f);
        int zero = Bin(freq), last = Bin(freq + BandAbove*Baud), first = Bin(freq - BandBelow*Baud);
        int count = last - first + 1, below = zero - first;                  // the first ones are negative frequencies
        float* z = _z.At, taper = Tables.Taper.At, re = band.Re + first, im = band.Im + first;
        new Span<float>(z + 2*(count - below), 2*(DownFft - count)).Clear();
        for (int q = 0; q < count; q++)
        {
            int at = 2*(q < below ? DownFft - below + q : q - below);
            z[at] = re[q];
            z[at + 1] = im[q];
        }
        for (int q = 0; q <= TaperBins; q++)                  // both edges are tapered over 6.25 Hz
        {
            float t = taper[TaperBins - q];
            float* low = z + 2*((DownFft - below + q)%DownFft), high = z + 2*(count - 1 - q - below);
            low[0] *= t; low[1] *= t; high[0] *= t; high[1] *= t;
        }
        Fft.Backward(Fft.Candidate, z);
        Vector256<float> scale = Simd.All(1/MathF.Sqrt((float)BandFft*DownFft));
        for (int i = 0; i < DownSamples; i += Lanes)
        {
            var (r, q) = Simd.Split(z + 2*i);
            (r*scale).Store(_re.At + i);
            (q*scale).Store(_im.At + i);
        }
    }

    /// <summary>Power in the 21 sync tones, if the signal starts at this sample.</summary>
    private float SyncPower(int start, int offset)
    {
        float sum = 0;
        float* re = _re.At, im = _im.At;
        float* cr = Tables.CostasR.At + offset*CostasLen*DownSymbol, ci = Tables.CostasI.At + offset*CostasLen*DownSymbol;
        for (int i = 0; i < CostasLen; i++, cr += DownSymbol, ci += DownSymbol)
        {
            for (int a = 0; a < CostasArrays; a++)
            {
                int at = start + (i + a*CostasStep)*DownSymbol;
                if (at < 0 || at + DownSymbol > DownSamples) continue;
                Vector256<float> zr = default, zi = default;
                for (int k = 0; k < DownSymbol; k += Lanes)
                {
                    Vector256<float> ar = Simd.Load(re + at + k), ai = Simd.Load(im + at + k), br = Simd.Load(cr + k), bi = Simd.Load(ci + k);
                    zr += ar*br + ai*bi;
                    zi += ai*br - ar*bi;
                }
                float r = Simd.Sum(zr), q = Simd.Sum(zi);
                sum += r*r + q*q;
            }
        }
        return sum;
    }

    // ---- demodulation ----------------------------------------------------------------------

    /// <summary>Bins 0 ... 7 of a DFT of 32 points: with n = a + 4b an FFT of 8 points over b, for the 4 values of a
    /// side by side, then a sum over a with twiddle factors.</summary>
    private static void SymbolTones(float* re, float* im, float* outR, float* outI)
    {
        Vector128<float> half = Vector128.Create(HalfSqrt2);
        static Vector128<float> At(float* p, int b) => Vector128.Load(p + 4*b);
        Vector128<float> s0r = At(re, 0) + At(re, 4), s0i = At(im, 0) + At(im, 4), d0r = At(re, 0) - At(re, 4), d0i = At(im, 0) - At(im, 4);
        Vector128<float> s1r = At(re, 1) + At(re, 5), s1i = At(im, 1) + At(im, 5), d1r = At(re, 1) - At(re, 5), d1i = At(im, 1) - At(im, 5);
        Vector128<float> s2r = At(re, 2) + At(re, 6), s2i = At(im, 2) + At(im, 6), d2r = At(re, 2) - At(re, 6), d2i = At(im, 2) - At(im, 6);
        Vector128<float> s3r = At(re, 3) + At(re, 7), s3i = At(im, 3) + At(im, 7), d3r = At(re, 3) - At(re, 7), d3i = At(im, 3) - At(im, 7);
        Vector128<float> ar = s0r + s2r, ai = s0i + s2i, br = s1r + s3r, bi = s1i + s3i, cr = s0r - s2r, ci = s0i - s2i, dr = s1r - s3r, di = s1i - s3i;
        Vector128<float> mr = (d1r - d3r)*half, mi = (d1i - d3i)*half, pr = (d1r + d3r)*half, pi = (d1i + d3i)*half;
        Vector128<float> er = d0r + d2i, ei = d0i - d2r, fr = mr + pi, fi = mi - pr, gr = d0r - d2i, gi = d0i + d2r, hr = pi - mr, hi = -pr - mi;
        Vector128<float>* y = stackalloc Vector128<float>[2*Tones];
        (y[0], y[1], y[2], y[3]) = (ar + br, er + fr, cr + di, gr + hr);
        (y[4], y[5], y[6], y[7]) = (ar - br, er - fr, cr - di, gr - hr);
        (y[8], y[9], y[10], y[11]) = (ai + bi, ei + fi, ci - dr, gi + hi);
        (y[12], y[13], y[14], y[15]) = (ai - bi, ei - fi, ci + dr, gi - hi);
        for (int k = 0; k < Tones; k++)
        {
            Vector128<float> c = Vector128.Load(Tables.ToneTwiddleR.At + 4*k), s = Vector128.Load(Tables.ToneTwiddleI.At + 4*k);
            (y[k], y[Tones + k]) = (y[k]*c - y[Tones + k]*s, y[k]*s + y[Tones + k]*c);
        }
        for (int h = 0; h < 2*Tones; h += 4)                  // add up the 4 numbers of 4 vectors at once
        {
            var (l0, h0) = Simd.Zip(y[h], y[h + 1]);
            var (l1, h1) = Simd.Zip(y[h + 2], y[h + 3]);
            Vector128<float> u = l0 + h0, v = l1 + h1;
            (Vector128.Create(u.GetLower(), v.GetLower()) + Vector128.Create(u.GetUpper(), v.GetUpper())).Store(h < Tones ? outR + h : outI + h - Tones);
        }
    }

    private static readonly int[] _gray = GrayMap;

    private void Demodulate(int start, int symbol)
    {
        int at = start + symbol*DownSymbol, o = symbol*Tones;
        float* r = stackalloc float[2*Tones], i = r + Tones;
        if (at >= 0 && at + DownSymbol <= DownSamples) SymbolTones(_re.At + at, _im.At + at, r, i);
        else new Span<float>(r, 2*Tones).Clear();
        Vector256<float> vr = Simd.Load(r), vi = Simd.Load(i);
        (vr*vr + vi*vi).Store(_power.At + o);
        for (int t = 0; t < Tones; t++)
        {
            _ampR.At[o + t] = r[_gray[t]];
            _ampI.At[o + t] = i[_gray[t]];
        }
    }

    /// <summary>Demodulates the sync symbols. Returns how many have their strongest tone in the right place.</summary>
    private int SyncSymbols(int start)
    {
        int good = 0;
        for (int a = 0; a < CostasArrays; a++)
        {
            for (int n = 0; n < CostasLen; n++)
            {
                int k = n + a*CostasStep, best = 0;
                Demodulate(start, k);
                float* power = _power.At + k*Tones;
                for (int t = 1; t < Tones; t++) if (power[t] > power[best]) best = t;
                if (best == Costas[n]) good++;
            }
        }
        return good;
    }

    /// <summary>The three bits of a tone number: the strongest pattern with the bit set, minus the strongest with it
    /// clear, from the largest power m for each value of the number. ratio: gets the same relative to the larger
    /// one, or null.</summary>
    private static void BitMetrics(float* m, float* bits, float* ratio)
    {
        float a01 = Simd.Larger(m[0], m[1]), a23 = Simd.Larger(m[2], m[3]), a45 = Simd.Larger(m[4], m[5]), a67 = Simd.Larger(m[6], m[7]);
        float a02 = Simd.Larger(m[0], m[2]), a13 = Simd.Larger(m[1], m[3]), a46 = Simd.Larger(m[4], m[6]), a57 = Simd.Larger(m[5], m[7]);
        Vector128<float> set = Vector128.Sqrt(Vector128.Create(Simd.Larger(a45, a67), Simd.Larger(a23, a67), Simd.Larger(a13, a57), 0));
        Vector128<float> clear = Vector128.Sqrt(Vector128.Create(Simd.Larger(a01, a23), Simd.Larger(a01, a45), Simd.Larger(a02, a46), 0));
        Vector128<float> metric = set - clear;
        (bits[0], bits[1], bits[2]) = (metric[0], metric[1], metric[2]);
        if (ratio == null) return;
        Vector128<float> larger = Simd.Larger(set, clear), relative = metric/larger & Vector128.GreaterThan(larger, default);
        (ratio[0], ratio[1], ratio[2]) = (relative[0], relative[1], relative[2]);
    }

    /// <summary>The bits of a group of symbols, as far as there are data bits. bit: number of the first one</summary>
    private static void GroupMetrics(float* m, int symbols, float* set, int bit)
    {
        float* bits = stackalloc float[3*SymbolBits];
        for (int n = 0; n < symbols; n++) BitMetrics(m + n*Tones, bits + n*SymbolBits, null);
        for (int b = 0; b < symbols*SymbolBits && bit + b < LdpcN; b++) set[bit + b] = bits[b];
    }

    /// <summary>Scales the soft bits to the same spread.</summary>
    private static void Normalize(float* soft)
    {
        new Span<float>(soft + LdpcN, BitPad - LdpcN).Clear();
        Vector256<float> sum = default, squares = default;
        for (int i = 0; i < BitPad; i += Lanes)
        {
            Vector256<float> v = Simd.Load(soft + i);
            sum += v;
            squares += v*v;
        }
        float mean = Simd.Sum(sum)/LdpcN, square = Simd.Sum(squares)/LdpcN, variance = square - mean*mean;
        Vector256<float> spread = Simd.All(MathF.Sqrt(variance > 0 ? variance : square)), scale = Simd.All(LlrScale);
        for (int i = 0; i < BitPad; i += Lanes) (scale*(Simd.Load(soft + i)/spread)).Store(soft + i);
    }

    /// <summary>Soft bits from the data symbols: for groups of 1, 2 and 3 symbols, the largest power of the sum of tone
    /// amplitudes over all tone patterns with a bit set, compared with the same for the bit clear. The largest
    /// powers are kept per tone of each symbol, which serves all its bits. A group that runs past the data borrows
    /// the next (sync) symbol, as in WSJT-X.</summary>
    private void SoftBits(int start)
    {
        const int Half = DataSymbols/2;
        float* ampR = _ampR.At, ampI = _ampI.At, m = stackalloc float[3*Tones];
        Vector256<float>* second = stackalloc Vector256<float>[Tones];
        for (int h = 0; h < 2; h++)
        {
            int first = CostasLen + h*CostasStep, bit = h*Half*SymbolBits;
            for (int k = 0; k < Half; k++) Demodulate(start, first + k);
            float* one = _soft.At, two = one + BitPad, three = two + BitPad, ratio = three + BitPad;
            for (int k = 0; k < Half; k++)
            {
                Vector256<float> r = Simd.Load(ampR + (first + k)*Tones), i = Simd.Load(ampI + (first + k)*Tones);
                (r*r + i*i).Store(m);
                BitMetrics(m, one + bit + SymbolBits*k, ratio + bit + SymbolBits*k);
            }
            for (int k = 0; k < Half; k += 2)
            {
                float* r1 = ampR + (first + k)*Tones, i1 = ampI + (first + k)*Tones;
                Vector256<float> r2 = Simd.Load(r1 + Tones), i2 = Simd.Load(i1 + Tones), last = Simd.All(-1);
                for (int i = 0; i < Tones; i++)
                {
                    Vector256<float> a = Simd.All(r1[i]) + r2, b = Simd.All(i1[i]) + i2, p = a*a + b*b;
                    last = Simd.Larger(p, last);
                    m[i] = Simd.Largest(p);
                }
                last.Store(m + Tones);
                GroupMetrics(m, 2, two, bit + SymbolBits*k);
            }
            for (int k = 0; k < Half; k += 3)
            {
                float* r1 = ampR + (first + k)*Tones, i1 = ampI + (first + k)*Tones, r2 = r1 + Tones, i2 = i1 + Tones;
                Vector256<float> r3 = Simd.Load(r2 + Tones), i3 = Simd.Load(i2 + Tones), last = Simd.All(-1);
                for (int j = 0; j < Tones; j++) second[j] = Simd.All(-1);
                for (int i = 0; i < Tones; i++)
                {
                    Vector256<float> row = Simd.All(-1);
                    for (int j = 0; j < Tones; j++)
                    {
                        Vector256<float> a = Simd.All(r1[i] + r2[j]) + r3, b = Simd.All(i1[i] + i2[j]) + i3, p = a*a + b*b;
                        row = Simd.Larger(p, row);
                        second[j] = Simd.Larger(p, second[j]);
                    }
                    m[i] = Simd.Largest(row);
                    last = Simd.Larger(row, last);
                }
                for (int j = 0; j < Tones; j++) m[Tones + j] = Simd.Largest(second[j]);
                last.Store(m + 2*Tones);
                GroupMetrics(m, 3, three, bit + SymbolBits*k);
            }
        }
        for (int s = 0; s < LlrSets; s++) Normalize(_soft.At + s*BitPad);
    }

    /// <summary>The soft bits with the known ones made certain.</summary>
    private void InsertKnown(Apriori known, float* soft)
    {
        float* received = _soft.At;
        float most = 0;
        for (int i = 0; i < LdpcN; i++) most = Simd.Larger(MathF.Abs(received[i]), most);
        most *= ApLlrGain;
        for (int i = 0; i < LdpcN; i++) soft[i] = known.Known[i] == 0 ? received[i] : known.Bits[i] != 0 ? most : -most;
        known.Known.CopyTo(_known.Span);
    }

    /// <summary>Signal-to-noise ratio in dB.</summary>
    private float SnrOf(byte[] tones, float noise)
    {
        float signal = 0;
        for (int k = 0; k < Symbols; k++) signal += _power.At[k*Tones + tones[k]];
        float ratio = signal/noise/SnrNoiseScale - 1;
        return DbPerBel*MathF.Log10(ratio > SnrRatioMin ? ratio : SnrRatioFloor) - SnrBandwidthDb;
    }
}
