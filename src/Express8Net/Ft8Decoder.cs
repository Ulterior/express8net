// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
namespace Express8Net;

/// <summary>How hard to search.</summary>
public enum DecodeDepth
{
    /// <summary>One stage, basic error correction.</summary>
    Fast = DepthFast,
    /// <summary>Three stages, stronger error correction.</summary>
    Normal = DepthNormal,
    /// <summary>All of that, then weaker candidates and harder error correction on what is left.</summary>
    Deep = DepthDeep
}

/// <summary>How far a contact has got, for a-priori decoding.</summary>
public enum QsoState
{
    /// <summary>Calling CQ, or listening.</summary>
    Calling,
    /// <summary>Replying to a call.</summary>
    Replying,
    /// <summary>Sending a report.</summary>
    Report,
    /// <summary>Sending R and a report.</summary>
    RogerReport,
    /// <summary>Sending RRR or RR73.</summary>
    Rogers,
    /// <summary>Sending 73.</summary>
    Signoff
}

/// <summary>Settings of <see cref="Ft8Decoder"/>.</summary>
public sealed record DecodeOptions
{
    /// <summary>How hard to search.</summary>
    public DecodeDepth Depth { get; init; } = DecodeDepth.Normal;
    /// <summary>Lower end of the band to search in Hz, for the lowest tone of a signal. Not below 100.</summary>
    public int LowFrequency { get; init; } = BandLow;
    /// <summary>Upper end of the band to search in Hz. Not above 4910.</summary>
    public int HighFrequency { get; init; } = BandHigh;
    /// <summary>Signals within 10 Hz of this frequency are tried first.</summary>
    public int QsoFrequency { get; init; } = QsoFreq;
    /// <summary>Decode weaker signals. This takes longer, and needs depth Normal or Deep.</summary>
    public bool ExtraDeep { get; init; }
    /// <summary>At depth Normal, one more stage with a corrected time refinement, which only adds messages.</summary>
    public bool RefineFix { get; init; }
    /// <summary>Use what is known about the contact to decode weaker signals.</summary>
    public bool Apriori { get; init; }
    /// <summary>Your callsign: for <see cref="Apriori"/>, and to recognise it when it is sent as a hash.</summary>
    public string MyCall { get; init; } = "";
    /// <summary>Callsign of the other station.</summary>
    public string HisCall { get; init; } = "";
    /// <summary>How far the contact has got, for <see cref="Apriori"/>.</summary>
    public QsoState QsoState { get; init; }
    /// <summary>For slots that follow each other: also look for messages that are expected from what was heard in the slots before. The same for
    /// all slots, which have to be decoded one after the other; null for not doing that. Set <see cref="Slot"/>, too.</summary>
    public Ft8Memory? Memory { get; init; }
    /// <summary>With <see cref="Memory"/>: the number of this slot, for example its UTC time in seconds divided by 15. The next one has the next
    /// number.</summary>
    public long? Slot { get; init; }
}

/// <summary>A decoded message.</summary>
/// <param name="Text">Decoded text.</param>
/// <param name="Snr">Signal-to-noise ratio in dB in 2500 Hz bandwidth, not below -24.</param>
/// <param name="TimeOffset">Start time in seconds relative to the nominal start, which is 0.5 s into the slot.</param>
/// <param name="Frequency">Frequency of the lowest tone in Hz.</param>
/// <param name="Sync">Strength of the synchronisation tones relative to the noise. If expected: how far it is above chance, in standard
/// deviations.</param>
/// <param name="Quality">Near 1 is a clean decode, near 0 or negative is marginal and more likely false. If expected: share of
/// the symbols whose strongest tone is the right one.</param>
/// <param name="AprioriType">Type of a-priori information used, 0 if none.</param>
/// <param name="ExtraDeep">Only the extra deep steps found it.</param>
/// <param name="Expected">It was only found because the memory expected it, see <see cref="DecodeOptions.Memory"/>.</param>
public sealed record Ft8Message(string Text, int Snr, float TimeOffset, float Frequency, float Sync, float Quality, int AprioriType, bool ExtraDeep = false,
    bool Expected = false);

/// <summary>How well each frequency matched the sync tones in the first search, for the curve in the spectrogram.</summary>
/// <param name="Match">Strength relative to the noise, for each bin of 3.125 Hz.</param>
/// <param name="FirstBin">Number of the first bin.</param>
/// <param name="Threshold">Strength from which on the decoder tries to decode.</param>
public sealed record SyncCurve(float[] Match, int FirstBin, float Threshold);

