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
    public const int SubBlocks = SignalSamples/SubBlock;
    public const int FilterBlocks = FilterLen/SubBlock;
    public const int PhaseBlock = 32;                         // samples per phase block
    public const int Trials = 3;                              // start times compared by the refinement
    public const int TrialStep = 90;                          // samples between them
    public const int TrialFft = 45000;                        // half the real FFT that measures the rest ...
    public const int TrialFftFix = 90000;                     //   ... and with the corrected refinement

    // ==== 3  decoder settings ====================================================

    public const int DepthFast = 1;
    public const int DepthNormal = 2;
    public const int DepthDeep = 3;

    // the middle stage uses the first 13.5 s of the audio
    public const int MiddleSamples = 47*3456;
    public const float EarlyMaxDt = 0.396f;                   // s: later signals are not complete at the middle stage
    public const int PassesFast = 2;                          // passes per stage at depth 1 ...
    public const int PassesFull = 3;                          //   ... and at depths 2 and 3
    public const int MaxPasses = 10;                          // searches per recording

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
    public const int SyncLagMax = 62;
    public const int SyncLagNear = 10;
    public const int SyncLagStart = 12;                       // lag 0 is a start 0.5 s into the slot
    public const float SyncPercentile = 0.40f;                // the bin that stands for no signal
    public const int MaxPreCandidates = 1000;                 // candidates before duplicates are removed
    public const int MaxCandidates = 600;                     //   ... and after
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
    public const float LlrLimit = 3.0e38f;                    // anything larger is no number
    public const int MaxHardErrors = 36;
    public const float SnrMin = -24f;                         // dB
    public const float SnrBandwidthDb = 27f;                  // from a tone's bandwidth to 2500 Hz
    public const float SnrNoiseScale = 3.0e6f;
    public const float SnrRatioMin = 0.1f;                    // below this ...
    public const float SnrRatioFloor = 0.001f;                //   ... the ratio counts as this
    public const float QualScale = 60f;                       // quality = 1 - (errors + distance)/60
    public const double ReuseChange = 1e-8;                   // a failed candidate is tried again if its band
                                                              // changed by more than this share of its energy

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

    // ordered-statistics decoding
    public const int OsdTriesDeep = 2;                        // sets of soft bits tried at depth 3
    public const int OsdPivotExtra = 20;                      // columns past LdpcK searched for a pivot
    public const int OsdTestBits = 40;                        // parity bits looked at first ...
    public const int OsdMaxErrors = 12;                       //   ... and the most errors allowed in them
    public const int OsdHashBits = 14;                        // parity bits hashed to find triples

    // a-priori decoding: the types of known message
    public const int ApCq = 1;                                // CQ ??? ???
    public const int ApMycall = 2;                            // MyCall ??? ???
    public const int ApBothCalls = 3;                         // MyCall DxCall ???
    public const int ApRrr = 4;                               // MyCall DxCall RRR
    public const int Ap73 = 5;
    public const int ApRr73 = 6;
    /// <summary>The types tried in each state of a contact.</summary>
    public static readonly int[][] ApTypes = [
        [ApCq, ApMycall], [ApMycall, ApBothCalls], [ApMycall, ApBothCalls], [ApBothCalls, ApRrr, Ap73, ApRr73],
        [ApBothCalls, ApRrr, Ap73, ApRr73], [ApBothCalls, ApCq, ApMycall]];
    public const int ApWidth = 75;                            // Hz around the QSO frequency
    public const float ApLlrGain = 1.01f;
    public const int ApCallBits = 29;                         // a callsign and its /R or /P
    public const string ApDummyCall = "KA1ABC";               // stands for an unknown second callsign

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
    public const string HashChars = " 0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ/";
    public const string HashFileHeader = "# express8c hashtable v1";   // the same file as the C version's

    public const string CallChars1 = " 0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    public const string CallChars2 = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    public const string CallChars3 = "0123456789";
    public const string CallChars4 = " ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    public const string FreeTextChars = " 0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ+-./?";
    public const string UnknownCall = "<...>";
    public const string PlaceholderCall = "QU1RK";

    // ==== 5  message fields ======================================================

    // message types: i3, and n3 when i3 is 0
    public const int N3Bit = 71;                              // their place in the message
    public const int I3Bit = 74;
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

    // grid locators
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

    public const int DxpReportBits = 5;                       // DXpedition: (dB + 30)/2
    public const int DxpReportOffset = 30;
    public const int DxpReportMax = 31;
    public const int FdTxBits = 4;                            // ARRL Field Day
    public const int FdTxPerType = 16;
    public const int FdTxMax = 32;
    public const int FdClassBits = 3;
    public const int FdSectionBits = 7;
    public const int TelemetryDigits = 18;                    // hexadecimal
    public const int TelemetryGroup = 6;
    public static readonly int[] TelemetryBits = [23, 24, 24];
    public const int WsprDbmBits = 5;                         // WSPR-type messages
    public const int WsprDbmMax = 60;
    public const double WsprDbmScale = 0.3;
    public const int WsprPrefixBits = 16;
    public const int WsprPrefixes = 46656;                    // 36^3; larger values are suffixes
    public const int WsprKindBit = 48;                        // two bits that tell the kinds apart
    public const int RttyStateBase = 8000;                    // RTTY Roundup; smaller values are serial numbers
    public const int RttyReportBits = 3;
    public const int RttyReportMax = 7;
    public const int RttyReportBase = 529;                    // 529 to 599 are sent as 0 to 7
    public const int RttyExchBits = 13;
    public static readonly string[] NonstdEnds = ["", " RRR", " RR73", " 73"];      // nonstandard callsigns
    public const int NonstdReportBits = 2;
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
    public const int SampleMax = 32767;

    // ==== 7  exit codes of the programs ==========================================

    public const int ExitOk = 0;
    public const int ExitBadInput = 1;                        // decoder: the WAV; encoder: an option
    public const int ExitUsage = 2;
    public const int ExitNotPossible = 51;                    // the message cannot be sent as FT8
    public const int ExitOutput = 60;
    public const int ExitInput = 70;
    public const int ExitMessageCount = 255;
    public const int MaxResults = 128;                        // messages printed by the decoder

    // ==== 8  spectrogram =========================================================

    // noise reference
    public const double P10ToMean = 1/0.105361;               // 10th percentile of noise power to its mean
    public const double MedianDb = 1.6;                       // median of noise, dB below the mean
    public const double SilentRow = 1e-6;                     // a row is silent below this share of the median
    public const int MinRows = 8;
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

    // ==== 9  implementation ======================================================

    public const int DefaultThreads = 4;
    public const string ThreadsVariable = "FT8_NTHREADS";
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
    public const int ParityBytes = 11;                        // bytes of its parity bits
    public const float OsdRounding = 1.0001f;                 // sums within this factor are compared exactly
    public const int RadixIndexBits = 11;                     // sorting, see Ranking
    public const int RadixMax = 1 << RadixIndexBits;
    public const int RadixBits = 8;
    public const int RadixPasses = 4;
}
