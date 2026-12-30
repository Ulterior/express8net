// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
namespace Express8Net.Tests;

/// <summary>Messages that are expected from the slots before are found, and only if they are there.</summary>
public class MemoryTests
{
    private const double Level = 0.05;                        // of the noise
    private const double Strong = -5, Weak = -25.5;           // dB; weak: far too weak for the decoder
    private readonly Random _random = new(11);

    /// <summary>A slot of noise with these signals.</summary>
    private float[] Slot(params (string Text, float Frequency, double Snr)[] signals)
    {
        double Normal() => Math.Sqrt(-2*Math.Log(1 - _random.NextDouble()))*Math.Cos(2*Math.PI*_random.NextDouble());
        float[] slot = [.. Enumerable.Range(0, Ft8Decoder.SlotSamples).Select(_ => (float)(Level*Normal()))];
        foreach (var (text, frequency, snr) in signals)
        {
            double amplitude = Level*Math.Sqrt(2*Math.Pow(10, snr/10)*2500/6000);
            float[] signal = Ft8Encoder.Encode(text, frequency, Ft8Decoder.SampleRate);
            for (int i = 0; i < signal.Length; i++) slot[6000 + i] += (float)(amplitude*signal[i]);
        }
        return slot;
    }

    /// <summary>Decodes slots that follow each other. Returns the texts of each, those that were expected with a +.</summary>
    private static string[] Decode(params float[][] slots)
    {
        var decoder = new Ft8Decoder();
        var memory = new Ft8Memory();
        return [.. slots.Select((samples, i) => string.Join(", ", decoder.Decode(samples, new() { Memory = memory, Slot = 100 + i }).Select(m => m.Text + (m.Expected ? " +" : ""))))];
    }

    [Fact]
    public void AStationThatHasFadedIsFoundUntilItIsGone() =>
        Assert.Equal(["CQ LY1H KO24", "", "CQ LY1H KO24 +", "", ""], Decode(Slot(("CQ LY1H KO24", 1000, Strong)), Slot(), Slot(("CQ LY1H KO24", 1001, Weak)), Slot(), Slot()));

    [Fact]
    public void TheNextStepsOfAContact() =>                   // also with another report, and on the frequency of the partner
        Assert.Equal(["CQ LY1H KO24", "LY1H K1ABC FN42", "K1ABC LY1H -13 +", "LY1H K1ABC R-07 +", "K1ABC LY1H RR73 +", "LY1H K1ABC R-09 +"],
            Decode(Slot(("CQ LY1H KO24", 1000, Strong)), Slot(("LY1H K1ABC FN42", 1500, Strong)), Slot(("K1ABC LY1H -13", 1000, Weak)),
                Slot(("LY1H K1ABC R-07", 1500, Weak)), Slot(("K1ABC LY1H RR73", 1500, Weak)), Slot(("LY1H K1ABC R-09", 1500, Weak))));

    [Fact]
    public void AnotherTextOfTheSameStationIsNotTakenForTheExpectedOne() =>
        Assert.Equal(["CQ LY1H KO24", "", ""], Decode(Slot(("CQ LY1H KO24", 1000, Strong)), Slot(), Slot(("K9XYZ LY1H -03", 1000, Weak))));

    [Fact]
    public void ItCanBeClearedAndNeedsTheSlot()
    {
        var decoder = new Ft8Decoder();
        var memory = new Ft8Memory();
        float[] strong = Slot(("CQ LY1H KO24", 1000, Strong)), weak = Slot(("CQ LY1H KO24", 1000, Weak));
        Assert.False(Assert.Single(decoder.Decode(strong, new() { Memory = memory, Slot = 7 })).Expected);
        Assert.Empty(decoder.Decode(weak));                   // it does not know the memory
        memory.Clear();
        Assert.Empty(decoder.Decode(weak, new() { Memory = memory, Slot = 9 }));
        Assert.Throws<ArgumentException>(() => decoder.Decode(strong, new() { Memory = memory }));
    }

    [Fact]
    public void ThreadsDoNotChangeTheResult()
    {
        float[][] slots = [Slot(("CQ LY1H KO24", 1000, Strong), ("CQ K1ABC FN42", 1500, Strong), ("CQ G4ABC IO91", 2000, Strong)), Slot(),
            Slot(("CQ LY1H KO24", 1000, Weak), ("CQ K1ABC FN42", 1500, Weak))];
        Ft8Decoder one = new(1), many = new(4);
        Ft8Memory a = new(), b = new();
        for (int i = 0; i < slots.Length; i++) Assert.Equal(one.Decode(slots[i], new() { Memory = a, Slot = i }), many.Decode(slots[i], new() { Memory = b, Slot = i }));
    }

    [Fact]
    public void AnySlotNumberAndNoSignal()
    {
        foreach (float[] samples in new[] { [], new float[180000] })
        {
            var memory = new Ft8Memory();
            var decoder = new Ft8Decoder();
            decoder.Decode(Slot(("CQ LY1H KO24", 1000, Strong)), new() { Memory = memory, Slot = -2 });
            Assert.Empty(decoder.Decode(samples, new() { Memory = memory, Slot = 0 }));
        }
    }
}
