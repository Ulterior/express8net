// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
namespace Express8Net;

/// <summary>How hard to search.</summary>
public enum DecodeDepth
{
    /// <summary>One stage, basic error correction.</summary>
    Fast = DepthFast,
    /// <summary>Three stages, stronger error correction.</summary>
    Normal = DepthNormal,
    /// <summary>Also weaker candidates, and harder error correction.</summary>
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
    /// <summary>Repeat the last stages with a corrected time refinement, which only adds messages. Not at depth Fast. Part of
    /// <see cref="ExtraDeep"/> at depth Deep.</summary>
    public bool RefineFix { get; init; }
    /// <summary>Use what is known about the contact to decode weaker signals.</summary>
    public bool Apriori { get; init; }
    /// <summary>Your callsign: for <see cref="Apriori"/>, and to recognise it when it is sent as a hash.</summary>
    public string MyCall { get; init; } = "";
    /// <summary>Callsign of the other station.</summary>
    public string HisCall { get; init; } = "";
    /// <summary>How far the contact has got, for <see cref="Apriori"/>.</summary>
    public QsoState QsoState { get; init; }
}

/// <summary>A decoded message.</summary>
/// <param name="Text">Decoded text.</param>
/// <param name="Snr">Signal-to-noise ratio in dB in 2500 Hz bandwidth, not below -24.</param>
/// <param name="TimeOffset">Start time in seconds relative to the nominal start, which is 0.5 s into the slot.</param>
/// <param name="Frequency">Frequency of the lowest tone in Hz.</param>
/// <param name="Sync">Strength of the synchronisation tones relative to the noise.</param>
/// <param name="Quality">Near 1 is a clean decode, near 0 or negative is marginal and more likely false.</param>
/// <param name="AprioriType">Type of a-priori information used, 0 if none.</param>
public sealed record Ft8Message(string Text, int Snr, float TimeOffset, float Frequency, float Sync, float Quality, int AprioriType);

/// <summary>How well each frequency matched the sync tones in the first search, for the curve in the spectrogram.</summary>
/// <param name="Match">Strength relative to the noise, for each bin of 3.125 Hz.</param>
/// <param name="FirstBin">Number of the first bin.</param>
/// <param name="Threshold">Strength from which on the decoder tries to decode.</param>
public sealed record SyncCurve(float[] Match, int FirstBin, float Threshold);

