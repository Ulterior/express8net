// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Buffers.Binary;

namespace Express8Net;

/// <summary>Reads and writes 16-bit WAV files.</summary>
/// <param name="SampleRate">Samples per second.</param>
/// <param name="Samples">The samples of the only channel.</param>
public sealed record WavFile(int SampleRate, short[] Samples)
{
    private const int RiffLength = 12, ChunkLength = 8, FormatLength = 16, HeaderLength = 44, Pcm = 1, Bits = 16, Bytes = 2;

    /// <summary>Reads a WAV file with one channel.</summary>
    /// <exception cref="InvalidDataException">It is something else.</exception>
    public static WavFile Read(string path) => Parse(File.ReadAllBytes(path));

    /// <summary>Reads the bytes of a WAV file with one channel.</summary>
    /// <exception cref="InvalidDataException">It is something else.</exception>
    public static WavFile Parse(ReadOnlySpan<byte> file)
    {
        if (file.Length < RiffLength || !file.StartsWith("RIFF"u8) || !file[8..].StartsWith("WAVE"u8)) throw new InvalidDataException("not a WAV file");
        int rate = 0, channels = 0, bits = 0;
        short[] samples = [];
        for (long at = RiffLength; at + ChunkLength <= file.Length;)
        {
            ReadOnlySpan<byte> chunk = file[(int)at..], body = chunk[ChunkLength..];
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            if (chunk.StartsWith("fmt "u8) && body.Length >= FormatLength)
            {
                channels = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(body[14..]);
            }
            else if (chunk.StartsWith("data"u8))
            {
                samples = new short[Math.Min(size, body.Length)/Bytes];
                for (int i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(body[(Bytes*i)..]);
                break;
            }
            at += ChunkLength + (long)size + size%2;
        }
        if (channels == 0) throw new InvalidDataException("no fmt chunk");
        if (channels != 1 || bits != Bits) throw new InvalidDataException("need mono 16-bit PCM");
        return new(rate, samples);
    }

    /// <summary>Makes the bytes of a WAV file. The channels are samples from -1 to 1; shorter ones are filled up with
    /// silence.</summary>
    public static byte[] Create(int sampleRate, params ReadOnlySpan<float[]> channels)
    {
        int count = 0;
        foreach (float[] channel in channels) count = Math.Max(count, channel.Length);
        int size = checked(count*channels.Length*Bytes);
        var file = new byte[HeaderLength + size];
        Span<byte> header = file;
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], HeaderLength - ChunkLength + size);
        "WAVEfmt "u8.CopyTo(header[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], FormatLength);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], Pcm);
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], (short)channels.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], sampleRate*channels.Length*Bytes);
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], (short)(channels.Length*Bytes));
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], Bits);
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], size);
        Span<byte> data = header[HeaderLength..];
        for (int c = 0; c < channels.Length; c++)
        {
            float[] channel = channels[c];
            for (int i = 0; i < channel.Length; i++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(data[((i*channels.Length + c)*Bytes)..], (short)(Math.Clamp(channel[i], -1, 1)*SampleMax));
            }
        }
        return file;
    }
}
