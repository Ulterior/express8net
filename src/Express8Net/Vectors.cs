// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

// Memory on the stack is not cleared: every method writes it before it reads it.
[module: SkipLocalsInit]

namespace Express8Net;

/// <summary>Working memory that the garbage collector does not move, aligned for vectors. It is zero at first.
/// The owner must stay reachable while the pointer is in use.</summary>
internal sealed unsafe class Memory<T> where T : unmanaged
{
    private readonly byte[] _bytes;
    public readonly T* At;
    public readonly int Length;

    public Memory(int length)
    {
        _bytes = GC.AllocateArray<byte>(length*sizeof(T) + Alignment, pinned: true);
        var start = (nuint)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(_bytes));
        At = (T*)((start + Alignment - 1) & ~(nuint)(Alignment - 1));
        Length = length;
    }

    public Span<T> Span => new(At, Length);
}

/// <summary>What <see cref="Vector256"/> has no single method for. Sums are kept in 8 lanes and folded in a fixed
/// order, and nothing is fused, so that every processor computes the same.</summary>
internal static unsafe class Simd
{
    public static Vector256<float> Load(float* p) => Vector256.Load(p);
    public static Vector256<float> All(float value) => Vector256.Create(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Sum(Vector256<float> v)
    {
        Vector128<float> s = v.GetLower() + v.GetUpper();
        s += Vector128.Shuffle(s, Vector128.Create(2, 3, 2, 3));
        return s.ToScalar() + s.GetElement(1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Largest(Vector256<float> v)
    {
        Vector128<float> m = Larger(v.GetLower(), v.GetUpper());
        m = Larger(m, Vector128.Shuffle(m, Vector128.Create(2, 3, 2, 3)));
        return Larger(m.ToScalar(), m.GetElement(1));
    }

    public static float Larger(float a, float b) => a > b ? a : b;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Larger(Vector128<float> a, Vector128<float> b) =>
        Vector128.ConditionalSelect(Vector128.GreaterThan(a, b), a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Larger(Vector256<float> a, Vector256<float> b) =>
        Avx.IsSupported ? Avx.Max(a, b) : Vector256.ConditionalSelect(Vector256.GreaterThan(a, b), a, b);

    /// <summary>Complex numbers (r0, i0, r1, i1, ...) to real and imaginary parts.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (Vector256<float> Re, Vector256<float> Im) Split(float* z)
    {
        Vector256<int> order = Vector256.Create(0, 2, 4, 6, 1, 3, 5, 7);
        Vector256<float> a = Vector256.Shuffle(Load(z), order), b = Vector256.Shuffle(Load(z + Lanes), order);
        return (Vector256.Create(a.GetLower(), b.GetLower()), Vector256.Create(a.GetUpper(), b.GetUpper()));
    }

    /// <summary>The same, with the numbers in reverse order.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (Vector256<float> Re, Vector256<float> Im) SplitReversed(float* z)
    {
        Vector256<int> order = Vector256.Create(6, 4, 2, 0, 7, 5, 3, 1);
        Vector256<float> a = Vector256.Shuffle(Load(z + Lanes), order), b = Vector256.Shuffle(Load(z), order);
        return (Vector256.Create(a.GetLower(), b.GetLower()), Vector256.Create(a.GetUpper(), b.GetUpper()));
    }

    /// <summary>(a0, b0, a1, b1) and (a2, b2, a3, b3)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (Vector128<float> Low, Vector128<float> High) Zip(Vector128<float> a, Vector128<float> b)
    {
        if (Sse.IsSupported) return (Sse.UnpackLow(a, b), Sse.UnpackHigh(a, b));
        if (AdvSimd.Arm64.IsSupported) return (AdvSimd.Arm64.ZipLow(a, b), AdvSimd.Arm64.ZipHigh(a, b));
        return (Vector128.Create(a[0], b[0], a[1], b[1]), Vector128.Create(a[2], b[2], a[3], b[3]));
    }

    /// <summary>table[at[0]], ..., table[at[7]]</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> LookUp(float* table, int* at) => Avx2.IsSupported
        ? Avx2.GatherVector256(table, Vector256.Load(at), sizeof(float))
        : Vector256.Create(table[at[0]], table[at[1]], table[at[2]], table[at[3]], table[at[4]], table[at[5]], table[at[6]], table[at[7]]);

    /// <summary>Takes the lowest set bit out of <paramref name="bits"/> and returns its position.</summary>
    public static int NextBit(ref ulong bits)
    {
        int at = BitOperations.TrailingZeroCount(bits);
        bits &= bits - 1;
        return at;
    }
}

/// <summary>Runs numbered tasks on several threads. Tasks are handed out one at a time, so that uneven ones
/// balance themselves.</summary>
internal sealed class Workers(int threads)
{
    private readonly ParallelOptions _options = new() { MaxDegreeOfParallelism = threads };

    public void Run(int tasks, Action<int> task)
    {
        if (threads < 2 || tasks < 2)
        {
            for (int t = 0; t < tasks; t++) task(t);
            return;
        }
        int next = -1;
        Parallel.For(0, Math.Min(threads, tasks), _options, _ =>
        {
            for (int t; (t = Interlocked.Increment(ref next)) < tasks;) task(t);
        });
    }
}
