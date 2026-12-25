// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
// Command-line decoder: a WAV file of 15 s in, one line per message out.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Express8Net;

const string Usage = "usage: express8net-decode <wav> [depth] [hashtable_file] [--png[=FILE]] [--refine-fix] [--threads N]";
var clock = Stopwatch.StartNew();

string? picture = null, threadsText = null;
bool refineFix = false;
var words = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    string arg = args[i];
    if (arg == "--refine-fix") refineFix = true;
    else if (arg == "--png") picture = "";
    else if (arg.StartsWith("--png=", StringComparison.Ordinal)) picture = arg["--png=".Length..];
    else if (arg == "--threads") threadsText = ++i < args.Length ? args[i] : "";
    else if (arg.StartsWith("--threads=", StringComparison.Ordinal)) threadsText = arg["--threads=".Length..];
    else if (arg is ['-', _, ..]) return Fail(ExitUsage, $"unknown option {arg}\n{Usage}");
    else words.Add(arg);
}
picture = Environment.GetEnvironmentVariable("FT8_SPECTROGRAM") ?? picture;
if (words.Count == 0) return Fail(ExitUsage, Usage);
string file = words[0], depthText = words.ElementAtOrDefault(1) ?? $"{DepthFast}";
string? callFile = words.ElementAtOrDefault(2);
if (depthText is not ("1" or "2" or "3")) return Fail(ExitUsage, $"depth must be 1, 2 or 3, not {depthText}\n{Usage}");
int? threads = Threads(threadsText ?? Environment.GetEnvironmentVariable(ThreadsVariable));
if (threadsText is not null && threads is null) return Fail(ExitUsage, $"--threads needs a whole number from 1 on\n{Usage}");

short[] samples;
try
{
    WavFile wav = WavFile.Read(file);
    if (wav.SampleRate != SampleRate) return Fail(ExitBadInput, $"expected {SampleRate} Hz, got {wav.SampleRate}");
    samples = wav.Samples.Length > SlotSamples ? wav.Samples[..SlotSamples] : wav.Samples;
}
catch (InvalidDataException error) { return Fail(ExitBadInput, error.Message); }
catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return Fail(ExitBadInput, $"cannot open {file}"); }

var decoder = new Ft8Decoder(threads);
if (File.Exists(callFile)) decoder.Callsigns.Load(File.ReadAllText(callFile, Encoding.Latin1));
Ft8Message[] messages = [.. decoder.Decode(samples, new() { Depth = (DecodeDepth)(depthText[0] - '0'), RefineFix = refineFix }).Take(MaxResults)];

var output = new StringBuilder("filename, index, message, sync, SNR, dr, freq, nap, qual\n");
for (int i = 0; i < messages.Length; i++)
{
    Ft8Message m = messages[i];
    output.Append(CultureInfo.InvariantCulture,
        $"{file}, {i}, {m.Text}, {Fixed(m.Sync, 1)}, {m.Snr}, {Fixed(m.TimeOffset, 1)}, {Fixed(m.Frequency, 1)}, {m.AprioriType}, {Fixed(m.Quality, 2)}\n");
}
Console.Out.Write(output);

if (callFile is not null)
{
    try { File.WriteAllText(callFile, decoder.Callsigns.ToString(), Encoding.Latin1); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"cannot write {callFile}, callsigns not saved"); }
}
if (picture is not null)
{
    if (picture == "") picture = (file.Length > 4 && file.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file) + ".png";
    try { WritePicture(picture); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"spectrogram: cannot write {picture}"); }
}
Console.Error.WriteLine($"elapsed {clock.Elapsed.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture)} s");
return ExitOk;

static int? Threads(string? text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int count) && count >= 1 ? count : null;

static int Fail(int code, string message)
{
    Console.Error.WriteLine(message);
    return code;
}

// The number with a fixed number of decimals. An exact half goes to the even digit, as in the C version.
static string Fixed(float x, int decimals)
{
    double scale = Math.Pow(10, decimals);                    // the product is exact: x has only 24 bits
    return (Math.Round(x*scale, MidpointRounding.ToEven)/scale).ToString($"F{decimals}", CultureInfo.InvariantCulture);
}

void WritePicture(string path)
{
    SpectrogramOptions options = PictureOptions();
    if (Spectrogram.Draw(samples, messages, decoder.Sync, options) is not { } drawn) return;
    if (Environment.GetEnvironmentVariable("FT8_SPEC_DEBUG") is { Length: > 0 } table)
    {
        File.WriteAllLines(table, drawn.Levels.Select((level, x) => string.Create(CultureInfo.InvariantCulture,
            $"{x} {level.Frequency:F2} {level.Noise:G4} {level.Mean:G4} {level.Maximum:G4}")));
    }
    File.WriteAllBytes(path, drawn.ToPng());
    Console.Error.WriteLine($"spectrogram: wrote {path} ({messages.Length} decode{(messages.Length == 1 ? "" : "s")} marked)");
}

// settings of the spectrogram from the environment
static SpectrogramOptions PictureOptions()
{
    static double? Number(string name) => Environment.GetEnvironmentVariable($"FT8_SPEC_{name}") is not { } text ? null
        : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0;
    static bool On(string name, bool standard) => Number(name) is { } value ? (int)value != 0 : standard;
    var standard = new SpectrogramOptions();
    bool marks = On("MARKS", true);
    return new()
    {
        LowFrequency = Number("FMIN") ?? standard.LowFrequency, HighFrequency = Number("FMAX") ?? standard.HighFrequency,
        Darkest = Number("MIN") ?? standard.Darkest, Brightest = Number("MAX") ?? standard.Brightest,
        RowPixels = (int)(Number("ROWPX") ?? standard.RowPixels), EvenOut = On("FLATTIME", standard.EvenOut),
        Boxes = marks && On("BOX", standard.Boxes), Labels = marks && On("LABELS", standard.Labels),
        Ruler = On("RULER", standard.Ruler), SyncCurve = On("SYNC", standard.SyncCurve),
        SyncMaximum = Number("SYNCMAX") ?? standard.SyncMaximum, SyncHeight = (int)(Number("SYNCH") ?? standard.SyncHeight)
    };
}
