// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Express8Net;

/// <summary>The pulse that shapes the frequency of a signal.</summary>
internal static class Gfsk
{
    /// <summary>The error function.</summary>
    private static double Erf(double x)
    {
        double z = Math.Abs(x), result;
        if (z < ErfSeriesEnd)                                 // power series
        {
            double term = z, sum = z;
            for (int n = 1; Math.Abs(term) > ErfPrecision*sum; n++)
            {
                term *= -z*z/n;
                sum += term/(2*n + 1);
            }
            result = 2/Math.Sqrt(Math.PI)*sum;
        }
        else                                                  // continued fraction
        {
            double f = 0;
            for (int n = ErfFractions; n > 0; n--) f = n/2.0/(z + f);
            result = 1 - Math.Exp(-z*z)/((z + f)*Math.Sqrt(Math.PI));
        }
        return x < 0 ? -result : result;
    }

    /// <summary>The pulse at t, in symbols from its middle.</summary>
    public static double Pulse(double t)
    {
        double c = Math.PI*Math.Sqrt(2/Math.Log(2))*GfskBt;
        return 0.5*(Erf(c*(t + 0.5)) - Erf(c*(t - 0.5)));
    }
}

/// <summary>Removes a decoded signal from the audio.
///
/// The message gives the transmitted waveform, so the signal is c(t) a(t), with c the known unit phasor and a the
/// unknown amplitude and phase, which only change slowly. a is estimated by low-pass filtering x(t) c*(t) with a
/// cos^2 window of 4001 samples, and 2 Re(a c) is subtracted.
///
/// The filter passes a few Hz, so its output is computed at every 16th sample, with straight lines between. With
/// cos^2(pi j/N) = 1/2 + 1/2 cos(2 pi j/N) it is a combination of three window sums (of y, y cos and y sin, y = x c*),
/// and each comes from sums over blocks of 16 samples as the difference of two running totals.
///
/// The second stage of ExtraDeep uses a longer window. It follows a changing amplitude less well, but leaves alone what a
/// second station only a few Hz away adds to it. RemoveTogether, for the last stage, does better: it finds the amplitudes of
/// stations that overlap together.</summary>
internal sealed unsafe partial class Subtractor(Workers workers)
{
    private const int Sums = 8, SymbolBlocks = SymbolSamples/SubBlock;
    private const int Tasks = (Symbols + SymbolTask - 1)/SymbolTask, PhaseBlocks = SymbolSamples/PhaseBlock;

    // ---- tables ----------------------------------------------------------------------------

    // Phase from the pulses of the next (0), this (1) and the previous symbol (2), integrated from the start of the
    // symbol: at the start of each phase block, and from there on.
    private static readonly double[,] _phaseAt = new double[PulseSymbols, PhaseBlocks + 1];
    private static readonly Memory<float> _phaseIn = new(PulseSymbols*SymbolSamples);
    private static readonly float[] _ramp = new float[SymbolSamples/RampFraction];
    private static readonly Memory<float> _line = new(SubBlock), _count = new(PhaseBlock);

    /// <summary>A low-pass filter.</summary>
    private sealed class Filter
    {
        public readonly int Length, Blocks;
        // a turn over the window: within a block, and at each block
        public readonly Memory<float> BlockCos = new(SubBlock), BlockSin = new(SubBlock);
        public readonly double[] TurnCos, TurnSin;
        // gain at the q-th block edge from the start and from the end, where part of the window hangs over it
        public readonly double[] StartGain, StopGain;

        public Filter(int length)
        {
            (Length, Blocks) = (length, length/SubBlock);
            for (int i = 0; i < SubBlock; i++) (BlockSin.At[i], BlockCos.At[i]) = ((float)Math.Sin(TwoPi*i/length), (float)Math.Cos(TwoPi*i/length));
            (TurnCos, TurnSin) = (new double[Blocks], new double[Blocks]);
            for (int i = 0; i < Blocks; i++) (TurnSin[i], TurnCos[i]) = Math.SinCos(TwoPi*i/Blocks);
            (StartGain, StopGain) = (Gains(0), Gains(1));
        }

