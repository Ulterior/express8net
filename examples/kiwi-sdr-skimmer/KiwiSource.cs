// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace KiwiSdrSkimmer;

/// <summary>A KiwiSDR receiver on the internet. PortGiven: its address had a port.</summary>
internal sealed partial record Receiver(string Host, int Port, bool Secure, bool PortGiven)
{
    [GeneratedRegex(@"^(?:(?<scheme>https?|wss?)://)?(?<host>[^:/?#\s]+)(?::(?<port>\d{1,5}))?(?:[/?#].*)?$")]
    private static partial Regex Form { get; }

    /// <summary>An address as in the browser. With http:// and no port it means port 80; a bare host the KiwiSDR's own port. What
    /// follows the port, as in links copied from a receiver's page, is ignored. Null if it is no address.</summary>
    public static Receiver? Parse(string text)
    {
        Match match = Form.Match(text.Trim());
        if (!match.Success) return null;
        string scheme = match.Groups["scheme"].Value;
        bool secure = scheme is "https" or "wss", given = match.Groups["port"].Success;
        int port = given ? int.Parse(match.Groups["port"].Value, CultureInfo.InvariantCulture) : secure ? HttpsPort : scheme != "" ? HttpPort : KiwiPort;
        return port is > 0 and <= MaxPort ? new(match.Groups["host"].Value, port, secure, given) : null;
    }

    public string Label => $"{Host}:{Port}";
    public bool IsSame(Receiver? other) => other is not null && (Host, Port, Secure) == (other.Host, other.Port, other.Secure);
}

/// <summary>What to receive. Password: only sent to the address.</summary>
internal sealed record KiwiSettings(Receiver? Address, double FreqKhz, int CentreHz, int WidthHz, string User, string Password);

/// <summary>15 s of audio for the decoder.</summary>
/// <param name="Start">Start of the slot, UTC.</param>
/// <param name="Coverage">Part of the slot that has audio.</param>
/// <param name="Level">Mean S-meter reading, dBm.</param>
/// <param name="Delay">Of the audio in s, already corrected in this slot.</param>
/// <param name="Receiver">Its label.</param>
/// <param name="Samples">12000 per second.</param>
internal sealed record Slot(DateTime Start, double Coverage, double Level, double Delay, string Receiver, short[] Samples);

/// <summary>A KiwiSDR receiver as the source of 15 s slots.</summary>
/// <remarks>
/// Protocol, as in the KiwiSDR project's own client (github.com/jks-prv/kiwiclient):
///   ws://HOST:PORT/time/SND
///   -> SET auth t=kiwi p=            (t=prot p=PASSWORD with a password)
///   from there: "MSG" and a byte, then name=value name=value ...
///        audio_rate=N    -> SET AR OK in=N out=44100
///        sample_rate=R   -> the settings of the receiver
///        too_busy, badp, down, redirect: refused
///   and "SND", flags (1 byte), sequence number (4), S-meter (2, big-endian), then the samples:
///        16 bits, big-endian, or IMA ADPCM with 4 bits
///   -> SET keepalive, once a second
///
/// Timing: the audio has no time stamps, so a sample's time is an anchor plus the number of samples before it. Audio can
/// arrive late but never early. So the anchor follows the earliest arrivals: audio earlier than expected moves it back at
/// once; it moves forward only if everything in a window of WindowMs came late, by more than DriftS (the receiver's clock
/// is slower than it says) or GapS (audio is missing). Samples go into the slot at their own time, so a gap stays silent
/// and what follows is not shifted. Small corrections wait for the next slot, because a jump in the middle of a signal
/// makes it weaker.
///
/// What delays all the audio, the receiver's buffer and the network, cannot be seen from this. The program finds it from the
/// time offsets of the messages, and SetDelay corrects it.
///
/// With a list, any failure moves on to the next receiver, in random order; the address given is tried first. A slot never
/// holds audio of two receivers.
///
/// All members are for one thread, and onSlot is called on it too: it should not decode there, that would hold up the audio.
/// </remarks>
internal sealed class KiwiSource(KiwiSettings settings, Receiver[] list, Action<Slot> onSlot)
{
    private enum State { Stopped, WaitRetry, Connecting, WaitAudio, Streaming }

