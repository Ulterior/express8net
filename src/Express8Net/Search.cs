// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Express8Net;

/// <summary>A place where there may be a signal. Time: start in s, relative to 0.5 s into the slot.</summary>
internal readonly record struct Candidate(float Freq, float Time, float Sync);

/// <summary>Finds places in time and frequency that correlate with the Costas arrays, in 372 spectra at steps of 1/4
/// symbol, and the noise baseline, from 92 other spectra.</summary>
internal sealed unsafe class Search
{
    private const int TopTone = 2*(CostasLen - 1);
    private const int SpecTasks = (SyncSpectra + SpecTask - 1)/SpecTask, BaseTasks = (BaseSpectra + BaseTask - 1)/BaseTask;
    private const int Row = SyncBlock + 2*Lanes;              // the bins of a block and the tones above it

    private readonly Workers _workers;
    private readonly Memory<float> _spectra = new(SpecBins*SyncSpectra);
    private readonly float[][] _sums = new float[BaseTasks][];
    // of each bin: the best match and its lag, within 10 steps of the nominal start and anywhere
    private readonly float[] _near = new float[SpecBins + 1], _far = new float[SpecBins + 1];
    private readonly int[] _nearLag = new int[SpecBins + 1], _farLag = new int[SpecBins + 1];
    private readonly int[] _order = new int[SpecBins + 1];
    private int _low, _high, _width;                          // bins searched, and bins of a stored spectrum

    [ThreadStatic] private static Memory<float>? _scratch;    // of a thread: spectrum and tones of one block, or FFT

    public Search(Workers workers)
    {
        _workers = workers;
        for (int t = 0; t < BaseTasks; t++) _sums[t] = new float[SpecBins];
    }

    /// <summary>The noise level in dB of each bin, from the last call of Run. Bin k is at k - 1.</summary>
    public float[] Noise { get; } = new float[SpecBins];
    /// <summary>The same by another way, see Baseline.Fit.</summary>
    public float[] NoiseInParts { get; } = new float[SpecBins];

    /// <summary>The match with the sync tones, relative to the noise, of bins low ... high, from the last call.</summary>
    public (float[] Match, int Low) Curve => (_near[_low..(_high + 1)], _low);

    // For each lag, array and tone: where the block of spectra has the sync tone, and the block of tone sums its symbol.
    // Symbols outside the recording are in row SyncSpectra, which is 0.
    private static readonly Memory<int> _tonePlaces = new(SyncLags*CostasArrays*CostasLen), _symbolPlaces = new(SyncLags*CostasArrays*CostasLen);

    static Search()
    {
        for (int i = 0; i < SyncLags*CostasArrays*CostasLen; i++)
        {
            int lag = i/(CostasArrays*CostasLen) - SyncLagMax, a = i/CostasLen%CostasArrays, n = i%CostasLen;
            int m = lag + SyncLagStart + SymbolSteps*(n + a*CostasStep) - 1;
            if (m is < 0 or > SyncSpectra) m = SyncSpectra;
            _tonePlaces.At[i] = m*Row + 2*Costas[n];
            _symbolPlaces.At[i] = m*SyncBlock;
        }
    }

    private static float* Scratch => (_scratch ??= new((SyncSpectra + 1)*(Row + SyncBlock))).At;

    /// <summary>Lists the candidates, the strongest first. Also updates the spectrum of the band.</summary>
    /// <param name="audio">Start of the recording, with zeros after it up to 16 s.</param>
    /// <param name="band">Gets the spectrum of the audio.</param>
    /// <param name="low">Band to search, Hz.</param>
    /// <param name="high">Band to search, Hz.</param>
    /// <param name="threshold">Least strength of a candidate.</param>
    /// <param name="qsoFreq">Candidates within 10 Hz of it come first.</param>
    public List<Candidate>? Run(float* audio, Band band, int low, int high, float threshold, int qsoFreq)
    {
        _low = Math.Max((int)MathF.Floor(low/SpecDf + 0.5f), 1);
        _high = (int)MathF.Floor(high/SpecDf + 0.5f);
        int count = _high - _low + 1;
        if ((int)MathF.Floor(SyncPercentile*count + 0.5f) < 1) return null;
        _width = Math.Min(_high + TopTone, SpecBins);
        band.SetRange(low, high);
        _workers.Run(1 + SpecTasks + BaseTasks, t =>
        {
            if (t == 0) band.Update(audio);
            else if (t <= SpecTasks) Spectra(audio, t - 1);
            else BaseSpectrum(audio, t - 1 - SpecTasks);
        });
        _workers.Run((count + SyncBlock - 1)/SyncBlock, t => Match(_low + t*SyncBlock));

        for (int t = 1; t < BaseTasks; t++) for (int i = 0; i < SpecBins; i++) _sums[0][i] += _sums[t][i];
        Array.Clear(Noise);
        Array.Clear(NoiseInParts);
        Baseline.Fit(_sums[0].AsSpan(_low - 1, count), Noise.AsSpan(_low - 1, count), NoiseInParts.AsSpan(_low - 1, count));
        return Candidates(threshold, qsoFreq);
    }