        private double[] Gains(int last)
        {
            var gains = new double[Blocks/2 + 1];
            double over = 0;
            for (int q = Blocks/2, j = Length/2; q >= 0; q--)
            {
                for (; j >= q*SubBlock - last; j--) over += Math.Pow(Math.Cos(Math.PI*j/Length), 2);
                gains[q] = 1/(1 - over/(Length/2));
            }
            return gains;
        }
    }
    private static readonly Filter _normal = new(FilterLen), _long = new(FilterLenLong);

    // The filter that cuts out the band around a bin of the spectrum of the whole recording. It is 0 in the middle of each band that
    // lands on the wanted one when only every 15th sample is kept, and below 1e-4 in all of them. What it does to the wanted band is
    // known and undone.
    private static readonly double[] _zoomShape = new double[ZoomOrder*Zoom];    // its taps for a band around 0 Hz
    private static readonly float[] _zoomUndo = new float[ZoomGains];            // for the power, by the distance from the middle

    static Subtractor()
    {
        _zoomShape[0] = 1;
        for (int k = 0; k < ZoomOrder; k++)
        {
            for (int i = _zoomShape.Length - 1; i >= 0; i--) for (int j = Math.Max(i - Zoom + 1, 0); j < i; j++) _zoomShape[i] += _zoomShape[j];
        }
        for (int k = 0; k < ZoomGains; k++)
        {
            double a = Math.PI*k/SlotSamples;
            _zoomUndo[k] = (float)Math.Pow(k == 0 ? 1.0/Zoom : Math.Sin(a)/Math.Sin(Zoom*a), 2*ZoomOrder);
        }
        for (int part = 0; part < PulseSymbols; part++)
        {
            double sum = 0, atBlock = 0;
            for (int u = 0; u < SymbolSamples; u++)
            {
                if (u%PhaseBlock == 0) _phaseAt[part, u/PhaseBlock] = atBlock = sum;
                _phaseIn.At[part*SymbolSamples + u] = (float)(sum - atBlock);
                sum += TwoPi/SymbolSamples*Gfsk.Pulse((part*SymbolSamples + u + 1)/(double)SymbolSamples - PulseSymbols/2.0);
            }
            _phaseAt[part, PhaseBlocks] = sum;
        }
        for (int i = 0; i < _ramp.Length; i++) _ramp[i] = (float)((1 - Math.Cos(TwoPi*i/(2*_ramp.Length)))/2);
        for (int i = 0; i < SubBlock; i++) _line.At[i] = i/(float)SubBlock;
        for (int i = 0; i < PhaseBlock; i++) _count.At[i] = i;
    }

    // ---- working memory --------------------------------------------------------------------

    /// <summary>For one start time of the signal: sums over the blocks, and the amplitude at their edges.</summary>
    private sealed class Estimate
    {
        public readonly Memory<float> Sums = new(SubBlocks*Subtractor.Sums), Re = new(SubBlocks + 1), Im = new(SubBlocks + 1);
        public readonly double[] Ring = new double[(FilterLenLong/SubBlock + 1)*6];
        public Memory<float>? Rest, Z;                        // for the refinement of the start time
    }

    private readonly Memory<float> _re = new(SignalSamples), _im = new(SignalSamples);       // the phasor
    private readonly Estimate _signal = new();
    private readonly Estimate[] _trials = [new(), new(), new()];

    // ---- the signal ------------------------------------------------------------------------