    private Receiver _now = settings.Address ?? list[0];
    private bool _otherPortTried, _picked, _anyAudio, _greeted;
    private int _redirects, _next, _tried;
    private State _state;
    private Connection? _connection;
    private Task _closing = Task.CompletedTask;
    private long _retryAt, _connectAt, _audioAt, _keepaliveAt, _backoff = BackoffMinMs;    // ms
    private double _offsetKhz, _rangeKhz;                     // a converter in front of the receiver; its highest frequency
    private double _sampleRate;
    private int _step, _lastSample;                           // ADPCM

    // timing
    private bool _anchored;
    private double _anchor, _leastLate, _delay;
    private long _received, _windowAt;

    // the slot being filled: number, next position and samples placed
    private short[] _slot = new short[SlotSamples];
    private long _slotNo = -1, _closedNo = -1;
    private int _pos, _placed, _levels;
    private double _levelSum;

    private static long NowMs => Stopwatch.GetTimestamp()/(Stopwatch.Frequency/MsPerS);
    private static double UtcNow => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;
    private static void Say(string text) => Log.Say(text);

    // ---- slots -----------------------------------------------------------------------------

    private void CloseSlot()
    {
        if (_slotNo < 0) return;
        _closedNo = _slotNo;
        _slotNo = -1;
        double coverage = Math.Min((double)_placed/SlotSamples, 1);
        DateTime start = DateTime.UnixEpoch.AddSeconds(_closedNo*SlotSeconds);
        if (coverage < CoverMin)
        {
            Log.Write(start, (LogKind.Skip, string.Create(CultureInfo.InvariantCulture, $"receiver={_now.Label} received={coverage:F2}, too little")));
            return;
        }
        onSlot(new(start, coverage, _levels > 0 ? _levelSum/_levels : 0, _delay, _now.Label, _slot));
        _slot = new short[SlotSamples];
    }

    private void AddSamples(ReadOnlySpan<short> samples, double level)
    {
        double rate = _sampleRate > 0 ? _sampleRate : SampleRate, now = UtcNow;
        int n = samples.Length;
        if (!_anchored) (_anchor, _received, _anchored, _leastLate, _windowAt) = (now - n/rate, 0, true, double.PositiveInfinity, NowMs);
        double late = now - (_anchor + (_received + n)/rate);
        if (late < 0)
        {
            _anchor += late;
            late = 0;
        }
        _leastLate = Math.Min(_leastLate, late);
        if (NowMs - _windowAt >= WindowMs)
        {
            if (_leastLate > GapS) Say(string.Create(CultureInfo.InvariantCulture, $"{_now.Label}: {_leastLate:F1} s of audio are missing"));
            if (_leastLate > DriftS) _anchor += _leastLate;
            (_leastLate, _windowAt) = (double.PositiveInfinity, NowMs);
        }
        double time = _anchor + _received/rate - _delay;
        _received += n;
        long no = (long)Math.Floor(time/SlotSeconds);
        int pos = (int)Math.Round((time - (double)no*SlotSeconds)*SampleRate);
        double slip = (double)(no - _slotNo)*SlotSamples + pos - _pos;       // against the end of the last samples
        if (_slotNo >= 0 && _pos < SlotSamples && Math.Abs(slip) < SlipS*SampleRate) (no, pos) = (_slotNo, _pos);
        for (int i = 0; i < n; i++, pos++)
        {
            if (pos >= SlotSamples)                           // the next slot starts at its exact time
            {
                pos = (int)Math.Round((time + i/rate - (double)(no + 1)*SlotSeconds)*SampleRate);
                if (pos < 0)
                {
                    pos = SlotSamples;
                    continue;
                }
                no++;
            }
            if (no != _slotNo)
            {
                if (no < _slotNo || no <= _closedNo) continue;       // the anchor went back over the end of a slot
                CloseSlot();
                (_slotNo, _placed, _levelSum, _levels) = (no, 0, 0, 0);
                Array.Clear(_slot);
            }
            _slot[pos] = samples[i];
            _placed++;
            _pos = pos + 1;
        }
        _levelSum += level;
        _levels++;
    }

