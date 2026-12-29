// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
namespace KiwiSdrSkimmer;

/// <summary>All constants of this program that are not those of the decoder.</summary>
internal static class KiwiConstants
{
    // ==== command line ===========================================================

    public const string OptDepth = "--depth";
    public const string OptList = "--list";
    public const string OptUser = "--user";
    public const string OptPassword = "--password";
    public const string OptCentre = "--cf";
    public const string OptWidth = "--bw";
    public const string OptSave = "--save";
    public const string OptOutput = "--output";
    // the usual FT8 frequencies of the bands a KiwiSDR receives, in kHz
    public static readonly (string Name, double Khz)[] Bands = [("160m", 1840), ("80m", 3573), ("60m", 5357), ("40m", 7074), ("30m", 10136),
        ("20m", 14074), ("17m", 18100), ("15m", 21074), ("12m", 24915), ("10m", 28074)];
    public const string BandExample = "20m";
    public const double FreqExample = 14074;
    public const double FreqMin = 100;
    public const double FreqMax = 32000;
    public const int CentreDefault = 1500;                    // Hz above the dial frequency
    public const int WidthDefault = 2400;
    public const int WidthMin = 100;
    public const int PassbandMax = 6000;                      // half the sample rate
    public const string UserDefault = "express8net";          // shown in the receiver's list of users
    public const string ListFile = "kiwi_receivers.txt";      // next to the program
    public const string SaveName = "yyMMdd_HHmmss";           // start of the slot, UTC
    public const string TimeForm = "HHmmss";
    public const string JsonTimeForm = "yyyy-MM-ddTHH:mm:ssZ";
    public const int MessageWidth = 22;                       // of the message, before the country
    public const int VersionParts = 3;                        // of the version of the program
    public const string LogTimeForm = "yyyy-MM-dd HH:mm:ss";  // in the file of --output
    public const int LogKindWidth = 5;                        // of the kind of a line in it
    public const string CtySource = "../../cty.dat";          // seen from the program, in the release packages

    // ==== times ==================================================================

    public const int StepMs = 100;                            // wait at most this long for the network
    public const int KeepaliveMs = 1000;
    public const int ConnectMs = 30000;                       // lookup, connection and login
    public const int ConnectListMs = 10000;                   //   ... with others left to try
    public const int StallMs = 10000;                         // no audio for this long: reconnect
    public const int CloseMs = 1000;                          // for saying goodbye
    public const int BackoffMinMs = 2000;                     // pauses between attempts, doubled each time
    public const int BackoffMaxMs = 60000;
    public const int AddressMs = 5000;                        // the receiver looks up its own address
    public const int BusyMs = 30000;                          // the receiver is full or down
    public const int UpdateMs = 60000;                        // the receiver updates its database
    public const int RedirectMs = 2000;
    public const int MoveOnMs = 1000;                         // before the next receiver of the list
    public const int PassMs = 60000;                          // before the list is tried again
    public const int MsPerS = 1000;
    public const double HzPerKhz = 1000;
    public const int MaxRedirects = 6;

    public const int QuietSlots = 5;                          // after so many slots without a message it goes on to another receiver

    // timing of the audio, see KiwiSource
    public const int RateSpread = 100;                        // samples/s; other rates than 12000 are not supported
    public const double GapS = 1;                             // all of a window later than this: audio is missing ...
    public const double DriftS = 0.01;                        //   ... or than this: the receiver's clock is slow
    public const int WindowMs = 3000;
    public const double SlipS = 0.2;                          // within a slot, corrections up to this wait for the next one
    public const double FlushS = 3;                           // a slot is closed this long after its end
    public const double CoverMin = 0.75;                      // part of a slot that has to be there
    public const double CoverFull = 0.995;                    // from here on it counts as complete
    public const int SlotSeconds = 15;
    public const int SlotsWaiting = 2;                        // slots that wait to be decoded

    // the delay of a receiver, from the time offsets of the messages
    public const int DelayMessages = 5;                       // needs this many ...
    public const int DelayKeep = 50;                          //   ... and uses the last ones
    public const double DelayStep = 0.1;                      // s; smaller changes are not made
    public const double DelayMax = 5;
    public const int DelayEmpty = 2;                          // after so many slots without a message ...
    public const double DelayGuess = 2.5;                     //   ... it tries this, as the decoder finds nothing that is later

    // ==== protocol ===============================================================

    public const int KiwiPort = 8073;
    public const int HttpPort = 80;
    public const int HttpsPort = 443;
    public const int MaxPort = 65535;
    public const double RangeDefault = 30000;                 // kHz, highest frequency of a receiver
    public const int MessageMax = 1 << 20;                    // bytes; no receiver sends more at a time
    public const int TagLen = 3;                              // "SND" or "MSG"
    public const int SndHeader = 7;                           // flags, sequence number, S-meter
    public const int SndMeter = 5;                            // byte offset of the S-meter
    public const int FlagStereo = 0x08;
    public const int FlagAdpcm = 0x10;
    public const int FlagLittle = 0x80;                       // little-endian samples
    public const double MeterScale = 0.1;                     // S-meter in dBm
    public const double MeterZero = -127;

    // IMA ADPCM
    public static readonly int[] AdpcmSteps = [
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97,
        107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796,
        876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428,
        4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350,
        22385, 24623, 27086, 29794, 32767];
    public static readonly int[] AdpcmMoves = [-1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8];
}
