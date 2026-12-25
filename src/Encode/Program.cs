// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
// Command-line encoder: one message, or many from a file, as a WAV file. An existing file is never overwritten.
using System.Globalization;
using System.Text;
using Express8Net;

try
{
    Run(args);
    return ExitOk;
}
catch (Stop stop)
{
    Console.Error.WriteLine(stop.Message);
    return stop.Code;
}
catch (Ft8MessageException error)
{
    Console.Error.WriteLine(error.Message);
    return ExitNotPossible;
}

static void Run(string[] args)
{
    string command = args.FirstOrDefault("");
    if (command is OptHelpShort or OptHelpLong) { Console.WriteLine(Options.Usage); return; }
    if (command is not (CmdFt8 or CmdMultift8)) throw new Stop(ExitUsage, $"{(command == "" ? "" : $"unknown sub-command '{command}'\n\n")}{Options.Usage}");
    var options = new Options(command, args[1..]);
    if (options.IsHelp) { Console.WriteLine(options.Help); return; }

    string[] messages = options.IsMany ? ReadMessages(options.Words[0]) : [string.Join(' ', options.Words)];
    var signals = new List<float[]>();
    for (int i = 0; i < messages.Length; i++)
    {
        double frequency = options.Baseband + i*(double)options.Spacing;
        if (options.IsVerbose) Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"encoding message #{i + 1} at {frequency:F1} Hz: {messages[i]}"));
        signals.Add(Ft8Encoder.Encode(messages[i], frequency, options.Rate));
    }
    if (options.IsSingleChannel) signals = [Mix(signals)];
    WriteOutput(options.Output, WavFile.Create(options.Rate*options.Speedup, [.. signals]));
    if (options.IsVerbose && options.Output != StdStream) Console.Error.WriteLine($"file {options.Output} written successfully");
}

static string[] ReadMessages(string file)
{
    string text;
    try
    {
        using Stream input = file == StdStream ? Console.OpenStandardInput() : File.OpenRead(file);
        text = new StreamReader(input, Encoding.Latin1).ReadToEnd();
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new Stop(ExitInput, $"cannot read {file}: {error.Message}"); }
    string[] lines = text.ReplaceLineEndings("\n").Split('\n');
    int tooLong = Array.FindIndex(lines, line => line.Length > MsgLen);
    if (tooLong >= 0) throw new Stop(ExitNotPossible, $"line {tooLong + 1} is too long, a message has at most {MsgLen} characters: {lines[tooLong]}");
    string[] messages = [.. lines.Where(line => line != "")];
    if (messages.Length == 0) throw new Stop(ExitMessageCount, $"{file} has no messages");
    if (messages.Length > Multift8MaxMessages) throw new Stop(ExitMessageCount, $"{file} has more than {Multift8MaxMessages} messages");
    return messages;
}

// adds up signals of the same length, so that the sum stays within -1 ... 1
static float[] Mix(List<float[]> signals)
{
    var sum = new float[signals[0].Length];
    foreach (float[] signal in signals) for (int i = 0; i < sum.Length; i++) sum[i] += signal[i]/signals.Count;
    return sum;
}

static void WriteOutput(string file, byte[] data)
{
    try
    {
        using Stream output = file == StdStream ? Console.OpenStandardOutput() : new FileStream(file, FileMode.CreateNew);
        output.Write(data);
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new Stop(ExitOutput, $"cannot write {file}: {error.Message}"); }
}