    /// <summary>The audio of this receiver arrives so late, in s. Corrects the slot being received, too.</summary>
    public void SetDelay(string receiver, double delay)
    {
        if (_state == State.Stopped || receiver != _now.Label || Math.Abs(delay) > DelayMax) return;
        int later = (int)Math.Round((delay - _delay)*SampleRate);
        _delay = delay;
        if (_slotNo < 0 || later == 0) return;
        // what is already in the slot belongs that much earlier
        int size = Math.Abs(later), kept = SlotSamples - size;
        Array.Copy(_slot, Math.Max(later, 0), _slot, Math.Max(-later, 0), kept);
        Array.Clear(_slot, later > 0 ? kept : 0, size);
        _pos = Math.Clamp(_pos - later, 0, SlotSamples);
        _placed = Math.Min(_placed, _pos);
    }

    // ---- which receiver, and when ----------------------------------------------------------

    private void CloseConnection()
    {
        if (_connection is { } old) _closing = Task.WhenAll(_closing, old.CloseAsync());
        _connection = null;
    }

    private void RetryAfter(long ms)
    {
        CloseConnection();
        (_state, _retryAt) = (State.WaitRetry, NowMs + ms);
    }

    private void Use(Receiver receiver)
    {
        if (!receiver.IsSame(_now)) _delay = 0;
        (_now, _otherPortTried) = (receiver, false);
    }

    private bool PickNext()
    {
        while (_next < list.Length)
        {
            Receiver receiver = list[_next++];
            if (receiver.IsSame(settings.Address)) continue;
            Use(receiver);
            _tried++;
            _picked = true;
            return true;
        }
        return false;
    }

    private void FirstOfList()
    {
        Random.Shared.Shuffle(list);
        (_next, _tried, _anyAudio) = (0, 0, false);
        if (settings.Address is null) PickNext();
        else
        {
            Use(settings.Address);
            _tried = 1;
        }
    }

    /// <summary>This receiver does not work: the next one of the list, or without a list the same one again after ms; ms = 0 takes a
    /// pause that gets longer each time, ms &lt; 0 gives up.</summary>
    private void Failed(long ms, string why)
    {
        bool unknownHost = _connection?.UnknownHost ?? false;
        CloseConnection();
        // an address without a port can mean the KiwiSDR's own port as well
        if (ms == 0 && !unknownHost && _state == State.Connecting && _now is { PortGiven: false, Secure: false } && !_otherPortTried && _now.Port != KiwiPort)
        {
            Say($"error: {_now.Label}: {why}");
            _otherPortTried = true;
            _now = _now with { Port = KiwiPort };
            RetryAfter(MoveOnMs);
            return;
        }
        _redirects = 0;
        if (list.Length > 0)
        {
            CloseSlot();
            long wait = MoveOnMs;
            Say($"error: {_now.Label}: {why}");
            if (!PickNext())
            {
                if (!_anyAudio)
                {
                    wait = PassMs;
                    Say($"none of the {_tried} receivers gave audio, starting again in {PassMs/MsPerS} s");
                }
                FirstOfList();
            }
            RetryAfter(wait);
        }
        else if (ms < 0)
        {
            Say($"error: {_now.Label}: {why}");
            _state = State.Stopped;
        }
        else
        {
            if (ms == 0) (ms, _backoff) = (_backoff, Math.Min(2*_backoff, BackoffMaxMs));
            Say($"error: {_now.Label}: {why}; trying again in {ms/MsPerS} s");
            Use(settings.Address!);
            RetryAfter(ms);
        }
    }

    /// <summary>A receiver that is full can name another one, and a web server can name the receiver's real address.</summary>
    private void Redirected(string to)
    {
        if (Receiver.Parse(to) is not { } receiver) Failed(BusyMs, $"it sends us to \"{to}\", which is not an address");
        else if (++_redirects > MaxRedirects) Failed(BusyMs, $"{MaxRedirects} redirects, and no receiver");
        else
        {
            string from = _now.Label;
            CloseSlot();
            Use(receiver);
            Say($"{from} sends us to {_now.Label}");
            RetryAfter(RedirectMs);
        }
    }

    private void Connect()
    {
        (_offsetKhz, _rangeKhz, _sampleRate, _step, _lastSample, _anchored, _greeted) = (0, RangeDefault, 0, 0, 0, false, false);
        _state = State.Connecting;
        _connectAt = _audioAt = _keepaliveAt = NowMs;
        Say($"connecting to {_now.Label}{(_picked ? ", chosen at random" : "")}");
        _picked = false;
        // the time only has to be new for each connection
        try { _connection = new(new($"{(_now.Secure ? "wss" : "ws")}://{_now.Label}/{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}/SND")); }
        catch (UriFormatException) { Failed(BusyMs, "that is not an address"); }
    }

