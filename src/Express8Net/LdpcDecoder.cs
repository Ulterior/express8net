// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Express8Net;

/// <summary>Finds the codeword for a set of soft bits: belief propagation first, then ordered-statistics decoding.</summary>
internal static unsafe class LdpcDecoder
{
    /// <summary>Returns whether a codeword was found.</summary>
    /// <param name="soft">Soft bits, BitPad numbers, positive for 1.</param>
    /// <param name="known">1 for each bit that is certain, else 0.</param>
    /// <param name="tries">What the ordered-statistics decoding tries: OsdNone, OsdOnBits, or this many sums of belief
    /// propagation.</param>
    /// <param name="word">Gets the codeword, one byte per bit.</param>
    /// <param name="errors">Number of bits corrected.</param>
    /// <param name="distance">Their weight.</param>
    public static bool Decode(float* soft, byte* known, int tries, byte* word, out int errors, out float distance) =>
        Decode(soft, known, tries, word, out errors, out distance, null, float.NegativeInfinity, 0, out _, out _);

    // the information in a soft bit, in bits, by its size: 1 if it is certain, 0 if it may be anything
    private static readonly float[] _information = [.. Enumerable.Range(0, InformationSize + 1).Select(i =>
    {
        double wrong = 1/(1 + Math.Exp(i/(double)InformationSteps));
        return (float)(1 + wrong*Math.Log2(wrong) + (1 - wrong)*Math.Log2(1 - wrong));
    })];

    private static float Information(float* soft)
    {
        float sum = 0;
        for (int i = 0; i < LdpcN; i++)
        {
            float at = MathF.Abs(soft[i])*InformationSteps;
            if (at >= InformationSize) { sum += 1; continue; }
            int k = (int)at;
            sum += _information[k] + (at - k)*(_information[k + 1] - _information[k]);
        }
        return sum;
    }

    /// <summary>The same for the soft bits of the channel tracker. The ordered-statistics decoding takes most of the time, and is left out
    /// if they promise less than <paramref name="least"/>. All but the first of its attempts need still more.</summary>
    /// <param name="soft">See above, also for the next five.</param>
    /// <param name="known"></param>
    /// <param name="tries"></param>
    /// <param name="word"></param>
    /// <param name="errors"></param>
    /// <param name="distance"></param>
    /// <param name="learnt">Gets the soft bits of round BpLearnt, or null.</param>
    /// <param name="least">See there.</param>
    /// <param name="failed">Leave out this many attempts, which have failed on the same soft bits before.</param>
    /// <param name="promise">What the soft bits promised if no codeword was found and there was a limit, else infinite.</param>
    /// <param name="hope">The same, but also if a codeword was found and is no message.</param>
    public static bool Decode(float* soft, byte* known, int tries, byte* word, out int errors, out float distance, float* learnt, float least,
        int failed, out float promise, out float hope)
    {
        promise = float.PositiveInfinity;
        hope = TrackLeastRounds;
        float* sums = stackalloc float[OsdMaxTries*BitPad];
        errors = 0;
        distance = 0;
        if (BeliefPropagation(soft, known, tries, sums, word, learnt, out int fewest))
        {
            for (int i = 0; i < LdpcN; i++) if (word[i] != 0 ? soft[i] < 0 : soft[i] > 0) errors++;
        }
        else
        {
            float value = float.PositiveInfinity;
            if (tries != OsdNone && least > float.NegativeInfinity) hope = value = Information(soft) - fewest;
            if (value < least)
            {
                promise = value;
                return false;
            }
            if (tries == OsdOnBits) errors = OrderedStatistics(soft, known, word);
            int attempts = value < OsdLeastMore ? Math.Min(tries, 1) : tries;
            for (int t = failed; t < attempts && errors <= 0; t++) errors = OrderedStatistics(sums + t*BitPad, known, word);
            if (errors <= 0)
            {
                promise = value;
                return false;
            }
        }
        int ones = 0;
        for (int i = 0; i < LdpcN; i++)
        {
            ones += word[i];
            if ((soft[i] >= 0 ? 1 : 0) != word[i]) distance += MathF.Abs(soft[i]);
        }
        return errors <= MaxHardErrors && ones > 0;
    }

