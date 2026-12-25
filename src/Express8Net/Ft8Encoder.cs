// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
namespace Express8Net;

/// <summary>The message cannot be sent exactly as it is.</summary>
public sealed class Ft8MessageException : Exception
{
    internal Ft8MessageException(string message, string? sent) : base(
        $"cannot encode message\ninput message ({message.Length} chars): {message}\nwhat FT8 can encode ({sent?.Length ?? 0} chars): {sent}") => Sent = sent;

    /// <summary>What a receiver would show, or null.</summary>
    public string? Sent { get; }
}

/// <summary>From the text of a message to its audio.</summary>
public static class Ft8Encoder
{
    /// <summary>The 79 tones, 0 to 7, of a message.</summary>
    /// <exception cref="Ft8MessageException">FT8 cannot send the message exactly.</exception>
    public static byte[] GetTones(string message)
    {
        var calls = new Callsigns();
        string text = MessageText.Clean(message);
        byte[] bits = MessageText.Pack(text, calls);
        string? sent = MessageText.Unpack(bits, calls);
        if (text.Length is 0 or > MsgLen || sent != text) throw new Ft8MessageException(message, sent);
        return LdpcCode.Tones(bits);
    }

    /// <summary>The audio of a message: 12.64 s, samples from -1 to 1. Start it 0.5 s after the slot boundary.</summary>
    /// <param name="message">Its text.</param>
    /// <param name="frequency">Frequency of the lowest tone in Hz.</param>
    /// <param name="sampleRate">Samples per second.</param>
    /// <exception cref="Ft8MessageException">FT8 cannot send the message exactly.</exception>
    public static float[] Encode(string message, double frequency = BasebandFt8, int sampleRate = SampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, (int)(2*Constants.Tones*Baud));
        byte[] tones = GetTones(message);
        int n = (int)(sampleRate/Baud);                       // samples per symbol
        var pulse = new double[PulseSymbols*n];
        for (int i = 0; i < pulse.Length; i++) pulse[i] = TwoPi/n*Gfsk.Pulse((i + 1)/(double)n - PulseSymbols/2.0);
        var audio = new float[Symbols*n];
        double carrier = TwoPi*frequency/sampleRate, phase = 0;
        for (int s = 0, i = 0; s < Symbols; s++)
        {
            int left = tones[Math.Max(s - 1, 0)], tone = tones[s], right = tones[Math.Min(s + 1, Symbols - 1)];
            for (int u = 0; u < n; u++, i++)
            {
                audio[i] = (float)Math.Sin(phase);
                phase = (phase + carrier + right*pulse[u] + tone*pulse[n + u] + left*pulse[2*n + u])%TwoPi;
            }
        }
        int ramp = (int)Math.Round(n/(double)RampFraction, MidpointRounding.AwayFromZero);
        for (int i = 0; i < ramp; i++)
        {
            double c = Math.Cos(TwoPi*i/(2*ramp));
            audio[i] *= (float)((1 - c)/2);
            audio[audio.Length - ramp + i] *= (float)((1 + c)/2);
        }
        return audio;
    }
}