    /// <summary>Removes a signal.</summary>
    /// <param name="audio">Start of the recording. There are zeros before and after it.</param>
    /// <param name="signal">What to remove.</param>
    /// <param name="refine">First find the start time that leaves the least power.</param>
    /// <param name="fix">See <see cref="PowerLeft"/>.</param>
    /// <param name="known">The start time if it is known already, as this method returned it.</param>
    /// <param name="longer">Use the longer filter.</param>
    /// <returns>The first sample of the signal, or null if no start time was found.</returns>
    public int? Remove(float* audio, Signal signal, bool refine = false, bool fix = false, int? known = null, bool longer = false)
    {
        Filter filter = longer ? _long : _normal;
        var turns = new Turns(signal);
        int StartAt(int shift) => (int)(signal.Time*SampleRate + 1f + shift) - 1;
        int start = known ?? StartAt(0);
        float* at = audio + start;
        if (!refine || known is not null)
        {
            ForSymbols(s => { MakePhasor(s, turns); SumSymbol(at, s, filter, _signal); });
        }
        else
        {
            ForSymbols(s => MakePhasor(s, turns));
            var power = new float[Trials];
            workers.Run(Trials, t => power[t] = PowerLeft(audio, StartAt((t - 1)*TrialStep), signal.Freq, fix, _trials[t]));
            // the lowest point of a parabola through the three
            float slope = (power[2] - power[0])/2, bend = (power[2] + power[0] - 2*power[1])/2, shift = -slope/(2*bend);
            if (!(MathF.Abs(shift) <= 1)) return null;
            start = StartAt((int)MathF.Round(TrialStep*shift, MidpointRounding.AwayFromZero));
            at = audio + start;
            float* moved = at;
            ForSymbols(s => SumSymbol(moved, s, filter, _signal));
        }
        Amplitude(filter, _signal);
        ForSymbols(s => RemoveSymbol(audio, start, s, _signal, audio + start));
        return start;
    }

    private void ForSymbols(Action<int> action) => workers.Run(Tasks, t =>
    {
        for (int s = t*SymbolTask; s < Math.Min((t + 1)*SymbolTask, Symbols); s++) action(s);
    });

    /// <summary>The phase of a signal.</summary>
    private sealed class Turns
    {
        private readonly byte[] _tones;
        public readonly double Speed;
        public readonly double[] Phases = new double[Symbols];   // at the start of each symbol

        public Turns(Signal signal)
        {
            (_tones, Speed) = (signal.Tones, TwoPi*signal.Freq/SampleRate);
            double phase = 0;
            for (int s = 0; s < Symbols; s++)
            {
                Phases[s] = phase;
                var (left, tone, right) = At(s);
                phase += Speed*SymbolSamples + left*_phaseAt[2, PhaseBlocks] + tone*_phaseAt[1, PhaseBlocks] + right*_phaseAt[0, PhaseBlocks];
                phase %= TwoPi;
            }
        }

        /// <summary>The tone of a symbol and those next to it.</summary>
        public (int Left, int Tone, int Right) At(int s) => (_tones[Math.Max(s - 1, 0)], _tones[s], _tones[Math.Min(s + 1, Symbols - 1)]);
    }

    /// <summary>sin and cos of 0 ... 200</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (Vector256<float> Sin, Vector256<float> Cos) SinCos(Vector256<float> x)
    {
        Vector256<int> n = Vector256.ConvertToInt32Native(x*Simd.All(TwoOverPi) + Simd.All(0.5f));
        Vector256<float> k = Vector256.ConvertToSingle(n);
        x = x - k*Simd.All(HalfPiA) - k*Simd.All(HalfPiB) - k*Simd.All(HalfPiC);
        Vector256<float> y = x*x;
        Vector256<float> s = x + x*y*(Simd.All(SinX3) + y*(Simd.All(SinX5) + y*Simd.All(SinX7)));
        Vector256<float> c = Simd.All(1) + y*Simd.All(CosX2) + y*y*(Simd.All(CosX4) + y*(Simd.All(CosX6) + y*Simd.All(CosX8)));
        Vector256<int> one = Vector256.Create(1), two = Vector256.Create(2);
        Vector256<float> odd = Vector256.Equals(n & one, one).AsSingle();
        Vector256<float> sin = Vector256.ConditionalSelect(odd, c, s), cos = Vector256.ConditionalSelect(odd, s, c);
        return (sin ^ ((n & two) << SignShift).AsSingle(), cos ^ (((n + one) & two) << SignShift).AsSingle());
    }

