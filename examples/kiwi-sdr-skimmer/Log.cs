// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Globalization;
using System.Text;

namespace KiwiSdrSkimmer;

/// <summary>What a line of the file is about. The time of the last three is the start of the slot.</summary>
internal enum LogKind
{
    /// <summary>Version and settings.</summary>
    Start,
    /// <summary>What standard error tells: connections, errors.</summary>
    Note,
    /// <summary>A decoded slot.</summary>
    Slot,
    /// <summary>A message of it.</summary>
    Msg,
    /// <summary>A slot that was not decoded.</summary>
    Skip
}

/// <summary>What the program tells on standard error, and the log file of --output, which gets that and more. Every line of the file is:
/// date and time (UTC), kind, text. All methods can be called from any thread; without an open file only Say does something.</summary>
internal static class Log
{
    private static readonly Lock _lock = new();
    private static FileStream? _file;
    private static bool _failed;

    /// <summary>Appends to the file.</summary>
    public static void Open(string path)
    {
        var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 0);
        file.Write("\n"u8);                                   // a power cut can have left half a line
        lock (_lock) (_file, _failed) = (file, false);
    }

    public static void Close()
    {
        lock (_lock)
        {
            _file?.Dispose();
            _file = null;
        }
    }

    /// <summary>Writes lines to the file. After a note or a slot it makes sure that they survive a power cut.</summary>
    public static void Write(DateTime time, params IReadOnlyCollection<(LogKind Kind, string Text)> lines)
    {
        lock (_lock)
        {
            if (_file is null) return;
            string start = time.ToString(LogTimeForm, CultureInfo.InvariantCulture);
            string text = string.Concat(lines.Select(line => $"{start}  {line.Kind.ToString().ToLowerInvariant().PadRight(LogKindWidth)}  {line.Text}\n"));
            try
            {
                _file.Write(Encoding.UTF8.GetBytes(text));
                if (lines.Any(line => line.Kind is LogKind.Note or LogKind.Slot)) _file.Flush(flushToDisk: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (!_failed) Console.Error.WriteLine("cannot write the log file, is the disk full?");
                _failed = true;
            }
        }
    }

    /// <summary>A line only for the file, with the time of now.</summary>
    public static void Note(LogKind kind, string text) => Write(DateTime.UtcNow, (kind, text));

    /// <summary>Tells the user something. The messages go to the other output.</summary>
    public static void Say(string text)
    {
        Console.Error.WriteLine(text);
        Note(LogKind.Note, text);
    }
}
