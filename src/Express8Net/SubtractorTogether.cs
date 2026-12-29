// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Buffers;
using System.Runtime.Intrinsics;

namespace Express8Net;

/// <summary>Removes all signals at once.</summary>
internal sealed unsafe partial class Subtractor
{
    private const int SlotBlocks = SlotSamples/SubBlock, PointBlocks = TogetherStep/SubBlock, Points = SlotSamples/TogetherStep + 2;
    private const int SolveTasks = (Points + TogetherTask - 1)/TogetherTask, PointRoom = SolveTasks*TogetherTask;

    [ThreadStatic] private static Estimate? _estimate;        // of a thread
    private readonly List<Station> _stations = [];            // their memory is used again

    /// <summary>One of the signals that are removed together.</summary>
    private sealed class Station
    {
        public int Start;
        public readonly float[] Re = new float[SubBlocks + 1], Im = new float[SubBlocks + 1];       // its amplitude at its own block edges
        // If it overlaps another one: one sample of c for each block of the recording, and the blocks it is in, ...
        public readonly float[] CosAt = new float[SlotBlocks], SinAt = new float[SlotBlocks];
        public int FirstBlock, EndBlock;
        // ... and at the points: 1/F(|c|^2), or 0 where the signal is not, the amplitude, and what it is without the others.
        public readonly float[] Share = new float[PointRoom], PointRe = new float[PointRoom], PointIm = new float[PointRoom];
        public readonly float[] SolvedRe = new float[PointRoom], SolvedIm = new float[PointRoom];
        public readonly List<Other> Others = [];
    }

    /// <summary>Another station that overlaps this one, their share, and its sign, as G_lk is the conjugate of G_kl.</summary>
    private readonly record struct Other(Station Station, float[] Re, float[] Im, float Sign);

    /// <summary>Removes all signals from the audio, which has all of them. One without a start is left out.
    ///
    /// With F the low-pass filter, F(x c_k*) is the amplitude a_k of signal k, but where signal l overlaps it that also has the
    /// share a_l F(c_l c_k*) of the other one, which is known but for a_l:
    ///     F(x c_k*) = a_k + sum over l of a_l G_kl,     G_kl = F(c_l c_k*)
    /// At every point of time these are as many equations as unknown amplitudes. They are solved in rounds: each amplitude from
    /// the newest values of the others (Gauss-Seidel). G is smooth and the phases of the signals differ slowly, so for G one
    /// sample of c in each block is enough, and one point in TogetherStep samples.</summary>
    public void RemoveTogether(float* audio, List<Signal> signals)
    {
        Signal[] list = [.. signals.Where(signal => signal.Start is not null)];
        while (_stations.Count < list.Length) _stations.Add(new());
        foreach (Station station in _stations) station.Others.Clear();
        bool AreNear(int k, int l) => k != l && MathF.Abs(list[k].Freq - list[l].Freq) < TogetherNear;
        workers.Run(list.Length, k => Measure(audio, list[k], Enumerable.Range(0, list.Length).Any(l => AreNear(k, l)), _stations[k]));
        var pairs = new List<(Station K, Station L, float[] Re, float[] Im)>();
        for (int k = 0; k < list.Length; k++)
        {
            for (int l = k + 1; l < list.Length; l++)
            {
                if (!AreNear(k, l)) continue;
                float[] re = new float[PointRoom], im = new float[PointRoom];
                pairs.Add((_stations[k], _stations[l], re, im));
                _stations[k].Others.Add(new(_stations[l], re, im, 1));
                _stations[l].Others.Add(new(_stations[k], re, im, -1));
            }
        }
        workers.Run(pairs.Count, p => ShareOf(pairs[p].K, pairs[p].L, pairs[p].Re, pairs[p].Im));
        Station[] overlapping = [.. _stations.Take(list.Length).Where(station => station.Others.Count > 0)];
        workers.Run(SolveTasks, t => Solve(overlapping, t*TogetherTask));
        for (int k = 0; k < list.Length; k++)
        {
            Station station = _stations[k];
            for (int q = 0; q <= SubBlocks && station.Others.Count > 0; q++)      // what the others have changed
            {
                int t = station.Start + q*SubBlock;
                if (t is < 0 or >= SlotSamples) continue;
                int p = t/TogetherStep;
                float v = t%TogetherStep/(float)TogetherStep;
                float r0 = station.SolvedRe[p] - station.PointRe[p], r1 = station.SolvedRe[p + 1] - station.PointRe[p + 1];
                float i0 = station.SolvedIm[p] - station.PointIm[p], i1 = station.SolvedIm[p + 1] - station.PointIm[p + 1];
                station.Re[q] += r0 + v*(r1 - r0);
                station.Im[q] += i0 + v*(i1 - i0);
            }
            station.Re.CopyTo(_signal.Re.Span);
            station.Im.CopyTo(_signal.Im.Span);
            var turns = new Turns(list[k]);
            ForSymbols(s => { MakePhasor(s, turns); RemoveSymbol(audio, station.Start, s, _signal, audio + station.Start); });
        }
    }

    /// <summary>The first block of the recording whose middle is not before this sample.</summary>
    private static int BlockFrom(int sample) => Math.Clamp(sample + SubBlock/2 - 1 >> SubShift, 0, SlotBlocks);

