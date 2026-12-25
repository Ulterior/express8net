// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Globalization;

namespace Express8Net;

/// <summary>From the text of a message to its 77 bits and back, after packjt77 of WSJT-X. Bits are arrays of 0 and 1.</summary>
internal static class MessageText
{
    private static readonly string[] _sections = ("AB AK AL AR AZ BC CO CT DE EB EMA ENY EPA EWA GA GH IA ID IL IN KS KY LA LAX NS MB MDC ME MI MN " +
        "MO MS MT NC ND NE NFL NH NL NLI NM NNJ NNY TER NTX NV OH OK ONE ONN ONS OR ORG PAC PR QC RI SB " +
        "SC SCV SD SDG SF SFL SJV SK SNJ STX SV TN UT VA VI VT WCF WI WMA WNY WPA WTX WV WWA WY DX PE NB").Split(' ');
    private static readonly string[] _states = [.. ("AL AK AZ AR CA CO CT DE FL GA HI ID IL IN IA KS KY LA ME MD MA MI MN MS MO MT NE NV NH NJ NM NY " +
        "NC ND OH OK OR PA RI SC SD TN TX UT VT VA WA WV WI WY NB NS QC ON MB SK AB BC NWT NF LB NU YT " +
        "PEI DC DR FR GD GR OV ZH ZL").Split(' '),
        .. Enumerable.Range(1, 99).Select(i => $"X{i:00}")];

    private const int Letters = 27, Alnum = 36, Digits = 10, Fields = 18;
    private static readonly string[] _callAlphabets = [CallChars1, CallChars2, CallChars3, CallChars4, CallChars4, CallChars4];

    // ---- words -----------------------------------------------------------------------------

    private static bool IsDigit(char c) => c is >= '0' and <= '9';
    private static bool IsLetter(char c) => c is >= 'A' and <= 'Z';
    private static bool IsAlnum(string text) => text.All(c => IsDigit(c) || IsLetter(c));
    private static bool IsHashed(string? word) => word is ['<', ..];
    private static bool IsGrid4(string word) => word.Length == 4 && StartsWithGrid(word);
    private static bool IsGrid6(string word) => word.Length == 6 && StartsWithGrid(word) && word[4] is >= 'A' and <= 'X' && word[5] is >= 'A' and <= 'X';
    private static bool StartsWithGrid(string word) =>
        word is [>= 'A' and <= 'R', >= 'A' and <= 'R', >= '0' and <= '9', >= '0' and <= '9', ..];

    /// <summary>A whole number, with or without a sign.</summary>
    private static bool TryInteger(string word, out long value) => long.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    private static string InBrackets(string word) => word[1..(word.IndexOf('>') is var end and > 0 ? end : 1)];
    private static string Report(int db) => $"{(db < 0 ? '-' : '+')}{Math.Abs(db):00}";
    private static char Letter(int n) => (char)('A' + n);

    // ---- bits ------------------------------------------------------------------------------

    private sealed class BitWriter
    {
        private readonly byte[] _bits = new byte[MsgBits];
        private int _at;

        public BitWriter Put(int width, UInt128 value)
        {
            for (int i = width - 1; i >= 0; i--, value >>= 1) _bits[_at + i] = (byte)(value & 1);
            _at += width;
            return this;
        }
        public BitWriter Put(int width, long value) => Put(width, (UInt128)(ulong)value);
        public BitWriter Put(bool value) => Put(1, value ? 1 : 0);

        public byte[] Type(int i3, int n3 = 0)
        {
            _at = i3 == I3N3 ? N3Bit : I3Bit;
            if (i3 == I3N3) Put(TypeBits, n3);
            Put(TypeBits, i3);
            return _bits;
        }
    }

    private ref struct BitReader(ReadOnlySpan<byte> bits, int at = 0)
    {
        private readonly ReadOnlySpan<byte> _bits = bits;
        private int _at = at;

        public UInt128 GetLong(int width)
        {
            UInt128 value = 0;
            for (int i = 0; i < width; i++) value = value << 1 | _bits[_at++];
            return value;
        }
        public int Get(int width) => (int)GetLong(width);
        public bool GetFlag() => Get(1) != 0;
    }