/// <summary>Decodes FT8 recordings of 15 s. Keep a decoder from slot to slot: it remembers callsigns. A decoder can only
/// decode one recording at a time; for several at once use several decoders.</summary>
/// <remarks>
/// At depth Normal and Deep there are three stages, like in WSJT-X while the audio is coming in: decode; subtract those
/// signals from fresh audio; decode what is left. Each decoding stage makes up to 3 passes of search, decode every
/// candidate, subtract the signals found. With RefineFix the last two stages are repeated. The second round starts again
/// from the decodes of the first stage, subtracts them with the corrected time refinement, and reports only messages
/// that the first round did not. The first round is not affected by it, so nothing it decodes can be lost. With ExtraDeep
/// the first round has the corrected refinement and the second round, at depth Deep, the other one.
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
    private readonly HashSet<int> _mine = [];                 // which of them this round knows
    private DecodeOptions _options = new();
    private List<Apriori>? _apriori;
    private int _low, _high;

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
        _band.Reset();
        Sync = null;
        _received.Span.CopyTo(_audio.Span);
        if (_options.Depth == DecodeDepth.Fast) Passes(PassesFast, SyncminNormal, _apriori, 0);
        else
        {
            Passes(PassesFull, _options.ExtraDeep ? SyncminTrack : SyncminEarly, null, 0);
            int early = _signals.Count;
            LastStages(early, false);
            // The second round would do nothing new if no signal of the first stage is refined.
            bool deep = _options.Depth == DecodeDepth.Deep, refined = _options.ExtraDeep || deep || _signals.Take(early).Any(s => !IsEarly(s));
            if ((_options.RefineFix || _options.ExtraDeep && deep) && refined) LastStages(early, true);
        }
        GC.KeepAlive(this);                                   // it owns the memory behind the pointers
        return [.. _messages];
    }

    /// <summary>Has the end of a signal arrived by the middle stage?</summary>
    private static bool IsEarly(Signal signal) => signal.Time - NominalStart < EarlyMaxDt;

    /// <summary>The middle and the full stage.</summary>
    /// <param name="early">How many signals the first stage found.</param>
    /// <param name="secondRound">Is this the second round?</param>
    private void LastStages(int early, bool secondRound)
    {
        bool extraDeep = _options.ExtraDeep, deep = _options.Depth == DecodeDepth.Deep, refine = extraDeep || deep, fix = extraDeep != secondRound;
        if (refine || !secondRound)                           // else this stage refines nothing, so it is the same in both rounds
        {
            _received.Span.CopyTo(_middle.Span);
            for (int i = 0; i < early; i++) if (IsEarly(_signals[i])) _subtractor.Remove(_middle.At + LeadIn, _signals[i], refine, fix);
        }
        // continue from there, with the end as received
        _received.Span.CopyTo(_audio.Span);
        _middle.Span[..(LeadIn + MiddleSamples)].CopyTo(_audio.Span);
        for (int i = 0; i < early; i++) if (!IsEarly(_signals[i])) _subtractor.Remove(_audio.At + LeadIn, _signals[i], true, fix);
        Passes(PassesFull, extraDeep ? SyncminTrack : deep ? SyncminDeep : SyncminNormal, _apriori, early, secondRound);
    }

    /// <summary>Decodes and subtracts the signals in the audio.</summary>
    /// <param name="count">Most passes to make.</param>
    /// <param name="threshold">Least strength of a candidate.</param>
    /// <param name="apriori">What is known about messages.</param>
    /// <param name="known">How many of the signals were already known at the start of this round.</param>
    /// <param name="secondRound">Is this the second round?</param>
    private void Passes(int count, float threshold, List<Apriori>? apriori, int known, bool secondRound = false)
    {
        float* audio = _audio.At + LeadIn;
        _mine.Clear();
        for (int i = 0; i < known; i++) _mine.Add(i);
        int foundBefore = 0;
        for (int pass = 1; pass <= count; pass++)
        {
            if (pass > 1 && _mine.Count == foundBefore) break;       // nothing new was subtracted
            if (pass > 1) foundBefore = _mine.Count;
            int depth = pass == 1 && _options.Depth == DecodeDepth.Deep ? DepthNormal : (int)_options.Depth;
            if (_search.Run(audio, _band, _low, _high, threshold, _options.QsoFrequency) is not { } candidates) return;
            if (Sync is null) { var (match, low) = _search.Curve; Sync = new(match, low, threshold); }

            candidates.RemoveAll(candidate => _band.WouldFail(candidate, depth, apriori is not null));
            var context = new PassContext(_band, depth, _options.ExtraDeep, Callsigns, apriori, _options.QsoFrequency);
            var results = new (Signal? Signal, Failure Failure)[candidates.Count];
            _workers.Run(candidates.Count, i =>
            {
                Candidate candidate = candidates[i];
                float level = _search.Noise[(int)MathF.Floor(candidate.Freq/SpecDf + 0.5f) - 1];
                Signal? signal = CandidateDecoder.OfThread.Decode(candidate, MathF.Pow(DbPerBel, BelPerDb*(level - BaseRefDb)), context, out Failure failure);
                results[i] = (signal, failure);
            });
            for (int i = 0; i < results.Length; i++)
            {
                var (signal, failure) = results[i];
                if (signal is null)
                {
                    if (failure != Failure.TryAgain) _band.RecordFailure(candidates[i], depth, failure);
                    continue;
                }
                Add(signal, secondRound);
                _subtractor.Remove(audio, signal);
            }
        }
    }

    /// <summary>Keeps a decoded signal if its message is new.</summary>
    private void Add(Signal signal, bool secondRound)
    {
        string text = MessageText.Unpack(signal.Bits, Callsigns, true, _options.MyCall, _options.HisCall) ?? "";
        // in the second round a <...> may read differently, so compare the message bits too
        int known = _texts.IndexOf(text);
        if (known < 0 && secondRound) known = _signals.FindIndex(s => s.Bits.AsSpan().SequenceEqual(signal.Bits));
        if (known >= 0)
        {
            _mine.Add(known);
            return;
        }
        if (_signals.Count >= MaxDecodes) return;
        _mine.Add(_signals.Count);
        _signals.Add(signal);
        _texts.Add(text);
        _messages.Add(new(text, (int)MathF.Round(signal.Snr, MidpointRounding.AwayFromZero), signal.Time - NominalStart, signal.Freq, signal.Sync,
            1 - (signal.Errors + signal.Distance)/QualScale, signal.Ap));
    }
}
