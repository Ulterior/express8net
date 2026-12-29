// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
namespace Express8Net;

/// <summary>The noise level at each frequency.</summary>
internal static class Baseline
{
    /// <summary>Fits a smooth curve to the lowest tenth of the values in each of 10 parts of a spectrum. power is
    /// changed to dB; level gets the curve in dB. It cannot follow the edges of a receiver's filter, where it is much too high or too
    /// low, so parts gets another one: the mean of these values in the middle of each part, and straight lines between. All start
    /// with the first bin of the band.</summary>
    public static void Fit(Span<float> power, Span<float> level, Span<float> parts)
    {
        foreach (ref float v in power) v = DbPerBel*MathF.Log10(v);
        int length = power.Length/BaseSegments, middle = power.Length/2, count = 0;
        Span<int> order = stackalloc int[SpecBins];
        var x = new double[BasePoints];
        var y = new double[BasePoints];
        var means = new double[BaseSegments];
        for (int n = 0; n < BaseSegments; n++)
        {
            Span<float> part = power.Slice(n*length, length);
            float limit = 0;
            if (length > 0)
            {
                Ranking.Sort(part, order);
                int rank = (int)MathF.Round(length*Percent*BasePercentile, MidpointRounding.AwayFromZero);
                limit = part[order[Math.Clamp(rank, 1, length) - 1]];
            }
            double sum = 0;
            int quiet = 0;
            for (int i = 0; i < length; i++)
            {
                if (!(part[i] <= limit)) continue;
                sum += part[i];
                quiet++;
                if (count == BasePoints) continue;
                x[count] = n*length + i - middle;
                y[count++] = part[i];
            }
            means[n] = quiet > 0 ? sum/quiet : limit;
        }
        var curve = new double[power.Length];
        FitCurve(x.AsSpan(0, count), y.AsSpan(0, count), -middle, curve);
        for (int i = 0; i < level.Length; i++) level[i] = (float)(curve[i] + BaseRaiseDb);
        for (int i = 0; i < parts.Length; i++)
        {
            double at = length > 0 ? Math.Clamp((double)i/length - 0.5, 0, BaseSegments - 1) : 0;
            int n = Math.Min((int)at, BaseSegments - 2);
            parts[i] = (float)(means[n] + (at - n)*(means[n + 1] - means[n]) + BaseRaiseDb);
        }
    }

    /// <summary>The smooth curve of 5 terms that lies closest to the points (least squares), at first, first + 1, ...
    ///
    /// The curve is a sum of polynomials p0, p1, ... that are orthogonal over the points: the sum of pj pk is 0 for
    /// j != k. So the share of each one is found by itself, and no system of equations has to be solved. Each
    /// polynomial follows from the two before it:
    ///     p0 = 1      p(j+1) = (x - centre) pj - ratio p(j-1)
    ///     centre = sum(x pj pj)/sum(pj pj)      ratio = sum(pj pj)/sum(p(j-1) p(j-1))
    /// The same steps give the polynomials at the points and along the curve. x is scaled to about -1 ... 1. If the
    /// points allow fewer terms, the curve has fewer.</summary>
    private static void FitCurve(ReadOnlySpan<double> x, ReadOnlySpan<double> y, double first, Span<double> curve)
    {
        int n = x.Length;
        double[] p = new double[n], pBefore = new double[n], c = new double[curve.Length], cBefore = new double[curve.Length];
        double[] rest = y.ToArray();                          // what the terms so far leave of y
        double scale = 2.0/Math.Max(curve.Length, 2), powerBefore = 1;
        Array.Fill(p, 1);
        Array.Fill(c, 1);
        for (int term = 0; term < BaseTerms && term < n; term++)
        {
            double power = 0, moment = 0, match = 0;
            for (int i = 0; i < n; i++)
            {
                double square = p[i]*p[i];
                power += square;
                moment += square*(x[i]*scale);
                match += p[i]*rest[i];
            }
            if (power <= n*FitMinPower) break;                // pj is 0 at every point
            double share = match/power, centre = moment/power, ratio = term > 0 ? power/powerBefore : 0;
            for (int i = 0; i < n; i++)
            {
                rest[i] -= share*p[i];
                pBefore[i] = (x[i]*scale - centre)*p[i] - ratio*pBefore[i];
            }
            for (int i = 0; i < curve.Length; i++)
            {
                curve[i] += share*c[i];
                cBefore[i] = ((first + i)*scale - centre)*c[i] - ratio*cBefore[i];
            }
            (p, pBefore) = (pBefore, p);
            (c, cBefore) = (cBefore, c);
            powerBefore = power;
        }
    }
}