    // ---- belief propagation ----------------------------------------------------------------

    /// <summary>tanh(x), a rational fit with an error below 1e-6</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Tanh(Vector256<float> x)
    {
        Vector256<float> limit = Simd.All(TanhLimit);
        x = Vector256.ConditionalSelect(Vector256.GreaterThan(x, limit), limit, x);
        x = Vector256.ConditionalSelect(Vector256.GreaterThan(-limit, x), -limit, x);
        Vector256<float> y = x*x;
        Vector256<float> p = Simd.All(TanhP13)*y + Simd.All(TanhP11);
        p = p*y + Simd.All(TanhP9);
        p = p*y + Simd.All(TanhP7);
        p = p*y + Simd.All(TanhP5);
        p = p*y + Simd.All(TanhP3);
        p = (p*y + Simd.All(TanhP1))*x;
        Vector256<float> q = Simd.All(TanhQ6)*y + Simd.All(TanhQ4);
        q = q*y + Simd.All(TanhQ2);
        q = q*y + Simd.All(TanhQ0);
        return p/q;
    }

    /// <summary>2 atanh(x), made of straight lines as in WSJT-X</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> TwiceAtanh(Vector256<float> x)
    {
        Vector256<float> sign = x & Simd.All(-0.0f), z = Vector256.Abs(x);
        Vector256<float> above = Vector256.GreaterThan(z, Simd.All(AtanhLimit1));
        Vector256<float> offset = above & Simd.All(AtanhOffset2), slope = Vector256.ConditionalSelect(above, Simd.All(AtanhSlope2), Simd.All(AtanhSlope1));
        above = Vector256.GreaterThan(z, Simd.All(AtanhLimit2));
        offset = Vector256.ConditionalSelect(above, Simd.All(AtanhOffset3), offset);
        slope = Vector256.ConditionalSelect(above, Simd.All(AtanhSlope3), slope);
        above = Vector256.GreaterThan(z, Simd.All(AtanhLimit3));
        offset = Vector256.ConditionalSelect(above, Simd.All(AtanhOffset4), offset);
        slope = Vector256.ConditionalSelect(above, Simd.All(AtanhSlope4), slope);
        Vector256<float> y = Vector256.ConditionalSelect(Vector256.GreaterThan(z, Simd.All(AtanhLimit4)), Simd.All(AtanhMax), (z - offset)/slope);
        return (y + y) | sign;
    }

