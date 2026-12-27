// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Express8Net;

/// <summary>The channel tracker: soft bits that use all 79 symbols together. An object is for one thread.</summary>
/// <remarks>
/// The other soft bits compare tones within groups of 1, 2 or 3 symbols, and know nothing of the phase from one group to
/// the next. But the phase of a transmission is continuous, and it only drifts slowly on its way, so what the other symbols
/// say about the phase helps to tell the tones of this one apart. The 21 sync symbols, whose tones are known, help most.
///
/// The channel multiplies the signal by a complex gain: one of TrackLevels amplitudes and TrackPhases phases, which wander
/// from symbol to symbol. The forward-backward algorithm gives the probability of every tone of every symbol, given all the
/// others. How fast the gain wanders is not known, nor the last bit of frequency offset, so several models are run and
/// averaged, each with the probability that it explains the recording. That probability against noise alone also tells if
/// there is a signal at all.
///
/// Models that are alike run side by side, one in each lane of a vector, see <see cref="Family"/>.
/// </remarks>
internal sealed unsafe class Tracker
{
    private const int Phases = TrackPhases, Half = Phases/2, Sets = TrackLevels + 1;
    /// <summary>Numbers per tone: the likelihoods of a steady signal, then of each amplitude of a fading one, for each
    /// phase; and per symbol.</summary>
    private const int ToneRow = Sets*Phases, SymbolRow = Tones*ToneRow;

    /// <summary>1 for a steady signal, then the amplitudes of fading, equally likely with a Rayleigh distribution of mean
    /// square 1.</summary>
    private static readonly float[] _amplitudes = [1, .. Enumerable.Range(0, TrackLevels).Select(l => (float)Math.Sqrt(-Math.Log(1 - (l + 0.5)/TrackLevels)))];
    private static readonly Vector256<float> _cos = Lane(q => Math.Cos(2*Math.PI*q/Phases)), _sin = Lane(q => Math.Sin(2*Math.PI*q/Phases));
    /// <summary>The number of a symbol in its Costas array, or -1.</summary>
    private static readonly int[] _syncOf = [.. Enumerable.Range(0, Symbols).Select(k => k%CostasStep < CostasLen ? k%CostasStep : -1)];
    /// <summary>The number of a data symbol among those.</summary>
    private static readonly int[] _dataOf = [.. Enumerable.Range(0, Symbols).Select(k => _syncOf[k] >= 0 ? -1 : k - CostasLen*(k/CostasStep + 1))];
    /// <summary>The tone for each number, and the number for each tone.</summary>
    private static readonly int[] _gray = GrayMap, _numberOf = [.. Enumerable.Range(0, Tones).Select(t => Array.IndexOf(GrayMap, t))];

    private static Vector256<float> Lane(Func<int, double> value) =>
        Vector256.Create((float[])[.. Enumerable.Range(0, Lanes).Select(i => (float)value(i))]);

    // ---- models ----------------------------------------------------------------------------

    /// <summary>How the gain changes from one symbol to the next.</summary>
    /// <param name="Step">Standard deviation of the phase.</param>
    /// <param name="Stay">Probability that the amplitude stays.</param>
    /// <param name="Offset">Of the frequency, in steps.</param>
    /// <param name="Odds">Logarithm of the probability of this model.</param>
    private sealed record Model(float Step, float Stay, int Offset, float Odds)
    {
        /// <summary>The probability of a turn by h - Half phases, for each h.</summary>
        public double[] Turns()
        {
            double[] p = [.. Enumerable.Range(0, Phases).Select(h => Enumerable.Range(-1, 3).Sum(whole =>
            {
                double x = (2*Math.PI*((h - Half)/(double)Phases + whole) - Offset*TrackOffset)/Step;
                return Math.Exp(-0.5*x*x);
            }))];
            double all = p.Sum();
            for (int h = 0; h < Phases; h++) if (h == 0 || p[h] < TrackTapMin*all) p[h] = 0;    // half a turn has no direction
            double kept = p.Sum();
            return [.. p.Select(x => x/kept)];
        }
    }

    private static Model[] Models(float step, float stay, int offsets) =>
        [.. Enumerable.Range(-offsets, 2*offsets + 1).Select(offset => new Model(step, stay, offset, (float)-Math.Log(2*offsets + 1)))];

