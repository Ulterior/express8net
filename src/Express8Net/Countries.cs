// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Buffers;
using System.Globalization;

namespace Express8Net;

/// <summary>What is known about the country of a callsign.</summary>
/// <param name="Name">Full name, as in cty.dat.</param>
/// <param name="Prefix">Its main prefix.</param>
/// <param name="Continent">EU, AS, AF, NA, SA, OC or AN.</param>
/// <param name="CqZone">CQ zone.</param>
/// <param name="ItuZone">ITU zone.</param>
/// <param name="Latitude">Degrees north.</param>
/// <param name="Longitude">Degrees east.</param>
/// <param name="UtcOffset">Local time in hours ahead of UTC.</param>
/// <param name="WaeOnly">Only the Worked All Europe award counts it as a country.</param>
public sealed record Country(string Name, string Prefix, string Continent, int CqZone, int ItuZone, double Latitude, double Longitude, double UtcOffset, bool WaeOnly);

/// <summary>The countries of the file cty.dat, https://www.country-files.com</summary>
/// <remarks>The search is that of WSJT-X and of https://github.com/Ulterior/Callsign-lookup: a callsign that the file lists by itself,
/// or else the longest prefix that fits.</remarks>
public sealed class Countries
{
    private static readonly SearchValues<char> _marks = SearchValues.Create(CtyMarks), _digits = SearchValues.Create(CtyDigits),
        _letters = SearchValues.Create(CtyLetters), _all = SearchValues.Create(CtyDigits + CtyLetters + "/");

    // prefix, or = and a callsign; the marks behind it change some values of its country:
    // (CQ zone) [ITU zone] <latitude/longitude> {continent} ~hours behind UTC~
    private readonly Dictionary<string, (Country Country, string Marks)> _entries = [];

    /// <summary>Reads the content of a cty.dat.</summary>
    /// <param name="text">The content of the file.</param>
    /// <exception cref="InvalidDataException">It is something else.</exception>
    public Countries(string text)
    {
        foreach (string part in text.Split(';'))
        {
            string[] fields = part.Split(':', StringSplitOptions.TrimEntries);
            if (fields.Length <= CtyFields) continue;
            string prefix = fields[7];
            bool waeOnly = prefix.StartsWith('*');
            var country = new Country(fields[0], waeOnly ? prefix[1..] : prefix, fields[3], (int)Number(fields[1]), (int)Number(fields[2]),
                Number(fields[4]), 0 - Number(fields[5]), 0 - Number(fields[6]), waeOnly);
            foreach (string entry in fields[CtyFields].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                int length = entry.AsSpan().IndexOfAny(_marks);
                if (length < 0) length = entry.Length;
                _entries[entry[..length]] = (country, entry[length..]);
            }
        }
        if (_entries.Count == 0) throw new InvalidDataException("not a cty.dat");
    }

    /// <summary>The number at the start of a text.</summary>
    private static double Number(ReadOnlySpan<char> text)
    {
        int end = text.IndexOfAnyExcept("+-.0123456789");
        return double.TryParse(end < 0 ? text : text[..end], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0;
    }

    /// <summary>The country of a callsign, or null if it is in none, or unknown.</summary>
    /// <param name="callsign">In capital letters.</param>
    public Country? Find(string callsign)
    {
        if (callsign.Length > CtyCallMax || callsign.EndsWith("/MM", StringComparison.Ordinal) || callsign.EndsWith("/AM", StringComparison.Ordinal)) return null;  // on the sea or in the air
        if (_entries.TryGetValue("=" + callsign, out var entry)) return With(entry.Country, entry.Marks);
        foreach (string part in CountryParts(callsign)) if (ByPrefix(part) is { } country) return country;
        return null;
    }

    private Country? ByPrefix(string part)
    {
        // KG4 and two letters is Guantanamo Bay; other KG4 callsigns are in the USA
        if (part.StartsWith(CtyGuantanamo, StringComparison.Ordinal) && part.Length is not (3 or 5)) part = CtyGuantanamoOthers;
        for (int length = part.Length; length > 0; length--) if (_entries.TryGetValue(part[..length], out var entry)) return With(entry.Country, entry.Marks);
        return null;
    }

    private static Country With(Country country, string marks)
    {
        if (marks == "") return country;
        double Marked(char mark, double usual) => marks.IndexOf(mark) is >= 0 and var at ? Number(marks.AsSpan(at + 1)) : usual;
        int brace = marks.IndexOf('{');
        return country with
        {
            CqZone = (int)Marked('(', country.CqZone), ItuZone = (int)Marked('[', country.ItuZone), Latitude = Marked('<', country.Latitude),
            Longitude = 0 - Marked('/', 0 - country.Longitude), UtcOffset = 0 - Marked('~', 0 - country.UtcOffset),
            Continent = brace < 0 ? country.Continent : marks.Substring(brace + 1, Math.Min(2, marks.Length - brace - 1))
        };
    }

    /// <summary>The parts of a callsign that can tell the country, the likely one first: LY1H/P -> LY1H, KH6/LY1H -> KH6 LY1H. The second one is
    /// for the case that the first is no prefix after all, as in W1MA/1MA.</summary>
    private static string[] CountryParts(string callsign)
    {
        int slash = callsign.IndexOf('/');
        if (slash < 0) return [callsign];
        string left = callsign[..slash], right = callsign[(slash + 1)..];
        return IsNoPrefix(right) ? [left] : right.Length >= left.Length ? [left, right] : [right, left];
    }

    /// <summary>After a slash: does it say nothing about the country?</summary>
    private static bool IsNoPrefix(string text) => (text.Length == 1 && CtyNoPrefixLetters.Contains(text[0]))
        || (text.StartsWith("QRP", StringComparison.Ordinal) && text.AsSpan(3).IndexOfAnyExcept('P') < 0) || CtyNoPrefix.Contains(text);

    private static bool IsCallsign(string word) => word.Length is >= CtyCallMin and <= CtyCallMax && word.AsSpan().IndexOfAnyExcept(_all) < 0
        && word.AsSpan().ContainsAny(_digits) && word.AsSpan().ContainsAny(_letters);

    /// <summary>The callsign of the station that sends a message, or null if it is unknown. It is the second one of a message, or the
    /// first after CQ.</summary>
    /// <param name="message">Decoded text.</param>
    public static string? SenderOf(string message)
    {
        string[] words = message.Replace("<", "").Replace(">", "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string unknown = UnknownCall[1..^1], sender = "";
        int first = 0;
        string Word(int i) => first + i < words.Length ? words[first + i] : "";
        if (Word(1) == WordRr73Next) sender = Word(3);        // K1ABC RR73; W9XYZ <KH1/KH7Z> -08: one station answers two
        else
        {
            if (Word(0) == WordTu) first++;
            if (Word(0) == WordCq) sender = Word(1) == unknown || IsCallsign(Word(1)) ? Word(1) : Word(2);
            else if (Word(0) is WordDe or WordQrz || Word(0) == unknown || IsCallsign(Word(0))) sender = Word(1);
        }
        return IsCallsign(sender) ? sender : null;
    }
}