/// <summary>Decodes FT8 recordings of 15 s. Keep a decoder from slot to slot: it remembers callsigns. A decoder can only
/// decode one recording at a time; for several at once use several decoders.</summary>
/// <remarks>
/// Depth Normal has three stages, like WSJT-X while the audio is coming in: decode; subtract those signals from fresh
/// audio; decode what is left. Each decoding stage makes up to 3 passes of search, decode every candidate, subtract the
/// signals found. For everything beyond depth Normal more stages follow: all signals found so far are taken out of fresh
/// audio, with the corrected time refinement, and then what is left is decoded. ExtraDeep has one with the channel tracker, and
/// then one more with a longer filter for the subtraction, which leaves more of the stations that are almost on top of another
/// one. Depth Deep has one with its own methods, after those. Before the last stage of ExtraDeep the amplitudes of all stations
/// that overlap are found together, and the tracker looks once more. These stages only add messages, so nothing that depth Normal
/// decodes can be lost. With a memory it looks at last for messages that are expected from the slots before.
///
/// The methods that came last (single tones that are hit and different noise in each tone at once; and the noise level that also
/// follows the edges of a receiver's filter) find more, but if their signals were subtracted at once, the older stages would see other
/// audio, and miss some of what they find now. So these signals wait until the last stage, and nothing is lost.
///
/// All candidates of a pass see the same audio, so they are decoded in parallel. Their results are then used in the order
/// of the candidates, so the messages do not depend on the number of threads.
/// </remarks>
public sealed unsafe class Ft8Decoder
{
    /// <summary>Samples per second of the recordings.</summary>
    public const int SampleRate = Constants.SampleRate;
    /// <summary>Samples of a slot of 15 s.</summary>
    public const int SlotSamples = Constants.SlotSamples;

    private readonly Workers _workers;
    private readonly Band _band = new();
    private readonly Search _search;
    private readonly Subtractor _subtractor;
    // The audio as received, as it is in this stage, and as it was after the middle stage.
    private readonly Memory<float> _received = new(AudioLength), _audio = new(AudioLength), _middle = new(AudioLength);
    private readonly List<Signal> _signals = [];              // what was found so far
    private readonly List<string> _texts = [];
    private readonly List<Ft8Message> _messages = [];
    private int _refined;                                     // for how many of the signals a start has been looked for
    private readonly List<(Signal Signal, string Text)> _extras = [];    // signals that only the methods that came last have found, see above
    private readonly HashSet<int> _mine = [];                 // which of them this stage knows
    private DecodeOptions _options = new();
    private List<Apriori>? _apriori;
    private int _low, _high;

    private enum Stage
    {
        Normal,                                               // one of depth 1 or 2
        Beyond,                                               // one more with the methods of depth 3, or with the corrected time refinement
        Tracker,                                              // one more with the channel tracker, ...
        TrackerLong,                                          //   ... after that with the longer filter for the subtraction, too, ...
        Last                                                  //   ... and once more, after a cleaner subtraction of the stations that overlap
    }
    private static bool Tracks(Stage stage) => stage >= Stage.Tracker;