    /// <summary>Models with the same amplitudes that run side by side. Their states are tables with a row for each phase. A
    /// row has some vectors with one model per lane: of fading models one for each amplitude, of steady ones as many as
    /// it takes for all of them.</summary>
    private sealed class Family
    {
        public readonly Model[] All;
        public readonly bool Fades;
        public readonly int Vectors, Size, Low, Turns;
        /// <summary>The probability of a turn by Low + h phases: for each h, and for steady models each vector.</summary>
        public readonly Memory<float> Taps;
        public readonly Vector256<float> Stay, Share;

        public Family(bool fades, params Model[] models)
        {
            (All, Fades) = (models, fades);
            Vectors = fades ? TrackLevels : (models.Length + Lanes - 1)/Lanes;
            Size = Phases*Vectors*Lanes;
            double[][] turns = [.. models.Select(m => m.Turns())];
            int from = Enumerable.Range(0, Phases).First(h => turns.Any(t => t[h] > 0)), to = Enumerable.Range(0, Phases).Last(h => turns.Any(t => t[h] > 0));
            (Low, Turns) = (from - Half, to - from + 1);
            int width = fades ? Lanes : Vectors*Lanes;
            Taps = new(Turns*width);
            for (int h = 0; h < Turns; h++) for (int m = 0; m < models.Length; m++) Taps.At[h*width + m] = (float)turns[m][from + h];
            if (!fades) return;
            Stay = Lane(m => m < models.Length ? models[m].Stay : 0);
            Share = Lane(m => m < models.Length ? (1 - models[m].Stay)/TrackLevels : 0);
        }
    }

    // The first model of the first family, where the gain fades fast, serves alone for a first test.
    private static readonly Family _fadingModels = new(true, [.. Models(TrackFastStep, TrackFastStay, 0),
        .. Models(TrackSlowStep, TrackSlowStay, TrackSlowOffsets), .. Models(TrackLooseStep, TrackLooseStay, 0)]);
    private static readonly Family _steadyModels = new(false, Models(TrackSteadyStep, 1, TrackSteadyOffsets));

    /// <summary>The working space of a family.</summary>
    private sealed class Run(Family family)
    {
        public readonly Family Family = family;
        /// <summary>The states on the way through the symbols, for each symbol and after the last.</summary>
        public readonly Memory<float> Forward = new((Symbols + 1)*family.Size);
        public readonly Memory<float> Backward = new(family.Size), Both = new(family.Size), Wide = new(3*family.Size);
        public readonly float[] Evidence = new float[family.All.Length];
        /// <summary>Models that are not far less likely than the best.</summary>
        public readonly bool[] Useful = new bool[family.All.Length];
        /// <summary>Forward and Evidence are still right.</summary>
        public bool Ready;
    }

    private readonly Run _fading = new(_fadingModels), _steady = new(_steadyModels);

    // ---- the likelihoods -------------------------------------------------------------------

    // for each symbol, the number a tone stands for, amplitude and phase: the likelihood, divided by the largest one of the
    // symbol, whose logarithm is in top; the same summed over the tones, times TrackScale; and the probability of the gain without this symbol
    private readonly Memory<float> _like = new(Symbols*SymbolRow), _sums = new(Symbols*ToneRow), _states = new(Symbols*ToneRow);
    // probability of each tone from elsewhere, and then from the recording
    private readonly Memory<float> _chance = new(Symbols*Tones), _post = new(DataSymbols*Tones);
    private readonly float[] _topSteady = new float[Symbols], _topFading = new float[Symbols];
    private float _noise, _signal;                            // power of the noise in a tone, and of the signal

    /// <summary>e^x for x up to 0, with a relative error below 1e-4. Everything below TrackLogMin counts as that: a symbol
    /// that is hit by something else must not rule out the right tones.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Exp(Vector256<float> x)
    {
        x = Simd.Larger(x, Simd.All(TrackLogMin));
        Vector256<int> n = Vector256.ConvertToInt32Native(x*Simd.All(OneOverLn2) - Simd.All(0.5f));
        Vector256<float> k = Vector256.ConvertToSingle(n), f = x - k*Simd.All(Ln2A) - k*Simd.All(Ln2B);
        Vector256<float> p = Simd.All(ExpX4)*f + Simd.All(ExpX3);
        p = p*f + Simd.All(0.5f);
        p = p*f + Simd.All(1);
        p = p*f + Simd.All(1);
        return (p.AsInt32() + (n << FloatExpShift)).AsSingle();
    }