    // ---- messages of the receiver ----------------------------------------------------------

    private void Set(FormattableString command) => _connection?.Send("SET " + command.ToString(CultureInfo.InvariantCulture));

    private void Refused(int code)
    {
        switch (code)
        {
            case 0: return;                                   // accepted
            case 1: Failed(-1, settings.Password != "" ? "the password is wrong" : "it wants a password, or all places without one are taken"); return;
            case 2: Failed(AddressMs, "it is still looking up its own address"); return;
            case 5: Failed(BusyMs, "it allows one connection from each address and has one from yours"); return;
            case 6: Failed(UpdateMs, "it is updating its database"); return;
            default: Failed(BusyMs, $"it refused the connection (badp={code})"); return;
        }
    }

    private void Tune()
    {
        double khz = settings.FreqKhz - _offsetKhz;
        if (khz < 0 || khz > _rangeKhz) Failed(-1, string.Create(CultureInfo.InvariantCulture, $"it does not receive {settings.FreqKhz:F3} kHz"));
        else Set($"mod=usb low_cut={settings.CentreHz - settings.WidthHz/2} high_cut={settings.CentreHz + settings.WidthHz/2} freq={khz:F3}");
    }

    private static double Number(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0;

    private void OnSetting(string name, string value)
    {
        double number = Number(value);
        switch (name)
        {
            case "audio_rate": Set($"AR OK in={(int)number} out=44100"); break;
            case "sample_rate":
                _sampleRate = number;
                if (Math.Abs(number - SampleRate) > RateSpread)
                {
                    Failed(-1, string.Create(CultureInfo.InvariantCulture, $"its audio has {number:F0} samples/s, only {SampleRate} are supported"));
                    return;
                }
                Set($"squelch=0 max=0");
                Set($"genattn=0");
                Set($"gen=0 mix=-1");
                Set($"ident_user={settings.User}");
                Tune();
                Set($"agc=1 hang=0 thresh=-100 slope=6 decay=1000 manGain=50");
                Set($"compression=0");                        // compressing would add noise
                Set($"keepalive");
                _keepaliveAt = NowMs;
                if (_state == State.Connecting) (_state, _audioAt) = (State.WaitAudio, NowMs);
                break;
            case "bandwidth": if (number > 0) _rangeKhz = number/HzPerKhz; break;
            case "freq_offset":
                bool changed = _offsetKhz != number;
                _offsetKhz = number;
                if (changed && _state != State.Connecting) Tune();
                break;
            case "too_busy": Failed(BusyMs, $"all {value} places are taken"); break;
            case "monitor": Failed(BusyMs, "all places are taken"); break;
            case "ip_limit": Failed(-1, $"your address has used up its {(int)Number(value.Split(',')[0])} minutes for today"); break;
            case "badp": Refused((int)number); break;
            case "down": Failed(BusyMs, "it is switched off"); break;
            case "redirect": Redirected(Uri.UnescapeDataString(value)); break;
        }
    }

    private short Adpcm(int code)
    {
        int step = AdpcmSteps[_step], change = (step >> 3) + ((code & 1) != 0 ? step >> 2 : 0) + ((code & 2) != 0 ? step >> 1 : 0) + ((code & 4) != 0 ? step : 0);
        _step = Math.Clamp(_step + AdpcmMoves[code], 0, AdpcmSteps.Length - 1);
        return (short)(_lastSample = Math.Clamp(_lastSample + ((code & 8) != 0 ? -change : change), short.MinValue, short.MaxValue));
    }

    private void OnAudio(ReadOnlySpan<byte> data)
    {
        if (data.Length <= SndHeader || (data[0] & FlagStereo) != 0) return;
        int flags = data[0];
        bool compressed = (flags & FlagAdpcm) != 0, little = (flags & FlagLittle) != 0;
        double level = MeterScale*(data[SndMeter] << 8 | data[SndMeter + 1]) + MeterZero;
        if (_state != State.Streaming)
        {
            (_state, _backoff, _redirects, _anyAudio) = (State.Streaming, BackoffMinMs, 0, true);
            Say(string.Create(CultureInfo.InvariantCulture, $"receiving {_now.Label}, {settings.FreqKhz:F3} kHz USB, {level:F0} dBm{(compressed ? ", compressed" : "")}"));
        }
        _audioAt = NowMs;
        data = data[SndHeader..];
        var samples = new short[compressed ? 2*data.Length : data.Length/2];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = compressed ? Adpcm(i%2 == 0 ? data[i/2] & 0x0f : data[i/2] >> 4)
                : (short)(little ? data[2*i] | data[2*i + 1] << 8 : data[2*i] << 8 | data[2*i + 1]);
        }
        if (samples.Length > 0) AddSamples(samples, level);
    }