    /// <summary>i3 and n3 of a message.</summary>
    public static (int I3, int N3) TypeOf(ReadOnlySpan<byte> bits)
    {
        var r = new BitReader(bits, N3Bit);
        int n3 = r.Get(TypeBits);
        return (r.Get(TypeBits), n3);
    }

    // ---- callsigns -------------------------------------------------------------------------

    /// <summary>The base callsign of a possibly compound one, or null if it is not a valid callsign.</summary>
    public static string? BaseCall(string word)
    {
        if (word.Length is 0 or > CallLen || word.AsSpan().ContainsAny(".+-?")) return null;
        int slash = word.IndexOf('/');
        string call = word;
        if (slash < 0) { if (word.Length > BaseCallLen) return null; }
        else
        {
            string before = word[..slash], after = word[(slash + 1)..];
            if (Math.Max(before.Length, after.Length) > BaseCallLen) return null;
            if (before != "" && after != "") call = before.Length <= after.Length ? after : before;
        }
        // a letter among the first two, a digit second or third, then 1 to 3 letters
        if (call.Length < 3 || !(IsLetter(call[0]) || IsLetter(call[1]))) return null;
        if (call[0] == 'Q' && call != PlaceholderCall) return null;
        int digit = IsDigit(call[2]) ? 2 : IsDigit(call[1]) ? 1 : -1, letters = call.Length - digit - 1;
        return digit > 0 && letters is >= 1 and <= 3 && call.Skip(digit + 1).All(IsLetter) ? call : null;
    }

    /// <summary>Where the area digit is, if the callsign fits the 28-bit form, else 0 (counted from 1).</summary>
    private static int StandardArea(string call)
    {
        int area = call.Length;
        while (area >= 2 && !IsDigit(call[area - 1])) area--;
        if (area is < 2 or > 3) return 0;
        string prefix = call[..(area - 1)];
        return !prefix.Any(IsLetter) || prefix.Count(IsDigit) >= area - 1 || call.Skip(area).Count(IsLetter) > 3 ? 0 : area;
    }

    /// <summary>Can the callsign be sent in full in a standard message?</summary>
    public static bool IsStandardCall(string call) => StandardArea(call) > 0;

    /// <summary>The number whose digits are the places of the characters in the alphabets.</summary>
    private static int Pack(string text, Func<int, string> alphabet)
    {
        int n = 0;
        for (int i = 0; i < text.Length; i++) n = n*alphabet(i).Length + alphabet(i).IndexOf(text[i]);
        return n;
    }
    private static string Unpack(int n, int length, Func<int, string> alphabet)
    {
        var text = new char[length];
        for (int i = length - 1; i >= 0; i--)
        {
            string a = alphabet(i);
            text[i] = a[i > 0 ? n%a.Length : n];
            n /= a.Length;
        }
        return new string(text).Trim();
    }

    /// <summary>A callsign, &lt;callsign&gt;, CQ, DE, QRZ or CQ_ with a modifier as a 28-bit number.</summary>
    private static int PackCall(string word, Callsigns calls)
    {
        switch (word)
        {
            case "DE": return TokenDe;
            case "QRZ": return TokenQrz;
            case "CQ": return TokenCq;
        }
        if (word.StartsWith("CQ_", StringComparison.Ordinal))
        {
            string what = word[3..];
            if (what.Length == 3 && what.All(IsDigit)) return TokenCqNum + int.Parse(what, CultureInfo.InvariantCulture);
            if (what.Length is >= 1 and <= 4 && what.All(IsLetter)) return TokenCqAbc + Pack(what.PadLeft(4), _ => CallChars4);
        }
        calls.Add(word);
        if (IsHashed(word)) return Tokens + Callsigns.Hash(InBrackets(word), Hash22);
        int area = StandardArea(word);
        if (area == 0) return Tokens + Callsigns.Hash(word, Hash22);
        string six = (area == 2 ? " " + word : word).PadRight(BaseCallLen)[..BaseCallLen];
        return Tokens + Hashes + Pack(six, i => _callAlphabets[i]);
    }

