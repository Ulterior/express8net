// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
namespace Express8Net;

/// <summary>What is computed once and then only read, by every decoder and thread.</summary>
internal static unsafe class Tables
{
    // ---- the LDPC code: see LdpcCode -------------------------------------------------------

    /// <summary>The bit at place t of check m: ChecksOf[t*CheckPad + m]. A missing 7th one is bit LdpcN, which is
    /// always 0.</summary>
    public static readonly Memory<int> CheckBit = new(CheckBits*CheckPad);
    /// <summary>All ones where there is such a bit, else 0.</summary>
    public static readonly Memory<int> CheckHas = new(CheckBits*CheckPad);
    /// <summary>The three checks of each bit, as places in tables like CheckBit.</summary>
    public static readonly Memory<int> BitEdge = new(BitChecks*BitPad);

    // ---- demodulation ----------------------------------------------------------------------

    /// <summary>The Costas tones at 200 samples per second, shifted by each frequency offset that is tried.</summary>
    public static readonly Memory<float> CostasR = new(FreqOffsets*CostasLen*DownSymbol), CostasI = new(FreqOffsets*CostasLen*DownSymbol);
    /// <summary>e^(-2 pi i a k/32), a = 0 ... 3 for each k = 0 ... 7</summary>
    public static readonly Memory<float> ToneTwiddleR = new(Tones*4), ToneTwiddleI = new(Tones*4);
    public static readonly Memory<float> Taper = new(TaperBins + 1);

    // ---- spectra ---------------------------------------------------------------------------

    public static readonly Memory<float> SpecTwiddleR = new(SpecBins + Lanes), SpecTwiddleI = new(SpecBins + Lanes);
    /// <summary>e^(-2 pi i k/192000) for k = 256 a + b, as the product of a coarse and a fine factor.</summary>
    public static readonly Memory<float> BandCoarseR = new(TwiddleCoarse), BandCoarseI = new(TwiddleCoarse),
        BandFineR = new(TwiddleFine), BandFineI = new(TwiddleFine);
    /// <summary>Window of the spectra for the noise baseline.</summary>
    public static readonly Memory<float> BaseWindow = new(SpecFft);

    static Tables()
    {
        LdpcGraph();
        for (int f = 0; f < FreqOffsets; f++)
        {
            for (int i = 0; i < CostasLen; i++)
            {
                for (int j = 0; j < DownSymbol; j++)
                {
                    double phase = TwoPi*(Costas[i]*j/(double)DownSymbol + (f - FreqOffsets/2)*(double)FreqStep*j*Down/SampleRate);
                    CostasR.At[(f*CostasLen + i)*DownSymbol + j] = (float)Math.Cos(phase);
                    CostasI.At[(f*CostasLen + i)*DownSymbol + j] = (float)Math.Sin(phase);
                }
            }
        }
        for (int k = 0; k < Tones; k++) for (int a = 0; a < 4; a++) Turn(ToneTwiddleR, ToneTwiddleI, 4*k + a, a*k, DownSymbol);
        for (int i = 0; i <= TaperBins; i++) Taper.At[i] = (float)(0.5*(1 + Math.Cos(Math.PI*i/TaperBins)));
        for (int k = 0; k < SpecTwiddleR.Length; k++) Turn(SpecTwiddleR, SpecTwiddleI, k, k, SpecFft);
        for (int k = 0; k < TwiddleCoarse; k++) Turn(BandCoarseR, BandCoarseI, k, (long)k*TwiddleFine, BandFft);
        for (int k = 0; k < TwiddleFine; k++) Turn(BandFineR, BandFineI, k, k, BandFft);
        double[] window = NuttallWindow(SpecFft);
        double sum = window.Sum();
        for (int i = 0; i < SpecFft; i++) BaseWindow.At[i] = (float)(window[i]/sum*SymbolSamples*2/WindowScale);
    }

    /// <summary>re[at] + i im[at] = e^(-2 pi i k/n)</summary>
    private static void Turn(Memory<float> re, Memory<float> im, int at, long k, int n)
    {
        re.At[at] = (float)Math.Cos(TwoPi*k/n);
        im.At[at] = (float)-Math.Sin(TwoPi*k/n);
    }

