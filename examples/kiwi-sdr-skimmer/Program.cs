// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
// Decodes FT8 live from a KiwiSDR receiver on the internet and prints the messages. The receiver is served on the main thread,
// see KiwiSource; a second thread decodes the slots, and a third one waits for Enter. With --extra-deep the decoding also uses a memory of the
// last slots, for messages that are expected.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Express8Net;
using KiwiSdrSkimmer;

string Usage() => string.Create(CultureInfo.InvariantCulture, $"""
    usage: kiwi-sdr-skimmer <band or frequency in kHz> [address] [options]

    Decodes FT8 live from a KiwiSDR receiver on the internet. Enter changes to another
    receiver of the list, Ctrl+C stops.
    Without an address it takes receivers from {ListFile}, in random order.
    It also goes on to those when the given receiver fails, or when a receiver brings no
    message in {QuietSlots} slots.

    example: kiwi-sdr-skimmer {BandExample}

      bands: {BandList(Bands[..(Bands.Length/2)])},
             {BandList(Bands[(Bands.Length/2)..])}

      {OptDepth} N        1, 2 or 3 ({DepthDeep})
      {OptExtraDeep}     search longer for weak signals; what only this finds has a {ExtraDeepMark} after the SNR.
                         Also look for messages that are expected from the last slots; those have a {ExpectedMark}
      {OptJson}           print each message as a JSON object
      {OptCty}[=FILE] add the country of the caller; with {OptJson} also its zones and position
      {OptList} FILE      another list of receivers, one address per line
      {OptUser} NAME      name in the receiver's list of users ({UserDefault})
      {OptPassword} PW    password for the given address
      {OptCentre} HZ, {OptWidth} HZ  centre and width of the passband ({CentreDefault}, {WidthDefault})
      {OptSave} FOLDER    also save every slot as a WAV file
      {OptOutput} FILE    also write everything to this file: messages with details, receivers, errors
    """);
static string BandList((string Name, double Khz)[] bands) => string.Join(", ", bands.Select(band => string.Create(CultureInfo.InvariantCulture, $"{band.Name} {band.Khz}")));

// ---- the command line --------------------------------------------------------------------------

if (args.Length == 0)
{
    Console.WriteLine(Usage());
    return ExitUsage;
}
double freq = 0;
int depth = DepthDeep, centre = CentreDefault, width = WidthDefault;
bool extraDeep = false, json = false;
string address = "", user = UserDefault, password = "";
string? listFile = null, countryFile = null, folder = null, logFile = null;
for (int i = 0; i < args.Length; i++)
{
    string arg = args[i];
    string? value = i + 1 < args.Length ? args[i + 1] : null;
    bool isNumber = double.TryParse(arg, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double number);
    if (Bands.FirstOrDefault(band => band.Name.Equals(arg, StringComparison.OrdinalIgnoreCase)) is { Khz: > 0 } named) (isNumber, number) = (true, named.Khz);
    bool Whole(out int result) => int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result) && ++i > 0;
    bool Text(out string result) => (result = value ?? "") != "" && ++i > 0;
    if (arg is OptHelpLong or OptHelpShort)
    {
        Console.WriteLine(Usage());
        return ExitOk;
    }
    if (arg == OptExtraDeep) extraDeep = true;
    else if (arg == OptJson) json = true;
    else if (arg == OptCty) countryFile = CtyBeside();
    else if (arg.StartsWith(OptCtyFile, StringComparison.Ordinal)) countryFile = arg[OptCtyFile.Length..];
    else if (arg == OptDepth && Whole(out int n)) depth = n;
    else if (arg == OptCentre && Whole(out n)) centre = n;
    else if (arg == OptWidth && Whole(out n)) width = n;
    else if (arg == OptList && Text(out string text)) listFile = text;
    else if (arg == OptUser && Text(out text)) user = text;
    else if (arg == OptPassword && Text(out text)) password = text;
    else if (arg == OptSave && Text(out text)) folder = text;
    else if (arg == OptOutput && Text(out text)) logFile = text;
    else if (isNumber && freq == 0) freq = number;
    else if (!isNumber && freq != 0 && address == "" && arg != "" && !arg.StartsWith(OptShort, StringComparison.Ordinal)) address = arg;
    else if (freq == 0 && !arg.StartsWith(OptShort, StringComparison.Ordinal)) return Fail(ExitUsage, $"the band or frequency has to come first, not \"{arg}\"");
    else return Fail(ExitUsage, $"cannot use \"{arg}\"");
}
if (freq == 0) return Fail(ExitUsage, "the band or frequency is missing");
if (depth is < DepthFast or > DepthDeep) return Fail(ExitUsage, "the depth is 1, 2 or 3");
if (extraDeep && depth == DepthFast) return Fail(ExitUsage, $"{OptExtraDeep} needs depth 2 or 3");
if (freq is < FreqMin or > FreqMax) return Fail(ExitUsage, $"the frequency is in kHz, {FreqMin} to {FreqMax}, for example {FreqExample}");
if (width < WidthMin || centre - width/2 < 0 || centre + width/2 > PassbandMax) return Fail(ExitUsage, $"the passband must be at least {WidthMin} Hz wide and within 0 to {PassbandMax} Hz");
if (logFile is not null)
{
    try { Log.Open(logFile); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
        Console.Error.WriteLine($"cannot write {logFile}");
        return ExitBadInput;
    }
}
Receiver? given = address == "" ? null : Receiver.Parse(address);
if (address != "" && given is null) return Fail(ExitUsage, $"\"{address}\" is not an address");