    /// <summary>Returns whether a valid codeword was found. Of the first <paramref name="keep"/> rounds, the sums of
    /// the soft bits so far go to <paramref name="kept"/>, and those of round BpLearnt to <paramref name="learnt"/>. fewest: the
    /// fewest checks that failed in a round.</summary>
    private static bool BeliefPropagation(float* input, byte* known, int keep, float* kept, byte* word, float* learnt, out int fewest)
    {
        const int Edges = CheckBits*CheckPad;
        // soft bits as received, after this round, and summed over the rounds; messages between bits and checks
        float* soft = stackalloc float[BitPad], z = stackalloc float[BitPad], sum = stackalloc float[BitPad];
        float* toBit = stackalloc float[Edges + Lanes], toCheck = stackalloc float[Edges];
        Vector256<float>* x = stackalloc Vector256<float>[CheckBits], right = stackalloc Vector256<float>[CheckBits];
        int* checkBit = Tables.CheckBit.At, edge = Tables.BitEdge.At;
        float* has = (float*)Tables.CheckHas.At;
        new Span<float>(input, LdpcN).CopyTo(new(soft, LdpcN));
        new Span<float>(soft + LdpcN, BitPad - LdpcN).Clear();
        new Span<float>(sum, BitPad).Clear();
        new Span<float>(toBit, Edges + Lanes).Clear();
        bool anyKnown = new Span<byte>(known, LdpcN).ContainsAnyExcept((byte)0);
        int stalled = 0, before = 0;
        fewest = LdpcM;
        for (int round = 0; ; round++)
        {
            for (int i = 0; i < BitPad; i += Lanes)
            {
                Vector256<float> v = Simd.Load(soft + i);
                if (round > 0) v = v + Simd.LookUp(toBit, edge + i) + Simd.LookUp(toBit, edge + BitPad + i) + Simd.LookUp(toBit, edge + 2*BitPad + i);
                v.Store(z + i);
            }
            if (anyKnown) for (int i = 0; i < LdpcN; i++) if (known[i] != 0) z[i] = soft[i];
            for (int i = 0; i < BitPad; i += Lanes) (Simd.Load(sum + i) + Simd.Load(z + i)).Store(sum + i);
            if (round > 0 && round <= keep) new Span<float>(sum, BitPad).CopyTo(new(kept + (round - 1)*BitPad, BitPad));
            if (round == BpLearnt && learnt != null) new Span<float>(z, BitPad).CopyTo(new(learnt, BitPad));

            int unsatisfied = 0;
            for (int m = 0; m < CheckPad; m += Lanes)
            {
                Vector256<float> parity = default;
                for (int t = 0; t < CheckBits; t++)
                {
                    Vector256<float> v = Simd.LookUp(z, checkBit + t*CheckPad + m);
                    v.Store(toCheck + t*CheckPad + m);
                    parity ^= Vector256.GreaterThan(v, default);
                }
                unsatisfied += BitOperations.PopCount(parity.ExtractMostSignificantBits());
            }
            fewest = Math.Min(fewest, unsatisfied);
            if (unsatisfied == 0)
            {
                for (int i = 0; i < LdpcN; i++) word[i] = z[i] > 0 ? (byte)1 : (byte)0;
                if (Crc(word) == 0) return true;
            }
            if (round > 0)
            {
                stalled = unsatisfied < before ? 0 : stalled + 1;
                if (stalled >= BpStall && round >= BpMinIter && unsatisfied > BpMinChecks) return false;
            }
            before = unsatisfied;
            if (round == BpMaxIter) return false;

            Vector256<float> one = Simd.All(1), half = Simd.All(-0.5f);
            for (int m = 0; m < CheckPad; m += Lanes)
            {
                for (int t = 0; t < CheckBits; t++)
                {
                    Vector256<float> v = Simd.Load(toCheck + t*CheckPad + m) - Simd.Load(toBit + t*CheckPad + m);
                    x[t] = Vector256.ConditionalSelect(Simd.Load(has + t*CheckPad + m), Tanh(v*half), one);
                }
                right[CheckBits - 1] = one;
                for (int t = CheckBits - 2; t >= 0; t--) right[t] = right[t + 1]*x[t + 1];
                Vector256<float> left = one;
                for (int t = 0; t < CheckBits; t++)           // the product over the other bits of the check
                {
                    TwiceAtanh(-(left*right[t])).Store(toBit + t*CheckPad + m);
                    left *= x[t];
                }
            }
        }
    }

    private static int Crc(byte* word)
    {
        int crc = 0;
        for (int i = 0; i < LdpcK; i++) if (word[i] != 0) crc ^= LdpcCode.CrcOf[i];
        return crc;
    }

    // ---- ordered-statistics decoding, order 3 ----------------------------------------------
    //
    // Re-encodes from the 91 most reliable independent bits and tries every pattern of 1 or 2 flipped bits that
    // leaves few errors in the next 40 bits, and every pattern of 3 whose first 14 parity errors number at most 1.
    // Those triples are found by hashing the 14-bit parity patterns of all pairs. The pairs are added as the outer
    // bit advances, so each triple turns up once. The result is the codeword with the smallest weighted distance.

    /// <summary>start plus the sum of the weights of the set bits of e, in ascending order. Gives up once it reaches
    /// the limit: the terms are not negative, so it could only end higher.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Weight(ulong e0, ulong e1, ulong e2, float* w, float start, float limit)
    {
        float s = 0;
        for (; e0 != 0;) { s += w[Simd.NextBit(ref e0)]; if (start + s >= limit) return limit; }
        for (; e1 != 0;) { s += w[CodeWordBits + Simd.NextBit(ref e1)]; if (start + s >= limit) return limit; }
        for (; e2 != 0;) { s += w[2*CodeWordBits + Simd.NextBit(ref e2)]; if (start + s >= limit) return limit; }
        return start + s;
    }

