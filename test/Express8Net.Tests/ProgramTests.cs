// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Diagnostics;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;

namespace Express8Net.Tests;

/// <summary>WAV files, pictures and the two programs: output, files and exit codes.</summary>
public sealed class ProgramTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("express8net-").FullName;
    private string At(string name) => Path.Combine(_folder, name);
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static (int Code, string Output) Run(string program, string[] args, string input = "")
    {
        var (code, bytes) = RunBinary(program, args, input);
        return (code, System.Text.Encoding.Latin1.GetString(bytes));
    }
    private static (int Code, byte[] Output) RunBinary(string program, string[] args, string input)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, $"express8net-{program}.dll"));
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using Process process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        var output = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(output);
        process.WaitForExit();
        return (process.ExitCode, output.ToArray());
    }

    [Fact]
    public void WavFiles()
    {
        byte[] file = WavFile.Create(12000, [0, 0.5f, -0.5f, 1, -1, 3, -3]);
        WavFile wav = WavFile.Parse(file);
        Assert.Equal(12000, wav.SampleRate);
        Assert.Equal<short>([0, 16383, -16383, 32767, -32767, 32767, -32767], wav.Samples);
        Assert.Throws<InvalidDataException>(() => WavFile.Parse(WavFile.Create(12000, [1], [1])));
        Assert.Throws<InvalidDataException>(() => WavFile.Parse(new byte[50]));
        for (int length = 0; length < file.Length; length++)
        {
            byte[] cut = file[..length];
            if (length < 36) Assert.Throws<InvalidDataException>(() => WavFile.Parse(cut));
            else WavFile.Parse(cut);
        }
    }

    [Fact]
    public void Picture()
    {
        var slot = new float[Ft8Decoder.SlotSamples];
        Ft8Encoder.Encode("CQ LY1H KO24", 1000).CopyTo(slot, 6000);
        var decoder = new Ft8Decoder();
        IReadOnlyList<Ft8Message> messages = decoder.Decode(slot);
        Spectrogram picture = Spectrogram.Draw(slot, messages, decoder.Sync)!;
        Assert.Equal(1280, picture.Width);
        Assert.Equal(1000, picture.Levels.MaxBy(level => level.Mean).Frequency, 25.0);
        Assert.Null(Spectrogram.Draw(new short[100]));
        Assert.NotNull(Spectrogram.Draw(slot, messages, decoder.Sync, new() { LowFrequency = 990, HighFrequency = 1010, RowPixels = 1, EvenOut = true }));
    }

    [Fact]
    public void EncodeThenDecode()
    {
        Assert.Equal(0, Run("encode", ["ft8", "-r", "12000", "-b", "1000", At("one.wav"), "CQ", "LY1H", "KO24"]).Code);
        var (code, output) = Run("decode", [At("one.wav"), "--threads", "2", "2", At("calls.txt"), "--png"]);
        Assert.Equal(output, Run("decode", ["--threads=1", At("one.wav"), "2"]).Output);
        Assert.Equal(0, code);
        string[] lines = output.ReplaceLineEndings("\n").Split('\n');
        Assert.Equal("filename, index, message, sync, SNR, dr, freq, nap, qual", lines[0]);
        Assert.Matches(@"one\.wav, 0, CQ LY1H KO24, [\d.]+, \d+, -0\.5, 1000\.0, 0, 1\.00$", lines[1]);
        Assert.Equal(("", 3), (lines[2], lines.Length));
        Assert.Matches(@"(?m)^22 \d+ LY1H$", File.ReadAllText(At("calls.txt")));
        byte[] png = File.ReadAllBytes(At("one.png"));
        int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        int data = png.AsSpan().IndexOf("IDAT"u8), size = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(data - 4));
        using var zip = new ZLibStream(new MemoryStream(png, data + 4, size), CompressionMode.Decompress);
        var pixels = new MemoryStream();
        zip.CopyTo(pixels);
        Assert.Equal((width + 1)*height, pixels.Length);
    }

    [Fact]
    public void JsonAndCountries()
    {
        string recording = Path.Combine(AppContext.BaseDirectory, "recordings", "240822_182015.wav");
        string[] Lines(params string[] options) => Run("decode", [recording, "2", "--extra-deep", .. options]).Output.ReplaceLineEndings("\n").Trim().Split('\n');
        string[] plain = Lines(), countries = Lines("--cty.dat"), json = Lines("--json"), full = Lines("--json", "--cty.dat");
        Assert.Matches(@", 8, <\.\.\.> OM8GT KN08, [\d.]+, -8\*, 1\.0, 481\.2, 0, [\d.]+$", plain[^1]);
        Assert.Equal(["country", "European Russia", "England", "European Russia", "Denmark", "European Russia", "European Russia", "Austria", "European Russia", "Slovak Republic"],
            countries.Select(line => line.Split(", ")[^1]));
        Assert.Equal(plain, countries.Select(line => line[..line.LastIndexOf(", ", StringComparison.Ordinal)]));
        for (int i = 0; i < json.Length; i++)
        {
            using JsonDocument one = JsonDocument.Parse(json[i]);
            JsonElement m = one.RootElement;
            string[] row = plain[i + 1].Split(", ");
            Assert.Equal((row[0], row[1], row[2], row[4]), (m.GetProperty("file").GetString(), m.GetProperty("index").GetRawText(), m.GetProperty("message").GetString(),
                m.GetProperty("snr").GetRawText() + (m.GetProperty("extra_deep").GetBoolean() ? "*" : "")));
        }
        Assert.Equal((9, 9), (json.Length, full.Length));
        Assert.EndsWith("""
            "extra_deep": false, "expected": false, "caller": {"callsign": "G0FHM", "country": "England", "prefix": "G", "continent": "EU", "cq_zone": 14, "itu_zone": 27, "latitude": 52.77, "longitude": -1.47, "utc_offset": 0, "wae_only": false}}
            """, full[1]);
        Assert.Equal(1, Run("decode", [recording, "--cty.dat=" + At("missing.dat")]).Code);
        File.WriteAllBytes(At("silent.wav"), WavFile.Create(12000, [new float[180000]]));
        Assert.Equal((0, ""), Run("decode", [At("silent.wav"), "2", "--json"]));
    }

    [Fact]
    public void ManyMessages()
    {
        const string Input = "CQ G0ABC IO91\r\n\nK1ABC W9XYZ -05\n";
        Assert.Equal(0, Run("encode", ["multift8", "-cr12000", "--baseband=1000", "--spacing", "100", At("many.wav"), "-"], Input).Code);
        string[] rows = Run("decode", [At("many.wav"), "2"]).Output.ReplaceLineEndings("\n").Trim().Split('\n')[1..];
        Assert.Equal(["CQ G0ABC IO91 1000.0", "K1ABC W9XYZ -05 1100.0"], rows.Select(row => row.Split(", ")).Select(row => $"{row[2]} {row[6]}").Order());
        byte[] wav = RunBinary("encode", ["multift8", "-", "-"], Input).Output;
        Assert.Equal((2, 48000), (BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22)), BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24))));
    }

    [Fact]
    public void ExitCodes()
    {
        File.WriteAllText(At("text.wav"), "no WAV file, but some text");
        File.WriteAllText(At("empty.txt"), "\n\n");
        File.WriteAllText(At("long.txt"), "CQ G0ABC IO91\n" + new string('X', 38));
        const string Cq = "CQ G0ABC IO91";
        (string Program, string[] Args, int Code)[] cases = [
            ("decode", [], 2), ("decode", ["--nonsense", "x.wav"], 2), ("decode", [At("text.wav"), "4"], 2), ("decode", [At("text.wav"), "1", "--extra-deep"], 2), ("decode", [At("text.wav")], 1),
            ("decode", [At("missing.wav")], 1),
            ("decode", [At("text.wav"), "--threads", "0"], 2), ("decode", [At("text.wav"), "--threads=x"], 2), ("decode", [At("text.wav"), "--threads"], 2),
            ("encode", [], 2), ("encode", ["nonsense"], 2), ("encode", ["--help"], 0),
            ("encode", ["ft8", "--help"], 0), ("encode", ["ft8", At("x.wav")], 1), ("encode", ["ft8", "-r", "8000", At("x.wav"), Cq], 1),
            ("encode", ["ft8", "-b", "high", At("x.wav"), Cq], 1), ("encode", ["ft8", At("text.wav"), Cq], 1),
            ("encode", ["ft8", "--spacing", "5", At("x.wav"), Cq], 1), ("encode", ["ft8", At("x.wav"), Cq, "-b"], 1),
            ("encode", ["ft8", At("x.wav"), "THIS TEXT IS TOO LONG"], 51), ("encode", ["multift8", At("x.wav"), At("long.txt")], 51),
            ("encode", ["ft8", Path.Combine(_folder, "missing", "x.wav"), Cq], 60), ("encode", ["multift8", At("x.wav"), At("missing.txt")], 70),
            ("encode", ["multift8", At("x.wav"), At("empty.txt")], 255)];
        foreach (var (program, args, code) in cases) Assert.True(code == Run(program, args).Code, $"{program} {string.Join(' ', args)}");
        Assert.False(File.Exists(At("x.wav")));
    }
}
