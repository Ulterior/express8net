// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
// Command-line decoder: a WAV file of 15 s in, one line per message out.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Express8Net;

const string Usage = "usage: express8net-decode <wav> [depth] [hashtable_file] [--png[=FILE]] [--extra-deep] [--json] [--cty.dat[=FILE]] [--threads N]";
var clock = Stopwatch.StartNew();

string? picture = null, threadsText = null, countryFile = null;
bool extraDeep = false, refineFix = false, json = false;
var words = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    string arg = args[i];
    if (arg == OptExtraDeep) extraDeep = true;
    else if (arg == OptRefineFix) refineFix = true;
    else if (arg == OptJson) json = true;
    else if (arg == OptCty) countryFile = Path.Combine(AppContext.BaseDirectory, CtyFile);
    else if (arg.StartsWith(OptCtyFile, StringComparison.Ordinal)) countryFile = arg[OptCtyFile.Length..];
    else if (arg == OptPng) picture = "";
    else if (arg.StartsWith(OptPngFile, StringComparison.Ordinal)) picture = arg[OptPngFile.Length..];
    else if (arg == OptThreads) threadsText = ++i < args.Length ? args[i] : "";
    else if (arg.StartsWith(OptThreadsValue, StringComparison.Ordinal)) threadsText = arg[OptThreadsValue.Length..];
    else if (arg.StartsWith(OptShort, StringComparison.Ordinal) && arg != StdStream) return Fail(ExitUsage, $"unknown option {arg}\n{Usage}");
    else words.Add(arg);
}
picture = Environment.GetEnvironmentVariable(EnvSpectrogram) ?? picture;
if (words.Count == 0) return Fail(ExitUsage, Usage);
string file = words[0], depthText = words.ElementAtOrDefault(1) ?? $"{(extraDeep ? DepthNormal : DepthFast)}";
string? callFile = words.ElementAtOrDefault(2);
if (depthText is not ("1" or "2" or "3")) return Fail(ExitUsage, $"depth must be 1, 2 or 3, not {depthText}\n{Usage}");
if (extraDeep && depthText == $"{DepthFast}") return Fail(ExitUsage, $"{OptExtraDeep} needs depth 2 or 3\n{Usage}");
int? threads = Threads(threadsText ?? Environment.GetEnvironmentVariable(EnvThreads));
if (threadsText is not null && threads is null) return Fail(ExitUsage, $"{OptThreads} needs a whole number from 1 on\n{Usage}");

Countries? countries = null;
try { if (countryFile is not null) countries = new(File.ReadAllText(countryFile, Encoding.Latin1)); }
catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { return Fail(ExitBadInput, $"cannot read {countryFile}"); }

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
Ft8Message[] messages = [.. decoder.Decode(samples, new() { Depth = (DecodeDepth)(depthText[0] - '0'), ExtraDeep = extraDeep, RefineFix = refineFix }).Take(MaxResults)];

var output = new StringBuilder(json ? "" : CsvHeader + (countries is null ? "" : CsvCountry) + "\n");
for (int i = 0; i < messages.Length; i++)
{
    Ft8Message m = messages[i];
    if (json)
    {
        output.Append(MessageJson.Create(m, file, i, countries)).Append('\n');
        continue;
    }
    output.Append(CultureInfo.InvariantCulture, $"{file}, {i}, {m.Text}, {MessageJson.Fixed(m.Sync, 1)}, {m.Snr}{(m.ExtraDeep ? ExtraDeepMark : "")}, ");
    output.Append(CultureInfo.InvariantCulture,
        $"{MessageJson.Fixed(m.TimeOffset, 1)}, {MessageJson.Fixed(m.Frequency, 1)}, {m.AprioriType}, {MessageJson.Fixed(m.Quality, 2)}");
    if (countries is not null) output.Append($", {(Countries.SenderOf(m.Text) is { } sender ? countries.Find(sender)?.Name : null)}");
    output.Append('\n');
}
Console.Out.Write(output);

if (callFile is not null)
{
    try { File.WriteAllText(callFile, decoder.Callsigns.ToString(), Encoding.Latin1); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"cannot write {callFile}, callsigns not saved"); }
}
if (picture is not null)
{
    if (picture == "") picture = (file.Length > ExtWav.Length && file.EndsWith(ExtWav, StringComparison.OrdinalIgnoreCase) ? file[..^ExtWav.Length] : file) + ExtPng;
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

void WritePicture(string path)
{
    SpectrogramOptions options = PictureOptions();
    if (Spectrogram.Draw(samples, messages, decoder.Sync, options) is not { } drawn) return;
    if (Environment.GetEnvironmentVariable(EnvSpecDebug) is { Length: > 0 } table)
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
    static double? Number(string name) => Environment.GetEnvironmentVariable(name) is not { } text ? null
        : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0;
    static bool On(string name, bool standard) => Number(name) is { } value ? (int)value != 0 : standard;
    var standard = new SpectrogramOptions();
    bool marks = On(EnvSpecMarks, true);
    return new()
    {
        LowFrequency = Number(EnvSpecFmin) ?? standard.LowFrequency, HighFrequency = Number(EnvSpecFmax) ?? standard.HighFrequency,
        Darkest = Number(EnvSpecMin) ?? standard.Darkest, Brightest = Number(EnvSpecMax) ?? standard.Brightest,
        RowPixels = (int)(Number(EnvSpecRowpx) ?? standard.RowPixels), EvenOut = On(EnvSpecFlattime, standard.EvenOut),
        Boxes = marks && On(EnvSpecBox, standard.Boxes), Labels = marks && On(EnvSpecLabels, standard.Labels),
        Ruler = On(EnvSpecRuler, standard.Ruler), SyncCurve = On(EnvSpecSync, standard.SyncCurve),
        SyncMaximum = Number(EnvSpecSyncmax) ?? standard.SyncMaximum, SyncHeight = (int)(Number(EnvSpecSynch) ?? standard.SyncHeight)
    };
}