    private void MakePhasor(int s, Turns turns) => MakePhasor(s, turns, _re.At + s*SymbolSamples, _im.At + s*SymbolSamples);

    /// <summary>The phasor of symbol s.</summary>
    private static void MakePhasor(int s, Turns turns, float* re, float* im)
    {
        double phase = turns.Phases[s], speed = turns.Speed;
        float* after = _phaseIn.At, now = after + SymbolSamples, before = now + SymbolSamples, count = _count.At;
        var (left, tone, right) = turns.At(s);
        Vector256<float> w = Simd.All((float)speed), vl = Simd.All(left), vt = Simd.All(tone), vr = Simd.All(right);
        for (int b = 0; b < PhaseBlocks; b++)
        {
            // the phase at the start of the block in double precision, then small steps in single precision
            double p = phase + speed*(b*PhaseBlock) + left*_phaseAt[2, b] + tone*_phaseAt[1, b] + right*_phaseAt[0, b];
            Vector256<float> start = Simd.All((float)(p - TwoPi*Math.Floor(p/TwoPi)));
            for (int t = 0, u = b*PhaseBlock; t < PhaseBlock; t += Lanes, u += Lanes)
            {
                var (sin, cos) = SinCos(start + (w*Simd.Load(count + t) + (vl*Simd.Load(before + u) + vt*Simd.Load(now + u) + vr*Simd.Load(after + u))));
                cos.Store(re + u);
                sin.Store(im + u);
            }
        }
        if (s == 0) for (int i = 0; i < _ramp.Length; i++) { re[i] *= _ramp[i]; im[i] *= _ramp[i]; }
        if (s == Symbols - 1)
        {
            for (int i = 0, u = SymbolSamples - _ramp.Length; i < _ramp.Length; i++, u++) { re[u] *= 1 - _ramp[i]; im[u] *= 1 - _ramp[i]; }
        }
    }

    // ---- the filter ------------------------------------------------------------------------

    /// <summary>For each block of 16 samples of y = x c*, with x from at on: the sums of y, y cos and y sin.</summary>
    private void SumSymbol(float* at, int s, Filter filter, Estimate estimate) =>
        SumSymbol(at, s, _re.At + s*SymbolSamples, _im.At + s*SymbolSamples, filter, estimate);

    private static void SumSymbol(float* at, int s, float* re, float* im, Filter filter, Estimate estimate)
    {
        float* x = at + s*SymbolSamples;
        float* sums = estimate.Sums.At + s*SymbolBlocks*Sums;
        Vector256<float> c0 = Simd.Load(filter.BlockCos.At), c1 = Simd.Load(filter.BlockCos.At + Lanes);
        Vector256<float> s0 = Simd.Load(filter.BlockSin.At), s1 = Simd.Load(filter.BlockSin.At + Lanes);
        for (int i = 0; i < SymbolSamples; i += SubBlock, sums += Sums)
        {
            Vector256<float> x0 = Simd.Load(x + i), x1 = Simd.Load(x + i + Lanes);
            Vector256<float> r0 = x0*Simd.Load(re + i), r1 = x1*Simd.Load(re + i + Lanes);
            Vector256<float> q0 = x0*Simd.Load(im + i), q1 = x1*Simd.Load(im + i + Lanes);
            sums[0] = Simd.Sum(r0 + r1);
            sums[1] = -Simd.Sum(q0 + q1);
            sums[2] = Simd.Sum(r0*c0 + r1*c1);
            sums[3] = -Simd.Sum(q0*c0 + q1*c1);
            sums[4] = Simd.Sum(r0*s0 + r1*s1);
            sums[5] = -Simd.Sum(q0*s0 + q1*s1);
        }
    }

