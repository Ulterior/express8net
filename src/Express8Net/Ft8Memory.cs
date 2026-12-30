// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
namespace Express8Net;

/// <summary>A message that was heard or is expected, see <see cref="Ft8Memory"/>. Standard ones have two callsigns, each with its /R or /P, and
/// what follows. The other kinds are only expected again as they were.</summary>
internal sealed class Text : IEquatable<Text>
{
    public const int Cq = 2*TokenCq;                          // a callsign with its /R or /P, as in the message
    private static readonly int _rr73 = Number(MessageText.Pack(WordRr73Example, new()), Grid4Bit, Grid4Bits);        // it is sent as a locator

    /// <summary>The three ways to end a contact.</summary>
    public static readonly int[] Ends = [_rr73, MaxGrid4 + Report73, MaxGrid4 + ReportRrr];

    public byte[] Bits { get; }
    public byte[] Tones { get; }
    /// <summary>Of the message, in a standard one the callsigns, and the locator or report.</summary>
    public int Type { get; }
    public int To { get; }
    public int From { get; }
    public int End { get; }
    public bool Standard { get; }
    public bool Roger { get; }

    public Text(byte[] bits, byte[] tones)
    {
        (Bits, Tones) = (bits, tones);
        Type = Number(bits, I3Bit, TypeBits);
        Standard = Type is I3Standard or I3StandardP;
        (To, From) = (Number(bits, 0, ApCallBits), Number(bits, ApCallBits, ApCallBits));
        Roger = bits[RogerBit] != 0;
        End = Number(bits, Grid4Bit, Grid4Bits);
    }

    /// <summary>A standard message.</summary>
    public static Text Of(int type, int to, int from, bool roger, int end)
    {
        var bits = new byte[MsgBits];
        Put(bits, 0, ApCallBits, to);
        Put(bits, ApCallBits, ApCallBits, from);
        bits[RogerBit] = (byte)(roger ? 1 : 0);
        Put(bits, Grid4Bit, Grid4Bits, end);
        Put(bits, I3Bit, TypeBits, type);
        return new(bits, LdpcCode.Tones(bits));
    }

    private static int Number(byte[] bits, int from, int count)
    {
        int n = 0;
        for (int i = from; i < from + count; i++) n = 2*n + bits[i];
        return n;
    }
    private static void Put(byte[] bits, int from, int count, int value) { for (int i = 0; i < count; i++) bits[from + i] = (byte)(value >> (count - 1 - i) & 1); }

    public bool HasLocator => End < MaxGrid4 && End != _rr73 && !Roger;
    public bool HasReport => End >= MaxGrid4 + ReportFirst;
    /// <summary>Is it to a station, and not CQ, DE or QRZ?</summary>
    public bool IsCall => To >= 2*Tokens;
    /// <summary>Is it from the same station?</summary>
    public bool HasSenderOf(Text other) => Standard ? other.Standard && other.From == From : Equals(other);

    public bool Equals(Text? other) => other is not null && Bits.AsSpan().SequenceEqual(other.Bits);
    public override bool Equals(object? other) => Equals(other as Text);
    public override int GetHashCode() => HashCode.Combine(Type, To, From, Roger, End);
}

/// <summary>Where and when a text was sent.</summary>
/// <param name="Text">The text.</param>
/// <param name="Freq">In Hz.</param>
/// <param name="Time">Start in s from the beginning of the recording.</param>
internal readonly record struct Heard(Text Text, float Freq, float Time);

/// <summary>Where to look for a station. Moved: not where it was heard last, but on the frequency of a partner.</summary>
internal readonly record struct Place(Heard Last, float Freq, bool Moved);

/// <summary>A message that was found. Clear: how far above chance it is, in standard deviations. Match: share of the symbols that fit. Power: of
/// the signal.</summary>
internal sealed record Find(Text Text, float Freq, float Time, float Clear, float Match, float Power);

/// <summary>What was heard in the last slots, to find messages that are expected from it. For a program that decodes slots that follow each
/// other: make one, and give it to every decoding, see <see cref="DecodeOptions.Memory"/>.</summary>
/// <remarks>
/// To read a message that can be anything, a signal has to be strong enough to tell its 91 bits. To tell whether a message that is
/// known already is there takes much less. So when the decoder is done with a slot and has subtracted all it has found, each station that
/// was heard at this time of the minute in the last 8 slots, and not now, is looked for in what is left, near its last frequency and
/// time, and on the frequency of its partner, where some go to call or to answer. These are the texts it may send:
/// what it has sent already;
/// to the stations it has called: RR73, 73, RRR, and R with a report if it has sent a locator, or another report if it has sent one,
/// because it may have changed;
/// CQ with its locator;
/// to those that have just called it: RR73, 73, RRR, and a report.
///
/// What was found goes into the memory as well. A station that is not there any more is not found again, whatever the memory says.
/// </remarks>
public sealed class Ft8Memory
{
    private readonly Dictionary<long, List<Heard>> _slots = [];

    /// <summary>Forgets everything, for another receiver or band.</summary>
    public void Clear() => _slots.Clear();

    private List<Heard> HeardIn(long slot) => _slots.GetValueOrDefault(slot) ?? [];

