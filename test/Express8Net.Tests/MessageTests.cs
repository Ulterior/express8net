// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
namespace Express8Net.Tests;

public class MessageTests
{
    private static readonly string[] _messages = [
        "CQ K1ABC FN42", "K1ABC W9XYZ EN37", "W9XYZ K1ABC -11", "K1ABC W9XYZ R-09", "W9XYZ K1ABC RRR", "K1ABC W9XYZ 73",
        "K1ABC W9XYZ RR73", "K1ABC W9XYZ", "K1ABC W9XYZ -35", "K1ABC W9XYZ +49", "CQ DX K1ABC FN42", "CQ 145 K1ABC FN42",
        "CQ TEST K1ABC/R FN42", "W9XYZ K1ABC/R R FN42", "CQ G4ABC/P IO91", "PA9XYZ G4ABC/P RR73", "QRZ K1ABC FN42", "DE K1ABC FN42",
        "K1ABC RR73; W9XYZ <KH1/KH7Z> -08", "K1ABC W9XYZ 6A WI", "W9XYZ K1ABC R 2B EMA", "W9XYZ K1ABC 17B EMA", "W9XYZ K1ABC R 32F DX",
        "K1ABC W9XYZ 579 WI", "W9XYZ K1ABC R 589 MA", "KA1ABC G3AAA 529 0013", "TU; KA0DEF K1ABC R 569 MA",
        "TU; G3AAA K1ABC R 559 X27", "<PA9XYZ> <G4ABC/P> 590003 IO91NP", "<G4ABC/P> <PA9XYZ> R 570007 JO22DB", "CQ PJ4/K1ABC",
        "PJ4/K1ABC <W9XYZ>", "W9XYZ <PJ4/K1ABC> -11", "<W9XYZ> PJ4/K1ABC RRR", "PJ4/K1ABC <W9XYZ> 73", "<W9XYZ> YW18FIFA RR73",
        "<W9XYZ> KA1ABC/7", "K1ABC FN42 37", "PJ4/K1ABC 37", "K1ABC/VE3 37", "KA1ABC/VEX 37", "K1ABC/W12 30", "123456789ABCDEF012",
        "TNX BOB 73 GL", "A", "CQ FOO BAR"];

    [Fact]
    public void EveryFormOfMessage()
    {
        foreach (string message in _messages) Assert.Equal(79, Ft8Encoder.GetTones(message).Length);
    }

    [Theory]
    [InlineData("CQ LY1H KO24", 600, 0)]
    [InlineData("W9XYZ K1ABC R 2B EMA", 1300, 0.1)]
    [InlineData("PJ4/K1ABC <W9XYZ> 73", 2000, 0.2)]
    [InlineData("123456789ABCDEF012", 2700, 0.3)]
    public void ThroughTheAir(string message, double frequency, double delay)
    {
        var slot = new float[Ft8Decoder.SlotSamples];
        Ft8Encoder.Encode(message, frequency).CopyTo(slot, 6000 + (int)(delay*Ft8Decoder.SampleRate));
        Ft8Message found = new Ft8Decoder().Decode(slot, new() { Depth = DecodeDepth.Fast })[0];
        Assert.Equal(message, found.Text.Replace("<...>", "<W9XYZ>"));
        Assert.InRange(found.Frequency - frequency, -0.5, 0.5);
        Assert.InRange(found.TimeOffset - delay, -0.01, 0.01);
    }

    [Theory]
    [InlineData("")]
    [InlineData("HELLO WORLD THIS IS LY1H")]
    [InlineData("K1ABC W9XYZ -05 73")]
    [InlineData("FFFFFFFFFFFFFFFFFF")]
    [InlineData("CQ \u0104\u010c\u0118")]
    [InlineData("K1ABC W9XYZ 2Z EMA")]
    [InlineData("<")]
    [InlineData("< < >")]
    [InlineData("K1ABC W9XYZ +99999999999999999999")]
    public void CannotBeSent(string message) => Assert.Throws<Ft8MessageException>(() => Ft8Encoder.GetTones(message));

    [Fact]
    public void SpacesAndSmallLetters() => Assert.Equal(Ft8Encoder.GetTones("CQ G0ABC IO91"), Ft8Encoder.GetTones(" cq  g0abc io91 "));

    /// <summary>Any 77 bits can arrive. They must not make the decoder fail, and what it shows must be stable.</summary>
    [Fact]
    public void AnyBits()
    {
        var random = new Random(1);
        var calls = new Callsigns();
        var bits = new byte[77];
        for (int i = 0; i < 300000; i++)
        {
            for (int k = 0; k < bits.Length; k++) bits[k] = (byte)random.Next(2);
            if (i%2 == 0) for (int k = 74; k < 77; k++) bits[k] = 0;                 // more of the rare types
            string? text = MessageText.Unpack(bits, calls, learn: i%3 == 0, "LY1H", "K1ABC");
            Assert.True(text is null || text.Length <= 37, text);
        }
    }

    [Fact]
    public void NoCqWhereTheSenderShouldBe()
    {
        foreach (int token in new[] { 1003 + 14*27*27*27 + 18*27*27 + 9*27 + 22, 0, 2 })              // CQ_NRIV, DE and CQ as the 28 bits of the sender
        {
            byte[] bits = MessageText.Pack("K1ABC W9XYZ EN37", new());
            for (int i = 0; i < 28; i++) bits[29 + i] = (byte)(token >> (27 - i) & 1);
            Assert.Null(MessageText.Unpack(bits, new()));
        }
    }

    [Fact]
    public void CallsignTableSurvivesSaving()
    {
        Callsigns calls = new(), copy = new();
        foreach (string call in new[] { "K1ABC", "<PJ4/W9XYZ>", "LY1H", "<...>", "K1ABC" }) calls.Add(call);
        Assert.Equal(3, calls.Count);
        Assert.Equal(9, copy.Load(calls.ToString()));
        Assert.Equal(calls.ToString(), copy.ToString());
        Assert.Equal(1, copy.Load("nonsense\n22 5\n22 5 K1ABC\r\n10 99999 X1X\n"));
        Assert.Equal("<K1ABC>", copy.Find(5, 22));
    }
}