    /// <summary>Natural logarithm, with a relative error below 1e-9. Those of the operating systems differ in the last digit,
    /// and so would the decodes.</summary>
    private static double Ln(double x)
    {
        long bits = BitConverter.DoubleToInt64Bits(x);
        int e = (int)(bits >> DoubleExpShift) - DoubleExpBias;
        double m = BitConverter.Int64BitsToDouble(bits & DoubleFraction | DoubleOne);
        if (m > Sqrt2)
        {
            m *= 0.5;
            e++;
        }
        double s = (m - 1)/(m + 1), q = s*s;                  // ln m = 2 artanh((m - 1)/(m + 1))
        return e*Ln2 + 2*s*(1 + q*(1.0/3 + q*(1.0/5 + q*(1.0/7 + q*(1.0/9 + q*(1.0/11))))));
    }

    /// <summary>Is the symbol outside the recording?</summary>
    private static bool IsErased(float* p) => p[0] + p[1] == 0;

    /// <summary>Measures noise and signal in the sync symbols. Symbols with far more noise than most, from a pulse, do not
    /// count.</summary>
    private void Measure(float* power)
    {
        const int Count = CostasArrays*CostasLen;
        float* on = stackalloc float[Count], off = stackalloc float[Count], sorted = stackalloc float[Count];
        int n = 0;
        for (int k = 0; k < Symbols; k++)
        {
            float* p = power + k*Tones;
            if (_syncOf[k] < 0 || IsErased(p)) continue;
            on[n] = p[Costas[_syncOf[k]]];
            sorted[n] = off[n] = Simd.Sum(Simd.Load(p)) - on[n];
            n++;
        }
        new Span<float>(sorted, n).Sort();
        float sumOn = 0, sumOff = 0;
        int count = 0;
        for (int i = 0; i < n; i++)
        {
            if (off[i] > TrackPulse*sorted[n/2]) continue;
            sumOff += off[i];
            sumOn += on[i];
            count++;
        }
        count = Math.Max(count, 1);
        _noise = sumOff/((Tones - 1)*count);
        _signal = MathF.Max(sumOn/count - _noise, TrackSnrMin*_noise);
        _noise = MathF.Max(_noise, _signal/TrackSnrMax);      // no need to tell strong signals apart
        if (!(_noise > 0)) _noise = 1;
    }

    /// <summary>How much more noise a symbol has than usual: 1 unless it is far more, which is a pulse.</summary>
    private float Pulse(float* p)
    {
        Vector256<float> v = Simd.Load(p);
        float more = (Simd.Sum(v) - Simd.Largest(v))/(TrackWeakTones*_noise);
        return more < TrackPulse ? 1 : more;
    }

    /// <summary>A quick test for a signal: the log of its probability against noise alone, from the powers of the tones, as if
    /// the gain changed completely from symbol to symbol.</summary>
    public float QuickTest(float* power)
    {
        Measure(power);
        float sum = 0;
        double product = 1;
        for (int k = 0; k < Symbols; k++)
        {
            float* p = power + k*Tones;
            if (IsErased(p)) continue;
            Vector256<float> v = Simd.Load(p);
            float n = _noise*Pulse(p), snr = _signal/n, g = snr/(1 + snr)/n, most = Simd.Largest(v);
            Vector256<float> e = Exp((v - Simd.All(most))*Simd.All(g));
            product *= (_syncOf[k] >= 0 ? e[Costas[_syncOf[k]]] : Simd.Sum(e)/Tones)/(1 + snr);
            sum += most*g;
            if (product >= TinyProduct) continue;
            sum += (float)Ln(product);
            product = 1;
        }
        return sum + (float)Ln(product);
    }