    /// <summary>The reverse; null if the number stands for no callsign.</summary>
    private static string? UnpackCall(int n, Callsigns calls)
    {
        if (n == TokenDe) return "DE";
        if (n == TokenQrz) return "QRZ";
        if (n == TokenCq) return "CQ";
        if (n <= TokenCqNumLast) return $"CQ_{n - TokenCqNum:000}";
        string call;
        if (n <= TokenCqAbcLast)
        {
            call = Unpack(n - TokenCqAbc, 4, _ => CallChars4);
            return call.Contains(' ') ? null : "CQ_" + call;
        }
        if (n < Tokens + Hashes) return calls.Find(n - Tokens, Hash22);
        call = Unpack(n - Tokens - Hashes, BaseCallLen, i => _callAlphabets[i]);
        return call.Contains(' ') ? null : call;
    }

    // ---- grid locators ---------------------------------------------------------------------

    private static int PackGrid4(string g) => (((g[0] - 'A')*Fields + g[1] - 'A')*Digits + g[2] - '0')*Digits + g[3] - '0';
    private static int PackGrid6(string g) => (PackGrid4(g)*Subsquares + g[4] - 'A')*Subsquares + g[5] - 'A';

    /// <summary>A locator, or null if the number is too large.</summary>
    private static string? UnpackGrid4(int n)
    {
        int square = n%(Digits*Digits), fields = n/(Digits*Digits);
        return fields < Fields*Fields ? $"{Letter(fields/Fields)}{Letter(fields%Fields)}{square:00}" : null;
    }
    /// <summary>size: Subsquares, or SubsquaresOpt if the last two letters can be missing</summary>
    private static string? UnpackGrid6(int n, int size)
    {
        string? grid = UnpackGrid4(n/(size*size));
        int a = n/size%size, b = n%size;
        return grid is null || (a == Subsquares && b == Subsquares) ? grid : $"{grid}{Letter(a)}{Letter(b)}";
    }

    // ---- free text -------------------------------------------------------------------------

    private static byte[] PackText(string text)
    {
        UInt128 n = 0;
        foreach (char c in text[..Math.Min(text.Length, FreeTextLen)].TrimEnd()) n = n*(uint)FreeTextChars.Length + (uint)Math.Max(FreeTextChars.IndexOf(c), 0);
        return new BitWriter().Put(N3Bit, n).Type(I3N3, N3FreeText);
    }
    private static string UnpackText(ReadOnlySpan<byte> bits)
    {
        UInt128 n = new BitReader(bits).GetLong(N3Bit);
        var text = new char[FreeTextLen];
        for (int i = FreeTextLen - 1; i >= 0; i--, n /= (uint)FreeTextChars.Length) text[i] = FreeTextChars[(int)(n%(uint)FreeTextChars.Length)];
        return new string(text).Trim();
    }

    // ---- packing, one method per type of message -------------------------------------------
    // Each returns the bits, or null if the words do not have its form.

    /// <summary>K1ABC RR73; W9XYZ &lt;KH1/KH7Z&gt; -08</summary>
    private static byte[]? PackDxpedition(string[] w, Callsigns calls)
    {
        if (w.Length != 5 || w[1] != "RR73;" || !IsHashed(w[3]) || !w[3].Contains('>') || !TryInteger(w[4], out long db)) return null;
        if (BaseCall(w[0]) is null || BaseCall(w[2]) is null) return null;
        long n = Math.Clamp((db + DxpReportOffset)/2, 0, DxpReportMax);
        int a = PackCall(w[0], calls), b = PackCall(w[2], calls);
        calls.Add(w[3]);
        return new BitWriter().Put(CallBits, a).Put(CallBits, b).Put(Hash10, Callsigns.Hash(InBrackets(w[3]), Hash10))
            .Put(DxpReportBits, n).Type(I3N3, N3Dxpedition);
    }

    /// <summary>W9XYZ K1ABC R 17B EMA</summary>
    private static byte[]? PackFieldDay(string[] w, Callsigns calls)
    {
        if (w.Length is < 4 or > 5 || BaseCall(w[0]) is null || BaseCall(w[1]) is null) return null;
        bool roger = w[2] == "R";
        int section = Array.IndexOf(_sections, w[^1]) + 1;
        string entry = w[^2];
        if (section == 0 || roger != (w.Length == 5) || entry.Length is < 2 or > 3 || entry[^1] is < 'A' or > 'H' || !entry[..^1].All(IsDigit)) return null;
        int tx = int.Parse(entry[..^1], CultureInfo.InvariantCulture);
        if (tx is < 1 or > FdTxMax) return null;
        bool many = tx > FdTxPerType;
        return new BitWriter().Put(CallBits, PackCall(w[0], calls)).Put(CallBits, PackCall(w[1], calls)).Put(roger)
            .Put(FdTxBits, tx - 1 - (many ? FdTxPerType : 0)).Put(FdClassBits, entry[^1] - 'A').Put(FdSectionBits, section)
            .Type(I3N3, many ? N3FieldDay2 : N3FieldDay);
    }