Receiver[] receivers = [];
Countries? countries = null;
string reading = listFile ?? Path.Combine(AppContext.BaseDirectory, ListFile);
try
{
    if (listFile is not null || File.Exists(reading)) receivers = ReadList(reading);
    if (countryFile is not null) countries = new(File.ReadAllText(reading = countryFile, Encoding.Latin1));
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
{
    Log.Say($"cannot read {reading}");
    return ExitBadInput;
}
if (given is null && receivers.Length == 0) return Fail(ExitUsage, $"no address, and no list of receivers ({ListFile})");

Log.Note(LogKind.Start, string.Create(CultureInfo.InvariantCulture, $"kiwi-sdr-skimmer {typeof(Slot).Assembly.GetName().Version?.ToString(VersionParts)} for {RuntimeInformation.RuntimeIdentifier}, ")
    + string.Create(CultureInfo.InvariantCulture, $"{freq:F3} kHz, passband {centre - width/2} to {centre + width/2} Hz, depth {depth}{(extraDeep ? " " + OptExtraDeep : "")}, ")
    + $"{Math.Min(DefaultThreads, Environment.ProcessorCount)} threads, {(given is null ? "no address" : $"address {given.Label}")}, {receivers.Length} receivers in the list"
    + (folder is null ? "" : $", slots saved in {folder}"));
Log.Note(LogKind.Start, $"msg: SNR in dB ({ExtraDeepMark} only extra deep found it, {ExpectedMark} only because it was expected), time offset in s, Hz, sync, quality, message | country");

// ---- receive and decode ------------------------------------------------------------------------

using var slots = new BlockingCollection<Slot>(SlotsWaiting);
var delays = new ConcurrentQueue<(string Receiver, double Delay)>();         // what the decoder found out about the delay
var quiet = new ConcurrentQueue<string>();                    // receivers that brought no message for a while
bool interrupted = false, next = false;
Console.CancelKeyPress += (_, press) =>
{
    press.Cancel = !Volatile.Read(ref interrupted);           // a second Ctrl+C ends it at once
    Volatile.Write(ref interrupted, true);
};
using PosixSignalRegistration ended = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal =>
{
    signal.Cancel = true;
    Volatile.Write(ref interrupted, true);
});
Log.Say("Enter: another receiver, Ctrl+C: stop");
var source = new KiwiSource(new(given, freq, centre, width, user, password), receivers, slot =>
{
    if (slots.TryAdd(slot)) return;
    Log.Say($"decoding takes too long, a slot is left out; try a lower {OptDepth}");
    Log.Write(slot.Start, (LogKind.Skip, string.Create(CultureInfo.InvariantCulture, $"receiver={slot.Receiver} received={slot.Coverage:F2}, no time to decode it")));
});
var decoding = new Thread(DecodeAll);
decoding.Start();
new Thread(WaitForEnter) { IsBackground = true }.Start();

