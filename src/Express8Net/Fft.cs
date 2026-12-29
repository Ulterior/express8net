// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Runtime.Intrinsics;
using NumSharp.Fourier;

namespace Express8Net;

/// <summary>The FFTs of the decoder: complex, in single precision, in place. The transforms are those of
/// NumSharp's pocketfft, which is fast for every length that FT8 needs. Plans can be shared by threads.</summary>
internal static unsafe class Fft
{
    public static readonly CfftpF Spectrum = new(SpecFft/2), Recording = new(BandFft/2), Candidate = new(DownFft);
    private static readonly Lazy<CfftpF> _trial = new(() => new(TrialFft)), _zoom = new(() => new(ZoomFft));
    public static CfftpF Trial => _trial.Value;
    public static CfftpF Zoom => _zoom.Value;

    public static void Forward(CfftpF plan, float* z) => plan.Exec((CmplxF*)z, 1, true);
    public static void Backward(CfftpF plan, float* z) => plan.Exec((CmplxF*)z, 1, false);

    // A real sequence of length 2M packed as z(n) = x(2n) + i x(2n+1) has the spectrum
    //   X(k) = 1/2 [ Z(k) + Z*(M-k) ] - i/2 e^(-2 pi i k/2M) [ Z(k) - Z*(M-k) ],
    // so a complex FFT of half the length and this step replace a real FFT.

    /// <summary>2 X(k) for 8 bins from k, with their twiddle factors.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static (Vector256<float> Re, Vector256<float> Im) Recombine(float* z, int half, int k, Vector256<float> wr, Vector256<float> wi)
    {
        var (ar, ai) = Simd.Split(z + 2*k);
        var (br, bi) = Simd.SplitReversed(z + 2*(half - k - Lanes + 1));
        Vector256<float> dr = ai + bi, di = br - ar;
        return (ar + br + (wr*dr - wi*di), ai - bi + (wr*di + wi*dr));
    }

    /// <summary>|X(k)|^2 for k = 1 ... count of the 3840 real samples in x, times scale. x is overwritten and
    /// needs room for 3842 numbers.</summary>
    public static void PowerSpectrum(float* x, float* power, int count, float scale)
    {
        Forward(Spectrum, x);
        x[2*SpecBins] = x[0];
        x[2*SpecBins + 1] = x[1];
        float* twiddleR = Tables.SpecTwiddleR.At, twiddleI = Tables.SpecTwiddleI.At;
        Vector256<float> factor = Simd.All(0.25f*scale);
        int k = 1;
        for (; k + Lanes - 1 <= count; k += Lanes)
        {
            var (re, im) = Recombine(x, SpecBins, k, Simd.Load(twiddleR + k), Simd.Load(twiddleI + k));
            ((re*re + im*im)*factor).Store(power + k - 1);
        }
        for (; k <= count; k++)
        {
            float* a = x + 2*k, b = x + 2*(SpecBins - k);
            float dr = a[1] + b[1], di = b[0] - a[0];
            float re = a[0] + b[0] + (twiddleR[k]*dr - twiddleI[k]*di), im = a[1] - b[1] + (twiddleR[k]*di + twiddleI[k]*dr);
            power[k - 1] = (re*re + im*im)*(0.25f*scale);
        }
    }

    /// <summary>Bins low ... high - 1, both multiples of 256, of the 192000-point real FFT, from the complex one of
    /// half the length.</summary>
    public static void RealBand(float* z, float* re, float* im, int low, int high)
    {
        Vector256<float> half = Simd.All(0.5f);
        float* fineR = Tables.BandFineR.At, fineI = Tables.BandFineI.At;
        for (int a = low >> TwiddleFineBits; a < high >> TwiddleFineBits; a++)
        {
            Vector256<float> ar = Simd.All(Tables.BandCoarseR.At[a]), ai = Simd.All(Tables.BandCoarseI.At[a]);
            for (int b = 0; b < TwiddleFine; b += Lanes)
            {
                Vector256<float> br = Simd.Load(fineR + b), bi = Simd.Load(fineI + b);
                int k = (a << TwiddleFineBits) + b;
                var (r, i) = Recombine(z, BandFft/2, k, ar*br - ai*bi, ar*bi + ai*br);
                (r*half).Store(re + k);
                (i*half).Store(im + k);
            }
        }
    }
}