    /// <summary>123456789ABCDEF012</summary>
    private static byte[]? PackTelemetry(string text)
    {
        if (text.Length is 0 or > TelemetryDigits || !text.All(char.IsAsciiHexDigitUpper)) return null;
        string digits = text.PadLeft(TelemetryDigits, '0');
        var bits = new BitWriter();
        for (int i = 0; i < TelemetryBits.Length; i++)
        {
            int group = Convert.ToInt32(digits.Substring(i*TelemetryGroup, TelemetryGroup), 16);
            if (group >= 1 << TelemetryBits[i]) return null;
            bits.Put(TelemetryBits[i], group);
        }
        return bits.Type(I3N3, N3Telemetry);
    }

    /// <summary>K1ABC FN42 37, PJ4/K1ABC 37 or K1ABC/VE3 37</summary>
    private static byte[]? PackWspr(string[] w, Callsigns calls)
    {
        if (w.Length is < 2 or > 3 || w[^1].Length > 2 || !w[^1].All(IsDigit)) return null;
        int dbm = (int)(WsprDbmScale*Math.Min(int.Parse(w[^1], CultureInfo.InvariantCulture), WsprDbmMax) + 0.5);
        if (w.Length == 3)
        {
            if (w[0].Length is < MinCallLen or > BaseCallLen || !IsGrid4(w[1])) return null;
            return new BitWriter().Put(CallBits, PackCall(w[0], calls)).Put(Grid4Bits, PackGrid4(w[1])).Put(WsprDbmBits, dbm).Type(I3N3, N3Wspr);
        }
        if (w[0].Length is < 5 or > 10 || w[0].Split('/') is not [var before, var after] || before == "" || after == "") return null;
        if (!IsAlnum(before) || !IsAlnum(after) || BaseCall(w[0]) is not { } call) return null;
        static int Value(string text) => Pack(text, _ => CallChars2);
        int affix;
        if (after.Length == 3 && !IsDigit(after[2])) return null;
        if (before.Length <= 3) affix = Value(before);
        else if (after.Length <= 2) affix = WsprPrefixes + Value(after);
        else if (after.Length == 3) affix = WsprPrefixes + Value(after[..2])*Digits + after[2] - '0';
        else return null;
        return new BitWriter().Put(CallBits, PackCall(call, calls)).Put(WsprPrefixBits, affix).Put(WsprDbmBits, dbm).Put(true).Type(I3N3, N3Wspr);
    }

    private static bool HasAffix(string word, char kind) => word.Length >= 5 && word[^2] == '/' && word[^1] == kind;