    /// <summary>Where to look for whom in this slot, when these signals were found.</summary>
    internal List<Place> PlacesFor(long slot, List<Signal> signals)
    {
        Text[] now = [.. signals.Select(signal => new Text(signal.Bits, signal.Tones))];
        var places = new List<Place>();
        for (int back = 2; back <= MemorySlots; back += 2)    // each station as it was heard last
        {
            foreach (Heard last in HeardIn(slot - back))
            {
                if (places.Count == MemoryStations) break;
                if (!places.Exists(p => last.Text.HasSenderOf(p.Last.Text) && MathF.Abs(p.Freq - last.Freq) < MemoryNear)) places.Add(new(last, last.Freq, false));
            }
        }
        places.RemoveAll(place => Array.Exists(now, place.Last.Text.HasSenderOf));
        foreach (Place place in places.ToArray()) AddPartners(slot, place.Last, places);
        return places;
    }

    /// <summary>Adds the frequencies where its partners were heard sending in the last slots: those it has called, and those that have called
    /// it.</summary>
    private void AddPartners(long slot, Heard last, List<Place> places)
    {
        Text text = last.Text;
        if (!text.Standard) return;
        for (int back = 1; back <= MemoryAnswers; back += 2)
        {
            foreach (var (other, freq, _) in HeardIn(slot - back))
            {
                if (places.Count == MemoryStations) return;
                if (!other.Standard || other.From != text.To && other.To != text.From) continue;
                if (!places.Exists(p => p.Last.Text.Standard && p.Last.Text.From == text.From && MathF.Abs(p.Freq - freq) <= MemoryDf*MemoryHz)) places.Add(new(last, freq, true));
            }
        }
    }

    /// <summary>What the station that was heard with this text may send, and whether that is a report that it has not sent yet.</summary>
    internal List<(Text Text, bool Report)> Expect(long slot, Text last)
    {
        var list = new List<(Text, bool)>();
        var known = new HashSet<Text>();
        int me = last.From;
        void Add(Text text, bool report) { if (list.Count < MemoryTexts && known.Add(text)) list.Add((text, report)); }
        void AddEnds(int to) { foreach (int end in Text.Ends) Add(Text.Of(last.Type, to, me, false, end), false); }
        void AddReports(int to, bool roger)
        {
            for (int db = MemoryReportMin; db <= MemoryReportMax; db++) Add(Text.Of(last.Type, to, me, roger, MaxGrid4 + ReportOffset + db), true);
        }

        if (!last.Standard)
        {
            Add(last, false);
            return list;
        }
        int? locator = null, cq = null;
        // whom it has called. Asked, Told: does it get an R with a report next, or a report?
        var partners = new List<(int Call, bool Asked, bool Told)>();
        for (int back = 2; back <= MemorySlots; back += 2)    // what it has sent
        {
            foreach (var (text, _, _) in HeardIn(slot - back))
            {
                if (!text.Standard || text.From != me) continue;
                Add(text, false);
                if (text.HasLocator) locator = text.End;
                if (!text.IsCall)
                {
                    cq ??= text.To;
                    continue;
                }
                int i = partners.FindIndex(p => p.Call == text.To);
                if (i < 0)
                {
                    if (partners.Count == MemoryPartners) continue;
                    i = partners.Count;
                    partners.Add((text.To, false, false));
                }
                var (call, asked, told) = partners[i];
                partners[i] = (call, asked || text.HasLocator && back <= MemorySlots/2 || text.HasReport && text.Roger, told || text.HasReport && !text.Roger);
            }
        }
        foreach (var partner in partners) AddEnds(partner.Call);
        if (locator is not null) Add(Text.Of(last.Type, cq ?? Text.Cq, me, false, locator.Value), false);
        for (int back = 1; back <= MemoryAnswers; back += 2)  // who has called it
        {
            foreach (var (text, _, _) in HeardIn(slot - back))
            {
                if (!text.Standard || text.To != me) continue;
                AddEnds(text.From);
                if (text.HasLocator) AddReports(text.From, false);
                else if (text.HasReport && !text.Roger) AddReports(text.From, true);
            }
        }
        foreach (var (call, asked, told) in partners)
        {
            if (asked) AddReports(call, true);
            if (told) AddReports(call, false);
        }
        return list;
    }

    /// <summary>Keeps the signals of this slot and what was found at the places, null where nothing was. Returns the finds that count.</summary>
    internal List<Find> Keep(long slot, List<Signal> signals, List<Place> places, Find?[] finds)
    {
        List<Heard> now = [.. signals.Select(s => new Heard(new(s.Bits, s.Tones), s.Freq, s.Time))];
        var kept = new List<Find>();
        var found = new HashSet<int>();                       // the callsigns
        for (int i = 0; i < finds.Length; i++)
        {
            Text last = places[i].Last.Text;
            if (finds[i] is not { } find || places[i].Moved && found.Contains(last.From)) continue;  // a station that was found near its last frequency has not moved
            if (last.Standard) found.Add(last.From);
            if (now.Exists(heard => heard.Text.Equals(find.Text))) continue;                       // a station at two places
            now.Add(new(find.Text, find.Freq, find.Time));
            kept.Add(find);
        }
        _slots[slot] = now;
        foreach (long old in _slots.Keys.Where(old => old <= slot - MemorySlots || old > slot).ToArray()) _slots.Remove(old);
        return kept;
    }
}
