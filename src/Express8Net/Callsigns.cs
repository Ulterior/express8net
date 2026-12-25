// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Globalization;
using System.Text;

namespace Express8Net;

/// <summary>The callsigns heard so far. FT8 sends some callsigns only as a hash of 10, 12 or 22 bits, which is
/// resolved with this table.</summary>
public sealed class Callsigns
{
    private const int WordBits = 64;
    private readonly Dictionary<int, string> _hash10 = [], _hash12 = [];
    private readonly List<(int Hash, string Call)> _hash22 = [];             // the newest first

    /// <summary>Hash of a callsign.</summary>
    internal static int Hash(string call, int bits)
    {
        ulong n = 0;
        for (int i = 0; i < CallLen; i++) n = (ulong)HashChars.Length*n + (ulong)(i < call.Length ? HashChars.IndexOf(call[i]) : 0);
        return (int)(HashMultiplier*n >> (WordBits - bits));
    }

    private Dictionary<int, string>? Short(int bits) => bits switch { Hash10 => _hash10, Hash12 => _hash12, _ => null };

    /// <summary>Number of callsigns in the table.</summary>
    public int Count => _hash22.Count;

    /// <summary>Remembers a callsign, which may stand in &lt; &gt;.</summary>
    public void Add(string call)
    {
        if (call.StartsWith(UnknownCall, StringComparison.Ordinal)) return;
        if (call.StartsWith('<')) call = call[1..];
        call = call.Split('>')[0].TrimEnd();
        if (call.Length < MinCallLen || call[0] == ' ') return;
        _hash10[Hash(call, Hash10)] = call;
        _hash12[Hash(call, Hash12)] = call;
        int hash = Hash(call, Hash22), known = _hash22.FindIndex(entry => entry.Hash == hash);
        if (known >= 0)
        {
            _hash22[known] = (hash, call);
            return;
        }
        _hash22.Insert(0, (hash, call));
        if (_hash22.Count > MaxCalls) _hash22.RemoveAt(MaxCalls);
    }

    /// <summary>The callsign with this hash as &lt;CALL&gt;, or &lt;...&gt; if it is not known.</summary>
    /// <param name="hash">The hash.</param>
    /// <param name="bits">Its size: 10, 12 or 22.</param>
    public string Find(int hash, int bits)
    {
        string? call = bits == Hash22 ? _hash22.Find(entry => entry.Hash == hash).Call : Short(bits)?.GetValueOrDefault(hash);
        return call is null ? UnknownCall : $"<{call}>";
    }

    /// <summary>The table as text, one entry per line: size of the hash, hash, callsign. It is the same format as that
    /// of express8c and express8js.</summary>
    public override string ToString()
    {
        var text = new StringBuilder(HashFileHeader).Append('\n');
        void Line(int bits, int hash, string call) => text.Append(CultureInfo.InvariantCulture, $"{bits} {hash} {call}\n");
        foreach (var (hash, call) in _hash22) Line(Hash22, hash, call);
        foreach (int bits in (int[])[Hash10, Hash12]) foreach (var (hash, call) in Short(bits)!.OrderBy(entry => entry.Key)) Line(bits, hash, call);
        return text.ToString();
    }

    /// <summary>Reads a table made by <see cref="ToString"/>. Replaces the 22-bit entries and adds to the others.</summary>
    /// <returns>How many entries were read.</returns>
    public int Load(string text)
    {
        int count = 0;
        _hash22.Clear();
        foreach (string line in text.Split('\n'))
        {
            string[] entry = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (entry.Length < 3 || !int.TryParse(entry[0], NumberStyles.None, CultureInfo.InvariantCulture, out int bits)
                || !int.TryParse(entry[1], NumberStyles.None, CultureInfo.InvariantCulture, out int hash)) continue;       // also skips the header
            string call = entry[2].Length > WordLen ? entry[2][..WordLen] : entry[2];
            if (bits == Hash22 && _hash22.Count < MaxCalls) _hash22.Add((hash, call));
            else if (Short(bits) is { } table && hash < 1 << bits) table[hash] = call;
            else continue;
            count++;
        }
        return count;
    }
}
