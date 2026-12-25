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
    /// <param name="depth">See DecodeOptions.</param>
    /// <param name="word">Gets the codeword, one byte per bit.</param>
    /// <param name="errors">Number of bits corrected.</param>
    /// <param name="distance">Their weight.</param>
    public static bool Decode(float* soft, byte* known, int depth, byte* word, out int errors, out float distance)
    {
        int tries = depth == DepthDeep ? OsdTriesDeep : 0;
        float* sums = stackalloc float[OsdTriesDeep*BitPad];
        errors = 0;
        distance = 0;
        if (BeliefPropagation(soft, known, tries, sums, word))
        {
            for (int i = 0; i < LdpcN; i++) if (word[i] != 0 ? soft[i] < 0 : soft[i] > 0) errors++;
        }
        else
        {
            if (depth == DepthNormal) errors = OrderedStatistics(soft, known, word);
            for (int t = 0; t < tries && errors <= 0; t++) errors = OrderedStatistics(sums + t*BitPad, known, word);
            if (errors <= 0) return false;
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
        Vector256<float> limit = Simd.All(7.90531110763549805f);
        x = Vector256.ConditionalSelect(Vector256.GreaterThan(x, limit), limit, x);
        x = Vector256.ConditionalSelect(Vector256.GreaterThan(-limit, x), -limit, x);
        Vector256<float> y = x*x;
        Vector256<float> p = Simd.All(-2.76076847742355e-16f)*y + Simd.All(2.00018790482477e-13f);
        p = p*y + Simd.All(-8.60467152213735e-11f);
        p = p*y + Simd.All(5.12229709037114e-08f);
        p = p*y + Simd.All(1.48572235717979e-05f);
        p = p*y + Simd.All(6.37261928875436e-04f);
        p = (p*y + Simd.All(4.89352455891786e-03f))*x;
        Vector256<float> q = Simd.All(1.19825839466702e-06f)*y + Simd.All(1.18534705686654e-04f);
        q = q*y + Simd.All(2.26843463243900e-03f);
        q = q*y + Simd.All(4.89352518554385e-03f);
        return p/q;
    }

    /// <summary>2 atanh(x), made of straight lines as in WSJT-X</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> TwiceAtanh(Vector256<float> x)
    {
        Vector256<float> sign = x & Simd.All(-0.0f), z = Vector256.Abs(x);
        Vector256<float> above = Vector256.GreaterThan(z, Simd.All(0.664f));
        Vector256<float> offset = above & Simd.All(0.4064f), slope = Vector256.ConditionalSelect(above, Simd.All(0.322f), Simd.All(0.83f));
        above = Vector256.GreaterThan(z, Simd.All(0.9217f));
        offset = Vector256.ConditionalSelect(above, Simd.All(0.8378f), offset);
        slope = Vector256.ConditionalSelect(above, Simd.All(0.0524f), slope);
        above = Vector256.GreaterThan(z, Simd.All(0.9951f));
        offset = Vector256.ConditionalSelect(above, Simd.All(0.9914f), offset);
        slope = Vector256.ConditionalSelect(above, Simd.All(0.0012f), slope);
        Vector256<float> y = Vector256.ConditionalSelect(Vector256.GreaterThan(z, Simd.All(0.9998f)), Simd.All(7), (z - offset)/slope);
        return (y + y) | sign;
    }

    /// <summary>Returns whether a valid codeword was found. Of the first <paramref name="keep"/> rounds, the sums of
    /// the soft bits so far go to <paramref name="kept"/>.</summary>
    private static bool BeliefPropagation(float* input, byte* known, int keep, float* kept, byte* word)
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
        for (; e1 != 0;) { s += w[64 + Simd.NextBit(ref e1)]; if (start + s >= limit) return limit; }
        for (; e2 != 0;) { s += w[128 + Simd.NextBit(ref e2)]; if (start + s >= limit) return limit; }
        return start + s;
    }

    /// <summary>bit j of a[i] with bit i of a[j]</summary>
    private static void Transpose(ulong* a)
    {
        ulong m = 0x00000000FFFFFFFF;
        for (int j = 32; j != 0; j >>= 1, m ^= m << j)
        {
            for (int k = 0; k < 64; k = (k + j + 1) & ~j)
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
    /// bits. Returns whether every row has one.</summary>
    private static bool Reduce(int* order, ulong* g)
    {
        ulong* low = stackalloc ulong[64], high = stackalloc ulong[64];
        for (int c = 0; c < CodeWords; c++)
        {
            for (int b = 0; b < 64; b++)
            {
                UInt128 column = 64*c + b < LdpcN ? LdpcCode.Column[order[64*c + b]] : 0;
                (low[b], high[b]) = ((ulong)column, (ulong)(column >> 64));
            }
            Transpose(low);
            Transpose(high);
            for (int r = 0; r < LdpcK; r++) g[c*Rows + r] = r < 64 ? low[r] : high[r - 64];
            g[c*Rows + LdpcK] = 0;
        }
        bool regular = true;
        Vector256<ulong> one = Vector256.Create(1UL);
        ulong* p = stackalloc ulong[CodeWords];
        for (int id = 0; id < LdpcK; id++)
        {
            for (int c = 0; c < CodeWords; c++) p[c] = g[c*Rows + id];
            int word = id >> 6, column = -1;
            ulong rest = p[word] >> (id & 63);
            if (rest != 0) column = id + BitOperations.TrailingZeroCount(rest);
            else if (word == 0 && p[1] != 0) column = 64 + BitOperations.TrailingZeroCount(p[1]);
            if (column < 0 || column > LdpcK + OsdPivotExtra - 1) { regular = false; continue; }
            ulong* gw = g + word*Rows;
            int shift = id & 63;
            if (column != id)
            {
                ulong* gc = g + (column >> 6)*Rows;
                int from = column & 63;
                for (int r = 0; r < Rows; r++)
                {
                    ulong differ = ((gw[r] >> shift) ^ (gc[r] >> from)) & 1;
                    gw[r] ^= differ << shift;
                    gc[r] ^= differ << from;
                }
                (order[id], order[column]) = (order[column], order[id]);
                for (int c = 0; c < CodeWords; c++) p[c] = g[c*Rows + id];
            }
            Vector256<ulong> p0 = Vector256.Create(p[0]), p1 = Vector256.Create(p[1]), p2 = Vector256.Create(p[2]);
            for (int r = 0; r < Rows; r += 4)
            {
                Vector256<ulong> mask = default(Vector256<ulong>) - ((Vector256.Load(gw + r) >> shift) & one);
                (Vector256.Load(g + r) ^ (p0 & mask)).Store(g + r);
                (Vector256.Load(g + Rows + r) ^ (p1 & mask)).Store(g + Rows + r);
                (Vector256.Load(g + 2*Rows + r) ^ (p2 & mask)).Store(g + 2*Rows + r);
            }
            for (int c = 0; c < CodeWords; c++) g[c*Rows + id] = p[c];       // the pivot row itself stays
        }
        return regular;
    }

    /// <summary>The parity bits of a codeword, the first one lowest.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Parity(ulong e1, ulong e2) => e1 >> (LdpcK - 64) | e2 << (128 - LdpcK);

    /// <summary>Returns the number of errors, or minus that if the CRC is wrong, or -1.</summary>
    [SkipLocalsInit]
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
            if (soft[order[i]] >= 0) hard[i >> 6] |= 1UL << (i & 63);
            if (known[order[i]] != 0 && i < LdpcK) fixedBits |= UInt128.One << i;
        }
        bool IsFixed(int r) => (fixedBits >> r & 1) != 0;

        // order 0: e = difference between the word as encoded again and the hard decisions
        ulong e0 = hard[0], e1 = hard[1], e2 = hard[2];
        for (int r = 0; r < LdpcK; r++) if ((hard[r >> 6] >> (r & 63) & 1) != 0) { e0 ^= g[r]; e1 ^= g1[r]; e2 ^= g2[r]; }
        (best[0], best[1], best[2]) = (e0, e1, e2);
        float least = Weight(e0, e1, e2, w, 0, float.PositiveInfinity);

        const ulong Test = (1UL << OsdTestBits) - 1, ParityOf1 = ~0UL << (LdpcK - 64);
        ulong* test = stackalloc ulong[LdpcK];
        for (int r = 0; r < LdpcK; r++) test[r] = Parity(g1[r], g2[r]) & Test | (IsFixed(r) ? ~Test : 0);

        // One and two flipped bits. Known bits are never flipped: their test has 24 extra ones, so it fails.
        for (int a = LdpcK - 1; a >= 0; a--)
        {
            if (IsFixed(a)) continue;
            ulong a0 = e0 ^ g[a], a1 = e1 ^ g1[a], a2 = e2 ^ g2[a], pattern = Parity(a1, a2) & Test;
            if (BitOperations.PopCount(pattern) + 1 <= OsdMaxErrors)
            {
                float d = Weight(0, a1 & ParityOf1, a2, w, w[a], least);
                if (d < least) { least = d; (best[0], best[1], best[2]) = (a0, a1, a2); }
            }
            for (int b = a - 1; b >= 0; b--)
            {
                if (BitOperations.PopCount(pattern ^ test[b]) + 2 > OsdMaxErrors) continue;
                ulong b0 = a0 ^ g[b], b1 = a1 ^ g1[b], b2 = a2 ^ g2[b];
                float d = Weight(0, b1 & ParityOf1, b2, w, w[a] + (((b < 64 ? b0 : b1) >> (b & 63) & 1) != 0 ? w[b] : 0), least);
                if (d < least) { least = d; (best[0], best[1], best[2]) = (b0, b1, b2); }
            }
        }

        // Three flipped bits a > b > c. weight[t]: of any 8 parity bits, to reject a triple with 11 look-ups. The
        // exact sum is only formed for those that come within its rounding of the best.
        float* weight = stackalloc float[ParityBytes*256];
        for (int t = 0; t < ParityBytes; t++)
        {
            float* row = weight + t*256;
            row[0] = 0;
            for (int b = 0; b < 8; b++)
            {
                float v = LdpcK + 8*t + b < LdpcN ? w[LdpcK + 8*t + b] : 0;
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
                        ulong low = Parity(c1, c2), high = c2 >> (LdpcK - 64);
                        float q1 = weight[(int)(low & 255)] + weight[256 + (int)(low >> 8 & 255)], q2 = weight[512 + (int)(low >> 16 & 255)] + weight[768 + (int)(low >> 24 & 255)];
                        float q3 = weight[1024 + (int)(low >> 32 & 255)] + weight[1280 + (int)(low >> 40 & 255)], q4 = weight[1536 + (int)(low >> 48 & 255)] + weight[1792 + (int)(low >> 56)];
                        float q5 = weight[2048 + (int)(high & 255)] + weight[2304 + (int)(high >> 8 & 255)] + weight[2560 + (int)(high >> 16)];
                        if (q1 + q2 + (q3 + q4) + q5 + (w[a] + w[b] + w[c]) > least*OsdRounding) continue;
                    }
                    float d = Weight(c0, c1, c2, w, 0, least);
                    if (d < least) { least = d; (best[0], best[1], best[2]) = (c0, c1, c2); }
                }
            }
        }

        int errors = 0;
        for (int c = 0; c < CodeWords; c++) errors += BitOperations.PopCount(best[c]);
        for (int i = 0; i < LdpcN; i++) word[order[i]] = (byte)((best[i >> 6] ^ hard[i >> 6]) >> (i & 63) & 1);
        return Crc(word) != 0 ? -errors : errors;
    }
}
