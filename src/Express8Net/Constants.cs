// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.

namespace Express8Net;

/// <summary>Every constant of the library and the programs, in one place. Changing a value in groups 1, 2, 4 or
/// 5 breaks compatibility with FT8; one in group 3 changes what is decoded.</summary>
internal static class Constants
{
    // ==== 1  FT8 protocol ========================================================

    // LDPC (174,91) code
    public const int LdpcN = 174;                             // bits of a codeword
    public const int LdpcK = 91;                              // information bits: MsgBits + CrcBits
    public const int LdpcM = 83;                              // parity bits
    public const int BitChecks = 3;                           // parity checks of each bit
    public const int CheckBits = 7;                           // bits of each parity check (some have 6)
    public const int MsgBits = 77;
    public const int CrcBits = 14;
    public const int CrcPolynomial = 0x2757;                // without its highest term
    public const int CrcInputBits = 82;                       // the message and 5 zeros

    // the 79 symbols: Costas 7, data 29, Costas 7, data 29, Costas 7
    public const int Symbols = 79;
    public const int DataSymbols = 58;
    public static readonly int[] Costas = [3, 1, 4, 0, 6, 5, 2];
    public const int CostasLen = 7;
    public const int CostasArrays = 3;
    public const int CostasStep = 36;                         // symbols from one Costas array to the next

    // 8-FSK with Gaussian shaping
    public const int Tones = 8;
    public const int SymbolBits = 3;                          // bits per data symbol
    public static readonly int[] GrayMap = [0, 1, 3, 2, 5, 6, 4, 7];
    public const float Baud = 6.25f;                          // symbols per second, and Hz between tones
    public const double GfskBt = 2.0;                         // bandwidth-time product of the pulse
    public const int PulseSymbols = 3;                        // symbols that a pulse extends over
    public const int RampFraction = 8;                        // 1/8 symbol of fade-in and fade-out
    public const float NominalStart = 0.5f;                   // s: a signal starts this long after the slot

    // ==== 2  audio and transforms ================================================

    public const double TwoPi = 2*Math.PI;
    public const int SampleRate = 12000;
    public const int SlotSamples = 180000;                    // 15 s
    public const int SymbolSamples = 1920;                    // SampleRate/BAUD
    public const int SignalSamples = Symbols*SymbolSamples;

    // candidates are demodulated at 200 samples per second
    public const int Down = 60;                               // SampleRate/200
    public const int DownRate = SampleRate/Down;
    public const int DownSymbol = 32;                         // samples per symbol
    public const int DownFft = 3200;                          // 16 s
    public const int DownSamples = 2812;                      // samples used; later ones count as empty
    public const int TaperBins = 100;                         // tapered bins at each edge of the band
    public const float BandBelow = 1.5f;                      // the band cut out for a signal, in tones
    public const float BandAbove = 8.5f;                      //   below and above its lowest tone

    // spectra for the sync search and the noise baseline
    public const int SpecFft = 3840;                          // 2*SymbolSamples
    public const int SpecBins = 1920;
    public const float SpecDf = 3.125f;                       // Hz per bin
    public const int SymbolSteps = 4;                         // spectra per symbol
    public const int SpecStep = SymbolSamples/SymbolSteps;
    public const int SyncSpectra = 372;                       // (SlotSamples - SymbolSamples)/SpecStep + 1
    public const int BaseSpectra = 92;                        // for the baseline: half-overlapped
    public const float SpecScale = 1f/90000f;
    public const float WindowScale = 300f;
    public static readonly double[] Nuttall = [0.3635819, -0.4891775, 0.1365995, -0.0106411];

    // spectrum of the whole recording: 16 s, 1/16 Hz per bin
    public const int BandFft = 192000;
    public const int BandBlock = 16;                          // bins per block (1 Hz) of the change record
    public const int BandMaxBin = 80384;                      // bins kept (5024 Hz; the band ends below)
    public const int BandBlocks = BandMaxBin/BandBlock;
    public const int BandAlign = 256;                         // the kept band starts and ends at multiples


    // signal subtraction
    public const int FilterLen = 4000;                        // length of the low-pass filter
    public const int SubBlock = 16;                           // its output is computed every 16th sample
    public const int SubShift = 4;                            // log2 of that
    public const int SubBlocks = SignalSamples/SubBlock;
    public const int FilterLenLong = 9600;                    // the same in the second stage of ExtraDeep
    public const float TogetherNear = 50f;                    // Hz: stations closer than this overlap; their amplitudes are found together, ...
    public const int TogetherStep = 64;                       //   ... at every 64th sample, ...
    public const int TogetherTask = 64;                       //   ... this many points per task, ...
    public const int TogetherRounds = 15;                     //   ... in this many rounds, ...
    public const float TogetherDamp = 0.01f;                  //   ... a little too small, in case two of them are hardly different
    public const float TogetherLeast = 1e-4f;                 // less of the filter's window than this is none
    public const int PhaseBlock = 32;                         // samples per phase block
    public const int Trials = 3;                              // start times compared by the refinement
    public const int TrialStep = 90;                          // samples between them
    public const int TrialFft = 45000;                        // half the real FFT that measures the rest
    // the corrected refinement measures only the band of the signal, which a filter cuts out
    public const int Zoom = 15;                               // its output is needed at every 15th sample. It is a sum of as many ...
    public const int ZoomOrder = 3;                           //   ... this many times over
    public const int ZoomRow = 16;                            // a block of samples and one more, for whole vectors
    public const int ZoomFft = SlotSamples/Zoom;              // of that output
    public const int ZoomGains = 480;                         // bins from the middle of the band to its ends, and some more

    // ==== 3  decoder settings ====================================================

    public const int DepthFast = 1;
    public const int DepthNormal = 2;
    public const int DepthDeep = 3;

