// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
namespace Express8Net;

/// <summary>Is one of the messages that are expected from a station there? See <see cref="Ft8Memory"/>.
///
/// With a text all 79 tones are known, so the amplitudes of these tones can be added over several symbols: over 1, 2, 4 and 8, as nobody
/// knows how fast the channel changes. How much of that is chance is measured at the same place with random messages, which gives the
/// result in standard deviations. All 58 data symbols have to be clear enough, and the last 29 of them alone, too. Those are only parity
/// and checksum, so they are different for each text: a station that sends another text to the same partner, whose first half is
/// nearly the same, does not pass.</summary>
internal sealed unsafe class ExpectedFinder
{
    [ThreadStatic] private static ExpectedFinder? _mine;
    public static ExpectedFinder OfThread => _mine ??= new();

    private const int Half = DataSymbols/2;                   // data symbols between two Costas arrays
    private static readonly byte[] _chance = Chance();        // the tones of the random messages

    private static byte[] Chance()
    {
        uint v = MemorySeed;
        var tones = new byte[MemoryChance*Symbols];
        for (int c = 0; c < MemoryChance; c++)
        {
            var bits = new byte[MsgBits];
            for (int i = 0; i < MsgBits; i++)
            {
                v = unchecked(v*RandomFactor + RandomStep);
                bits[i] = (byte)(v >> 16 & 1);
            }
            LdpcCode.Tones(bits).CopyTo(tones, c*Symbols);
        }
        return tones;
    }

    /// <summary>For a text and a size of the groups: the best sum over the data symbols, over the second half of them, with the sync symbols, and its
    /// place.</summary>
    private struct Score { public float All, Half, Total; public int Df, Dt; }

    private readonly Memory<float> _ampR = new(Symbols*Tones), _ampI = new(Symbols*Tones), _level = new(Symbols*Tones);
    private Score[] _scores = [];

    /// <summary>Looks for the clearest of the texts. Returns null if there is none.</summary>
    public Find? Look(Band band, Place place, List<(Text Text, bool Report)> expected)
    {
        CandidateDecoder demodulator = CandidateDecoder.OfThread;
        int count = expected.Count, start = (int)MathF.Floor(place.Last.Time*DownRate + 1.5f);
        var tones = new byte[(count + MemoryChance)*Symbols];                // the random messages follow the texts
        for (int i = 0; i < count; i++) expected[i].Text.Tones.CopyTo(tones, i*Symbols);
        _chance.CopyTo(tones, count*Symbols);
        demodulator.Downsample(band, place.Freq - MemoryDf*MemoryHz);
        float noise = demodulator.NoiseOfTone();

        Compare(band, place.Freq, start, noise, tones, count + MemoryChanceCoarse, MemoryCoarse);
        double[] clear = AboveChance(half: false, count, MemoryChanceCoarse);
        if (!(clear.Max() > MemoryLeastCoarse)) return null;
        Compare(band, place.Freq, start, noise, tones, count + MemoryChance, 1);
        clear = AboveChance(half: false, count, MemoryChance);
        int best = Array.IndexOf(clear, clear.Max());
        var (text, report) = expected[best];
        if (!(clear[best] > (report ? MemoryLeastReport : MemoryLeast))) return null;
        if (!(AboveChance(half: true, count, MemoryChance)[best] > (report ? MemoryLeastReportHalf : MemoryLeastHalf))) return null;
        Score score = _scores[best*MemoryGroups + MemoryGroups/2];
        return Describe(band, text, place.Freq + score.Df*MemoryHz, start + score.Dt, noise, place.Last.Time + score.Dt/(float)DownRate, (float)clear[best]);
    }

    /// <summary>Finds the best place for each of the first messages in tones, near freq and start.</summary>
    private void Compare(Band band, float freq, int start, float noise, byte[] tones, int count, int step)
    {
        CandidateDecoder demodulator = CandidateDecoder.OfThread;
        if (_scores.Length < count*MemoryGroups) _scores = new Score[count*MemoryGroups];
        for (int i = 0; i < count*MemoryGroups; i++) _scores[i].Total = -1;
        float* sync = stackalloc float[MemoryGroups], one = stackalloc float[MemoryGroups], two = stackalloc float[MemoryGroups];
        fixed (byte* list = tones, chance = _chance)
        fixed (Score* scores = _scores)
        {
            for (int df = -MemoryDf; df <= MemoryDf; df += step)
            {
                demodulator.Downsample(band, freq + df*MemoryHz);
                for (int dt = -MemoryDt; dt <= MemoryDt; dt += step)
                {
                    demodulator.ToneAmplitudes(start + dt, noise, _ampR.At, _ampI.At, _level.At);
                    for (int g = 0; g < MemoryGroups; g++) sync[g] = 0;
                    for (int a = 0; a < CostasArrays; a++) Add(chance, a*CostasStep, CostasLen, sync);
                    Score* score = scores;
                    for (int i = 0; i < count; i++)
                    {
                        for (int g = 0; g < MemoryGroups; g++) one[g] = two[g] = 0;
                        Add(list + i*Symbols, CostasLen, Half, one);
                        Add(list + i*Symbols, CostasStep + CostasLen, Half, two);
                        for (int g = 0; g < MemoryGroups; g++, score++)
                        {
                            float data = one[g] + two[g], total = data + sync[g];
                            if (total > score->Total) *score = new() { All = data, Half = two[g], Total = total, Df = df, Dt = dt };
                        }
                    }
                }
            }
        }
    }