    /// <summary>The amplitude of the signal at the edges of the blocks.</summary>
    private static void Amplitude(Filter filter, Estimate estimate)
    {
        int blocks = filter.Blocks, half = blocks/2, rows = blocks + 1;
        double[] turnCos = filter.TurnCos, turnSin = filter.TurnSin, startGain = filter.StartGain, stopGain = filter.StopGain;
        float* sums = estimate.Sums.At, re = estimate.Re.At, im = estimate.Im.At;
        fixed (double* ring = estimate.Ring)                  // the running totals at the last edges
        {
            Vector256<double> turned = default;               // sum y cos, sum y sin
            Vector128<double> plain = default;                // sum y
            int slot = 0, into = 0, turn = 0;                 // edge modulo rows and blocks, q modulo blocks
            for (int edge = 0; edge <= SubBlocks + half; edge++)
            {
                turned.Store(ring + 6*slot);
                plain.Store(ring + 6*slot + 4);
                int q = edge - half;                          // its window covers the blocks q - half ... q + half - 1
                if (q >= 0)
                {
                    Vector256<double> t = turned;
                    Vector128<double> p = plain;
                    if (q >= half)
                    {
                        double* old = ring + 6*(slot + 1 == rows ? 0 : slot + 1);
                        t -= Vector256.Load(old);
                        p -= Vector128.Load(old + 4);
                    }
                    double gain = 0.5/(filter.Length/2);
                    if (q <= half) gain *= startGain[q];
                    if (SubBlocks - q <= half) gain *= stopGain[SubBlocks - q];
                    p = (p + t.GetLower()*turnCos[turn] + t.GetUpper()*turnSin[turn])*gain;
                    re[q] = (float)p[0];
                    im[q] = (float)p[1];
                    if (++turn == blocks) turn = 0;
                }
                if (edge < SubBlocks)
                {
                    float* b = sums + edge*Sums;
                    double c = turnCos[into], s = turnSin[into];
                    plain += Vector128.Create((double)b[0], b[1]);
                    turned += Vector256.Create((double)b[2], b[3], b[4], b[5])*c + Vector256.Create(-(double)b[4], -(double)b[5], b[2], b[3])*s;
                }
                if (++slot == rows) slot = 0;
                if (++into == blocks) into = 0;
            }
        }
    }

    /// <summary>Writes symbol s of the audio, without the signal, to output[s*1920 ...]. Only for samples that are in
    /// the recording.</summary>
    private void RemoveSymbol(float* audio, int start, int s, Estimate estimate, float* output)
    {
        int first = s*SymbolSamples, from = Math.Max(first, -start), to = Math.Min(first + SymbolSamples, SlotSamples - start);
        float* x = audio + start, re = _re.At, im = _im.At, line = _line.At;
        for (int b = first/SubBlock; b < (first + SymbolSamples)/SubBlock; b++)
        {
            int i = b*SubBlock;
            float r0 = estimate.Re.At[b], q0 = estimate.Im.At[b], dr = estimate.Re.At[b + 1] - r0, dq = estimate.Im.At[b + 1] - q0;
            if (i >= from && i + SubBlock <= to)
            {
                for (int t = 0; t < SubBlock; t += Lanes)
                {
                    Vector256<float> f = Simd.Load(line + t), r = Simd.All(r0) + Simd.All(dr)*f, q = Simd.All(q0) + Simd.All(dq)*f;
                    (Simd.Load(x + i + t) - Simd.All(2)*(r*Simd.Load(re + i + t) - q*Simd.Load(im + i + t))).Store(output + i + t);
                }
                continue;
            }
            for (int k = Math.Max(i, from); k < Math.Min(i + SubBlock, to); k++)
            {
                float f = line[k - i];
                output[k] = x[k] - 2*((r0 + dr*f)*re[k] - (q0 + dq*f)*im[k]);
            }
        }
    }

    // ---- the start time --------------------------------------------------------------------