    // the middle stage uses the first 13.5 s of the audio
    public const int MiddleSamples = 47*3456;
    public const float EarlyMaxDt = 0.396f;                   // s: later signals are not complete at the middle stage
    public const int PassesFast = 2;                          // passes per stage at depth 1 ...
    public const int PassesFull = 3;                          //   ... and at depths 2 and 3
    public const int TriedTracker = 8;                        // added to the depth for failed candidates that were tried with the tracker
    public const int MaxPasses = 18;                          // searches per recording

    // band searched, Hz
    public const int BandLow = 200;
    public const int BandHigh = 4000;
    public const int BandLowLimit = 100;                      // the decoder cannot go beyond these
    public const int BandHighLimit = 4910;
    public const int BandMinWidth = 100;
    public const int BandMarginLow = 20;                      // spectrum kept beyond the band
    public const int BandMarginHigh = 70;
    public const int QsoFreq = 1500;                          // tried first ...
    public const int QsoNear = 10;                            //   ... with everything this near to it

    // sync search: lags in spectra (1/4 symbol)
    public const float SyncminEarly = 2.0f;                   // threshold for candidates
    public const float SyncminNormal = 1.6f;
    public const float SyncminDeep = 1.3f;
    public const float SyncminTrack = 1.3f;                   // with the channel tracker
    public const int SyncLagMax = 62;
    public const int SyncLags = 2*SyncLagMax + 1;
    public const int SyncLagNear = 10;
    public const int SyncLagStart = 12;                       // lag 0 is a start 0.5 s into the slot
    public const float SyncPercentile = 0.40f;                // the bin that stands for no signal
    public const int MaxCandidates = 600;                     // candidates of a pass, without duplicates
    public const float DupFreq = 4.0f;                        // two candidates nearer than this in Hz ...
    public const float DupTime = 0.04f;                       //   ... and s are one

    // one candidate
    public const int TimeSearch = 10;                         // 5 ms steps, first search ...
    public const int TimeRefine = 4;                          //   ... and second
    public const int FreqOffsets = 11;                        // frequency offsets tried ...
    public const float FreqStep = 0.5f;                       //   ... this far apart in Hz
    public const float FreqSearch = 2.5f;                     // the largest one
    public const int SyncReject = 6;                          // with at most this many good sync symbols a
                                                              // candidate is given up
    public const int SyncWeak = 10;                           // with at most this many it needs SnrMin
    public const int LlrSets = 4;                             // sets of soft bits: 1, 2, 3 symbols, ratios
    public const float LlrScale = 2.83f;
    // Second try of a signal that did not decode, a little beside the best time and frequency of its sync symbols: steps of
    // 5 ms and of SecondTryHz. The first SecondTries at depth 2, all at depth 3.
    public const int SyncSecondTry = 10;                      // least number of good sync symbols
    public const int SecondTries = 4;
    public const float SecondTryHz = 0.25f;
    public static readonly (int Time, int Freq)[] SecondTrySteps = [(-1, 0), (1, 0), (0, -1), (0, 1), (-2, 0), (2, 0), (0, -2), (0, 2)];
    public const float LlrLimit = 3.0e38f;                    // anything larger is no number
    public const int MaxHardErrors = 36;
    public const float SnrMin = -24f;                         // dB
    public const float SnrBandwidthDb = 27f;                  // from a tone's bandwidth to 2500 Hz
    public const float SnrNoiseScale = 3.0e6f;
    public const float SnrRatioMin = 0.1f;                    // below this ...
    public const float SnrRatioFloor = 0.001f;                //   ... the ratio counts as this
    public const float QualScale = 60f;                       // quality = 1 - (errors + distance)/60
    public const double ReuseChange = 1e-8;                   // a failed candidate is tried again if its band
                                                              // changed by more than this share of its energy, ...
    public const double ReuseChangeDeep = 1e-4;               //   ... beyond depth 2 ...
    public const double ReuseChangeLast = 1e-2;               //   ... and in the last stage of ExtraDeep

    // noise baseline
    public const int BaseSegments = 10;
    public const int BasePercentile = 10;
    public const int BaseTerms = 5;                           // of the polynomial
    public const int BasePoints = 1000;
    public const float BaseRaiseDb = 0.65f;
    public const float BaseRefDb = 40f;
    public const double FitMinPower = 1e-20;                  // a term is left out if its mean square over the
                                                              // points is no more than this

    // belief propagation
    public const int BpMaxIter = 30;
    public const int BpStall = 5;                             // give up after this many rounds without gain
    public const int BpMinIter = 10;                          //   ... but not before this one
    public const int BpMinChecks = 15;                        //   ... nor with so few checks unsatisfied

    public const int BpLearnt = 6;                            // the round that tells the channel tracker what it has
                                                              // learnt. If it does not converge, later ones are
                                                              // chaotic: rounding would change the messages

    // ordered-statistics decoding
    public const int OsdNone = -1;                            // sets of soft bits tried: no decoding of this kind, ...
    public const int OsdOnBits = 0;                           //   ... only the ones that were received, ...
    public const int OsdTriesDeep = 2;                        //   ... at depth 3 this many from belief propagation ...
    public const int OsdMaxTries = 3;                         //   ... and with the channel tracker, too
    public const int OsdPivotExtra = 20;                      // columns past LdpcK searched for a pivot
    public const int OsdTestBits = 40;                        // parity bits looked at first ...
    public const int OsdMaxErrors = 12;                       //   ... and the most errors allowed in them
    public const int OsdHashBits = 14;                        // parity bits hashed to find triples