/// <summary>Ends the program with a message and an exit code.</summary>
internal sealed class Stop(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>The command line of a sub-command.</summary>
internal sealed class Options
{
    public const string Usage = """
        usage: express8net-encode ft8       [options] <out.wav> <message>
               express8net-encode multift8  [options] <out.wav> <messages.txt>

          ft8        one message, given on the command line
          multift8   many messages, one per line in a file (- for stdin),
                     spread across the band

          --help on either sub-command for the full option list
          (an existing output file is never overwritten -- remove it first)

        examples:
          express8net-encode ft8 -r 12000 -b 1500 out.wav "CQ G0ABC IO91"
          express8net-encode multift8 -r 12000 -c out.wav msgs.txt
        """;

    /// <summary>Short: its letter, or none. Argument: N, F or none. Default: for each sub-command, null if it does not have the option.</summary>
    private sealed record Option(string Name, char? Short, string? Argument, string Text, string? Ft8, string? Multift8);

    private static readonly Option[] _all = [
        new(OptHelp, null, null, "show help and exit immediately", ValueOff, ValueOff),
        new(OptVerbose, 'v', null, "enable verbose output", ValueOff, ValueOff),
        new(OptSampleRate, 'r', ValueNumber, "the sample rate of the output file", $"{RateHigh}", $"{RateHigh}"),
        new(OptBaseband, 'b', ValueReal, "the baseband freq of the signal in hertz", $"{BasebandFt8}", $"{BasebandMultift8}"),
        new(OptSpeedup, null, ValueNumber, "speedup signal by factor", $"{SpeedupDefault}", null),
        new(OptSingleChannel, 'c', null, "create a single channel output file", null, ValueOff),
        new(OptSpacing, null, ValueNumber, "spacing between transmitted signals in Hz", null, $"{SpacingDefault}")];

    private readonly string _command;
    private readonly Dictionary<string, string> _values = [];

    public bool IsMany => _command == CmdMultift8;
    public bool IsHelp => _values[OptHelp] == ValueOn;
    public bool IsVerbose => _values[OptVerbose] == ValueOn;
    public bool IsSingleChannel => _values.GetValueOrDefault(OptSingleChannel) == ValueOn;
    public int Rate { get; }
    public double Baseband { get; }
    public int Speedup { get; }
    public int Spacing { get; }
    public string Output { get; } = "";
    public string[] Words { get; } = [];

    private string? DefaultOf(Option option) => IsMany ? option.Multift8 : option.Ft8;

    public string Help
    {
        get
        {
            string name = IsMany ? ArgSource : ArgMessage, text = IsMany ? "the path to the source file, - for stdin" : "the message to transmit";
            return $"usage: express8net-encode {_command} [OPTION]... <{ArgOutput}> <{name}>\n\nwith parameters\n"
                + $" <{ArgOutput}> the path to the output file, - for stdout\n <{name}> {text}\nwhere OPTION is zero or more of\n"
                + string.Join('\n', _all.Where(option => DefaultOf(option) is not null).Select(option =>
                    $" {(option.Short is null ? "" : $"{OptShort}{option.Short}, ")}{OptLong}{option.Name}{(option.Argument is null ? "" : " " + option.Argument)} {option.Text} [default: {DefaultOf(option)}]"));
        }
    }

    public Options(string command, string[] args)
    {
        _command = command;
        foreach (Option option in _all) if (DefaultOf(option) is { } standard) _values[option.Name] = standard;
        List<string> words = Parse(args);
        if (IsHelp) return;
        (Rate, Speedup, Spacing) = (Whole(OptSampleRate), Whole(OptSpeedup), Whole(OptSpacing));
        if (!double.TryParse(_values[OptBaseband], NumberStyles.Float, CultureInfo.InvariantCulture, out double baseband) || !double.IsFinite(baseband))
        {
            throw Bad($"{OptLong}{OptBaseband} needs a number, not {_values[OptBaseband]}");
        }
        Baseband = baseband;
        if (Rate is not (RateLow or RateHigh)) throw Bad($"sample rate must be {RateLow} or {RateHigh}, not {Rate}");
        if (Baseband < BasebandMin) throw Bad(string.Create(CultureInfo.InvariantCulture, $"baseband freq must be at least {BasebandMin} Hz, not {Baseband} Hz"));
        if (_values.ContainsKey(OptSpeedup) && Speedup is 0 or > SpeedupMax) throw Bad($"{OptLong}{OptSpeedup} must be from 1 to {SpeedupMax}");
        if (words.Count < WordsNeeded || (IsMany && words.Count > WordsNeeded)) throw Bad($"{(words.Count > WordsNeeded ? "too many" : "not enough")} arguments\n{Help}");
        (Output, Words) = (words[0], [.. words[1..]]);
        if (Output != StdStream && File.Exists(Output)) throw Bad($"file {Output} already exists, not overwriting");
    }

    private static Stop Bad(string message) => new(ExitBadInput, message);

    private int Whole(string name)
    {
        if (!_values.TryGetValue(name, out string? text)) return name == OptSpeedup ? SpeedupDefault : 0;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : throw Bad($"{OptLong}{name} needs a whole number, not {text}");
    }

    /// <summary>Takes the options out: --name value, --name=value, -n value, -nvalue, and -cv for several without a value.</summary>
    private List<string> Parse(string[] args)
    {
        var words = new List<string>();
        Option Find(Func<Option, bool> is_, string given) =>
            _all.FirstOrDefault(option => DefaultOf(option) is not null && is_(option)) ?? throw Bad($"unknown option {given}");
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == OptLong) { words.AddRange(args[(i + 1)..]); break; }
            string Next(string name) => ++i < args.Length ? args[i] : throw Bad($"{name} needs a value");
            if (arg.StartsWith(OptLong, StringComparison.Ordinal))
            {
                string[] parts = arg[OptLong.Length..].Split('=', 2);
                Option option = Find(o => o.Name == parts[0], arg);
                if (option.Argument is null && parts.Length > 1) throw Bad($"{OptLong}{option.Name} takes no value");
                _values[option.Name] = option.Argument is null ? ValueOn : parts.Length > 1 ? parts[1] : Next(arg);
            }
            else if (arg.StartsWith(OptShort, StringComparison.Ordinal) && arg != StdStream)
            {
                for (int k = 1; k < arg.Length; k++)
                {
                    Option option = Find(o => o.Short == arg[k], $"{OptShort}{arg[k]}");
                    _values[option.Name] = option.Argument is null ? ValueOn : k + 1 < arg.Length ? arg[(k + 1)..] : Next($"{OptShort}{arg[k]}");
                    if (option.Argument is not null) break;
                }
            }
            else words.Add(arg);
        }
        return words;
    }
}