    private void OnMessage(byte[] message)
    {
        if (message.Length <= TagLen) return;
        ReadOnlySpan<byte> tag = message.AsSpan(0, TagLen);
        if (tag.SequenceEqual("SND"u8)) OnAudio(message.AsSpan(TagLen));
        if (!tag.SequenceEqual("MSG"u8)) return;
        Connection? from = _connection;
        foreach (string part in Encoding.Latin1.GetString(message.AsSpan(TagLen + 1)).Split([' ', '\0'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (_connection != from) return;                  // it has refused us
            int equals = part.IndexOf('=');
            OnSetting(equals < 0 ? part : part[..equals], equals < 0 ? "" : part[(equals + 1)..]);
        }
    }

    // ---- from the program ------------------------------------------------------------------

    public void Start()
    {
        if (list.Length > 0) FirstOfList();
        Connect();
    }

    /// <summary>Does the work of the next StepMs; to be called all the time. False if there is nothing left to try.</summary>
    public bool Step()
    {
        if (_state == State.Stopped) return false;
        if (_connection is null) Thread.Sleep(StepMs);
        // waits only for the first message; those that are here already are read as well
        for (int wait = StepMs; _connection?.Receive(wait) is { } message; wait = 0) OnMessage(message);
        long now = NowMs;
        if (_slotNo >= 0 && UtcNow > (double)(_slotNo + 1)*SlotSeconds + _delay + FlushS) CloseSlot();
        if (_state == State.Stopped) return false;
        if (_state == State.WaitRetry)
        {
            if (now >= _retryAt) Connect();
            return true;
        }
        if (_connection is not { } connection) return true;
        if (connection.IsClosed)
        {
            if (connection.Location is { } location) Redirected(location);
            else Failed(0, connection.Reason);
        }
        else if (_state == State.Connecting && now - _connectAt > (list.Length > 0 ? ConnectListMs : ConnectMs)) Failed(0, "no answer");
        else if (_state != State.Connecting && now - _audioAt > StallMs) Failed(0, $"no audio for {StallMs/MsPerS} s");
        else if (connection.IsOpen)
        {
            if (!_greeted)
            {
                if (settings.Password != "" && _now.IsSame(settings.Address)) Set($"auth t=prot p={settings.Password}");
                else Set($"auth t=kiwi p=");
                _greeted = true;
            }
            if (_state != State.Connecting && now - _keepaliveAt >= KeepaliveMs)
            {
                Set($"keepalive");
                _keepaliveAt = now;
            }
        }
        return _state != State.Stopped;
    }

    /// <summary>Goes on to another receiver of the list now.</summary>
    public void Next()
    {
        if (list.Length == 0)
        {
            Say("there is no list of receivers to choose from");
            return;
        }
        CloseConnection();
        CloseSlot();
        _redirects = 0;
        Receiver before = _now;
        for (int i = 0; i < 2; i++)
        {
            if (!PickNext()) FirstOfList();
            if (!_now.IsSame(before)) break;
        }
        RetryAfter(0);
    }

    /// <summary>This receiver brought no message for a while: goes on to another one, if it is still the one in use and there is a list.</summary>
    public void Leave(string receiver)
    {
        if (list.Length == 0 || receiver != _now.Label) return;
        Say($"{receiver}: no message in {QuietSlots} slots, going on to another receiver");
        Next();
    }

    public void Stop()
    {
        CloseConnection();
        _state = State.Stopped;
        _closing.Wait(2*CloseMs);
    }
}