    // channel tracker, see Tracker. The gain of the channel is one of TrackLevels amplitudes and TrackPhases phases.
    public const int TrackLlr = LlrSets;                      // number of its set of soft bits
    public const int TrackPhases = 16;
    public const int TrackLevels = 3;
    public const double TrackOffset = 0.2;                    // one frequency offset: radians per symbol, 0.2 Hz
    // Models of the channel: with fast fading, slow fading, a phase that says next to nothing, and no fading.
    public const float TrackFastStep = 0.8f;                  // how much the phase wanders per symbol: standard deviation ...
    public const float TrackSlowStep = 0.4f;
    public const float TrackLooseStep = 3.0f;
    public const float TrackSteadyStep = 0.2f;
    public const float TrackFastStay = 0.5f;                  //   ... and the probability that the amplitude stays
    public const float TrackSlowStay = 0.7f;
    public const float TrackLooseStay = 0.5f;
    public const int TrackSlowOffsets = 1;                    // frequency offsets each way
    public const int TrackSteadyOffsets = 5;
    public const double TrackTapMin = 1e-4;                   // less likely steps are left out
    public const int TrackRounds = 2;                         // rounds with what the error correction has learnt ...
    public const float TrackFeedback = 0.8f;                  //   ... and the share of it that is used
    public const float TrackFeedbackMax = 8f;
    public const float TrackKnown = 20f;                      // log-likelihood ratio of a bit that is known a priori
    public const int TrackOsdTries = 2;
    public const int TrackTries = 3;                          // second tries, as above: at depth 2; all of these at depth 3
    public static readonly (int Time, int Freq)[] TrackTrySteps =
        [(-1, 0), (1, 0), (-2, 0), (2, 0), (-3, 0), (3, 0), (0, -1), (0, 1), (0, -2), (0, 2)];
    public const float TrackUnlikely = 5f;                    // models this much (e^5) less likely than the best are left out
    public const float TrackSnrMin = 0.5f;                    // signal to noise in a tone is taken as at least this ...
    public const float TrackSnrMax = 40f;                     //   ... and at most this
    public const float TrackLogMin = -80f;                    // logarithm of the least likelihood of a symbol
    // The numbers of the tracker have to stay above the least normal one, 1e-38, below which processors are very slow. So the
    // likelihoods, which go down to e^-80, are multiplied by a power of 2, and gains less likely than this are left out.
    public const float TrackScale = 1.2980742146337069e33f;   // 2^110
    public const float TrackGainMin = 1e-32f;
    public const float TrackPulse = 2.2f;                     // a symbol with this many times the usual noise was hit by a pulse
    public const float TrackWeakTones = 6.4f;                 // mean noise of the tones but the strongest, in units of one tone
    public const float TrackToneNoiseMin = 0.8f;              // least noise of one tone, relative to the mean
    // A signal that does not decode is tried again as if other stations were in the way: with some tones that are hit by
    // them, then with other noise in each tone, then with both.
    public const float TrackHit = 0.05f;                      // share of the tones that are hit ...
    public const float TrackHitNoise = 5f;                    //   ... and their noise, relative to the usual
    public const float TrackCalm = 0.7f;                      // the noise of a tone is the mean of this share of its powers, the weakest ...
    public const float TrackUnevenMin = 0.3f;                 //   ... but at least this, relative to the mean of the tones
    // what a candidate has to reach: log of its probability against noise alone
    public const float TrackQuick = 15f;                      // in the quick test
    public const float TrackOne = 12f;                        // with the first model
    public const float TrackAll = 25f;                        // with all models
    // A message with many errors has to explain the recording better than chance, less a margin, as no model of the channel
    // is exact: this much, and this share of the evidence for a signal.
    public const int TrackCheckErrors = 24;
    public const float TrackCheckSlack = 10f;
    public const float TrackCheckShare = 0.01f;
    // Some kinds of message are rare on the air, but random bits are often one: /R at a callsign, /P at both, R with a locator, the
    // contest messages, a callsign of 11 characters. Free text and telemetry can be any bits. These are checked from fewer
    // errors on, and have to be better than chance by this much.
    public const int TrackCheckErrorsRare = 16;
    public const float TrackCheckLeastRare = 5f;
    public const float TrackCheckLeastText = 0f;
    // What the soft bits of the tracker have to promise, or the ordered-statistics decoding is left out: their information in
    // bits, of which a message needs 91, less the fewest failed checks of belief propagation. The least with which a message was
    // found in 861 busy slots is given behind.
    public const float TrackLeastFirst = -15f;                // in the first round: -8
    public const float TrackLeastRounds = 5f;                 // in the first round, for more rounds: 11
    public const float TrackLeastLast = 8f;                   // in the last round: 15
    public const float TrackLeastOthers = 45f;                // in the first round, to try those of the decoder without the tracker, too
    public const float OsdLeastMore = 12f;                    // for more than the first set of sums from belief propagation
    public const int InformationSteps = 16;                   // table of the information in a soft bit: steps for 1 ...
    public const int InformationSize = 256;                   //   ... and all of them

    // a-priori decoding: the types of known message
    public const int ApCq = 1;                                // CQ ??? ???
    public const int ApMycall = 2;                            // MyCall ??? ???
    public const int ApBothCalls = 3;                         // MyCall DxCall ???
    public const int ApRrr = 4;                               // MyCall DxCall RRR
    public const int Ap73 = 5;
    public const int ApRr73 = 6;                              // sent as a locator, as most programs do
    public const int ApRr73Report = 7;                        // sent as a report, as WSJT-X does from version 3.3 on;
                                                              // counts as ApRr73
    /// <summary>The types tried in each state of a contact.</summary>
    public static readonly int[][] ApTypes = [
        [ApCq, ApMycall], [ApMycall, ApBothCalls], [ApMycall, ApBothCalls], 
        [ApBothCalls, ApRrr, Ap73, ApRr73, ApRr73Report], [ApBothCalls, ApRrr, Ap73, ApRr73, ApRr73Report],
        [ApBothCalls, ApCq, ApMycall]];
    public const int ApWidth = 75;                            // Hz around the QSO frequency
    public const float ApLlrGain = 1.01f;
    public const int ApCallBits = 29;                         // a callsign and its /R or /P
    public const string ApDummyCall = "KA1ABC";               // stands for an unknown second callsign