    private static void LdpcGraph()
    {
        CheckBit.Span.Fill(LdpcN);
        BitEdge.Span.Fill(CheckBits*CheckPad);                // the place that is always 0
        var count = new int[LdpcN];
        for (int m = 0; m < LdpcM; m++)
        {
            for (int t = 0; t < LdpcTables.Checks[m].Length; t++)
            {
                int bit = LdpcTables.Checks[m][t] - 1;
                CheckBit.At[t*CheckPad + m] = bit;
                CheckHas.At[t*CheckPad + m] = -1;
                BitEdge.At[count[bit]++*BitPad + bit] = t*CheckPad + m;
            }
        }
    }

    public static double[] NuttallWindow(int length)
    {
        var window = new double[length];
        for (int i = 0; i < length; i++) for (int k = 0; k < Nuttall.Length; k++) window[i] += Nuttall[k]*Math.Cos(k*TwoPi*i/length);
        return window;
    }
}

/// <summary>The error-correcting code: 77 message bits, a CRC of 14 bits and 83 parity bits.</summary>
internal static class LdpcCode
{
    private const int HexBits = 4;

    /// <summary>Row i of the generator matrix as columns: bit i of Column[j] is set if codeword bit j adds up
    /// information bit i.</summary>
    public static readonly UInt128[] Column = new UInt128[LdpcN];

    /// <summary>The CRC is linear: the check of a word is the XOR of these for its set bits. A valid word has the
    /// check 0.</summary>
    public static readonly ushort[] CrcOf = new ushort[LdpcK];

    static LdpcCode()
    {
        for (int k = 0; k < LdpcK; k++) Column[k] = UInt128.One << k;
        for (int m = 0; m < LdpcM; m++)
        {
            for (int k = 0; k < LdpcK; k++)
            {
                int digit = Convert.ToInt32(LdpcTables.Generator[m][k/HexBits].ToString(), 16);
                if ((digit >> (HexBits - 1 - k%HexBits) & 1) != 0) Column[LdpcK + m] |= UInt128.One << k;
            }
        }
        for (int k = 0; k < LdpcK; k++)
        {
            var one = new byte[MsgBits];
            if (k < MsgBits) one[k] = 1;
            CrcOf[k] = (ushort)(k < MsgBits ? Crc14(one) : 1 << (LdpcK - 1 - k));
        }
    }

    /// <summary>CRC-14 of the message followed by 5 zeros.</summary>
    private static int Crc14(ReadOnlySpan<byte> message)
    {
        int crc = 0;
        for (int i = 0; i < CrcInputBits; i++)
        {
            int top = crc >> (CrcBits - 1) & 1, bit = i < MsgBits ? message[i] : 0;
            crc = crc << 1 & (1 << CrcBits) - 1;
            if (top != bit) crc ^= CrcPolynomial;
        }
        return crc;
    }

    /// <summary>The 79 tones of 77 message bits.</summary>
    public static byte[] Tones(ReadOnlySpan<byte> message)
    {
        int crc = Crc14(message);
        UInt128 information = 0;
        for (int i = 0; i < LdpcK; i++)
        {
            int bit = i < MsgBits ? message[i] : crc >> (LdpcK - 1 - i) & 1;
            information |= (UInt128)bit << i;
        }
        var tones = new byte[Symbols];
        for (int a = 0; a < CostasArrays; a++) for (int i = 0; i < CostasLen; i++) tones[a*CostasStep + i] = (byte)Costas[i];
        for (int k = 0; k < DataSymbols; k++)
        {
            int value = 0;
            for (int i = SymbolBits*k; i < SymbolBits*(k + 1); i++) value = 2*value + (int)(UInt128.PopCount(information & Column[i]) & 1);
            tones[DataSymbol(k)] = (byte)GrayMap[value];
        }
        return tones;
    }

    /// <summary>Where data symbol k is among the 79 symbols.</summary>
    private static int DataSymbol(int k) => k + CostasLen*(k < DataSymbols/2 ? 1 : 2);
}