    /// <summary>CQ K1ABC FN42, K1ABC W9XYZ R-09, K1ABC/P &lt;PJ4/W9XYZ&gt; RR73 and so on</summary>
    private static byte[]? PackStandard(string[] w, Callsigns calls)
    {
        if (w.Length is < 2 or > 4) return null;
        static bool Hashed(string word) => IsHashed(word) && word.IndexOf('>') >= 4;
        string last = w[^1];
        bool token = w[0] is "DE" or "CQ" or "QRZ" || w[0].StartsWith("CQ_", StringComparison.Ordinal), roger = false;
        if (!(token || Hashed(w[0]) || BaseCall(w[0]) is not null) || !(Hashed(w[1]) || BaseCall(w[1]) is not null)) return null;
        if ((IsHashed(w[0]) && w[1].Contains('/')) || (IsHashed(w[1]) && w[0].Contains('/'))) return null;
        if (w.Length == 4 && w[2] != "R") return null;
        long end;
        if (w.Length == 2)
        {
            if (w[1].Contains('/')) return null;
            end = MaxGrid4 + ReportBlank;
        }
        else if (StartsWithGrid(last))
        {
            roger = w[2] == "R";                              // RR73 is sent as a locator, too
            end = PackGrid4(last);
        }
        else if (last is ['+' or '-', ..] or ['R', '+' or '-', ..])
        {
            roger = last[0] == 'R';
            if (!TryInteger(roger ? last[1..] : last, out long db)) return null;
            if (db is >= ReportWrapMin and <= ReportWrapMax) db += ReportWrap;
            end = MaxGrid4 + ReportOffset + db;
        }
        else if (last is "RRR" or "73") end = MaxGrid4 + (last == "RRR" ? ReportRrr : Report73);
        else return null;
        bool portable = HasAffix(w[0], 'P') || HasAffix(w[1], 'P');
        int Call(int i) => PackCall((token && i == 0) || IsHashed(w[i]) ? w[i] : BaseCall(w[i])!, calls);
        bool Affix(int i) => HasAffix(w[i], 'P') || HasAffix(w[i], 'R');
        return new BitWriter().Put(CallBits, Call(0)).Put(Affix(0)).Put(CallBits, Call(1)).Put(Affix(1)).Put(roger).Put(Grid4Bits, end)
            .Type(portable ? I3StandardP : I3Standard);
    }

    /// <summary>TU; W9XYZ K1ABC R 579 MA or W9XYZ G8ABC 559 0013</summary>
    private static byte[]? PackRtty(string[] words, Callsigns calls)
    {
        if (words.Length is < 4 or > 6) return null;
        bool thanks = words[0] == "TU;";
        string[] w = thanks ? words[1..] : words;
        bool roger = w[2] == "R";
        if (w.Length != (roger ? 5 : 4) || BaseCall(w[0]) is null || BaseCall(w[1]) is null) return null;
        if (w[^2] is not ['5', >= '2' and <= '9', '9']) return null;
        int state = Array.IndexOf(_states, w[^1]) + 1;
        if (!TryInteger(w[^1], out long serial)) serial = 0;
        if (state == 0 && serial <= 0) return null;
        int report = Math.Clamp((int.Parse(w[^2], CultureInfo.InvariantCulture) - RttyReportBase)/10, 0, RttyReportMax);
        return new BitWriter().Put(thanks).Put(CallBits, PackCall(w[0], calls)).Put(CallBits, PackCall(w[1], calls)).Put(roger)
            .Put(RttyReportBits, report).Put(RttyExchBits, state > 0 ? RttyStateBase + state : serial).Type(I3Rtty);
    }

    /// <summary>CQ PJ4/K1ABC, &lt;W9XYZ&gt; PJ4/K1ABC RRR or PJ4/K1ABC &lt;W9XYZ&gt; 73</summary>
    private static byte[]? PackNonstandard(string[] w, Callsigns calls)
    {
        if (w.Length is < 2 or > 3) return null;
        bool cq = w[0] == "CQ";
        if (cq ? w.Length > 2 || w[1].Length <= 4 : !IsHashed(w[0]) && !IsHashed(w[1])) return null;
        int end = cq ? 0 : Array.IndexOf(NonstdEnds, w.Length > 2 ? " " + w[2] : "");
        static string Bare(string word) => IsHashed(word) && word.Length > 1 ? word[1..^1] : word;
        if (end < 0 || (BaseCall(Bare(w[0])) == Bare(w[0]) && BaseCall(Bare(w[1])) == Bare(w[1]))) return null;
        bool flip = !cq && !IsHashed(w[0]);
        string full = Bare(flip ? w[0] : w[1]), other = w[flip ? 1 : 0];
        if (full.Length is 0 or > CallLen || !full.All(c => c != ' ' && HashChars.Contains(c))) return null;
        ulong n = 0;
        foreach (char c in full.PadLeft(CallLen)) n = n*(ulong)HashChars.Length + (ulong)HashChars.IndexOf(c);
        calls.Add(cq ? w[1] : other);
        return new BitWriter().Put(Hash12, cq ? 0 : Callsigns.Hash(InBrackets(other), Hash12)).Put(Call58Bits, n).Put(flip)
            .Put(NonstdReportBits, end).Put(cq).Type(I3Nonstandard);
    }