    // Expected messages, see Ft8Memory.cs: what the stations of the last slots have sent, or would send next, is compared with what is
    // left of the audio
    public const int MemorySlots = 8;                         // slots back
    public const int MemoryAnswers = 3;                       //   ... and for messages that ask for an answer
    public const int MemoryStations = 600;                    // looked for in a slot
    public const int MemoryPartners = 4;                      // whom a station has called, its last ones
    public const int MemoryTexts = 2048;                      // expected of a station
    public const float MemoryNear = 10f;                      // Hz: a station heard at two places further apart than this sends two signals
    public const int MemoryDf = 4;                            // it is looked for around its last place, this many steps each way in frequency ...
    public const int MemoryDt = 4;                            //   ... and in time ...
    public const float MemoryHz = 0.5f;                       //   ... of 0.5 Hz and 5 ms, ...
    public const int MemoryCoarse = 2;                        //   ... first only at every second one
    public const int MemoryGroups = 4;                        // the amplitudes of 1, 2, 4 and 8 symbols are added before they are squared
    public const float MemoryCap = 12f;                       // the most that one group can count, in units of the noise
    public const int MemoryChance = 64;                       // random messages that show what chance reaches ...
    public const int MemoryChanceCoarse = 16;                 //   ... and in the first look
    public const uint MemorySeed = 12345;
    public const uint RandomFactor = 1103515245;
    public const uint RandomStep = 12345;
    public const double MemorySpreadMin = 1e-3;
    public const int MemoryReportMin = -26;                   // dB: reports that are expected
    public const int MemoryReportMax = 24;
    // What a message has to reach, in standard deviations of the random ones: all of it, and its second half alone, which has nothing
    // but parity and checksum, so that it is different for each text of a station. More for a report, as there are 51 of them
    public const double MemoryLeast = 6;
    public const double MemoryLeastHalf = 4;
    public const double MemoryLeastReport = 7;
    public const double MemoryLeastReportHalf = 5.5;
    public const double MemoryLeastCoarse = 2.5;              // in the first look

    public const int MaxDecodes = 200;                        // messages kept per recording

    // ==== 4  text and callsigns ==================================================

    public const int MsgLen = 37;                             // characters of a message
    public const int WordLen = 13;                            // a callsign, with room for < and >
    public const int CallLen = 11;                            // the longest callsign
    public const int BaseCallLen = 6;                         // a callsign without prefix or suffix
    public const int MinCallLen = 3;
    public const int FreeTextLen = 13;

    // callsign memory
    public const int Hash10 = 10;
    public const int Hash12 = 12;
    public const int Hash22 = 22;
    public const int MaxCalls = 1000;                         // callsigns with a 22-bit hash
    public const ulong HashMultiplier = 47055833459;
    public const int HashProductBits = 64;                    // the hash is the upper bits of the product
    public const int HashedMinLen = 5;                        // a callsign of 3 characters in < >
    public const int HashFileFields = 3;                      // hash size, hash, callsign
    public const string HashChars = " 0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ/";
    public const string HashFileHeader = "# express8c hashtable v1";   // the same file as the C version's

    public const string CallChars1 = " 0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    public const string CallChars2 = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    public const string CallChars3 = "0123456789";
    public const string CallChars4 = " ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    public const string FreeTextChars = " 0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ+-./?";
    public static readonly string[] CallAlphabets = [CallChars1, CallChars2, CallChars3, CallChars4, CallChars4, CallChars4];
    public const string NotInCalls = ".+-?";
    public const int DigitBase = 10;
    public const int AlnumBase = 36;                          // a digit or a letter
    public const int HexBase = 16;
    public const int HexBits = 4;

    // words with a meaning
    public const string WordCq = "CQ";
    public const string WordCqSp = "CQ ";
    public const string WordCqMod = "CQ_";                    // CQ with a modifier: "CQ DX" becomes CQ_DX
    public const string WordDe = "DE";
    public const string WordQrz = "QRZ";
    public const string WordRrr = "RRR";
    public const string WordRr73 = "RR73";
    public const string WordRr73Example = "K1ABC W9XYZ RR73"; // a message with it
    public const string Word73 = "73";
    public const string WordR = "R";
    public const string WordRSp = "R ";
    public const string WordTu = "TU;";
    public const string WordTuSp = "TU; ";
    public const string WordRr73Next = "RR73;";               // DXpedition: one gets RR73, the next a report
    public const string UnknownCall = "<...>";
    public const string PlaceholderCall = "QU1RK";
    public const string BadCq = "CQ <";
    public const string AnyCq = "CQ K1ABC FN42";              // any message that starts with CQ
    public const string SuffixP = "/P";
    public const string SuffixR = "/R";

    // ==== 5  message fields ======================================================

    // message types: i3, and n3 when i3 is 0
    public const int N3Bit = 71;                              // their place in the message
    public const int I3Bit = 74;
    public const int Suffix1Bit = 28;                         // in a standard message: /R or /P at the first callsign, ...
    public const int Suffix2Bit = 57;                         //   ... at the second, ...
    public const int RogerBit = 58;                           //   ... R before what follows, ...
    public const int Grid4Bit = 59;                           //   ... and the locator or report
    public const int TypeBits = 3;
    public const int I3N3 = 0;
    public const int I3Standard = 1;                          // with /R
    public const int I3StandardP = 2;                         // with /P
    public const int I3Rtty = 3;
    public const int I3Nonstandard = 4;
    public const int I3EuVhf = 5;
    public const int N3FreeText = 0;
    public const int N3Dxpedition = 1;
    public const int N3FieldDay = 3;                          // up to 16 transmitters
    public const int N3FieldDay2 = 4;                         // 17 to 32
    public const int N3Telemetry = 5;
    public const int N3Wspr = 6;

