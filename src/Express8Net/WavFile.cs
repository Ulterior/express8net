// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Buffers.Binary;

namespace Express8Net;

/// <summary>Reads and writes 16-bit WAV files.</summary>
/// <param name="SampleRate">Samples per second.</param>
/// <param name="Samples">The samples of the only channel.</param>
public sealed record WavFile(int SampleRate, short[] Samples)
{
    /// <summary>Reads a WAV file with one channel.</summary>
    /// <exception cref="InvalidDataException">It is something else.</exception>
    public static WavFile Read(string path) => Parse(File.ReadAllBytes(path));

    /// <summary>Reads the bytes of a WAV file with one channel.</summary>
    /// <exception cref="InvalidDataException">It is something else.</exception>
    public static WavFile Parse(ReadOnlySpan<byte> file)
    {
        if (file.Length < WavRiffLen || !file.StartsWith(WavRiff) || !file[WavChunkLen..].StartsWith(WavWave)) throw new InvalidDataException("not a WAV file");
        int rate = 0, channels = 0, bits = 0;
        short[] samples = [];
        for (long at = WavRiffLen; at + WavChunkLen <= file.Length;)
        {
            ReadOnlySpan<byte> chunk = file[(int)at..], body = chunk[WavChunkLen..];
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[WavTagLen..]);
            if (chunk.StartsWith(WavFmt) && body.Length >= WavFmtLen)
            {
                channels = BinaryPrimitives.ReadUInt16LittleEndian(body[WavFmtChannels..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(body[WavFmtRate..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(body[WavFmtBits..]);
            }
            else if (chunk.StartsWith(WavData))
            {
                samples = new short[Math.Min(size, body.Length)/SampleBytes];
                for (int i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(body[(SampleBytes*i)..]);
                break;
            }
            at += WavChunkLen + (long)size + size%2;
        }
        if (channels == 0) throw new InvalidDataException("no fmt chunk");
        if (channels != WavMono || bits != SampleBits) throw new InvalidDataException("need mono 16-bit PCM");
        return new(rate, samples);
    }

    /// <summary>Makes the bytes of a WAV file. The channels are samples from -1 to 1; shorter ones are filled up with
    /// silence.</summary>
    public static byte[] Create(int sampleRate, params ReadOnlySpan<float[]> channels)
    {
        int count = 0;
        foreach (float[] channel in channels) count = Math.Max(count, channel.Length);
        int size = checked(count*channels.Length*SampleBytes);
        var file = new byte[WavHeaderLen + size];
        Span<byte> data = file.AsSpan(WavHeaderLen), format = file.AsSpan(WavRiffLen + WavChunkLen);
        Chunk(file, WavRiff, WavHeaderLen - WavChunkLen + size);
        WavWave.CopyTo(file.AsSpan(WavChunkLen));
        Chunk(file.AsSpan(WavRiffLen), WavFmt, WavFmtLen);
        BinaryPrimitives.WriteInt16LittleEndian(format, WavPcm);
        BinaryPrimitives.WriteInt16LittleEndian(format[WavFmtChannels..], (short)channels.Length);
        BinaryPrimitives.WriteInt32LittleEndian(format[WavFmtRate..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(format[WavFmtByteRate..], sampleRate*channels.Length*SampleBytes);
        BinaryPrimitives.WriteInt16LittleEndian(format[WavFmtFrame..], (short)(channels.Length*SampleBytes));
        BinaryPrimitives.WriteInt16LittleEndian(format[WavFmtBits..], SampleBits);
        Chunk(format[WavFmtLen..], WavData, size);
        for (int c = 0; c < channels.Length; c++)
        {
            float[] channel = channels[c];
            for (int i = 0; i < channel.Length; i++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(data[((i*channels.Length + c)*SampleBytes)..], (short)(Math.Clamp(channel[i], -1, 1)*SampleMax));
            }
        }
        return file;
    }

    private static void Chunk(Span<byte> at, ReadOnlySpan<byte> tag, int size)
    {
        tag.CopyTo(at);
        BinaryPrimitives.WriteInt32LittleEndian(at[WavTagLen..], size);
    }
}