    /// <summary>&lt;PA3XYZ&gt; &lt;G4ABC/P&gt; R 590003 IO91NP</summary>
    private static byte[]? PackEuVhf(string[] w, Callsigns calls)
    {
        if (w.Length is < 4 or > 5) return null;
        bool roger = w[2] == "R";
        if (w.Length != (roger ? 5 : 4) || !IsHashed(w[0]) || !IsHashed(w[1]) || !TryInteger(w[^2], out long exchange) || !IsGrid6(w[^1])) return null;
        if (exchange is < VhfExchMin or > VhfExchMax) return null;
        calls.Add(w[1]);
        calls.Add(w[0]);                                      // last: it is the one with the short hash
        return new BitWriter().Put(Hash12, Callsigns.Hash(InBrackets(w[0]), Hash12)).Put(Hash22, Callsigns.Hash(InBrackets(w[1]), Hash22))
            .Put(roger).Put(VhfReportBits, exchange/VhfExchDiv - VhfReportBase).Put(VhfSerialBits, Math.Min(exchange%VhfExchDiv, VhfSerialMax))
            .Put(Grid6Bits, PackGrid6(w[^1])).Type(I3EuVhf);
    }

    /// <summary>The text as it is sent: in capitals, with single spaces.</summary>
    public static string Clean(string message) => string.Join(' ', message.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    /// <summary>The 77 bits of a message. Text that has no other form becomes free text of 13 characters. Callsigns in it
    /// are added to calls.</summary>
    public static byte[] Pack(string message, Callsigns calls)
    {
        string text = Clean(message);
        if (text.Length > MsgLen) text = text[..MsgLen].TrimEnd();
        string[] w = [.. text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Cut)];
        bool special = w is ["CQ" or "DE" or "QRZ", ..];
        if (w is ["CQ", _, _, ..] && BaseCall(w[2]) is not null) w = [Cut("CQ_" + w[1]), .. w[2..]];
        return (special ? null : PackDxpedition(w, calls) ?? PackFieldDay(w, calls) ?? PackTelemetry(text))
            ?? PackWspr(w, calls) ?? PackStandard(w, calls) ?? PackRtty(w, calls) ?? PackNonstandard(w, calls) ?? PackEuVhf(w, calls) ?? PackText(text);
        static string Cut(string word) => word.Length > WordLen ? word[..WordLen] : word;
    }

    // ---- unpacking -------------------------------------------------------------------------

    /// <summary>The text of 77 received bits, or null if they are no valid message. Callsigns are looked up in calls.</summary>
    /// <param name="bits">The message.</param>
    /// <param name="calls">Known callsigns.</param>
    /// <param name="learn">Also add the callsigns to them.</param>
    /// <param name="myCall">Your callsign, if known.</param>
    /// <param name="hisCall">That of the other station, if known.</param>
    public static string? Unpack(ReadOnlySpan<byte> bits, Callsigns calls, bool learn = true, string myCall = "", string hisCall = "")
    {
        string? text = UnpackAny(bits, calls, learn, myCall, hisCall);
        if (text is null || text.StartsWith("CQ <", StringComparison.Ordinal)) return null;
        return text.Length > MsgLen ? text[..MsgLen].TrimEnd() : text;
    }