    // callsigns
    public const int CallBits = 28;
    public const int Tokens = 2063592;                        // CQ, DE, QRZ and CQ with a modifier
    public const int Hashes = 4194304;                        // 2^HASH22
    public const int TokenDe = 0;
    public const int TokenQrz = 1;
    public const int TokenCq = 2;
    public const int TokenCqNum = 3;                          // CQ 000 ...
    public const int TokenCqNumLast = 1002;
    public const int TokenCqAbc = 1003;                       // CQ with 1 to 4 letters ...
    public const int TokenCqAbcLast = 532443;
    public const int Call58Bits = 58;                         // a whole callsign
    public const ulong Call58Long = 6278211847988224;         // 38^10: from here on it does not start with a blank
    public const int CallAreaMin = 2;                         // place of the digit of a standard callsign: 2nd ...
    public const int CallAreaMax = 3;                         // ... or 3rd character
    public const int CallSuffixMax = 3;                       // letters after it
    public const int CqNumDigits = 3;                         // CQ 000 to CQ 999
    public const int CqAbcLen = 4;                            // CQ A to CQ ZZZZ

    // grid locators
    public const int Grid4Len = 4;
    public const int Grid6Len = 6;
    public const int GridFields = 18;                         // A to R
    public const char GridFieldLast = 'R';
    public const char GridSubsquareLast = 'X';
    public const int Grid4Bits = 15;
    public const int Grid6Bits = 25;
    public const int MaxGrid4 = 32400;                        // 18*18*10*10; larger values are reports
    public const int MaxGrid6 = 18662400;                     // 18*18*10*10*24*24
    public const int Subsquares = 24;                         // A to X
    public const int SubsquaresOpt = 25;                      //   ... or none

    // reports, after MaxGrid4
    public const int ReportBlank = 1;
    public const int ReportRrr = 2;
    public const int ReportRr73 = 3;
    public const int Report73 = 4;
    public const int ReportFirst = 5;                         // a number from here on: dB + ReportOffset
    public const int ReportOffset = 35;
    public const int ReportMax = 50;                          // -50 to -31 dB are sent as 51 to 70
    public const int ReportWrap = 101;
    public const int ReportWrapMin = -50;
    public const int ReportWrapMax = -31;

    // words of each kind of message; those with one more for R have it as the last
    public const int DxpWords = 5;
    public const int FdWordsMin = 4;
    public const int FdWordsMax = 5;
    public const int WsprWords = 2;
    public const int WsprWordsGrid = 3;
    public const int StdWordsMin = 2;
    public const int StdWordsMax = 4;
    public const int RttyWords = 4;                           // without TU; and R
    public const int RttyWordsMax = 6;
    public const int NonstdWordsMin = 2;
    public const int NonstdWordsMax = 3;
    public const int VhfWordsMin = 4;
    public const int VhfWordsMax = 5;

    public const int DxpReportBits = 5;                       // DXpedition: (dB + 30)/2
    public const int DxpReportOffset = 30;
    public const int DxpReportMax = 31;
    public const int FdTxBits = 4;                            // ARRL Field Day
    public const int FdTxPerType = 16;
    public const int FdTxMax = 32;
    public const int FdClassBits = 3;
    public const int FdSectionBits = 7;
    public const int FdEntryMin = 2;                          // characters of transmitters and class
    public const int FdEntryMax = 3;
    public const char FdClassLast = 'H';
    /// <summary>The sections of ARRL Field Day.</summary>
    public const string Sections = "AB AK AL AR AZ BC CO CT DE EB EMA ENY EPA EWA GA GH IA ID IL IN KS KY LA LAX NS MB MDC ME MI MN " +
        "MO MS MT NC ND NE NFL NH NL NLI NM NNJ NNY TER NTX NV OH OK ONE ONN ONS OR ORG PAC PR QC RI SB " +
        "SC SCV SD SDG SF SFL SJV SK SNJ STX SV TN UT VA VI VT WCF WI WMA WNY WPA WTX WV WWA WY DX PE NB";
    /// <summary>The states and provinces of RTTY Roundup. X01 to X99 follow.</summary>
    public const string States = "AL AK AZ AR CA CO CT DE FL GA HI ID IL IN IA KS KY LA ME MD MA MI MN MS MO MT NE NV NH NJ NM NY " +
        "NC ND OH OK OR PA RI SC SD TN TX UT VT VA WA WV WI WY NB NS QC ON MB SK AB BC NWT NF LB NU YT " +
        "PEI DC DR FR GD GR OV ZH ZL";
    public const char RttyOtherPrefix = 'X';
    public const int RttyOtherMax = 99;
    public const int TelemetryDigits = 18;                    // hexadecimal
    public const int TelemetryGroup = 6;
    public static readonly int[] TelemetryBits = [23, 24, 24];
    public const int WsprDbmBits = 5;                         // WSPR-type messages
    public const int WsprDbmMax = 60;
    public const double WsprDbmScale = 0.3;
    public const int WsprDbmLen = 2;                          // digits
    public const int WsprCallMin = 5;                         // length of a callsign with a prefix or suffix
    public const int WsprCallMax = 10;
    public const int WsprAffixLen = 3;                        // characters of a prefix or suffix
    public const int WsprSuffix2Len = 2;                      // a suffix of 3 characters ends with a digit, a shorter one need not
    public const int WsprPrefixBits = 16;
    public const int WsprPrefixes = 46656;                    // 36^3; larger values are suffixes
    public const int WsprKindBit = 48;                        // two bits that tell the kinds apart
    public const int RttyStateBase = 8000;                    // RTTY Roundup; smaller values are serial numbers
    public const int RttyReportBits = 3;
    public const int RttyReportMax = 7;
    public const int RttyReportBase = 529;                    // 529 to 599 are sent as 0 to 7
    public const int RttyReportStep = 10;
    public const int RttyExchBits = 13;
    public static readonly string[] NonstdEnds = ["", " RRR", " RR73", " 73"];      // nonstandard callsigns
    public const int NonstdReportBits = 2;
    public const int NonstdCqMin = 5;                         // length of the shortest nonstandard callsign after CQ
    public const int VhfExchMin = 520001;                     // EU VHF contest: a report of 52 to 59 and a serial number
    public const int VhfExchMax = 594095;
    public const int VhfExchDiv = 10000;
    public const int VhfReportBase = 52;
    public const int VhfReportBits = 3;
    public const int VhfSerialBits = 11;
    public const int VhfSerialMax = 2047;