    /// <summary>Makes a decoder.</summary>
    /// <param name="threads">Number of threads to use, by default 4 or the number of processors if that is lower.</param>
    /// <param name="callsigns">A table of callsigns to use instead of a new one.</param>
    public Ft8Decoder(int? threads = null, Callsigns? callsigns = null)
    {
        int count = threads ?? Math.Min(DefaultThreads, Environment.ProcessorCount);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1, nameof(threads));
        _workers = new(count);
        _search = new(_workers);
        _subtractor = new(_workers);
        Callsigns = callsigns ?? new();
    }

    /// <summary>The callsigns heard so far. They stay from one recording to the next.</summary>
    public Callsigns Callsigns { get; }

    /// <summary>The match with the sync tones in the last recording, or null.</summary>
    public SyncCurve? Sync { get; private set; }

    /// <summary>Decodes one slot of 15 s, from the slot boundary on (seconds 0, 15, 30 or 45).</summary>
    /// <param name="samples">Mono, 12000 samples per second. A shorter recording is filled up with silence, a longer one is
    /// cut.</param>
    /// <param name="options">Settings.</param>
    /// <returns>At most 200 messages, in the order they were decoded.</returns>
    public IReadOnlyList<Ft8Message> Decode(ReadOnlySpan<short> samples, DecodeOptions? options = null)
    {
        Span<float> received = Received(samples.Length);
        for (int i = 0; i < received.Length; i++) received[i] = samples[i];
        return Decode(options);
    }

    /// <summary>Decodes one slot of 15 s, with samples from -1 to 1.</summary>
    /// <inheritdoc cref="Decode(ReadOnlySpan{short}, DecodeOptions?)"/>
    public IReadOnlyList<Ft8Message> Decode(ReadOnlySpan<float> samples, DecodeOptions? options = null)
    {
        Span<float> received = Received(samples.Length);
        for (int i = 0; i < received.Length; i++) received[i] = samples[i]*SampleMax;
        return Decode(options);
    }

    private Span<float> Received(int length)
    {
        Span<float> slot = _received.Span.Slice(LeadIn, SlotSamples);         // before and after it there is always silence
        length = Math.Min(length, SlotSamples);
        slot[length..].Clear();
        return slot[..length];
    }

    private void SetOptions(DecodeOptions options)
    {
        if (!Enum.IsDefined(options.Depth)) throw new ArgumentOutOfRangeException(nameof(options), $"unknown depth {options.Depth}");
        if (options.ExtraDeep && options.Depth == DecodeDepth.Fast) throw new ArgumentOutOfRangeException(nameof(options), "ExtraDeep needs depth Normal or Deep");
        if (!Enum.IsDefined(options.QsoState)) throw new ArgumentOutOfRangeException(nameof(options), $"unknown state of the contact {options.QsoState}");
        if (options.Memory is not null && options.Slot is null) throw new ArgumentException("Memory needs the number of the slot", nameof(options));
        (_low, _high) = (options.LowFrequency, options.HighFrequency);
        if (_low > _high) throw new ArgumentOutOfRangeException(nameof(options), $"the band from {_low} to {_high} Hz is empty");
        int width = Math.Min(_high - _low, BandMinWidth);      // keep clear of the edges of the filter
        if (_low < BandLowLimit) (_low, _high) = (BandLowLimit, Math.Max(_high, BandLowLimit + width));
        if (_high > BandHighLimit) (_low, _high) = (Math.Min(_low, BandHighLimit - width), BandHighLimit);
        _options = options with { MyCall = options.MyCall.Trim().ToUpperInvariant(), HisCall = options.HisCall.Trim().ToUpperInvariant() };
    }

    private Ft8Message[] Decode(DecodeOptions? options)
    {
        SetOptions(options ?? new());
        if (_options.MyCall != "") Callsigns.Add(_options.MyCall);
        if (_options.HisCall != "") Callsigns.Add(_options.HisCall);
        _apriori = _options.Apriori ? MessageText.Known(_options.MyCall, _options.HisCall, (int)_options.QsoState) : null;
        _signals.Clear();
        _texts.Clear();
        _messages.Clear();
        _extras.Clear();
        _refined = 0;
        _band.Reuse = ReuseChange;
        _band.Reset();
        Sync = null;
        _received.Span.CopyTo(_audio.Span);
        if (_options.Depth == DecodeDepth.Fast) Passes(PassesFast, SyncminNormal, _apriori, 0);
        else
        {
            Passes(PassesFull, SyncminEarly, null, 0);
            FullStage();
            if (_options.ExtraDeep)
            {
                OneMoreStage(Stage.Tracker);
                OneMoreStage(Stage.TrackerLong);
            }
            // the tracker misses a few messages that the methods of depth 3 find
            if (_options.Depth == DecodeDepth.Deep || _options.RefineFix && !_options.ExtraDeep) OneMoreStage(Stage.Beyond);
            if (_options.ExtraDeep) LastStage();
        }
        Ft8Message[] messages = Merged();
        if (_options is { Memory: { } memory, Slot: { } slot }) messages = [.. messages, .. Expected(memory, slot)];
        GC.KeepAlive(this);                                   // it owns the memory behind the pointers
        return messages;
    }

    private static float PowerOf(float[] noise, float freq) => MathF.Pow(DbPerBel, BelPerDb*(noise[(int)MathF.Floor(freq/SpecDf + 0.5f) - 1] - BaseRefDb));

    /// <summary>The messages that are expected from the slots before and are in what is left of the recording.</summary>
    private Ft8Message[] Expected(Ft8Memory memory, long slot)
    {
        List<Place> places = memory.PlacesFor(slot, _signals);
        // for the spectrum and the noise
        if (places.Count > 0 && _search.Run(_audio.At + LeadIn, _band, _low, _high, SyncminNormal, _options.QsoFrequency) is null) places = [];
        var finds = new Find?[places.Count];
        _workers.Run(finds.Length, i => finds[i] = ExpectedFinder.OfThread.Look(_band, places[i], memory.Expect(slot, places[i].Last.Text)));
        return [.. memory.Keep(slot, _signals, places, finds).Select(find =>
        {
            string text = MessageText.Unpack(find.Text.Bits, Callsigns, true, _options.MyCall, _options.HisCall) ?? "";
            float snr = MathF.Max(CandidateDecoder.SnrOf(find.Power, PowerOf(_search.Noise, find.Freq)), SnrMin);
            return new Ft8Message(text, Rounded(snr), find.Time - NominalStart, find.Freq, find.Clear, find.Match, 0, Expected: true);
        })];
    }
    private static int Rounded(float snr) => (int)MathF.Round(snr, MidpointRounding.AwayFromZero);

    /// <summary>A callsign that was &lt;...&gt; at first can be known later in the slot, so a message can be there twice, with the
    /// same bits but another text. Both are subtracted, because taking out what is left of the signal uncovers others. Here the
    /// first one stays, with the newer text.</summary>
    private Ft8Message[] Merged()
    {
        var merged = new List<(byte[] Bits, Ft8Message Message)>();
        for (int i = 0; i < _messages.Count; i++)
        {
            byte[] bits = _signals[i].Bits;
            int first = merged.FindIndex(m => m.Bits.AsSpan().SequenceEqual(bits));
            if (first < 0) merged.Add((bits, _messages[i]));
            else merged[first] = (bits, merged[first].Message with { Text = _messages[i].Text });
        }
        return [.. merged.Select(m => m.Message)];
    }

    /// <summary>Has the end of a signal arrived by the middle stage?</summary>
    private static bool IsEarly(Signal signal) => signal.Time - NominalStart < EarlyMaxDt;

    /// <summary>The middle and the full stage of depth 2, after the first one.</summary>
    private void FullStage()
    {
        int early = _signals.Count;
        _received.Span.CopyTo(_middle.Span);
        for (int i = 0; i < early; i++) if (IsEarly(_signals[i])) _subtractor.Remove(_middle.At + LeadIn, _signals[i]);
        // continue from there, with the end as received
        _received.Span.CopyTo(_audio.Span);
        _middle.Span[..(LeadIn + MiddleSamples)].CopyTo(_audio.Span);
        for (int i = 0; i < early; i++) if (!IsEarly(_signals[i])) _subtractor.Remove(_audio.At + LeadIn, _signals[i], true);
        Passes(PassesFull, SyncminNormal, _apriori, early);
    }

    /// <summary>What goes beyond depth 2, on what is left of the recording.</summary>
    private void OneMoreStage(Stage stage)
    {
        _band.Reuse = ReuseChangeDeep;
        RemoveAll(stage == Stage.TrackerLong);
        Passes(PassesFull, Tracks(stage) ? SyncminTrack : _options.Depth == DecodeDepth.Deep ? SyncminDeep : SyncminNormal, _apriori, 0, stage);
    }

    /// <summary>Takes all signals out of fresh audio, and finds the starts that are not known yet.</summary>
    private void RemoveAll(bool longer)
    {
        _received.Span.CopyTo(_audio.Span);
        foreach (Signal signal in _signals) signal.Start = _subtractor.Remove(_audio.At + LeadIn, signal, true, true, signal.Start, longer);
        _refined = _signals.Count;
    }

    /// <summary>The last stage of ExtraDeep.</summary>
    private void LastStage()
    {
        foreach (var (signal, text) in _extras)               // now they take part, too
        {
            if (Find(signal, text, true) < 0 && _signals.Count < MaxDecodes) Keep(signal, text, true);
        }
        if (_refined < _signals.Count) RemoveAll(false);
        _received.Span.CopyTo(_audio.Span);
        _band.Reuse = ReuseChangeLast;
        _subtractor.RemoveTogether(_audio.At + LeadIn, _signals);
        Passes(PassesFull, SyncminTrack, _apriori, 0, Stage.Last);
    }

    /// <summary>Decodes and subtracts the signals in the audio.</summary>
    /// <param name="count">Most passes to make.</param>
    /// <param name="threshold">Least strength of a candidate.</param>
    /// <param name="apriori">What is known about messages.</param>
    /// <param name="known">How many of the signals were already known at the start.</param>
    /// <param name="stage">See there.</param>
    private void Passes(int count, float threshold, List<Apriori>? apriori, int known, Stage stage = Stage.Normal)
    {
        bool track = Tracks(stage), longer = stage == Stage.TrackerLong, lower = _options.ExtraDeep && stage != Stage.Normal;
        int full = stage != Stage.Normal ? (int)_options.Depth : Math.Min((int)_options.Depth, DepthNormal);
        float* audio = _audio.At + LeadIn;
        _mine.Clear();
        for (int i = 0; i < known; i++) _mine.Add(i);
        int foundBefore = 0;
        for (int pass = 1; pass <= count; pass++)
        {
            if (pass > 1 && _mine.Count == foundBefore) break;       // nothing new was subtracted
            if (pass > 1) foundBefore = _mine.Count;
            int depth = pass == 1 && track ? DepthNormal : full, method = track ? TriedTracker + depth : depth;
            if (_search.Run(audio, _band, _low, _high, threshold, _options.QsoFrequency) is not { } candidates) return;
            if (Sync is null) { var (match, low) = _search.Curve; Sync = new(match, low, threshold); }

            candidates.RemoveAll(candidate => _band.WouldFail(candidate, method, apriori is not null));
            var context = new PassContext(_band, depth, track, Callsigns, apriori, _options.QsoFrequency);
            var results = new (Signal? Signal, Failure Failure)[candidates.Count];
            _workers.Run(candidates.Count, i =>
            {
                Candidate candidate = candidates[i];
                float printed = PowerOf(_search.Noise, candidate.Freq);
                var noise = new Noise(printed, lower ? MathF.Min(printed, PowerOf(_search.NoiseInParts, candidate.Freq)) : printed);
                bool again = track && depth == DepthDeep && _band.WouldFail(candidate, TriedTracker + DepthNormal, apriori is not null);
                Signal? signal = CandidateDecoder.OfThread.Decode(candidate, noise, again, context, out Failure failure);
                results[i] = (signal, failure);
            });
            for (int i = 0; i < results.Length; i++)
            {
                var (signal, failure) = results[i];
                if (signal is null)
                {
                    if (failure != Failure.TryAgain) _band.RecordFailure(candidates[i], method, failure);
                    continue;
                }
                if (signal.Extra is not (Failure.None or Failure.TryAgain)) _band.RecordFailure(candidates[i], method, signal.Extra);
                if (signal.Extra == Failure.None || stage == Stage.Last) _subtractor.Remove(audio, signal, longer: longer);
                Add(signal, stage);
            }
        }
    }

    /// <summary>The number of a message that is known already, or -1. bits: beyond depth 2 a &lt;...&gt; may read differently, so compare
    /// the message bits too.</summary>
    private int Find(Signal signal, string text, bool bits)
    {
        for (int i = 0; i < _signals.Count; i++) if (_texts[i] == text || bits && IsSame(_signals[i], signal)) return i;
        return -1;
    }

    private static bool IsSame(Signal one, Signal other) => one.Bits.AsSpan().SequenceEqual(other.Bits);

    /// <summary>Keeps a decoded signal if its message is new.</summary>
    private void Add(Signal signal, Stage stage)
    {
        string text = MessageText.Unpack(signal.Bits, Callsigns, true, _options.MyCall, _options.HisCall) ?? "";
        bool beyond = stage != Stage.Normal;
        int known = Find(signal, text, beyond);
        if (known >= 0 && beyond && IsSame(_signals[known], signal))      // it may know the callsign
        {
            _texts[known] = text;
            _messages[known] = _messages[known] with { Text = text };
        }
        if (signal.Extra != Failure.None && stage != Stage.Last)
        {
            if (known < 0 && !_extras.Exists(extra => IsSame(extra.Signal, signal))) _extras.Add((signal, text));
            return;
        }
        if (known < 0 && _signals.Count >= MaxDecodes) return;
        _mine.Add(known < 0 ? _signals.Count : known);
        if (known < 0) Keep(signal, text, Tracks(stage));
    }

    /// <summary>A new signal, and what is reported about it.</summary>
    private void Keep(Signal signal, string text, bool extraDeep)
    {
        _signals.Add(signal);
        _texts.Add(text);
        _messages.Add(new(text, Rounded(signal.Snr), signal.Time - NominalStart, signal.Freq, signal.Sync,
            1 - (signal.Errors + signal.Distance)/QualScale, signal.Ap, extraDeep));
    }
}
