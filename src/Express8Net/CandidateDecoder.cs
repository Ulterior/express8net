// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Express8Net;

/// <summary>A decoded signal. Time: start in s from the beginning of the recording.</summary>
internal sealed record Signal(byte[] Bits, byte[] Tones, float Freq, float Time, float Snr, float Sync, int Errors, float Distance, int Ap)
{
    /// <summary>The refined start in the recording, if it was measured, see Subtractor.Remove.</summary>
    public int? Start { get; set; }

    /// <summary>None, or only the methods that came last have found it, see Ft8Decoder. Then this is how it would have failed without them.</summary>
    public Failure Extra { get; init; }
}

/// <summary>Power of the noise in a bin of the sync search: for the SNR, and the lowest it may be.</summary>
internal readonly record struct Noise(float Printed, float Least);

/// <summary>A message that is partly known. Known: 1 for each known bit of the codeword.</summary>
internal sealed record Apriori(int Type, byte[] Bits, byte[] Known);

/// <summary>What all candidates of a pass share.</summary>
internal sealed record PassContext(Band Band, int Depth, bool ExtraDeep, Callsigns Calls, IReadOnlyList<Apriori>? Apriori, int QsoFreq);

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
    private readonly Memory<float> _first = new(3*PowerSize);                // the last three, before the second tries
    private readonly Memory<float> _soft = new((LlrSets + 1)*BitPad);        // soft bits; the last set is for a-priori decoding
    private readonly Memory<byte> _known = new(LdpcN), _word = new(LdpcN);

    // The order of the sets of soft bits. Number 0 is from 1 symbol, which is enough for strong signals. After that of the
    // channel tracker the rest finds few more, so depth 2 leaves it out, and depth 3 only tries it if the tracker's promise much.
    private static readonly int[] _setsNormal = [0, 1, 2, 3], _setsExtra = [0, TrackLlr], _setsExtraDeep = [0, TrackLlr, 1, 2, 3];

    private static readonly int[] _setTracked = [TrackLlr];
    private static readonly int[] _setsShifted = [1, 2];      // a small change of frequency only matters over 2 or 3 symbols

    private Tracker? _tracker;                                // made when it is first needed
    private readonly Memory<float> _tracked = new(BitPad), _learnt = new(BitPad), _prior = new(BitPad);

    // A signal that only the lower noise level lets through. What else there is to try may find a better one.
    private Signal? _kept;
    private int _failed;                                      // attempts of the error correction that have failed on the same data in an earlier pass
    private float _hope;                                      // what the soft bits of the tracker promised in the first round

    /// <summary>Returns the signal, or null.</summary>
    /// <param name="candidate">Where it is.</param>
    /// <param name="noise">See there.</param>
    /// <param name="again">The tracker of depth 2 has failed with it on the same data.</param>
    /// <param name="context">See there.</param>
    /// <param name="failure">Why there is none.</param>
    public Signal? Decode(in Candidate candidate, Noise noise, bool again, PassContext context, out Failure failure)
    {
        _kept = null;
        _failed = again ? TrackOsdTries : 0;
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

        int good = SyncSymbols(start);
        failure = Failure.Sync;
        if (good <= SyncReject) return null;
        DataTones(start);
        SoftBits();
        bool extraDeep = context.ExtraDeep, deep = context.Depth == DepthDeep;
        int[] order = _setsNormal;
        int tries = context.Depth == DepthFast ? OsdNone : deep ? OsdTriesDeep : OsdOnBits;
        if (extraDeep)
        {
            order = deep ? _setsExtraDeep : _setsExtra;
            tries = deep ? OsdMaxTries : TrackOsdTries;
            if (!TrackSignal())
            {
                if (MathF.Abs(freq - context.QsoFreq) > QsoNear) return null;
                order = [];                                   // near the contact, known bits may still help
            }
        }
        failure = context.Apriori is null ? Failure.Decode : Failure.TryAgain;
        for (int pass = 0; pass < order.Length + (context.Apriori?.Count ?? 0); pass++)
        {
            Apriori? extra = pass < order.Length ? null : context.Apriori![pass - order.Length];
            if (extraDeep && extra is null && order[pass] is > 0 and < TrackLlr && _hope < TrackLeastOthers) continue;
            if (extra?.Type >= ApBothCalls && MathF.Abs(freq - context.QsoFreq) > ApWidth) continue;
            float* soft = _soft.At + (extra is null ? order[pass] : LlrSets)*BitPad;
            if (extra is null) _known.Span.Clear();
            else InsertKnown(extra, extraDeep ? TrackKnownBits(extra) : _soft.At, soft);
            int errors;
            float distance;
            // with the tracker, soft bits from 1 symbol are only for strong signals
            if (extra is null && order[pass] == TrackLlr ? !DecodeTracked(tries, _failed, out errors, out distance)
                : !LdpcDecoder.Decode(soft, _known.At, extraDeep && extra is null && order[pass] == 0 ? OsdNone : tries, _word.At, out errors, out distance)) continue;
            Signal? signal = Accept(candidate, freq, start, good, errors, distance, extra, second: false, noise, context, out bool tooWeak);
            if (tooWeak) failure = Failure.TryAgain;
            if (tooWeak || signal is not null) return signal;
        }
        // the tracker has told that there is a signal; without it, enough sync symbols have to be right
        if (context.Depth == DepthFast || (extraDeep ? order.Length == 0 : good < SyncSecondTry)) return null;
        float[] uneven = [];
        if (extraDeep)
        {
            uneven = UnevenNoise();
            if (TryWithInterference([(null, true), (uneven, false)], candidate, freq, start, good, noise, tries, context) is { } found) return found;
            _power.Span.CopyTo(_first.Span);
            _ampR.Span.CopyTo(_first.Span[PowerSize..]);
            _ampI.Span.CopyTo(_first.Span[(2*PowerSize)..]);
        }
        if (SecondTry(candidate, freq, start, noise, tries, context) is { } second) return second;
        if (extraDeep && _kept is null)
        {
            _first.Span[..PowerSize].CopyTo(_power.Span);     // as it was before the second tries
            _first.Span.Slice(PowerSize, PowerSize).CopyTo(_ampR.Span);
            _first.Span.Slice(2*PowerSize, PowerSize).CopyTo(_ampI.Span);
            _kept = TryWithInterference([(uneven, true)], candidate, freq, start, good, noise, tries, context) ?? _kept;
        }
        return _kept is null ? null : _kept with { Extra = failure };
    }

    /// <summary>For the second tries, where a signal that is too weak to be believed does not end the search: returns it, or null and keeps it.</summary>
    private Signal? Take(Signal? signal)
    {
        if (signal is null || signal.Extra == Failure.None) return signal;
        _kept ??= signal;
        return null;
    }

    /// <summary>The error correction has found a codeword, in _word: is it a message? Returns the signal, or null. What only
    /// depth 3 or a second try finds is checked more strictly. So are a free text, because any random bits are one, and rare kinds of
    /// message.</summary>
    /// <param name="candidate">What is being decoded.</param>
    /// <param name="freq">Its frequency.</param>
    /// <param name="start">Its first sample.</param>
    /// <param name="good">Number of good sync symbols.</param>
    /// <param name="errors">Errors that were corrected.</param>
    /// <param name="distance">Their weight.</param>
    /// <param name="apriori">What was known, or null.</param>
    /// <param name="second">Is this a second try?</param>
    /// <param name="noise">See Decode.</param>
    /// <param name="context">See there.</param>
    /// <param name="tooWeak">It cannot be believed, and other soft bits will not help.</param>
    private Signal? Accept(in Candidate candidate, float freq, int start, int good, int errors, float distance, Apriori? apriori, bool second,
        Noise noise, PassContext context, out bool tooWeak)
    {
        const float Step = 1f/DownRate;
        tooWeak = false;
        byte[] bits = _word.Span[..MsgBits].ToArray();
        if (MessageText.Unpack(bits, context.Calls, learn: false) is null) return null;
        byte[] tones = LdpcCode.Tones(bits);
        if (errors > TrackCheckErrorsRare)
        {
            bool rare = MessageText.IsRare(bits), freeText = MessageText.TypeOf(bits) is (I3N3, N3FreeText or N3Telemetry);
            bool strict = rare || freeText || errors > TrackCheckErrors && (context.ExtraDeep || second || context.Depth == DepthDeep);
            var (slack, share) = rare ? (-TrackCheckLeastRare, 0) : freeText ? (-TrackCheckLeastText, 0) : (TrackCheckSlack, TrackCheckShare);
            if (strict && !IsBelievable(tones, apriori?.Known, slack, share)) return null;
        }
        float snr = SnrOf(tones, noise.Printed);
        bool weak = good <= SyncWeak && snr < SnrMin;
        tooWeak = weak && SnrOf(tones, noise.Least) < SnrMin;
        return tooWeak ? null : new(bits, tones, freq, (start - 1)*Step, MathF.Max(snr, SnrMin), candidate.Sync, errors, distance, apriori?.Type ?? 0)
        {
            Extra = weak ? Failure.TryAgain : Failure.None
        };
    }

    /// <summary>Noise of each tone relative to the mean, from the weakest of its powers: the signal is in it only now and
    /// then.</summary>
    private float[] UnevenNoise()
    {
        var uneven = new float[Tones];
        Span<double> calm = stackalloc double[Tones];
        calm.Clear();                                         // memory on the stack is not
        Span<float> powers = stackalloc float[Symbols];
        double mean = 0;
        for (int t = 0; t < Tones; t++)
        {
            int n = 0;
            for (int k = 0; k < Symbols; k++)
            {
                float* p = _power.At + k*Tones;
                bool inside = p[0] + p[1] != 0;               // of the recording
                if (inside && !(k%CostasStep is var c && c < CostasLen && Costas[c] == t)) powers[n++] = p[t];
            }
            powers[..n].Sort();
            int few = (int)(TrackCalm*n);
            for (int i = 0; i < few; i++) calm[t] += powers[i];
            if (few > 0) calm[t] /= few;
            mean += calm[t]/Tones;
        }
        for (int t = 0; t < Tones; t++) uneven[t] = mean > 0 ? MathF.Max((float)(calm[t]/mean), TrackUnevenMin) : 1;
        return uneven;
    }

    /// <summary>A signal is there, but it did not decode. Try again as if other stations were in the way: with this much noise in each tone,
    /// or null, and maybe with single tones that are hit by them. Returns the signal, or null.</summary>
    private Signal? TryWithInterference((float[]? Uneven, bool Hit)[] ways, in Candidate candidate, float freq, int start, int good, Noise noise, int tries, PassContext context)
    {
        _known.Span.Clear();
        foreach (var (uneven, hit) in ways)
        {
            _tracker!.Prepare(_power.At, _ampR.At, _ampI.At, null, uneven, hit);
            if (_tracker.Track(null, null, _tracked.At) < TrackAll || !DecodeTracked(tries, _failed, out int errors, out float distance)) continue;
            if (Take(Accept(candidate, freq, start, good, errors, distance, null, second: true, noise, context, out _)) is { } signal) return signal;
        }
        return null;
    }

    /// <summary>A signal is there, but it did not decode. The best time and frequency for the sync symbols is not always the best
    /// for the others: another signal, noise or fading may have moved it. So try again a little beside it. _re and _im hold
    /// its band. Returns the signal, or null.</summary>
    private Signal? SecondTry(in Candidate candidate, float freq, int start, Noise noise, int tries, PassContext context)
    {
        bool extraDeep = context.ExtraDeep, deep = context.Depth == DepthDeep;
        (int Time, int Freq)[] steps = extraDeep ? TrackTrySteps : SecondTrySteps;
        int count = deep ? steps.Length : extraDeep ? TrackTries : SecondTries, shift = 0;          // shift: of the band in _re and _im
        _known.Span.Clear();
        for (int i = 0; i < count; i++)
        {
            int at = start + steps[i].Time;
            float near = freq + steps[i].Freq*SecondTryHz;
            if (steps[i].Freq != shift) Downsample(context.Band, near);
            shift = steps[i].Freq;
            int good = SyncSymbols(at);
            if (good <= SyncReject) continue;
            DataTones(at);
            if (extraDeep)
            {
                _tracker!.Prepare(_power.At, _ampR.At, _ampI.At);
                if (_tracker.Track(null, null, _tracked.At) < TrackAll) continue;
            }
            else SoftBits();
            foreach (int set in extraDeep ? _setTracked : shift == 0 ? _setsNormal : _setsShifted)
            {
                int errors;
                float distance;
                if (extraDeep ? !DecodeTracked(tries, i < TrackTries ? _failed : 0, out errors, out distance)
                    : !LdpcDecoder.Decode(_soft.At + set*BitPad, _known.At, OsdOnBits, _word.At, out errors, out distance)) continue;
                if (Take(Accept(candidate, near, at, good, errors, distance, null, second: true, noise, context, out _)) is { } signal) return signal;
            }
        }
        return null;
    }

    /// <summary>Cuts the band freq - 1.5 ... freq + 8.5 tones out of the spectrum of the recording, moves freq to zero
    /// and transforms back: 2812 samples, 200 per second.</summary>
    public void Downsample(Band band, float freq)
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

    /// <summary>For ExpectedFinder, after Downsample: mean power of a tone in the band.</summary>
    public float NoiseOfTone()
    {
        double sum = 0;
        for (int i = 0; i < DownSamples; i++) sum += _re.At[i]*_re.At[i] + _im.At[i]*_im.At[i];
        return (float)(sum/DownSamples*DownSymbol*DownRate/((BandBelow + BandAbove)*Baud));
    }

    /// <summary>For ExpectedFinder, after Downsample: the amplitudes of all tones of a signal that begins at start. Each is divided by the noise:
    /// the mean of half the power of the other tones and half of `noise`, which goes to level. 0 outside the recording.</summary>
    public void ToneAmplitudes(int start, float noise, float* ampR, float* ampI, float* level)
    {
        for (int k = 0; k < Symbols; k++, ampR += Tones, ampI += Tones, level += Tones)
        {
            int at = start + k*DownSymbol;
            if (at < 0 || at + DownSymbol > DownSamples)
            {
                new Span<float>(ampR, Tones).Clear();
                new Span<float>(ampI, Tones).Clear();
                new Span<float>(level, Tones).Clear();
                continue;
            }
            SymbolTones(_re.At + at, _im.At + at, ampR, ampI);
            Vector256<float> r = Simd.Load(ampR), q = Simd.Load(ampI), p = r*r + q*q;
            float sum = 0;
            for (int t = 0; t < Tones; t++) sum += p.GetElement(t);
            Vector256<float> v = (Simd.All(sum) - p)*(0.5f/(Tones - 1)) + Simd.All(0.5f*noise), scale = Vector256<float>.One/Vector256.Sqrt(v);
            scale = Vector256.ConditionalSelect(Vector256.GreaterThan(v, default), scale, default);
            v.Store(level);
            (r*scale).Store(ampR);
            (q*scale).Store(ampI);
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

    private void DataTones(int start)
    {
        for (int h = 0; h < 2; h++)
        {
            for (int k = 0; k < DataSymbols/2; k++) Demodulate(start, CostasLen + h*CostasStep + k);
        }
    }

    /// <summary>Soft bits from the data symbols: for groups of 1, 2 and 3 symbols, the largest power of the sum of tone
    /// amplitudes over all tone patterns with a bit set, compared with the same for the bit clear. The largest
    /// powers are kept per tone of each symbol, which serves all its bits. A group that runs past the data borrows
    /// the next (sync) symbol, as in WSJT-X.</summary>
    private void SoftBits()
    {
        const int Half = DataSymbols/2;
        float* ampR = _ampR.At, ampI = _ampI.At, m = stackalloc float[3*Tones];
        Vector256<float>* second = stackalloc Vector256<float>[Tones];
        for (int h = 0; h < 2; h++)
        {
            int first = CostasLen + h*CostasStep, bit = h*Half*SymbolBits;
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

    // ---- with the channel tracker ----------------------------------------------------------

    /// <summary>Is there a signal at all? If so, _tracked gets the soft bits of the channel tracker.</summary>
    private bool TrackSignal()
    {
        _tracker ??= new();
        if (_tracker.QuickTest(_power.At) < TrackQuick) return false;
        _tracker.Prepare(_power.At, _ampR.At, _ampI.At);
        return _tracker.TrackFirst() >= TrackOne && _tracker.Track(null, null, _tracked.At) >= TrackAll;
    }

    /// <summary>Error correction of the soft bits of the tracker. If it fails, what it has learnt about the bits helps the
    /// tracker to tell the tones apart, and it tries again, unless the soft bits are hopeless. failed: see LdpcDecoder.Decode</summary>
    private bool DecodeTracked(int tries, int failed, out int errors, out float distance)
    {
        float* soft = _tracked.At, learnt = _learnt.At, prior = _prior.At;
        _learnt.Span.Clear();                                 // belief propagation can end before it is written
        bool found = LdpcDecoder.Decode(soft, _known.At, tries, _word.At, out errors, out distance, learnt, TrackLeastFirst, failed, out float promise, out _hope);
        if (!found && promise < TrackLeastRounds) return false;
        for (int round = 1; round <= TrackRounds && !found; round++)
        {
            for (int i = 0; i < LdpcN; i++) prior[i] = Math.Clamp(TrackFeedback*(learnt[i] - soft[i]), -TrackFeedbackMax, TrackFeedbackMax);
            _tracker!.Track(null, prior, soft);
            found = LdpcDecoder.Decode(soft, _known.At, round == TrackRounds ? tries : OsdNone, _word.At, out errors, out distance, learnt, TrackLeastLast, failed, out _, out _);
        }
        return found;
    }

    /// <summary>The soft bits of the tracker with some bits known. Known bits mean known tones, which help it like the sync
    /// symbols do.</summary>
    private float* TrackKnownBits(Apriori apriori)
    {
        for (int i = 0; i < LdpcN; i++) _prior.At[i] = apriori.Known[i] == 0 ? 0 : apriori.Bits[i] != 0 ? TrackKnown : -TrackKnown;
        _tracker!.Prepare(_power.At, _ampR.At, _ampI.At);
        _tracker.Track(null, _prior.At, _tracked.At);
        return _tracked.At;
    }

    /// <summary>Is this message a much better explanation of the recording than a random one? The error correction finds some
    /// codeword near any soft bits if it searches long enough. Among 2^77 messages one is by chance better than the
    /// average by a factor of 2^77, so a real one has to be better than that; by less if some bits were known. slack:
    /// a real one between strong neighbours can miss that by a little, and by a share of the evidence for a signal.</summary>
    private bool IsBelievable(byte[] tones, byte[]? known, float slack, float share)
    {
        int unknown = MsgBits - (known?.AsSpan(0, MsgBits).Count((byte)1) ?? 0);
        _tracker ??= new();
        _tracker.Prepare(_power.At, _ampR.At, _ampI.At, tones);
        float message = _tracker.Track(tones, null, null), any = _tracker.Track(null, null, null);
        _tracker.Prepare(_power.At, _ampR.At, _ampI.At);      // as it was
        return message - any - (float)Ln2*unknown >= -slack - share*any;
    }

    /// <summary>The soft bits with the known ones made certain.</summary>
    private void InsertKnown(Apriori known, float* received, float* soft)
    {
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
        return SnrOf(signal, noise);
    }
    public static float SnrOf(float signal, float noise)
    {
        float ratio = signal/noise/SnrNoiseScale - 1;
        return DbPerBel*MathF.Log10(ratio > SnrRatioMin ? ratio : SnrRatioFloor) - SnrBandwidthDb;
    }
}