    /// <summary>bit j of a[i] with bit i of a[j]</summary>
    private static void Transpose(ulong* a)
    {
        ulong m = LowHalf;
        for (int j = CodeWordBits/2; j != 0; j >>= 1, m ^= m << j)
        {
            for (int k = 0; k < CodeWordBits; k = (k + j + 1) & ~j)
            {
                ulong t = ((a[k] >> j) ^ a[k + j]) & m;
                a[k] ^= t << j;
                a[k + j] ^= t;
            }
        }
    }

    private const int Rows = LdpcK + 1, Pairs = LdpcK*(LdpcK - 1)/2;

    /// <summary>The generator matrix with its columns in the given order, packed by rows: g[c*Rows + r] is word c of
    /// row r. Reduced to systematic form; the pivot of a row is searched up to 20 columns past the information
    /// bits. Returns whether every row has one.
    ///
    /// Until the end the matrix is kept by columns: 32 of the 91 bits of column c are part[k*BitPad + c]. To add the pivot row to the
    /// others then means to add one mask to all columns that have its bit.</summary>
    private static bool Reduce(int* order, ulong* g)
    {
        const int PartBits = 32, Parts = (LdpcK + PartBits - 1)/PartBits;
        uint* part = stackalloc uint[Parts*BitPad];
        new Span<uint>(part, Parts*BitPad).Clear();
        for (int c = 0; c < LdpcN; c++)
        {
            UInt128 column = LdpcCode.Column[order[c]];
            for (int k = 0; k < Parts; k++) part[k*BitPad + c] = (uint)(column >> k*PartBits);
        }
        bool regular = true;
        Vector256<uint> one = Vector256.Create(1u);
        uint* mask = stackalloc uint[Parts];
        for (int id = 0; id < LdpcK; id++)
        {
            int shift = id%PartBits, pivot = id;
            uint* own = part + id/PartBits*BitPad;
            while (pivot < LdpcK + OsdPivotExtra && (own[pivot] >> shift & 1) == 0) pivot++;
            if (pivot == LdpcK + OsdPivotExtra) { regular = false; continue; }
            if (pivot != id)
            {
                for (int k = 0; k < Parts; k++) (part[k*BitPad + id], part[k*BitPad + pivot]) = (part[k*BitPad + pivot], part[k*BitPad + id]);
                (order[id], order[pivot]) = (order[pivot], order[id]);
            }
            for (int k = 0; k < Parts; k++) mask[k] = part[k*BitPad + id];
            mask[id/PartBits] ^= 1u << shift;
            if ((mask[0] | mask[1] | mask[2]) == 0) continue; // an information bit: nothing to add
            Vector256<uint> m0 = Vector256.Create(mask[0]), m1 = Vector256.Create(mask[1]), m2 = Vector256.Create(mask[2]);
            for (int c = regular ? id/Lanes*Lanes : 0; c < BitPad; c += Lanes)     // the columns before have a single 1
            {
                Vector256<uint> has = default(Vector256<uint>) - (Vector256.Load(own + c) >>> shift & one);
                (Vector256.Load(part + c) ^ m0 & has).Store(part + c);
                (Vector256.Load(part + BitPad + c) ^ m1 & has).Store(part + BitPad + c);
                (Vector256.Load(part + 2*BitPad + c) ^ m2 & has).Store(part + 2*BitPad + c);
            }
        }
        ulong* low = stackalloc ulong[CodeWordBits], high = stackalloc ulong[CodeWordBits];
        for (int c = 0; c < CodeWords; c++)                   // and now by rows
        {
            for (int b = 0; b < CodeWordBits; b++)
            {
                int at = CodeWordBits*c + b;
                (low[b], high[b]) = at < LdpcN ? (part[at] | (ulong)part[BitPad + at] << PartBits, part[2*BitPad + at]) : (0, 0);
            }
            Transpose(low);
            Transpose(high);
            for (int r = 0; r < LdpcK; r++) g[c*Rows + r] = r < CodeWordBits ? low[r] : high[r - CodeWordBits];
            g[c*Rows + LdpcK] = 0;
        }
        return regular;
    }