source.Start();
bool working = true;
while (!Volatile.Read(ref interrupted) && (working = source.Step()))
{
    while (delays.TryDequeue(out var late)) source.SetDelay(late.Receiver, late.Delay);
    while (quiet.TryDequeue(out string? receiver)) source.Leave(receiver);
    if (!Interlocked.Exchange(ref next, false)) continue;
    Log.Note(LogKind.Note, "Enter was pressed");
    source.Next();
}
source.Stop();
slots.CompleteAdding();
decoding.Join();
Log.Note(LogKind.Note, working ? "stopped" : "no receiver left, stopped");
Log.Close();
return working ? ExitOk : ExitBadInput;

// Waits for Enter without the Console class, which would change the settings of the terminal.
void WaitForEnter()
{
    using Stream keyboard = Console.OpenStandardInput();
    for (int c; (c = keyboard.ReadByte()) >= 0;) if (c == '\n') Volatile.Write(ref next, true);
}

void DecodeAll()
{
    var decoder = new Ft8Decoder();
    var finder = new DelayFinder();
    var quietFinder = new QuietFinder();
    var options = new DecodeOptions { Depth = (DecodeDepth)depth, ExtraDeep = extraDeep, Memory = extraDeep ? new() : null };
    Slot? before = null;                                      // the memory is for one receiver, and for times that stay the same
    foreach (Slot slot in slots.GetConsumingEnumerable())
    {
        if (folder is not null) Save(slot);
        if (before?.Receiver != slot.Receiver || Math.Abs(before.Delay - slot.Delay) > DelayStep/2) options.Memory?.Clear();
        before = slot;
        long begin = Stopwatch.GetTimestamp();
        IReadOnlyList<Ft8Message> messages = decoder.Decode(slot.Samples, options with { Slot = (long)Math.Round((slot.Start - DateTime.UnixEpoch).TotalSeconds/SlotSeconds) });
        TimeSpan took = Stopwatch.GetElapsedTime(begin);
        string part = slot.Coverage < CoverFull ? $"  ({100*slot.Coverage:F0}% of the slot received)" : "";
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"---- {slot.Start:HH:mm:ss} UTC  {slot.Receiver}  {slot.Level:F0} dBm{part}"));
        Console.Write(string.Concat(messages.Select(m => (json ? JsonLine(slot, m) : Row(slot, m)) + "\n")));
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{messages.Count} message{(messages.Count == 1 ? "" : "s")}, decoded in {took.TotalSeconds:F2} s"));
        Log.Write(slot.Start, LogLines(slot, messages, took.TotalSeconds));
        if (quietFinder.Add(slot.Receiver, messages.Count)) quiet.Enqueue(slot.Receiver);
        if (finder.Add(slot.Receiver, slot.Delay, [.. messages.Where(m => !m.Expected).Select(m => (double)m.TimeOffset)], messages.Count(m => m.Expected)) is not { } delay) continue;
        if (messages.Count > 0 && Math.Abs(delay - slot.Delay) > SlipS)
            Log.Say(string.Create(CultureInfo.InvariantCulture, $"the audio arrives {Math.Abs(delay):F1} s {(delay > 0 ? "late" : "early")}, corrected from now on"));
        delays.Enqueue((slot.Receiver, delay));
    }
}

string? CountryOf(Ft8Message m) => countries is null || Countries.SenderOf(m.Text) is not { } sender ? null : countries.Find(sender)?.Name;

// After the SNR: how was this message found?
static string MarkOf(Ft8Message m) => m.Expected ? ExpectedMark : m.ExtraDeep ? ExtraDeepMark : " ";