    // ==== 6  encoder =============================================================

    public const int RateLow = SampleRate;
    public const int RateHigh = 48000;
    public const int BasebandMin = 51;                        // Hz
    public const int BasebandFt8 = 1500;
    public const int BasebandMultift8 = 235;
    public const int SpacingDefault = 55;                     // Hz
    public const int Multift8MaxMessages = 254;

    // ==== 7  command line, files and exit codes ==================================

    public const string StdStream = "-";                      // standard input or output
    // cty.dat, see Countries.cs
    public const int CtyFields = 8;                           // that end with a colon, before the prefixes of a country
    public const string CtyMarks = "([<{~";                   // begin what differs from the country, behind a prefix
    public const int CtyCallMin = 3;                          // length of a callsign
    public const int CtyCallMax = 15;
    public const string CtyDigits = "0123456789";
    public const string CtyLetters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    public const string CtyNoPrefixLetters = CtyDigits + "AMPQR";       // after a slash alone: says nothing about the country ...
    public static readonly string[] CtyNoPrefix = ["FD", "FF", "AM", "MM", "LH", "LT", "LGT"];     //   ... nor do these, nor QRP
    public const string CtyGuantanamo = "KG4";
    public const string CtyGuantanamoOthers = "K";

    public const string OptShort = "-";                       // before the letter of an option
    public const string OptLong = "--";                       // before the name of an option; alone it ends the options
    public const string ValueNumber = "N";                    // kinds of option value, as the help shows them
    public const string ValueReal = "F";
    public const string ValueOn = "on";
    public const string ValueOff = "off";

    // decoder
    public const string OptPng = "--png";
    public const string OptPngFile = "--png=";
    public const string OptExtraDeep = "--extra-deep";
    public const string OptJson = "--json";
    public const string OptCty = "--cty.dat";                 // add the country of the caller, ...
    public const string OptCtyFile = "--cty.dat=";            //   ... from another file
    public const string CtyFile = "cty.dat";                  // next to the program
    public const string OptRefineFix = "--refine-fix";        // for command lines made for earlier versions
    public const string OptThreads = "--threads";
    public const string OptThreadsValue = "--threads=";
    public const string ExtWav = ".wav";
    public const string ExtPng = ".png";
    public const string CsvHeader = "filename, index, message, sync, SNR, dr, freq, nap, qual";
    public const string CsvCountry = ", country";             // with --cty.dat, the last column
    public const string ExtraDeepMark = "*";                  // after the SNR of a message that only --extra-deep finds
    public const string ExpectedMark = "+";                   // after the SNR of a message that was only found because it was expected
    public const string EnvSpectrogram = "FT8_SPECTROGRAM";
    public const string EnvSpecFmin = "FT8_SPEC_FMIN";
    public const string EnvSpecFmax = "FT8_SPEC_FMAX";
    public const string EnvSpecMin = "FT8_SPEC_MIN";
    public const string EnvSpecMax = "FT8_SPEC_MAX";
    public const string EnvSpecRowpx = "FT8_SPEC_ROWPX";
    public const string EnvSpecFlattime = "FT8_SPEC_FLATTIME";
    public const string EnvSpecMarks = "FT8_SPEC_MARKS";
    public const string EnvSpecBox = "FT8_SPEC_BOX";
    public const string EnvSpecLabels = "FT8_SPEC_LABELS";
    public const string EnvSpecRuler = "FT8_SPEC_RULER";
    public const string EnvSpecSync = "FT8_SPEC_SYNC";
    public const string EnvSpecSyncmax = "FT8_SPEC_SYNCMAX";
    public const string EnvSpecSynch = "FT8_SPEC_SYNCH";
    public const string EnvSpecDebug = "FT8_SPEC_DEBUG";

    // encoder
    public const string CmdFt8 = "ft8";
    public const string CmdMultift8 = "multift8";
    public const string OptHelp = "help";
    public const string OptHelpLong = "--help";
    public const string OptHelpShort = "-h";
    public const string OptVerbose = "verbose";
    public const string OptSampleRate = "sample-rate";
    public const string OptBaseband = "baseband";
    public const string OptSpeedup = "speedup";
    public const string OptSingleChannel = "single-channel";
    public const string OptSpacing = "spacing";
    public const string ArgOutput = "output-file-name";
    public const string ArgSource = "source-file-name";
    public const string ArgMessage = "message";
    public const int SpeedupDefault = 1;
    public const int SpeedupMax = int.MaxValue/RateHigh;
    public const int WordsNeeded = 2;                         // the output file, and the message or its file