    /// <summary>Prepares the likelihoods of the symbols.</summary>
    /// <param name="power">Of the tones.</param>
    /// <param name="ampR">Amplitudes of the tones, in the order of the bits they stand for.</param>
    /// <param name="ampI">Imaginary part.</param>
    /// <param name="tones">Those of the message, if one is known. The noise is then measured on all the others, for each tone by
    /// itself.</param>
    /// <param name="uneven">The noise of each tone relative to the mean, if other stations may be in the way.</param>
    /// <param name="hit">A small share of the tones may have far more noise than usual, from other stations. A tone much stronger
    /// than the signal can be then says little, instead of being strong evidence.</param>
    public void Prepare(float* power, float* ampR, float* ampI, byte[]? tones = null, float[]? uneven = null, bool hit = false)
    {
        Measure(power);
        float* noises = stackalloc float[Tones];
        new Span<float>(noises, Tones).Fill(_noise);
        foreach (Run run in (ReadOnlySpan<Run>)[_fading, _steady])
        {
            Array.Fill(run.Useful, true);
            run.Ready = false;
        }
        if (tones is not null) MeasureAround(power, tones, noises);
        else if (uneven is not null) for (int t = 0; t < Tones; t++) noises[t] *= uneven[t];
        float* less = stackalloc float[Tones];                // log of the likelihood of noise alone, against the usual noise
        new Span<float>(less, Tones).Clear();
        float root = MathF.Sqrt(_signal);
        for (int k = 0; k < Symbols; k++)
        {
            float* p = power + k*Tones, like = _like.At + k*SymbolRow;
            if (IsErased(p))
            {
                new Span<float>(like, SymbolRow).Fill(1);
                _topSteady[k] = _topFading[k] = 0;
                continue;
            }
            float more = 1;
            Vector256<float> v = Simd.Load(p), n = Simd.Load(noises);
            if (tones is null) more = Pulse(p);
            else if ((Simd.Sum(v/n) - p[tones[k]]/noises[tones[k]])/(Tones - 1) is var r && r >= TrackPulse) more = r;
            n *= Simd.All(more);
            if (hit)
            {
                Vector256<float> x = v/n*Simd.All(1 - 1/TrackHitNoise), alone = Exp(-x);
                for (int t = 0; t < Tones; t++) less[t] = -x[t] - (float)Ln((1 - TrackHit)*alone[t] + TrackHit/TrackHitNoise);
            }
            Vector256<float> size = Vector256.Sqrt(v), extra = Simd.Load(less);
            float top = float.NegativeInfinity;
            for (int l = 0; l < Sets; l++)
            {
                float a = root*_amplitudes[l];
                top = MathF.Max(top, Simd.Largest((Simd.All(2*a)*size - Simd.All(a*a))/n + extra));
                if (l == 0) (_topSteady[k], top) = (top, float.NegativeInfinity);
            }
            _topFading[k] = top;
            for (int l = 0; l < Sets; l++)
            {
                float a = root*_amplitudes[l], most = l == 0 ? _topSteady[k] : top;
                for (int b = 0; b < Tones; b++)
                {
                    float noise = n[_gray[b]], slope = 2*a/noise;
                    Vector256<float> z = Simd.All(-a*a/noise - most + less[_gray[b]]);
                    Vector256<float> x = Simd.All(slope*ampR[k*Tones + b])*_cos + Simd.All(slope*ampI[k*Tones + b])*_sin;
                    float* to = like + b*ToneRow + l*Phases;
                    Exp(z + x).Store(to);
                    Exp(z - x).Store(to + Half);              // half a turn further
                }
            }
        }
    }

    /// <summary>The noise next to a known message, for each tone, and the power of its signal.</summary>
    private void MeasureAround(float* power, byte[] tones, float* noises)
    {
        float all = 0, on = 0;
        int count = 0, heard = 0;
        for (int t = 0; t < Tones; t++)
        {
            float sum = 0;
            int n = 0;
            for (int k = 0; k < Symbols; k++)
            {
                if (tones[k] == t || IsErased(power + k*Tones)) continue;
                sum += power[k*Tones + t];
                n++;
            }
            if (n > 0) noises[t] = sum/n;
            all += sum;
            count += n;
        }
        if (count > 0) _noise = all/count;
        for (int t = 0; t < Tones; t++) noises[t] = MathF.Max(noises[t], TrackToneNoiseMin*_noise);
        for (int k = 0; k < Symbols; k++)
        {
            if (IsErased(power + k*Tones)) continue;
            on += power[k*Tones + tones[k]] - noises[tones[k]];
            heard++;
        }
        _signal = MathF.Max(heard > 0 ? on/heard : 0, TrackSnrMin*_noise);
        float low = _signal/(TrackSnrMax*_noise);
        if (low > 1) for (int t = 0; t < Tones; t++) noises[t] *= low;
    }