    private static void Measure(float* audio, Signal signal, bool overlaps, Station station)
    {
        Estimate estimate = _estimate ??= new();
        var turns = new Turns(signal);
        float* re = stackalloc float[2*SymbolSamples + Alignment/sizeof(float)];
        re = (float*)(((nuint)re + Alignment - 1) & ~(nuint)(Alignment - 1));
        float* im = re + SymbolSamples;
        int start = station.Start = signal.Start!.Value;
        (station.FirstBlock, station.EndBlock) = (BlockFrom(start), BlockFrom(start + SignalSamples));
        for (int s = 0; s < Symbols; s++)
        {
            MakePhasor(s, turns, re, im);
            SumSymbol(audio + start, s, re, im, _normal, estimate);
            if (!overlaps) continue;
            int first = start + s*SymbolSamples;              // the samples that are in the middle of a block of the recording
            for (int b = BlockFrom(first), end = BlockFrom(first + SymbolSamples); b < end; b++)
            {
                int i = b*SubBlock + SubBlock/2 - first;
                (station.CosAt[b], station.SinAt[b]) = (re[i], im[i]);
            }
        }
        Amplitude(_normal, estimate);
        estimate.Re.Span[..(SubBlocks + 1)].CopyTo(station.Re);
        estimate.Im.Span[..(SubBlocks + 1)].CopyTo(station.Im);
        if (!overlaps) return;
        ShareOf(station, station, station.Share, station.PointIm);
        for (int p = 0; p < PointRoom; p++)
        {
            float u = (p*TogetherStep - start)/(float)SubBlock, q = MathF.Floor(u), share = station.Share[p];
            station.Share[p] = station.PointRe[p] = station.PointIm[p] = 0;
            if (q < 0 || q >= SubBlocks || share <= TogetherLeast) continue;
            int n = (int)q;
            station.Share[p] = 1/share;
            station.PointRe[p] = station.Re[n] + (u - q)*(station.Re[n + 1] - station.Re[n]);
            station.PointIm[p] = station.Im[n] + (u - q)*(station.Im[n + 1] - station.Im[n]);
        }
    }

    /// <summary>F(c_l c_k*) at the points, from one sample in the middle of each block of the recording.</summary>
    private static void ShareOf(Station k, Station l, float[] re, float[] im)
    {
        int from = Math.Max(k.FirstBlock, l.FirstBlock), to = Math.Max(Math.Min(k.EndBlock, l.EndBlock), from);
        int blocks = _normal.Blocks, half = blocks/2, low = from, high = from;
        var (halfSin, halfCos) = Math.SinCos(Math.PI/blocks);  // from the edge of a block to its middle
        double[] turnCos = _normal.TurnCos, turnSin = _normal.TurnSin;
        Vector256<double>[] y = ArrayPool<Vector256<double>>.Shared.Rent(SlotBlocks);       // real and imaginary part, twice
        for (int b = from; b < to; b++)
        {
            float kr = k.CosAt[b], ki = k.SinAt[b], lr = l.CosAt[b], li = l.SinAt[b];
            double r = lr*kr + li*ki, i = li*kr - lr*ki;
            y[b] = Vector256.Create(r, i, r, i);
        }
        Vector128<double> plain = default;                    // sums of y, y cos and y sin over the blocks low ... high - 1
        Vector256<double> turned = default;
        for (int p = 0; p < Points; p++)
        {
            int at = p*PointBlocks, start = Math.Max(at - half, from), end = Math.Min(at + half, to);
            for (; high < end; high++)
            {
                double c = turnCos[high%blocks], s = turnSin[high%blocks];
                plain += y[high].GetLower();
                turned += y[high]*Vector256.Create(c, c, s, s);
            }
            for (; low < start && low < high; low++)
            {
                double c = turnCos[low%blocks], s = turnSin[low%blocks];
                plain -= y[low].GetLower();
                turned -= y[low]*Vector256.Create(c, c, s, s);
            }
            if (low >= high) (plain, turned) = (default, default);
            double cos = turnCos[at%blocks], sin = turnSin[at%blocks];
            (cos, sin) = (cos*halfCos + sin*halfSin, sin*halfCos - cos*halfSin);
            Vector128<double> sum = (plain + turned.GetLower()*cos + turned.GetUpper()*sin)/blocks;
            re[p] = (float)sum[0];
            im[p] = (float)sum[1];
        }
        ArrayPool<Vector256<double>>.Shared.Return(y);
    }

    /// <summary>The amplitudes of the stations that overlap, at the points from ... from + TogetherTask - 1.</summary>
    private static void Solve(Station[] stations, int from)
    {
        foreach (Station station in stations)
        {
            station.SolvedRe.AsSpan(from, TogetherTask).Clear();
            station.SolvedIm.AsSpan(from, TogetherTask).Clear();
        }
        static Vector256<float> At(float[] values, int p) => Vector256.Create(values.AsSpan(p, Lanes));
        Vector256<float> less = Simd.All(1 + TogetherDamp);
        for (int round = 0; round < TogetherRounds; round++)
        {
            foreach (Station station in stations)
            {
                for (int p = from; p < from + TogetherTask; p += Lanes)
                {
                    Vector256<float> r = default, i = default, share = At(station.Share, p);
                    foreach (Other other in station.Others)
                    {
                        Vector256<float> gr = At(other.Re, p), gi = other.Sign*At(other.Im, p), zr = At(other.Station.SolvedRe, p), zi = At(other.Station.SolvedIm, p);
                        r += gr*zr - gi*zi;
                        i += gr*zi + gi*zr;
                    }
                    ((At(station.PointRe, p) - share*r)/less).CopyTo(station.SolvedRe, p);
                    ((At(station.PointIm, p) - share*i)/less).CopyTo(station.SolvedIm, p);
                }
            }
        }
    }
}