    // WAV files
    public static ReadOnlySpan<byte> WavRiff => "RIFF"u8;
    public static ReadOnlySpan<byte> WavWave => "WAVE"u8;
    public static ReadOnlySpan<byte> WavFmt => "fmt "u8;
    public static ReadOnlySpan<byte> WavData => "data"u8;
    public const int WavTagLen = 4;
    public const int WavRiffLen = 12;                         // RIFF, size, WAVE
    public const int WavChunkLen = 8;                         // tag, size
    public const int WavFmtLen = 16;
    public const int WavFmtChannels = 2;                      // byte offsets in the fmt chunk
    public const int WavFmtRate = 4;
    public const int WavFmtByteRate = 8;
    public const int WavFmtFrame = 12;
    public const int WavFmtBits = 14;
    public const int WavHeaderLen = 44;
    public const int WavPcm = 1;
    public const int WavMono = 1;
    public const int SampleBits = 16;
    public const int SampleBytes = 2;
    public const int SampleMax = 32767;

    // exit codes
    public const int ExitOk = 0;
    public const int ExitBadInput = 1;                        // decoder: the WAV; encoder: an option
    public const int ExitUsage = 2;
    public const int ExitNotPossible = 51;                    // the message cannot be sent as FT8
    public const int ExitOutput = 60;
    public const int ExitInput = 70;
    public const int ExitMessageCount = 255;
    public const int MaxResults = 200;                        // messages printed by the decoder

    // ==== 8  spectrogram =========================================================

    // default settings
    public const double DefaultLowFrequency = 0;              // Hz
    public const double DefaultHighFrequency = 4000;
    public const double DefaultDarkest = -8;                  // dB relative to the noise
    public const double DefaultBrightest = 24;
    public const int DefaultRowPixels = 2;
    public const double DefaultSyncMaximum = 6;
    public const int DefaultSyncHeight = 90;

    // noise reference
    public const double P10ToMean = 1/0.105361;               // 10th percentile of noise power to its mean
    public const double MedianDb = 1.6;                       // median of noise, dB below the mean
    public const double SilentRow = 1e-6;                     // a row is silent below this share of the median
    public const int MinRows = 8;
    public const int MinFfts = 4;                             // recordings shorter than this are drawn whole
    public const int NoiseQuantile = 10;                      // 1/10
    public const double TinyPower = 1e-20;

    // picture
    public const int RulerHeight = 20;                        // pixels
    public const int RulerEnd = 6000;                         // Hz
    public const int Tick = 100;
    public const int TickLabel = 500;
    public const int TickLen = 2;
    public const int TickLenLabel = 5;
    public const int RulerTextY = 8;
    public const int LabelStep = 20;
    public const int LabelGap = 4;
    public const int LabelChars = 39;
    public const int LabelEdge = 3;                           // a label is this much narrower than the picture
    public const int SyncDim = 3;                             // the background of the sync curve is 1/3 as bright
    public const int SyncDash = 3;
    public const int SyncMinHeight = 8;
    public const double SyncMinScale = 0.1;
    public const int RowPixelsMax = 8;
    public const int GlyphHeight = 9;
    public const int GlyphAdvance = 7;                        // from one character to the next

    // palette: a gradient, then fixed colours
    public const int PaletteSize = 256;
    public const int GradientSize = 248;
    public const int ColRuler = 248;                          // background of the frequency scale
    public const int ColTick = 249;
    public const int ColText = 250;
    public const int ColTextBack = 252;
    public const int ColBox = 253;
    public const int ColSync = 254;
    public const int ColThreshold = 255;
    public const int Rgb = 3;
    /// <summary>From navy over blue, grey and yellow to red: position, red, green, blue.</summary>
    public static readonly double[][] Gradient = [[0, 0, 0, 36], [0.18, 8, 16, 150], [0.38, 22, 36, 210], [0.55, 70, 110, 205],
        [0.66, 170, 185, 190], [0.76, 236, 232, 120], [0.86, 255, 224, 40], [0.94, 255, 150, 10], [1, 214, 26, 20]];
    public static ReadOnlySpan<byte> RgbTick => [190, 190, 190];
    public static ReadOnlySpan<byte> RgbText => [255, 255, 255];
    public static ReadOnlySpan<byte> RgbTextBack => [12, 12, 28];
    public static ReadOnlySpan<byte> RgbBox => [255, 0, 255];
    public static ReadOnlySpan<byte> RgbSync => [255, 255, 255];
    public static ReadOnlySpan<byte> RgbThreshold => [140, 140, 150];

    // PNG files
    public static ReadOnlySpan<byte> PngSignature => [137, 80, 78, 71, 13, 10, 26, 10];
    public static ReadOnlySpan<byte> PngIhdr => "IHDR"u8;
    public static ReadOnlySpan<byte> PngPlte => "PLTE"u8;
    public static ReadOnlySpan<byte> PngIdat => "IDAT"u8;
    public static ReadOnlySpan<byte> PngIend => "IEND"u8;
    public const int PngIhdrLen = 13;
    public const int PngIhdrHeight = 4;                       // byte offsets in it, after the width at 0
    public const int PngIhdrDepth = 8;
    public const int PngIhdrColor = 9;                        // the rest is 0: deflate, no filter, not interlaced
    public const byte PngBitDepth = 8;
    public const byte PngColorPalette = 3;
    public const uint Crc32Poly = 0xedb88320;

    // ==== 9  implementation ======================================================