    // ---- from symbol to symbol -------------------------------------------------------------

    /// <summary>product = gain times the likelihood of a symbol, summed over the tones. total: its sum for each model, one
    /// vector for fading models, else as many as a row has.</summary>
    private static void Hear(Family f, float* gain, float* sums, float* product, Vector256<float>* total)
    {
        for (int v = 0; v < f.Vectors; v++) total[v] = default;
        for (int q = 0; q < Phases; q++)
        {
            for (int v = 0; v < f.Vectors; v++)
            {
                int at = (q*f.Vectors + v)*Lanes;
                Vector256<float> p = Simd.Load(gain + at)*Simd.All(sums[f.Fades ? (1 + v)*Phases + q : q]);
                p.Store(product + at);
                total[f.Fades ? 0 : v] += p;
            }
        }
    }

    private static Vector256<float> Above(Vector256<float> x, Vector256<float> least) => x & Vector256.GreaterThan(x, least);
    private static Vector256<float> Inverse(Vector256<float> x) => Vector256.GreaterThan(x, default) & Simd.All(1)/x;

    /// <summary>The gain one symbol further, or back. What is less than TrackGainMin becomes 0. from: the middle one of three tables with room for copies of
    /// it.</summary>
    private static void Wander(Family f, float* from, Vector256<float>* scale, float* to, bool back)
    {
        int row = f.Vectors*Lanes, size = f.Size;
        Unsafe.CopyBlockUnaligned(from - size, from, (uint)(size*sizeof(float)));
        Unsafe.CopyBlockUnaligned(from + size, from, (uint)(size*sizeof(float)));
        // turned by h phases: phase q gets what was at q - h
        int step = back ? row : -row;
        from += f.Low*step;
        float* taps = f.Taps.At;
        if (f.Fades)
        {
            Vector256<float> stay = f.Stay, share = f.Share, factor = scale[0], least = Inverse(factor)*Simd.All(TrackGainMin);
            for (int q = 0; q < Phases; q++, from += row, to += row)
            {
                Vector256<float> a = default, b = default, c = default;      // one for each of the TrackLevels
                float* p = from;
                for (int h = 0; h < f.Turns; h++, p += step)
                {
                    Vector256<float> tap = Simd.Load(taps + h*Lanes);
                    a += tap*Simd.Load(p);
                    b += tap*Simd.Load(p + Lanes);
                    c += tap*Simd.Load(p + 2*Lanes);
                }
                Vector256<float> others = (a + b + c)*share;
                (Above(stay*a + others, least)*factor).Store(to);
                (Above(stay*b + others, least)*factor).Store(to + Lanes);
                (Above(stay*c + others, least)*factor).Store(to + 2*Lanes);
            }
            return;
        }
        for (int v = 0; v < f.Vectors; v++)
        {
            Vector256<float> least = Inverse(scale[v])*Simd.All(TrackGainMin);
            for (int q = 0; q < Phases; q += 2)
            {
                Vector256<float> a = default, b = default;
                float* p = from + q*row + v*Lanes;
                for (int h = 0; h < f.Turns; h++, p += step)
                {
                    Vector256<float> tap = Simd.Load(taps + h*row + v*Lanes);
                    a += tap*Simd.Load(p);
                    b += tap*Simd.Load(p + row);
                }
                (Above(a, least)*scale[v]).Store(to + q*row + v*Lanes);
                (Above(b, least)*scale[v]).Store(to + (q + 1)*row + v*Lanes);
            }
        }
    }

    private static bool AnyUseful(Run run) => run.Useful.Contains(true);

