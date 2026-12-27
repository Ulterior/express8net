// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Globalization;

namespace Express8Net.Tests;

public class DecoderTests
{
    private static string At(params string[] path) => Path.Combine([AppContext.BaseDirectory, .. path]);
    private static short[] Recording(string name) => WavFile.Read(At("recordings", name + ".wav")).Samples;

    /// <summary>The 54 recordings against the output of express8c.</summary>
    [Theory]
    [InlineData("depth1", DecodeDepth.Fast)]
    [InlineData("depth2", DecodeDepth.Normal)]
    [InlineData("depth3", DecodeDepth.Deep)]
    [InlineData("depth2fix", DecodeDepth.Normal, false, true)]
    [InlineData("depth3fix", DecodeDepth.Deep, false, true)]
    [InlineData("depth2extra", DecodeDepth.Normal, true)]
    [InlineData("depth3extra", DecodeDepth.Deep, true)]
    public void SameAsTheCVersion(string file, DecodeDepth depth, bool extra = false, bool fix = false)
    {
        ILookup<string, string[]> expected = File.ReadLines(At("expected", file + ".txt")).Select(line => line.Split(", ")).ToLookup(row => row[0]);
        string[] files = Directory.GetFiles(At("recordings"), "*.wav");
        Assert.Equal(54, files.Length);
        foreach (string name in files.Select(path => Path.GetFileNameWithoutExtension(path)))
        {
            Ft8Message[] found = [.. new Ft8Decoder().Decode(Recording(name), new() { Depth = depth, ExtraDeep = extra, RefineFix = fix })];
            string[][] rows = [.. expected[name]];
            Assert.Equal(rows.Select(row => row[2]), found.Select(m => m.Text));
            for (int i = 0; i < rows.Length; i++)
            {
                double Value(int column) => double.Parse(rows[i][column], CultureInfo.InvariantCulture);
                Ft8Message m = found[i];
                Assert.Equal(rows[i][4], $"{m.Snr}{(m.ExtraDeep ? "*" : "")}");
                Assert.Equal(Value(7), m.AprioriType);
                Assert.InRange(m.Sync - Value(3), -0.0551, 0.0551);  // printed with one or two decimals, and rounded differently on the way
                Assert.InRange(m.TimeOffset - Value(5), -0.0501, 0.0501);
                Assert.InRange(m.Frequency - Value(6), -0.0501, 0.0501);
                Assert.InRange(m.Quality - Value(8), -0.00501, 0.00501);
            }
        }
    }

    [Fact]
    public void ThreadsDoNotChangeTheResult()
    {
        short[] samples = Recording("241002_075830");
        foreach (bool extra in new[] { false, true })
        {
            var options = new DecodeOptions { Depth = DecodeDepth.Deep, ExtraDeep = extra };
            IReadOnlyList<Ft8Message> one = new Ft8Decoder(1).Decode(samples, options);
            foreach (int threads in new[] { 2, 3, 8 }) Assert.Equal(one, new Ft8Decoder(threads).Decode(samples, options));
        }
    }

    [Fact]
    public void SeveralDecodersAtOnce()
    {
        short[] samples = Recording("240822_182015");
        IReadOnlyList<Ft8Message> expected = new Ft8Decoder().Decode(samples);
        Parallel.For(0, 12, _ => Assert.Equal(expected, new Ft8Decoder().Decode(samples)));
    }

    [Fact]
    public void SamplesFromMinusOneToOne()
    {
        short[] samples = Recording("240822_182015");
        float[] scaled = [.. samples.Select(v => v/32767f)];
        Assert.Equal(new Ft8Decoder().Decode(samples).Select(m => (m.Text, m.Snr)), new Ft8Decoder().Decode(scaled).Select(m => (m.Text, m.Snr)));
    }

    [Fact]
    public void RemembersCallsignsFromSlotToSlot()
    {
        var decoder = new Ft8Decoder();
        string Decode(string message, double frequency)
        {
            var slot = new float[Ft8Decoder.SlotSamples];
            Ft8Encoder.Encode(message, frequency).CopyTo(slot, 6000);
            return decoder.Decode(slot)[0].Text;
        }
        Assert.Equal("W9XYZ <...> -11", Decode("W9XYZ <PJ4/K1ABC> -11", 1000));
        Assert.Equal("CQ PJ4/K1ABC", Decode("CQ PJ4/K1ABC", 700));
        Assert.Equal("W9XYZ <PJ4/K1ABC> -11", Decode("W9XYZ <PJ4/K1ABC> -11", 1000));
    }

