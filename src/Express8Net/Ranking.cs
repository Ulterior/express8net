// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
namespace Express8Net;

/// <summary>Sorts by index with a radix sort, 8 bits at a time. The bits of a float, with the sign bit turned over
/// and those of a negative number inverted, sort like the numbers themselves. Equal values stay in their
/// original order, and NaNs come last.</summary>
internal static class Ranking
{
    private const uint Sign = 0x80000000, Infinity = 0x7f800000;
    private const int Values = 1 << RadixBits;

    private static uint Key(float value)
    {
        uint bits = BitConverter.SingleToUInt32Bits(value);
        if ((bits & ~Sign) > Infinity) return uint.MaxValue;
        return (bits & Sign) != 0 ? ~bits : bits | Sign;
    }

    /// <summary>Fills <paramref name="order"/> with the positions of at most 2048 values, from the smallest to the
    /// largest.</summary>
    public static void Sort(ReadOnlySpan<float> values, Span<int> order)
    {
        Span<ulong> from = stackalloc ulong[RadixMax], to = stackalloc ulong[RadixMax];
        Span<int> start = stackalloc int[RadixPasses*Values];
        start.Clear();
        for (int i = 0; i < values.Length; i++)
        {
            uint key = Key(values[i]);
            from[i] = (ulong)key << RadixIndexBits | (uint)i;
            for (int p = 0; p < RadixPasses; p++) start[p*Values + (int)(key >> RadixBits*p & (Values - 1))]++;
        }
        for (int p = 0; p < RadixPasses; p++)
        {
            Span<int> place = start.Slice(p*Values, Values);
            int next = 0;
            foreach (ref int count in place) (count, next) = (next, next + count);
            for (int i = 0; i < values.Length; i++) to[place[(int)(from[i] >> (RadixIndexBits + RadixBits*p) & (Values - 1))]++] = from[i];
            Span<ulong> t = from;
            from = to;
            to = t;
        }
        for (int i = 0; i < values.Length; i++) order[i] = (int)(from[i] & (RadixMax - 1));
    }
}