    /// <summary>Power that is left in the band of the signal if it is removed at a start time.
    ///
    /// With fix, that is the power of the whole signal, as in WSJT-X, see BandPower. By default it is what the original express8
    /// measured: an FFT over the first 7.5 s only, read at twice the frequency of the signal, and raw samples past the
    /// end of the FFT.</summary>
    private float PowerLeft(float* audio, int start, float freq, bool fix, Estimate estimate)
    {
        const int half = TrialFft;
        float* rest = (estimate.Rest ??= new(RestLength)).At, z = (estimate.Z ??= new(2*TrialFft)).At;
        for (int s = 0; s < Symbols; s++) SumSymbol(audio + start, s, _normal, estimate);
        Amplitude(_normal, estimate);
        // silence where the signal is outside the recording; after the signal it always is
        new Span<float>(rest, Math.Clamp(-start, 0, SignalSamples)).Clear();
        int end = Math.Clamp(SlotSamples - start, 0, SignalSamples);
        new Span<float>(rest + end, SignalSamples - end).Clear();
        for (int s = 0; s < Symbols; s++) RemoveSymbol(audio, start, s, estimate, rest);
        const float Df = (float)SampleRate/SlotSamples;
        int low = (int)((freq - BandBelow*Baud)/Df), high = (int)((freq + BandAbove*Baud)/Df);
        if (fix) return BandPower(rest, z, low, high);
        new Span<float>(rest, 2*half).CopyTo(new(z, 2*half));
        Fft.Forward(Fft.Trial, z);
        double sum = 0;
        for (int i = low; i <= high; i++)
        {
            double re, im;
            if (i > half) (re, im) = (rest[2*i], rest[2*i + 1]);
            else
            {
                float* a = z + 2*(i%half), b = z + 2*((half - i)%half);
                var (sin, cos) = Math.SinCos(Math.PI*i/half);
                double dr = a[1] + b[1], di = b[0] - a[0];
                re = 0.5*(a[0] + b[0] + cos*dr + sin*di);
                im = 0.5*(a[1] - b[1] + cos*di - sin*dr);
            }
            sum += re*re + im*im;
        }
        return (float)sum;
    }

    /// <summary>The power of the signal in x between two bins of the spectrum of the whole recording, both included.</summary>
    private static float BandPower(float* x, float* z, int from, int to)
    {
        int middle = (from + to)/2;
        float* taps = stackalloc float[2*ZoomOrder*ZoomRow];
        new Span<float>(taps, 2*ZoomOrder*ZoomRow).Clear();
        for (int n = 0; n < ZoomOrder*Zoom; n++)              // the latest sample has the first tap
        {
            var (sin, cos) = Math.SinCos(TwoPi*(middle*n%SlotSamples)/SlotSamples);
            int at = 2*ZoomRow*(n/Zoom) + Zoom - 1 - n%Zoom;
            taps[at] = (float)(_zoomShape[n]*cos);
            taps[ZoomRow + at] = (float)(_zoomShape[n]*sin);
        }
        const int Blocks = SignalSamples/Zoom;
        // what the next two outputs have so far
        float oneR = 0, oneI = 0, twoR = 0, twoI = 0;
        for (int b = 0; b < Blocks; b++)
        {
            Vector256<float> x0 = Simd.Load(x + b*Zoom), x1 = Simd.Load(x + b*Zoom + Lanes);
            float Part(int row) => Simd.Sum(x0*Simd.Load(taps + row*ZoomRow) + x1*Simd.Load(taps + row*ZoomRow + Lanes));
            z[2*b] = oneR + Part(0);
            z[2*b + 1] = oneI + Part(1);
            (oneR, oneI, twoR, twoI) = (twoR + Part(2), twoI + Part(3), Part(4), Part(5));
        }
        new Span<float>(z + 2*Blocks, 2*(ZoomFft - Blocks)).Clear();
        (z[2*Blocks], z[2*Blocks + 1], z[2*Blocks + 2], z[2*Blocks + 3]) = (oneR, oneI, twoR, twoI);
        Fft.Forward(Fft.Zoom, z);
        double sum = 0;
        for (int i = from; i <= to; i++)
        {
            float* v = z + 2*(i%ZoomFft);
            sum += (v[0]*v[0] + v[1]*v[1])*_zoomUndo[Math.Abs(i - middle)];
        }
        return (float)sum;
    }
}