    /// <summary>Adds the power of the sums over groups of 1, 2, 4 and 8 of n symbols from first on, if these tones are sent.</summary>
    private void Add(byte* tones, int first, int n, float* sums)
    {
        float* r = stackalloc float[Half], q = stackalloc float[Half];
        float* ampR = _ampR.At + first*Tones, ampI = _ampI.At + first*Tones;
        for (int k = 0; k < n; k++)
        {
            int i = k*Tones + tones[first + k];
            r[k] = ampR[i];
            q[k] = ampI[i];
        }
        int groups = n, last = 1;                             // the last group has the symbols that are left
        for (int g = 0, size = 1; g < MemoryGroups; g++, size *= 2)
        {
            float sum = 0, share = 1f/size;
            int end = groups - 1;
            for (int k = 0; k < end; k++)
            {
                float p = (r[k]*r[k] + q[k]*q[k])*share;
                sum += p < MemoryCap ? p : MemoryCap;
            }
            float rest = (r[end]*r[end] + q[end]*q[end])/last;
            sums[g] += sum + (rest < MemoryCap ? rest : MemoryCap);
            int next = groups + 1 >> 1, pairs = groups >> 1;
            for (int k = 0; k < pairs; k++)
            {
                r[k] = r[2*k] + r[2*k + 1];
                q[k] = q[2*k] + q[2*k + 1];
            }
            if (pairs < next)
            {
                r[pairs] = r[2*pairs];
                q[pairs] = q[2*pairs];
            }
            groups = next;
            last = n - (groups - 1)*2*size;
        }
    }

    /// <summary>How far each text is above the random messages, in standard deviations of those: for each size of the groups, then for the sum over
    /// them.</summary>
    private double[] AboveChance(bool half, int texts, int chances)
    {
        int count = texts + chances;
        var sums = new double[count];
        double squares = 0;
        for (int g = 0; g < MemoryGroups; g++)
        {
            double Value(int i) => half ? _scores[i*MemoryGroups + g].Half : _scores[i*MemoryGroups + g].All;
            double sum = 0;
            squares = 0;
            for (int i = texts; i < count; i++)
            {
                double v = Value(i);
                sum += v;
                squares += v*v;
            }
            double mean = sum/chances, spread = Math.Sqrt(Math.Max(squares/chances - mean*mean, 0)) + MemorySpreadMin;
            for (int i = 0; i < count; i++) sums[i] += (Value(i) - mean)/spread;
        }
        squares = 0;
        for (int i = texts; i < count; i++) squares += sums[i]*sums[i];
        double deviation = squares > 0 ? Math.Sqrt(squares/chances) : 1;
        return [.. sums.Take(texts).Select(v => v/deviation)];
    }

    /// <summary>Its power, and the share of its data symbols whose strongest tone is the right one.</summary>
    private Find Describe(Band band, Text text, float freq, int start, float noise, float time, float clear)
    {
        CandidateDecoder demodulator = CandidateDecoder.OfThread;
        demodulator.Downsample(band, freq);
        demodulator.ToneAmplitudes(start, noise, _ampR.At, _ampI.At, _level.At);
        float Strength(int i) => _ampR.At[i]*_ampR.At[i] + _ampI.At[i]*_ampI.At[i];
        float power = 0;
        int right = 0;
        for (int k = 0; k < Symbols; k++)
        {
            int o = k*Tones, best = o, tone = o + text.Tones[k];
            for (int t = o + 1; t < o + Tones; t++) if (Strength(t) > Strength(best)) best = t;
            if (k%CostasStep >= CostasLen && best == tone) right++;
            power += Strength(tone)*_level.At[tone];
        }
        return new(text, freq, time, clear, right/(float)DataSymbols, power);
    }
}