    private static string? UnpackAny(ReadOnlySpan<byte> bits, Callsigns calls, bool learn, string myCall, string hisCall)
    {
        var (i3, n3) = TypeOf(bits);
        var r = new BitReader(bits);
        bool IsMine(int hash, int size) => myCall.Length >= MinCallLen && hash == Callsigns.Hash(myCall, size);
        static bool IsToken(string call) => call is "DE" or "QRZ" or "CQ";
        switch (i3, n3)
        {
            case (I3N3, N3FreeText): return UnpackText(bits) is { Length: > 0 } free ? free : null;
            case (I3N3, N3Dxpedition):
            {
                string? a = UnpackCall(r.Get(CallBits), calls), b = UnpackCall(r.Get(CallBits), calls);
                int n10 = r.Get(Hash10), db = 2*r.Get(DxpReportBits) - DxpReportOffset;
                if (a is null || b is null || IsToken(a) || IsToken(b)) return null;
                bool his = hisCall.Length >= MinCallLen && Callsigns.Hash(hisCall, Hash10) == n10;
                return $"{a} RR73; {b} {(his ? $"<{hisCall}>" : calls.Find(n10, Hash10))} {Report(db)}";
            }
            case (I3N3, N3FieldDay or N3FieldDay2):
            {
                string? a = UnpackCall(r.Get(CallBits), calls), b = UnpackCall(r.Get(CallBits), calls);
                bool roger = r.GetFlag();
                int tx = r.Get(FdTxBits) + 1 + (n3 == N3FieldDay2 ? FdTxPerType : 0), kind = r.Get(FdClassBits), section = r.Get(FdSectionBits);
                if (a is null || b is null || IsToken(a) || IsToken(b) || section < 1 || section > _sections.Length) return null;
                return $"{a} {b} {(roger ? "R " : "")}{tx}{Letter(kind)} {_sections[section - 1]}";
            }
            case (I3N3, N3Telemetry):
            {
                string text = "";
                foreach (int width in TelemetryBits) text += r.Get(width).ToString("X6", CultureInfo.InvariantCulture);
                return text.TrimStart('0');
            }
            case (I3N3, N3Wspr): return UnpackWspr(bits, r, calls, learn);
            case (I3Standard or I3StandardP, _): break;
            case (I3Rtty, _):
            {
                bool thanks = r.GetFlag();
                string? a = UnpackCall(r.Get(CallBits), calls), b = UnpackCall(r.Get(CallBits), calls);
                bool roger = r.GetFlag();
                int report = RttyReportBase + 10*r.Get(RttyReportBits), n = r.Get(RttyExchBits), state = n - RttyStateBase - 1;
                if (a is null || b is null) return null;
                string text = $"{(thanks ? "TU; " : "")}{a} {b}{(roger ? " R" : "")}";
                if (state >= 0 && state < _states.Length) return $"{text} {report} {_states[state]}";
                return n >= 1 && n < RttyStateBase ? $"{text} {report} {n:0000}" : text;
            }
            case (I3Nonstandard, _):
            {
                int n12 = r.Get(Hash12);
                var n = (ulong)r.GetLong(Call58Bits);
                var letters = new char[CallLen];
                for (int i = CallLen - 1; i >= 0; i--, n /= (ulong)HashChars.Length) letters[i] = HashChars[(int)(n%(ulong)HashChars.Length)];
                string full = new string(letters).Trim(), other = calls.Find(n12, Hash12);
                bool flip = r.GetFlag();
                int end = r.Get(NonstdReportBits);
                bool cq = r.GetFlag();
                if (learn) calls.Add(full);
                if (!flip && IsMine(n12, Hash12) && (other == UnknownCall || full == hisCall)) other = $"<{myCall}>";
                if (cq) return $"CQ {(flip ? other : full)}";
                return (flip ? $"{full} {other}" : $"{other} {full}") + NonstdEnds[end];
            }
            case (I3EuVhf, _):
            {
                int n12 = r.Get(Hash12), n22 = r.Get(Hash22);
                bool roger = r.GetFlag();
                int report = VhfReportBase + r.Get(VhfReportBits), serial = r.Get(VhfSerialBits), grid = r.Get(Grid6Bits);
                if (grid >= MaxGrid6) return null;
                string a = IsMine(n12, Hash12) ? $"<{myCall}>" : calls.Find(n12, Hash12);
                return $"{a} {calls.Find(n22, Hash22)} {(roger ? "R " : "")}{report}{serial:0000} {UnpackGrid6(grid, Subsquares)}";
            }
            default: return null;
        }

        // the standard message
        var words = new List<string>();
        for (int i = 0; i < 2; i++)
        {
            int n = r.Get(CallBits);
            bool affix = r.GetFlag();
            string? call = i == 0 && IsMine(n - Tokens, Hash22) ? $"<{myCall}>" : UnpackCall(n, calls);
            if (call is null) return null;
            if (i == 0 && call.StartsWith("CQ_", StringComparison.Ordinal)) call = "CQ " + call[3..];
            if (!IsHashed(call) && call is not ("DE" or "CQ") && !call.StartsWith("CQ ", StringComparison.Ordinal))
            {
                if (affix) call += i3 == I3Standard ? "/R" : "/P";
                if (learn) calls.Add(call);
            }
            words.Add(call);
        }
        bool rogered = r.GetFlag(), isCq = words[0] == "CQ" || words[0].StartsWith("CQ ", StringComparison.Ordinal);
        int last = r.Get(Grid4Bits);
        if (last <= MaxGrid4)
        {
            if (UnpackGrid4(last) is not { } grid || (isCq && rogered)) return null;
            words.Add(rogered ? "R " + grid : grid);
        }
        else
        {
            last -= MaxGrid4;
            if (isCq && last >= ReportRrr) return null;
            if (last >= ReportFirst)
            {
                last -= ReportOffset;
                if (last > ReportMax) last -= ReportWrap;
                words.Add((rogered ? "R" : "") + Report(last));
            }
            else if (last != ReportBlank) words.Add(last switch { ReportRrr => "RRR", ReportRr73 => "RR73", _ => "73" });
        }
        return string.Join(' ', words);
    }