    public const int DefaultThreads = 4;
    public const string EnvThreads = "FT8_NTHREADS";
    public const int Alignment = 64;                          // bytes
    public const int Lanes = 8;                               // floats handled at once
    public const int CheckPad = 88;                           // LdpcM rounded up to whole vectors
    public const int BitPad = 176;                            // LdpcN rounded up to whole vectors
    public const int SyncBlock = 64;                          // bins handled at once by the sync search
    public const int SpecTask = 12;                           // work per parallel task: spectra ...
    public const int BaseTask = 8;                            //   ... baseline spectra ...
    public const int SymbolTask = 8;                          //   ... and symbols
    public const int TwiddleFineBits = 8;                     // twiddle factors of the long FFT: a fine table ...
    public const int TwiddleFine = 1 << TwiddleFineBits;
    public const int TwiddleCoarse = 384;                     //   ... and a coarse one
    public const int LeadIn = 27000;                          // zeros before the recording: a signal can start earlier
    public const int AudioLength = LeadIn + BandFft;          //   ... or run past its end
    public const int RestLength = SlotSamples + 2;            // samples of the rest that the refinement measures
    public const int CodeWords = 3;                           // 64-bit words of a codeword
    public const int CodeWordBits = 64;
    public const int CodeWordShift = 6;                       // bit i is in word i >> CodeWordShift ...
    public const int CodeWordMask = CodeWordBits - 1;         // ... at i & CodeWordMask
    public const ulong LowHalf = 0xffffffff;                  // start of a 64x64 bit transposition
    public const int ParityBytes = 11;                        // bytes of its parity bits
    public const int ByteBits = 8;
    public const int ByteValues = 1 << ByteBits;
    public const int ByteMask = ByteValues - 1;
    public const float OsdRounding = 1.0001f;                 // sums within this factor are compared exactly
    public const int RadixIndexBits = 11;                     // sorting, see Ranking
    public const int RadixMax = 1 << RadixIndexBits;
    public const int RadixBits = 8;
    public const int RadixPasses = 4;
    public const uint FloatSignBit = 0x80000000;
    public const uint FloatInfBits = 0x7f800000;              // the bits of +infinity; larger ones, without sign, are NaNs

    // ==== 10  mathematics ========================================================

    public const float HalfSqrt2 = 0.70710678f;               // cos 45
    public const float Tiny = 1e-37f;                         // a probability that is as good as 0, but has a logarithm
    public const double TinyProduct = 1e-200;                 // products of probabilities go into a logarithm below this

    // e^x = 2^n e^f with f = x - n ln 2, where e^f = 1 + f + f^2/2 + ExpX3 f^3 + ExpX4 f^4
    public const float ExpX3 = 1.66666667e-1f;
    public const float ExpX4 = 4.31e-2f;                      // a little more than 1/24, for the terms left out
    public const float OneOverLn2 = 1.44269504f;
    public const float Ln2A = 0.693359375f;                   // ln 2 in two parts, so that n Ln2A is exact
    public const float Ln2B = -2.12194440e-4f;
    public const double Ln2 = 0.693147180559945309417;
    public const double Sqrt2 = 1.41421356237309504880;
    public const int FloatExpShift = 23;                      // the exponent in the bits of a float
    public const int DoubleExpShift = 52;                     // the same for a double, its offset, the bits of the
    public const int DoubleExpBias = 1023;                    // fraction and those of 1.0
    public const long DoubleFraction = 0x000FFFFFFFFFFFFF;
    public const long DoubleOne = 0x3FF0000000000000;
    public const float DbPerBel = 10;                         // dB = 10 log10(ratio) ...
    public const float BelPerDb = 0.1f;                       // ... and ratio = 10^(dB/10)
    public const float Percent = 0.01f;

    // tanh x = x (P1 + P3 x^2 + ... + P13 x^12)/(Q0 + Q2 x^2 + Q4 x^4 + Q6 x^6) for |x| <= TanhLimit; beyond it tanh
    // is 1 to float accuracy
    public const float TanhLimit = 7.90531110763549805f;
    public const float TanhP1 = 4.89352455891786e-03f;
    public const float TanhP3 = 6.37261928875436e-04f;
    public const float TanhP5 = 1.48572235717979e-05f;
    public const float TanhP7 = 5.12229709037114e-08f;
    public const float TanhP9 = -8.60467152213735e-11f;
    public const float TanhP11 = 2.00018790482477e-13f;
    public const float TanhP13 = -2.76076847742355e-16f;
    public const float TanhQ0 = 4.89352518554385e-03f;
    public const float TanhQ2 = 2.26843463243900e-03f;
    public const float TanhQ4 = 1.18534705686654e-04f;
    public const float TanhQ6 = 1.19825839466702e-06f;

    // atanh in straight pieces, as in WSJT-X: (x - offset)/slope between the limits, and AtanhMax above the last one
    public const float AtanhLimit1 = 0.664f;
    public const float AtanhLimit2 = 0.9217f;
    public const float AtanhLimit3 = 0.9951f;
    public const float AtanhLimit4 = 0.9998f;
    public const float AtanhOffset2 = 0.4064f;                // the first piece starts at 0
    public const float AtanhOffset3 = 0.8378f;
    public const float AtanhOffset4 = 0.9914f;
    public const float AtanhSlope1 = 0.83f;
    public const float AtanhSlope2 = 0.322f;
    public const float AtanhSlope3 = 0.0524f;
    public const float AtanhSlope4 = 0.0012f;
    public const float AtanhMax = 7;

    // sine and cosine: x less the nearest multiple of pi/2, which is subtracted in three parts, then a polynomial
    public const float TwoOverPi = 0.636619772367581f;
    public const float HalfPiA = 1.5703125f;
    public const float HalfPiB = 4.837512969970703e-4f;
    public const float HalfPiC = 7.549789948768648e-8f;
    public const float SinX3 = -1.6666654611e-1f;
    public const float SinX5 = 8.3321608736e-3f;
    public const float SinX7 = -1.9515295891e-4f;
    public const float CosX2 = -0.5f;
    public const float CosX4 = 4.166664568298827e-2f;
    public const float CosX6 = -1.388731625493765e-3f;
    public const float CosX8 = 2.443315711809948e-5f;
    public const int SignShift = 30;                          // from bit 1 to the sign bit of a float

    // the error function: a power series below ErfSeriesEnd, a continued fraction above it
    public const double ErfSeriesEnd = 2.5;
    public const double ErfPrecision = 1e-17;                 // of the last term
    public const int ErfFractions = 60;
}