    /// <summary>Spectra of half-overlapped symbols, filled up with zeros.</summary>
    private void Spectra(float* audio, int task)
    {
        float* x = Scratch;
        for (int j = task*SpecTask; j < Math.Min((task + 1)*SpecTask, SyncSpectra); j++)
        {
            new ReadOnlySpan<float>(audio + j*SpecStep, SymbolSamples).CopyTo(new(x, SymbolSamples));
            new Span<float>(x + SymbolSamples, SpecFft - SymbolSamples).Clear();
            Fft.PowerSpectrum(x, _spectra.At + j*_width, _width, SpecScale);
        }
    }

    private void BaseSpectrum(float* audio, int task)
    {
        float* x = Scratch, power = x + SpecFft + 2*Lanes, window = Tables.BaseWindow.At;
        float[] sum = _sums[task];
        Array.Clear(sum);
        for (int j = task*BaseTask; j < Math.Min((task + 1)*BaseTask, BaseSpectra); j++)
        {
            float* from = audio + j*(SpecFft/2);
            for (int i = 0; i < SpecFft; i += Lanes) (Simd.Load(from + i)*Simd.Load(window + i)).Store(x + i);
            Fft.PowerSpectrum(x, power, SpecBins, 1);
            for (int i = 0; i < SpecBins; i++) sum[i] += power[i];
        }
    }