    private static string? UnpackWspr(ReadOnlySpan<byte> bits, BitReader r, Callsigns calls, bool learn)
    {
        string Power(int n) => ((int)(n/WsprDbmScale + 0.5)).ToString(CultureInfo.InvariantCulture);
        bool first = bits[WsprKindBit] != 0, second = bits[WsprKindBit + 1] != 0;
        if (first && !second)                                 // <PJ4/K1ABC> FK52UD
        {
            string hashed = calls.Find(r.Get(Hash22), Hash22);
            return UnpackGrid6(r.Get(Grid6Bits), SubsquaresOpt) is { } square ? $"{hashed} {square}" : null;
        }
        if (UnpackCall(r.Get(CallBits), calls) is not { } call) return null;
        if (!first && !second)                                // K1ABC FN42 37
        {
            if (UnpackGrid4(r.Get(Grid4Bits)) is not { } grid) return null;
            if (learn) calls.Add(call);
            return $"{call} {grid} {Power(r.Get(WsprDbmBits))}";
        }
        int affix = r.Get(WsprPrefixBits);                    // PJ4/K1ABC 37 or K1ABC/VE3 37
        static string Text(int n, int least)
        {
            string text = "";
            for (; n > 0 || text.Length < least; n /= Alnum) text = CallChars2[n%Alnum] + text;
            return text;
        }
        string full;
        if (affix < WsprPrefixes) full = $"{Text(affix, 1)}/{call}";
        else
        {
            affix -= WsprPrefixes;
            if (affix >= Alnum*Alnum*Digits) return null;
            full = $"{call}/{(affix < Alnum*Alnum ? Text(affix, 1) : Text(affix/Digits, 2) + (char)('0' + affix%Digits))}";
        }
        if (learn) calls.Add(full);
        return $"{full} {Power(r.Get(WsprDbmBits))}";
    }

    // ---- a-priori information --------------------------------------------------------------

    /// <summary>What is known about messages from the state of the contact.</summary>
    public static List<Apriori> Known(string myCall, string hisCall, int qsoState)
    {
        var calls = new Callsigns();
        var list = new List<Apriori>();
        void Add(int type, string message, Func<int, bool> known) =>
            list.Add(new(type, Pack(message, calls), [.. Enumerable.Range(0, LdpcN).Select(i => known(i) ? (byte)1 : (byte)0)]));
        static bool InType(int i) => i is >= I3Bit and < MsgBits;
        foreach (int type in ApTypes[qsoState])
        {
            if (type == ApCq) { Add(type, "CQ K1ABC FN42", i => i < ApCallBits || InType(i)); continue; }
            if (myCall == "") continue;
            // as they are sent: a callsign that does not fit the standard form is hashed
            string start = $"{(IsStandardCall(myCall) ? myCall : $"<{myCall}>")} {(hisCall == "" ? ApDummyCall : hisCall)}";
            if (TypeOf(Pack($"{start} RRR", calls)).I3 != I3Standard) continue;
            if (type == ApMycall) Add(type, $"{start} RRR", i => i < ApCallBits || InType(i));
            else if (hisCall == "" || BaseCall(hisCall) is null) continue;
            else if (type == ApBothCalls) Add(type, $"{start} RRR", i => i < 2*ApCallBits || InType(i));
            else Add(type, $"{start} {type switch { ApRrr => "RRR", Ap73 => "73", _ => "RR73" }}", i => i < MsgBits);
        }
        return list;
    }
}