    [Fact]
    public void AprioriInformationFindsWeakerSignals()
    {
        var random = new Random(7);
        double Noise() => Math.Sqrt(-2*Math.Log(1 - random.NextDouble()))*Math.Cos(2*Math.PI*random.NextDouble());
        var options = new DecodeOptions { Apriori = true, MyCall = "LY1H", HisCall = "K1ABC", QsoState = QsoState.RogerReport };
        const double Level = 0.05, Snr = -22.5;
        double amplitude = Level*Math.Sqrt(2*Math.Pow(10, Snr/10)*2500/6000);
        int[] without = [0, 0], with = [0, 0];
        for (int i = 0; i < 24; i++)
        {
            float[] signal = Ft8Encoder.Encode("LY1H K1ABC RR73", 1490 + i);
            var samples = new float[Ft8Decoder.SlotSamples];
            for (int k = 0; k < samples.Length; k++) samples[k] = (float)(Level*Noise());
            for (int k = 0; k < signal.Length; k++) samples[6000 + k] += (float)(amplitude*signal[k]);
            for (int extra = 0; extra < 2; extra++)
            {
                without[extra] += new Ft8Decoder().Decode(samples, new() { ExtraDeep = extra > 0 }).Count;
                with[extra] += new Ft8Decoder().Decode(samples, options with { ExtraDeep = extra > 0 }).Count(m => m.Text == "LY1H K1ABC RR73");
            }
        }
        // The first stage fails without it. If the last one then skipped these signals, only half of them would be found.
        string counts = $"{with[0]}, {with[1]} with, {without[0]}, {without[1]} without";
        Assert.True(with[0] > without[0] + 2 && with[0] >= 15, counts);
        Assert.True(with[1] > without[1] + 2 && with[1] >= 18, counts);
    }

    [Fact]
    public void BothWaysToSendRr73()
    {
        byte[][] bits = [.. MessageText.Known("LY1H", "K1ABC", (int)QsoState.RogerReport).Where(a => a.Type == Constants.ApRr73).Select(a => a.Bits)];
        Assert.Equal(2, bits.Length);
        Assert.NotEqual(bits[0], bits[1]);
        Assert.All(bits, b => Assert.Equal("LY1H K1ABC RR73", MessageText.Unpack(b, new(), learn: false)));
    }

    [Fact]
    public void NoSignal()
    {
        short[][] recordings = [new short[180000], [], [.. Enumerable.Repeat((short)9, 500)], [.. Enumerable.Repeat(short.MaxValue, 200000)],
            [.. Enumerable.Range(0, 180000).Select(i => i%7919 == 0 ? short.MaxValue : (short)0)]];
        foreach (short[] samples in recordings)
        {
            foreach (DecodeDepth depth in Enum.GetValues<DecodeDepth>()) 
            {
                Assert.Empty(new Ft8Decoder().Decode(samples, new() { Depth = depth, RefineFix = true }));
                if (depth != DecodeDepth.Fast) Assert.Empty(new Ft8Decoder().Decode(samples, new() { Depth = depth, ExtraDeep = true }));
            }
        }
    }

    [Fact]
    public void BandLimits()
    {
        short[] samples = Recording("240822_182015");
        IReadOnlyList<Ft8Message> part = new Ft8Decoder().Decode(samples, new() { LowFrequency = 800, HighFrequency = 1100 });
        Assert.Contains(part, m => m.Text == "UA3LID RW3DW KO84");
        Assert.All(part, m => Assert.InRange(m.Frequency, 797, 1103));
        foreach (var (low, high) in new[] { (0, 100000), (100, 100), (4910, 4910), (-500, -400), (9000, 9050) })
        {
            new Ft8Decoder().Decode(samples, new() { LowFrequency = low, HighFrequency = high });
        }
    }

    [Fact]
    public void WrongOptions()
    {
        void Throws(DecodeOptions options) => Assert.Throws<ArgumentOutOfRangeException>(() => new Ft8Decoder().Decode(new short[10], options));
        Throws(new() { Depth = (DecodeDepth)4 });
        Throws(new() { Depth = DecodeDepth.Fast, ExtraDeep = true });
        Throws(new() { QsoState = (QsoState)6 });
        Throws(new() { LowFrequency = 2000, HighFrequency = 1000 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new Ft8Decoder(0));
    }
}