    /// <summary>The best match of up to 64 bins from first on. For each lag the 21 sync tones are compared with the
    /// mean of the other 6 of the 7 tones of their symbols.</summary>
    private void Match(int first)
    {
        int count = Math.Min(_high + 1 - first, SyncBlock), have = Math.Min(_width - (first - 1), Row);
        float* power = Scratch, sums = power + (SyncSpectra + 1)*Row;
        new Span<float>(power + SyncSpectra*Row, Row).Clear();
        new Span<float>(sums + SyncSpectra*SyncBlock, SyncBlock).Clear();
        for (int m = 0; m < SyncSpectra; m++)
        {
            float* row = power + m*Row;
            new ReadOnlySpan<float>(_spectra.At + m*_width + first - 1, have).CopyTo(new(row, have));
            new Span<float>(row + have, Row - have).Clear();
            for (int t = 0; t < SyncBlock; t += Lanes)
            {
                Vector256<float> sum = default;
                for (int p = 0; p < CostasLen; p++) sum += Simd.Load(row + t + 2*p);
                sum.Store(sums + m*SyncBlock + t);
            }
        }
        const int Vectors = SyncBlock/Lanes;
        Vector256<float>* near = stackalloc Vector256<float>[Vectors], far = stackalloc Vector256<float>[Vectors];
        Vector256<int>* nearLag = stackalloc Vector256<int>[Vectors], farLag = stackalloc Vector256<int>[Vectors];
        Vector256<float> others = Simd.All(CostasLen - 1);
        int* tone = _tonePlaces.At, symbol = _symbolPlaces.At;
        for (int j = -SyncLagMax; j <= SyncLagMax; j++, tone += CostasArrays*CostasLen, symbol += CostasArrays*CostasLen)
        {
            Vector256<int> lag = Vector256.Create(j);
            for (int i = 0; i*Lanes < count; i++)
            {
                // the sync tones of the three arrays, and all tones of the same symbols
                Vector256<float> ta = default, tb = default, tc = default, sa = default, sb = default, sc = default;
                float* tones = power + i*Lanes, symbols = sums + i*Lanes;
                for (int n = 0; n < CostasLen; n++)
                {
                    ta += Simd.Load(tones + tone[n]);
                    sa += Simd.Load(symbols + symbol[n]);
                    tb += Simd.Load(tones + tone[CostasLen + n]);
                    sb += Simd.Load(symbols + symbol[CostasLen + n]);
                    tc += Simd.Load(tones + tone[2*CostasLen + n]);
                    sc += Simd.Load(symbols + symbol[2*CostasLen + n]);
                }
                Vector256<float> x = ta + tb + tc, all = x/((sa + sb + sc - x)/others);
                x = tb + tc;                                  // without the first array, for a late start of the audio
                Vector256<float> last = x/((sb + sc - x)/others), v = Simd.Larger(all, last);
                if (j == -SyncLagMax) (far[i], farLag[i]) = (v, lag);
                else Improve(ref far[i], ref farLag[i], v, lag);
                if (j == -SyncLagNear) (near[i], nearLag[i]) = (v, lag);
                else if (j > -SyncLagNear && j <= SyncLagNear) Improve(ref near[i], ref nearLag[i], v, lag);
            }
        }
        new Span<float>(near, count).CopyTo(_near.AsSpan(first));
        new Span<float>(far, count).CopyTo(_far.AsSpan(first));
        new Span<int>(nearLag, count).CopyTo(_nearLag.AsSpan(first));
        new Span<int>(farLag, count).CopyTo(_farLag.AsSpan(first));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Improve(ref Vector256<float> best, ref Vector256<int> bestLag, Vector256<float> v, Vector256<int> lag)
    {
        Vector256<float> better = Vector256.GreaterThan(v, best);
        best = Vector256.ConditionalSelect(better, v, best);
        bestLag = Vector256.ConditionalSelect(better.AsInt32(), lag, bestLag);
    }

    private List<Candidate> Candidates(float threshold, int qsoFreq)
    {
        int count = _high - _low + 1, rank = (int)MathF.Floor(SyncPercentile*count + 0.5f) - 1;
        Span<float> near = _near.AsSpan(_low, count), far = _far.AsSpan(_low, count);
        Span<int> order = _order.AsSpan(0, count);
        Ranking.Sort(far, order);
        float farNoise = far[order[rank]];
        Ranking.Sort(near, order);
        float nearNoise = near[order[rank]];
        foreach (ref float v in near) v /= nearNoise;
        foreach (ref float v in far) v /= farNoise;

        // strongest bins first: the best lag near the nominal time, and the best anywhere if that is another one. All bins
        // count: a strong signal that starts at another time can have one of the lowest values near the nominal one.
        var found = new List<Candidate>();
        void Add(int bin, int lag, float sync)
        {
            if (sync >= threshold) found.Add(new(bin*SpecDf, (lag - 0.5f)*(SpecStep/(float)SampleRate), sync));
        }
        for (int i = count - 1; i >= 0; i--)
        {
            int bin = _low + order[i];
            Add(bin, _nearLag[bin], _near[bin]);
            if (_farLag[bin] != _nearLag[bin]) Add(bin, _farLag[bin], _far[bin]);
        }

        // of two closer than 4 Hz and 40 ms keep the stronger
        var sync = new float[found.Count];
        for (int i = 0; i < sync.Length; i++) sync[i] = found[i].Sync;
        for (int i = 1; i < sync.Length; i++)
        {
            for (int j = 0; j < i; j++)
            {
                if (!(MathF.Abs(found[i].Freq - found[j].Freq) < DupFreq && MathF.Abs(found[i].Time - found[j].Time) < DupTime)) continue;
                if (sync[i] >= sync[j]) sync[j] = 0;
                if (sync[i] < sync[j]) sync[i] = 0;
            }
        }
        var ranks = new int[sync.Length];
        Ranking.Sort(sync, ranks);
        var list = new List<Candidate>();
        for (int i = 0; i < sync.Length; i++)                 // near the QSO frequency
        {
            if (!(MathF.Abs(found[i].Freq - qsoFreq) <= QsoNear && sync[i] >= threshold)) continue;
            list.Add(found[i]);
            sync[i] = 0;
        }
        for (int i = sync.Length - 1; i >= 0 && list.Count < MaxCandidates; i--) if (sync[ranks[i]] >= threshold) list.Add(found[ranks[i]]);
        return list;
    }
}