    /// <summary>Through all symbols. Sets the evidence: the log of the probability of the recording against noise
    /// alone.</summary>
    private void RunForward(Run run, float top)
    {
        Family f = run.Family;
        int models = f.All.Length;
        if (!AnyUseful(run))
        {
            Array.Fill(run.Evidence, float.NegativeInfinity);
            return;
        }
        double* log = stackalloc double[models], product = stackalloc double[models];
        for (int m = 0; m < models; m++) (log[m], product[m]) = (f.All[m].Odds + top, 1);
        Vector256<float>* total = stackalloc Vector256<float>[f.Vectors];
        float* gain = run.Forward.At, heard = run.Wide.At + f.Size;
        new Span<float>(gain, f.Size).Fill(1f/(Phases*(f.Fades ? TrackLevels : 1)));
        for (int k = 0; k < Symbols; k++, gain += f.Size)
        {
            Hear(f, gain, _sums.At + k*ToneRow, heard, total);
            for (int m = 0; m < models; m++)
            {
                float s = ((float*)total)[m];
                product[m] *= (s > 0 ? s : Tiny)/(double)TrackScale;
                if (product[m] >= TinyProduct) continue;
                log[m] += Ln(product[m]);
                product[m] = 1;
            }
            for (int v = 0; v < f.Vectors; v++) total[v] = Inverse(total[v]);
            Wander(f, heard, total, gain + f.Size, back: false);
        }
        for (int m = 0; m < models; m++) run.Evidence[m] = run.Useful[m] ? (float)(log[m] + Ln(product[m])) : float.NegativeInfinity;
    }

    /// <summary>The way back, with the results of RunForward. Sets the states: the probability of the gain of every data symbol
    /// without its own tones, for each model as much as its share.</summary>
    private void RunBackward(Run run, float most)
    {
        Family f = run.Family;
        int row = f.Vectors*Lanes;
        Vector256<float>* total = stackalloc Vector256<float>[f.Vectors], shares = stackalloc Vector256<float>[f.Vectors];
        for (int v = 0; v < f.Vectors; v++) shares[v] = default;
        for (int m = 0; m < f.All.Length; m++) if (run.Useful[m]) ((float*)shares)[m] = Exp(Simd.All(run.Evidence[m] - most)).ToScalar();
        float* gain = run.Backward.At, both = run.Both.At, heard = run.Wide.At + f.Size;
        new Span<float>(gain, f.Size).Fill(1);
        for (int k = Symbols - 1; k >= CostasLen; k--)
        {
            float* sums = _sums.At + k*ToneRow;
            if (_syncOf[k] < 0)
            {
                float* forward = run.Forward.At + k*f.Size;
                for (int i = 0; i < f.Size; i += Lanes) (Simd.Load(gain + i)*Simd.Load(forward + i)).Store(both + i);
                Hear(f, both, sums, heard, total);
                for (int v = 0; v < f.Vectors; v++) total[v] = Inverse(total[v])*Simd.All(TrackScale)*shares[v];
                float* states = _states.At + k*ToneRow;
                for (int q = 0; q < Phases; q++)
                {
                    if (f.Fades) for (int v = 0; v < TrackLevels; v++) states[(1 + v)*Phases + q] = Simd.Sum(Simd.Load(both + q*row + v*Lanes)*total[0]);
                    else
                    {
                        Vector256<float> s = default;
                        for (int v = 0; v < f.Vectors; v++) s += Simd.Load(both + q*row + v*Lanes)*total[v];
                        states[q] = Simd.Sum(s);
                    }
                }
            }
            Hear(f, gain, sums, heard, total);
            for (int v = 0; v < f.Vectors; v++) total[v] = Inverse(total[v]);
            Wander(f, heard, total, gain, back: true);
        }
    }