// The slot and its messages, for the file of --output
(LogKind, string)[] LogLines(Slot slot, IReadOnlyList<Ft8Message> messages, double seconds)
{
    double rms = Math.Sqrt(slot.Samples.Sum(v => (double)v*v)/(slot.Coverage*SlotSamples)), ready = (DateTime.UtcNow - slot.Start).TotalSeconds - SlotSeconds;
    int peak = slot.Samples.Max(v => Math.Abs((int)v));
    string Line(Ft8Message m) => string.Create(CultureInfo.InvariantCulture, $"{m.Snr,4}{MarkOf(m)} ")
        + $"{MessageJson.Fixed(m.TimeOffset, 1),5} {MessageJson.Fixed(m.Frequency, 1),6} {MessageJson.Fixed(m.Sync, 1),5} {MessageJson.Fixed(m.Quality, 2),5}  {m.Text}{(CountryOf(m) is { } name ? " | " + name : "")}";
    return [(LogKind.Slot, string.Create(CultureInfo.InvariantCulture, $"receiver={slot.Receiver} level={slot.Level:F0} received={slot.Coverage:F2} delay={slot.Delay:F2} ")
        + string.Create(CultureInfo.InvariantCulture, $"rms={rms:F0} peak={peak} messages={messages.Count} decode_s={seconds:F2} ready_s={ready:F1}")),
        .. messages.Select(m => (LogKind.Msg, Line(m)))];
}

// As in WSJT-X: time, SNR, time offset, frequency and message; then the country
string Row(Slot slot, Ft8Message m)
{
    string text = CountryOf(m) is not { } country ? m.Text : $"{m.Text.PadRight(MessageWidth)}  {country}";
    return string.Create(CultureInfo.InvariantCulture, $"{slot.Start.ToString(TimeForm, CultureInfo.InvariantCulture)} {m.Snr,4}{MarkOf(m)}")
        + $"{MessageJson.Fixed(m.TimeOffset, 1),5} {MessageJson.Fixed(m.Frequency, 0),5} ~  {text}";
}

string JsonLine(Slot slot, Ft8Message m) => string.Create(CultureInfo.InvariantCulture,
    $"{{\"time\": \"{slot.Start.ToString(JsonTimeForm, CultureInfo.InvariantCulture)}\", \"receiver\": \"{slot.Receiver}\", \"level_dbm\": {slot.Level:F0}, \"received\": {slot.Coverage:F2}, ")
    + string.Create(CultureInfo.InvariantCulture, $"\"dial_khz\": {freq:F3}, \"rf_khz\": {freq + m.Frequency/HzPerKhz:F3}, ") + MessageJson.Create(m, countries: countries)[1..];

void Save(Slot slot)
{
    byte[] file = WavFile.Create(SampleRate, new float[SlotSamples]);
    MemoryMarshal.AsBytes<short>(slot.Samples).CopyTo(file.AsSpan(WavHeaderLen));
    string path = Path.Combine(folder!, slot.Start.ToString(SaveName, CultureInfo.InvariantCulture) + ExtWav);
    try { File.WriteAllBytes(path, file); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Log.Say($"cannot write {path}"); }
}

static Receiver[] ReadList(string file)
{
    string[] lines = [.. File.ReadLines(file).Select(line => line.Trim()).Where(line => line != "" && line[0] != '#')];
    Receiver[] found = [.. lines.Select(Receiver.Parse).OfType<Receiver>()];
    int skipped = lines.Length - found.Length;
    if (skipped > 0) Log.Say($"{file}: {skipped} line{(skipped == 1 ? "" : "s")} skipped, not an address");
    return found;
}

// The country list is next to the program, or in the main folder of the package.
static string CtyBeside()
{
    string beside = Path.Combine(AppContext.BaseDirectory, CtyFile);
    return File.Exists(beside) ? beside : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, CtySource));
}

int Fail(int code, string why)
{
    Log.Say($"{why}\n\n{Usage()}");
    return code;
}