    /// <summary>The parity bits of a codeword, the first one lowest.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Parity(ulong e1, ulong e2) => e1 >> (LdpcK - CodeWordBits) | e2 << (2*CodeWordBits - LdpcK);

    /// <summary>The weight of the parity bits in byte t, which is byte k of bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Look(float* weight, int t, ulong bits, int k) => weight[t*ByteValues + (int)(bits >> k*ByteBits & ByteMask)];

    /// <summary>Returns the number of errors, or minus that if the CRC is wrong, or -1.</summary>
    private static int OrderedStatistics(float* soft, byte* known, byte* word)
    {
        float* size = stackalloc float[LdpcN], w = stackalloc float[LdpcN];
        int* ranks = stackalloc int[LdpcN], order = stackalloc int[LdpcN];
        for (int i = 0; i < LdpcN; i++)
        {
            size[i] = MathF.Abs(soft[i]);
            if (!(size[i] <= LlrLimit)) return -1;
        }
        Ranking.Sort(new(size, LdpcN), new(ranks, LdpcN));
        for (int i = 0; i < LdpcN; i++) order[i] = ranks[LdpcN - 1 - i];     // the most reliable first
        ulong* g = stackalloc ulong[CodeWords*Rows], g1 = g + Rows, g2 = g + 2*Rows;
        bool regular = Reduce(order, g);

        ulong* hard = stackalloc ulong[CodeWords], best = stackalloc ulong[CodeWords];
        UInt128 fixedBits = 0;
        for (int c = 0; c < CodeWords; c++) hard[c] = 0;
        for (int i = 0; i < LdpcN; i++)
        {
            w[i] = size[order[i]];
            if (soft[order[i]] >= 0) hard[i >> CodeWordShift] |= 1UL << (i & CodeWordMask);
            if (known[order[i]] != 0 && i < LdpcK) fixedBits |= UInt128.One << i;
        }
        bool IsFixed(int r) => (fixedBits >> r & 1) != 0;

        // order 0: e = difference between the word as encoded again and the hard decisions
        ulong e0 = hard[0], e1 = hard[1], e2 = hard[2];
        for (int r = 0; r < LdpcK; r++) if ((hard[r >> CodeWordShift] >> (r & CodeWordMask) & 1) != 0) { e0 ^= g[r]; e1 ^= g1[r]; e2 ^= g2[r]; }
        (best[0], best[1], best[2]) = (e0, e1, e2);
        float least = Weight(e0, e1, e2, w, 0, float.PositiveInfinity);

        const ulong Test = (1UL << OsdTestBits) - 1, ParityOf1 = ~0UL << (LdpcK - CodeWordBits);
        ulong* test = stackalloc ulong[LdpcK];
        for (int r = 0; r < LdpcK; r++) test[r] = Parity(g1[r], g2[r]) & Test | (IsFixed(r) ? ~Test : 0);

        // One and two flipped bits. If regular, the information bits differ in these only, so their weight is known. Known bits are never flipped: their test has 24 extra ones, so it fails.
        for (int a = LdpcK - 1; a >= 0; a--)
        {
            if (IsFixed(a)) continue;
            ulong a0 = e0 ^ g[a], a1 = e1 ^ g1[a], a2 = e2 ^ g2[a], pattern = Parity(a1, a2) & Test;
            if (BitOperations.PopCount(pattern) + 1 <= OsdMaxErrors)
            {
                float d = regular ? Weight(0, a1 & ParityOf1, a2, w, w[a], least) : Weight(a0, a1, a2, w, 0, least);
                if (d < least) { least = d; (best[0], best[1], best[2]) = (a0, a1, a2); }
            }
            for (int b = a - 1; b >= 0; b--)
            {
                if (BitOperations.PopCount(pattern ^ test[b]) + 2 > OsdMaxErrors) continue;
                ulong b0 = a0 ^ g[b], b1 = a1 ^ g1[b], b2 = a2 ^ g2[b];
                bool isSet = ((b < CodeWordBits ? b0 : b1) >> (b & CodeWordMask) & 1) != 0;
                float d = regular ? Weight(0, b1 & ParityOf1, b2, w, w[a] + (isSet ? w[b] : 0), least) : Weight(b0, b1, b2, w, 0, least);
                if (d < least) { least = d; (best[0], best[1], best[2]) = (b0, b1, b2); }
            }
        }

        // Three flipped bits a > b > c. weight[t]: of any 8 parity bits, to reject a triple with 11 look-ups. The
        // exact sum is only formed for those that come within its rounding of the best.
        float* weight = stackalloc float[ParityBytes*ByteValues];
        for (int t = 0; t < ParityBytes; t++)
        {
            float* row = weight + t*ByteValues;
            row[0] = 0;
            for (int b = 0; b < ByteBits; b++)
            {
                int bit = LdpcK + ByteBits*t + b;
                float v = bit < LdpcN ? w[bit] : 0;
                for (int k = 0; k < 1 << b; k++) row[(1 << b) + k] = row[k] + v;
            }
        }
        const uint Hash = (1u << OsdHashBits) - 1;
        ushort* head = stackalloc ushort[1 << OsdHashBits], next = stackalloc ushort[Pairs + 1];
        byte* pairB = stackalloc byte[Pairs + 1], pairC = stackalloc byte[Pairs + 1];
        new Span<ushort>(head, 1 << OsdHashBits).Clear();
        int* free = stackalloc int[LdpcK];                    // the bits that may be flipped
        uint* hash = stackalloc uint[LdpcK];
        int count = 0, pairs = 0;
        for (int r = 0; r < LdpcK; r++) if (!IsFixed(r)) { free[count] = r; hash[count++] = (uint)test[r] & Hash; }
        int* hits = stackalloc int[OsdHashBits + 1];
        for (int ia = 2; ia < count; ia++)
        {
            for (int ic = ia - 2; ic >= 0; ic--)              // add the pairs whose larger bit is the previous one
            {
                uint p = hash[ia - 1] ^ hash[ic];
                pairs++;
                (pairB[pairs], pairC[pairs], next[pairs]) = ((byte)free[ia - 1], (byte)free[ic], head[p]);
                head[p] = (ushort)pairs;
            }
            int a = free[ia];
            ulong a0 = e0 ^ g[a], a1 = e1 ^ g1[a], a2 = e2 ^ g2[a];
            uint pattern = (uint)Parity(a1, a2) & Hash;
            int found = 0;
            for (int i = 0; i <= OsdHashBits; i++)            // without branches: most places are empty
            {
                int q = head[pattern ^ ((1u << i) >> 1)];
                hits[found] = q;
                found += q != 0 ? 1 : 0;
            }
            for (int i = 0; i < found; i++)
            {
                for (int q = hits[i]; q != 0; q = next[q])
                {
                    int b = pairB[q], c = pairC[q];
                    ulong c0 = a0 ^ g[b] ^ g[c], c1 = a1 ^ g1[b] ^ g1[c], c2 = a2 ^ g2[b] ^ g2[c];
                    if (regular)
                    {
                        ulong low = Parity(c1, c2), high = c2 >> (LdpcK - CodeWordBits);
                        float q1 = Look(weight, 0, low, 0) + Look(weight, 1, low, 1), q2 = Look(weight, 2, low, 2) + Look(weight, 3, low, 3);
                        float q3 = Look(weight, 4, low, 4) + Look(weight, 5, low, 5), q4 = Look(weight, 6, low, 6) + Look(weight, 7, low, 7);
                        float q5 = Look(weight, 8, high, 0) + Look(weight, 9, high, 1) + Look(weight, 10, high, 2);
                        if (q1 + q2 + (q3 + q4) + q5 + (w[a] + w[b] + w[c]) > least*OsdRounding) continue;
                    }
                    float d = Weight(c0, c1, c2, w, 0, least);
                    if (d < least) { least = d; (best[0], best[1], best[2]) = (c0, c1, c2); }
                }
            }
        }

        int errors = 0;
        for (int c = 0; c < CodeWords; c++) errors += BitOperations.PopCount(best[c]);
        for (int i = 0; i < LdpcN; i++) word[order[i]] = (byte)((best[i >> CodeWordShift] ^ hard[i >> CodeWordShift]) >> (i & CodeWordMask) & 1);
        return Crc(word) != 0 ? -errors : errors;
    }
}
