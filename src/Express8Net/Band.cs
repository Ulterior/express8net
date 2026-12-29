// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Runtime.Intrinsics;

namespace Express8Net;

/// <summary>Why a candidate gave no message.</summary>
internal enum Failure { None, Sync, Decode, TryAgain }

/// <summary>The spectrum of the whole recording, 1/16 Hz per bin, which the candidates are cut out of, and which of
/// them have failed.
///
/// Between passes only the signals just decoded are subtracted. Most candidates are far from them in frequency, so
/// the next pass would demodulate the same data and fail in the same way. For every pass the energy of the change in
/// each 1 Hz block of the spectrum is kept. A candidate that failed is skipped if the changes since then, within the
/// band it is demodulated from, add up to less than 1e-8 of that band's energy (-80 dB). Beyond depth 2 every stage subtracts all
/// signals anew and in another way, which changes every band a little, so there the limit is higher.</summary>
internal sealed unsafe class Band
{
    private record struct Attempt(float Freq, float Time, int Pass, int Next, Failure Failure, int Method);

    private readonly Memory<float> _z = new(BandFft + 2);
    private readonly Memory<float>[] _re = [new(BandMaxBin), new(BandMaxBin)], _im = [new(BandMaxBin), new(BandMaxBin)];
    private readonly double[] _energy = new double[BandBlocks + 1];          // of this pass: sums over the blocks before
    private readonly double[][] _change = new double[MaxPasses][];           // of pass p against p - 1: the same
    private readonly List<Attempt> _attempts = [];
    private readonly int[] _last = new int[SpecBins + 1];                    // the last attempt near each frequency
    private int _current, _passes, _low, _high;

    public Band()
    {
        for (int p = 0; p < MaxPasses; p++) _change[p] = new double[BandBlocks + 1];
    }

    /// <summary>The limit of this stage, see ReuseChange.</summary>
    public double Reuse { get; set; } = ReuseChange;

    public float* Re => _re[_current].At;
    public float* Im => _im[_current].At;

    /// <summary>For a new recording.</summary>
    public void Reset()
    {
        _current = _passes = 0;
        _attempts.Clear();
        Array.Fill(_last, -1);
    }

    /// <summary>Before <see cref="Update"/>: the band to search, in Hz.</summary>
    public void SetRange(int low, int high)
    {
        int from = Math.Max((low - BandMarginLow)*BandBlock & -BandAlign, BandAlign);
        int to = Math.Min((high + BandMarginHigh)*BandBlock + BandAlign - 1 & -BandAlign, BandMaxBin);
        if (from != _low || to != _high || _passes >= MaxPasses) Reset();
        (_low, _high) = (from, to);
    }

    /// <summary>The spectrum of the audio for the next pass, and its change since the last one.</summary>
    public void Update(float* audio)
    {
        int c = _passes > 0 ? 1 - _current : 0;
        new ReadOnlySpan<float>(audio, BandFft).CopyTo(_z.Span);
        Fft.Forward(Fft.Recording, _z.At);
        float* re = _re[c].At, im = _im[c].At, reBefore = _re[1 - c].At, imBefore = _im[1 - c].At;
        Fft.RealBand(_z.At, re, im, _low, _high);
        double[] change = _change[_passes];
        double energySum = 0, changeSum = 0;
        for (int b = 0; b < BandBlocks; b++)
        {
            int k = b*BandBlock;
            if (k >= _low && k < _high)
            {
                Vector256<float> energy = default, moved = default;
                for (int i = k; i < k + BandBlock; i += Lanes)
                {
                    Vector256<float> r = Simd.Load(re + i), q = Simd.Load(im + i), dr = r - Simd.Load(reBefore + i), dq = q - Simd.Load(imBefore + i);
                    energy += r*r + q*q;
                    moved += dr*dr + dq*dq;
                }
                energySum += Simd.Sum(energy);
                changeSum += Simd.Sum(moved);
            }
            _energy[b + 1] = energySum;
            change[b + 1] = changeSum;
        }
        _current = c;
        _passes++;
    }

    private static int BinOf(float freq) => Math.Clamp((int)(freq/SpecDf + 0.5f), 0, SpecBins);

    /// <summary>Has the candidate failed before, and has its band not changed since? apriori: known bits will be tried, which
    /// may succeed where nothing else did.</summary>
    public bool WouldFail(in Candidate candidate, int method, bool apriori)
    {
        // the demodulator reads 1.5 tones below to 8.5 above, after moving the frequency by up to 2.5 Hz
        int from = Math.Max((int)(candidate.Freq - FreqSearch - BandBelow*Baud) - 1, 0);
        int to = Math.Min((int)(candidate.Freq + FreqSearch + BandAbove*Baud) + 2, BandBlocks);
        for (int i = _last[BinOf(candidate.Freq)]; i >= 0; i = _attempts[i].Next)
        {
            Attempt a = _attempts[i];
            if (a.Freq != candidate.Freq || a.Time != candidate.Time || !(a.Failure == Failure.Sync || !apriori && a.Method == method)) continue;
            double moved = 0;                                 // amplitudes add up at worst
            for (int p = a.Pass + 1; p < _passes; p++) moved += Math.Sqrt(_change[p][to] - _change[p][from]);
            if (moved*moved <= Reuse*(_energy[to] - _energy[from])) return true;
        }
        return false;
    }

    /// <summary>Remembers that a candidate failed in this pass. method: what it was tried with, any number.</summary>
    public void RecordFailure(in Candidate candidate, int method, Failure failure)
    {
        ref int last = ref _last[BinOf(candidate.Freq)];
        _attempts.Add(new(candidate.Freq, candidate.Time, _passes - 1, last, failure, method));
        last = _attempts.Count - 1;
    }
}