    /// <summary>Sets the probabilities of the tones before the recording is heard, and sums the likelihoods over the
    /// tones.</summary>
    private void SumTones(byte[]? tones, float* prior)
    {
        float* x = stackalloc float[Tones];
        for (int k = 0; k < Symbols; k++)
        {
            int c = _syncOf[k], number = c >= 0 ? _numberOf[Costas[c]] : tones is not null ? _numberOf[tones[k]] : -1;
            float* chance = _chance.At + k*Tones, like = _like.At + k*SymbolRow, sums = _sums.At + k*ToneRow;
            if (number >= 0)
            {
                for (int t = 0; t < Tones; t++) chance[t] = t == number ? 1 : 0;
                for (int i = 0; i < ToneRow; i += Lanes) (Simd.Load(like + number*ToneRow + i)*Simd.All(TrackScale)).Store(sums + i);
                continue;
            }
            if (prior == null) new Span<float>(chance, Tones).Fill(1f/Tones);
            else
            {
                float* p = prior + SymbolBits*_dataOf[k];
                for (int t = 0; t < Tones; t++) x[t] = 0.5f*(((t & 4) != 0 ? p[0] : -p[0]) + ((t & 2) != 0 ? p[1] : -p[1]) + ((t & 1) != 0 ? p[2] : -p[2]));
                Vector256<float> v = Simd.Load(x), e = Exp(v - Simd.All(Simd.Largest(v)));
                (e/Simd.All(Simd.Sum(e))).Store(chance);
            }
            for (int i = 0; i < ToneRow; i += Lanes)
            {
                Vector256<float> s = default;
                for (int t = 0; t < Tones; t++) s += Simd.All(chance[t])*Simd.Load(like + t*ToneRow + i);
                (s*Simd.All(TrackScale)).Store(sums + i);
            }
        }
    }

    /// <summary>The evidence of the first model alone, for a first test.</summary>
    public float TrackFirst()
    {
        SumTones(null, null);
        RunForward(_fading, _topFading.Sum());
        _fading.Ready = true;
        return _fading.Evidence[0];
    }

    /// <summary>Runs all models that were likely enough every time since Prepare.</summary>
    /// <param name="tones">The tones are these, or null.</param>
    /// <param name="prior">If not, the log-likelihood ratios of the bits that are known from elsewhere, or null.</param>
    /// <param name="soft">Gets those of the data bits without prior, or null.</param>
    /// <returns>The log of the probability of the recording against noise alone.</returns>
    public float Track(byte[]? tones, float* prior, float* soft)
    {
        if (!_fading.Ready || tones is not null || prior != null)
        {
            SumTones(tones, prior);
            RunForward(_fading, _topFading.Sum());
        }
        _fading.Ready = false;
        RunForward(_steady, _topSteady.Sum());
        float most = MathF.Max(_fading.Evidence.Max(), _steady.Evidence.Max()), all = 0;
        ReadOnlySpan<Run> runs = [_fading, _steady];
        foreach (Run run in runs)
        {
            for (int m = 0; m < run.Evidence.Length; m++)
            {
                if (run.Evidence[m] < most - TrackUnlikely) run.Useful[m] = false;
                else all += Exp(Simd.All(run.Evidence[m] - most)).ToScalar();
            }
        }
        if (soft != null)
        {
            _states.Span.Clear();
            foreach (Run run in runs) if (AnyUseful(run)) RunBackward(run, most);
            SoftBits(prior, soft);
        }
        return most + (float)Ln(all);
    }

    private void SoftBits(float* prior, float* soft)
    {
        for (int k = 0; k < Symbols; k++)
        {
            if (_syncOf[k] >= 0) continue;
            float* post = _post.At + _dataOf[k]*Tones, states = _states.At + k*ToneRow, like = _like.At + k*SymbolRow;
            for (int t = 0; t < Tones; t++, like += ToneRow)
            {
                Vector256<float> s = default;
                for (int i = 0; i < ToneRow; i += Lanes) s += Simd.Load(states + i)*Simd.Load(like + i);
                post[t] = Simd.Sum(s)*_chance.At[k*Tones + t];
            }
            for (int b = 0; b < SymbolBits; b++)
            {
                float on = Tiny, off = Tiny;
                for (int t = 0; t < Tones; t++) if ((t >> (SymbolBits - 1 - b) & 1) != 0) on += post[t]; else off += post[t];
                int i = _dataOf[k]*SymbolBits + b;
                soft[i] = (float)Ln(on/off) - (prior == null ? 0 : prior[i]);
            }
        }
        new Span<float>(soft + LdpcN, BitPad - LdpcN).Clear();
    }
}
