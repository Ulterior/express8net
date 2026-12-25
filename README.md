# express8net: FT8 decoder and encoder in C#

express8net decodes 15-second FT8 recordings, makes FT8 signals and draws spectrograms, for .NET 10.
It is all C#, with no native libraries, and runs on Windows and Linux.

![Spectrogram of a recording with 22 decoded messages](https://raw.githubusercontent.com/Ulterior/express8net/main/docs/spectrogram.png)

**Decoding speed comparison** on 2 cores of an Intel Xeon server (virtual machine, 8 GB of memory, Linux x64):

| Project | Depth 1 ST | Depth 2 ST | Depth 3 ST | Depth 1 MT4 | Depth 2 MT4 | Depth 3 MT4 |
|---|---|---|---|---|---|---|
| [express8c](https://github.com/Ulterior/express8c) (C) | 17 ms | 33 ms | 69 ms | 10 ms | 20 ms | 39 ms |
| [express8js](https://github.com/Ulterior/express8js) (JavaScript, Node.js 22) | 115 ms | 232 ms | 458 ms | – | – | – |
| [express8net](https://github.com/Ulterior/express8net) (C#, .NET 10) | 46 ms | 90 ms | 155 ms | 26 ms | 53 ms | 89 ms |
| [express8java](https://github.com/Ulterior/express8java) (Java 21) | 69 ms | 130 ms | 215 ms | 38 ms | 72 ms | 117 ms |
| [express8rust](https://github.com/Ulterior/express8rust) (Rust) | 17 ms | 37 ms | 74 ms | 10 ms | 23 ms | 45 ms |

ST is 1 thread and MT4 is 4 threads, which share the 2 cores here. The times are averages per 15-second recording over the
54 test recordings, for the decoding alone, once the program has warmed up. express8js always uses 1 thread.

It is a translation of [express8c](https://github.com/Ulterior/express8c), the C version. On the 54 test
recordings, both print exactly the same results at every depth. There is also a version in
[JavaScript](https://github.com/Ulterior/express8js).

**Contents:**
[Quick start](#quick-start) ·
[Library](#library) ·
[Threads](#threads) ·
[Decoder program](#decoder-program) ·
[Spectrogram](#spectrogram) ·
[Encoder program](#encoder-program) ·
[Programs without .NET](#programs-without-net) ·
[Speed](#speed) ·
[Tests](#tests) ·
[License and credits](#license-and-credits)

## Quick start

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and git:

```sh
git clone https://github.com/Ulterior/express8net
cd express8net
dotnet run -c Release --project src/Decode -- test/Express8Net.Tests/recordings/240822_182015.wav 2
```

```
filename, index, message, sync, SNR, dr, freq, nap, qual
test/Express8Net.Tests/recordings/240822_182015.wav, 0, UA3LID RW3DW KO84, 85.9, 4, 0.5, 908.9, 0, 1.00
test/Express8Net.Tests/recordings/240822_182015.wav, 1, CQ G0FHM JO02, 26.4, 0, 0.5, 577.6, 0, 1.00
test/Express8Net.Tests/recordings/240822_182015.wav, 2, F5OYA/P RX3VF R-09, 22.4, -10, 1.1, 1031.2, 0, 0.92
...
```

## Library

In your own project:

```sh
dotnet add package express8net
```

```csharp
using Express8Net;

var decoder = new Ft8Decoder();            // keep it from slot to slot: it remembers callsigns

WavFile slot = WavFile.Read("slot.wav");   // 12000 samples per second, mono, 16-bit
foreach (Ft8Message m in decoder.Decode(slot.Samples, new() { Depth = DecodeDepth.Normal }))
{
    Console.WriteLine($"{m.Snr} {m.TimeOffset:F1} {m.Frequency:F0} {m.Text}");
}

float[] audio = Ft8Encoder.Encode("CQ G0ABC IO91", frequency: 1500, sampleRate: 48000);
File.WriteAllBytes("cq.wav", WavFile.Create(48000, audio));
```

If you share a program that contains express8net, its [license](#license-and-credits) applies to the whole
program.

### `decoder.Decode(samples, options)`

`samples` is one 15-second slot, from the slot boundary on (seconds 0, 15, 30 or 45): 12000 samples per second
as `short`, or as `float` from -1 to 1. A shorter recording is filled up with silence, and a longer one is cut.

| `DecodeOptions` | Default | Meaning |
|---|---|---|
| `Depth` | `Normal` | `Fast`, `Normal` or `Deep`: how hard to search, see [Depth](#depth) |
| `LowFrequency`, `HighFrequency` | 200, 4000 | Band to search in Hz, for the lowest tone of a signal, from 100 to 4910 |
| `QsoFrequency` | 1500 | Signals within 10 Hz of this frequency are tried first |
| `RefineFix` | `false` | Find a few more signals on busy bands, see [below](#--refine-fix) |
| `Apriori` | `false` | Use what is known about your contact, see below |
| `MyCall`, `HisCall` | | Callsigns, for `Apriori` |
| `QsoState` | `Calling` | How far the contact has got, for `Apriori` |

It returns a list of messages in the order they were decoded, at most 200:

| `Ft8Message` | Meaning |
|---|---|
| `Text` | Decoded text |
| `Snr` | Signal-to-noise ratio in dB in 2500 Hz bandwidth, not below -24 |
| `TimeOffset` | Start time in seconds relative to the nominal start, which is 0.5 s into the slot |
| `Frequency` | Frequency of the lowest tone in Hz |
| `Sync` | Strength of the synchronisation tones relative to the noise |
| `Quality` | Near 1 is a clean decode, near 0 or negative is marginal and more likely false |
| `AprioriType` | Type of a-priori information used, 0 if none |

One decoder can only decode one recording at a time. To decode several at once, use a decoder for each. See also
[Threads](#threads).

### Known callsigns (`Apriori`)

When you wait for an answer, most of the next message is known already. With `Apriori` the decoder uses that to
find weaker signals near `QsoFrequency`:

```csharp
decoder.Decode(samples, new() { Apriori = true, MyCall = "LY1H", HisCall = "K1ABC", QsoFrequency = 1210, QsoState = QsoState.RogerReport });
```

| `QsoState` | It looks for |
|---|---|
| `Calling` | `CQ`, and messages to you |
| `Replying`, `Report` | messages to you, and those from the other station |
| `RogerReport`, `Rogers` | messages from the other station, and exactly `RRR`, `73` and `RR73` |
| `Signoff` | messages from the other station, `CQ`, and messages to you |

### Other members

| Member | Does |
|---|---|
| `Ft8Encoder.Encode(message, frequency, sampleRate)` | The audio of a message: 12.64 s, from -1 to 1. Start it 0.5 s after the slot boundary. |
| `Ft8Encoder.GetTones(message)` | The 79 tones, 0 to 7 |
| `WavFile.Read(path)`, `WavFile.Parse(bytes)` | Reads a mono 16-bit WAV file |
| `WavFile.Create(sampleRate, channels)` | Makes the bytes of a 16-bit WAV file, one array per channel |
| `Spectrogram.Draw(samples, messages, decoder.Sync, options)` | A [picture](#spectrogram); `ToPng()` makes a PNG file of it |
| `decoder.Callsigns.ToString()`, `.Load(text)` | Save and load the [callsigns](#hashed-callsigns) |

`Encode` and `GetTones` throw an `Ft8MessageException` if FT8 cannot send the text exactly. Its `Sent` is what a
receiver would show.

## Threads

The decoder uses 4 threads, or fewer if the computer has fewer processors. The number only changes the speed: the
messages are always the same. To set another one:

| Where | How |
|---|---|
| Library | `new Ft8Decoder(threads: 2)` |
| Decoder program | `--threads 2` |
| Decoder program, for all runs | `FT8_NTHREADS=2` in the environment. `--threads` takes precedence. |

When you decode several recordings at once, one thread for each decoder is usually best.

## Decoder program

```
express8net-decode <wav> [depth] [hashtable_file] [--png[=FILE]] [--refine-fix] [--threads N]
```

| Argument | Default | Meaning |
|---|---|---|
| `<wav>` | required | Recording to decode: mono, 16-bit, 12000 samples per second |
| `depth` | 1 | 1, 2 or 3: how hard to search |
| `hashtable_file` | none | Remembers callsigns between runs, see [Hashed callsigns](#hashed-callsigns) |
| `--png` | off | Draw a [spectrogram](#spectrogram) next to the WAV, with the extension `.png` |
| `--png=FILE` | off | Draw it to `FILE` |
| `--refine-fix` | off | Find a few more signals on busy bands |
| `--threads N` | 4 | Number of [threads](#threads) |

The `--` options can stand anywhere. The others go by position, so to give a callsign file you must also give
the depth. **The default depth of the program is 1 (`Fast`), that of the library is `Normal`.**

One line per message goes to standard output, after a header line. The columns are the members of `Ft8Message`;
`dr` is `TimeOffset`, `nap` is `AprioriType` and `qual` is `Quality`. At most 128 messages are printed. The line
`elapsed ...` and all error messages go to standard error.

### Depth

| Depth | How it works | Decodes in the 54 test recordings |
|---|---|---|
| 1, `Fast` | One stage, basic error correction | 343 |
| 2, `Normal` | Three stages, stronger error correction | 403 |
| 3, `Deep` | As 2, but also tries weaker candidates and harder error correction | 415 |

### `--refine-fix`

The original decoder has a small error in how it refines the start time of a signal. With this option the decoder
first does its normal work and then repeats the later stages with the error corrected. New messages are added at
the end of the list, and the normal results stay the same. It works at depth 2 and 3 and adds 1 message at depth 2
and 5 at depth 3 in the 54 test recordings.

### Hashed callsigns

FT8 shortens some callsigns to a hash. The decoder can show such a callsign only if it has heard it in full before:
`<...>` is not known, `<IK8HEQ>` was recognised. To remember callsigns from run to run, give a file name after the
depth and use the same file for each slot, in order of time. It is created if it does not exist, and has the same
format as in the C and JavaScript versions.

### Exit codes

| Code | Meaning |
|---|---|
| 0 | Decoded, even if no message was found, or the picture or callsign file could not be written |
| 1 | The WAV file cannot be opened or has the wrong format |
| 2 | No arguments, an unknown option, or a wrong depth or number of threads |

## Spectrogram

Frequency runs from left to right and time from top to bottom. Each message has a box around its signal and a label
with its index and text. The white curve at the bottom is the synchronisation strength at each frequency, and the
dotted line is the threshold for trying to decode.

| `SpectrogramOptions` | Environment variable | Default | Meaning |
|---|---|---|---|
| | `FT8_SPECTROGRAM` | | File name. Same as `--png=FILE`, and takes precedence over it. |
| `LowFrequency`, `HighFrequency` | `FT8_SPEC_FMIN`, `FT8_SPEC_FMAX` | 0, 4000 | Frequency range in Hz, up to 6000. One pixel is 3.125 Hz. |
| `Darkest`, `Brightest` | `FT8_SPEC_MIN`, `FT8_SPEC_MAX` | -8, 24 | Levels in dB, relative to the noise, of the darkest and brightest colour |
| `RowPixels` | `FT8_SPEC_ROWPX` | 2 | Height in pixels of each 0.04 s, 1 to 8 |
| `EvenOut` | `FT8_SPEC_FLATTIME` | off | Evens out level changes over time, such as noise bursts |
| `Boxes`, `Labels` | `FT8_SPEC_BOX`, `FT8_SPEC_LABELS` | on | Boxes and labels. `FT8_SPEC_MARKS=0` hides both. |
| `SyncCurve` | `FT8_SPEC_SYNC` | on | The curve at the bottom |
| `SyncMaximum`, `SyncHeight` | `FT8_SPEC_SYNCMAX`, `FT8_SPEC_SYNCH` | 6, 90 | Value at the top of the curve, and its height in pixels |
| `Ruler` | `FT8_SPEC_RULER` | on | The frequency scale |
| | `FT8_SPEC_DEBUG` | | File for a table of levels: column, Hz, noise, mean, maximum |

For on and off in the environment, use 1 and 0.

## Encoder program

`ft8` writes one message, and `multift8` writes many at different frequencies:

```
express8net-encode ft8      [options] <out.wav> <message>
express8net-encode multift8 [options] <out.wav> <messages.txt>
```

| Option | Default | Meaning |
|---|---|---|
| `-r`, `--sample-rate N` | 48000 | 12000 or 48000. Use 12000 for the decoder program. |
| `-b`, `--baseband F` | 1500, `multift8`: 235 | Frequency of the lowest tone in Hz, at least 51 |
| `--speedup N` | 1 | `ft8` only: plays N times as fast |
| `-c`, `--single-channel` | off | `multift8` only: all messages in one channel. Without it, each has its own. |
| `--spacing N` | 55 | `multift8` only: Hz from one message to the next |
| `-v`, `--verbose` | off | Report what is done |

`-` stands for standard output or input. An existing file is never overwritten.

| Exit code | Meaning |
|---|---|
| 0 | The file was written |
| 1, 2 | Wrong options or arguments, or the output file exists already |
| 51 | FT8 cannot send the message exactly |
| 60, 70 | The output cannot be written, the input cannot be read |
| 255 | No messages, or more than 254 |

## Programs without .NET

Published like this, a program is one file that needs no .NET on the computer:

```sh
dotnet publish src/Decode -c Release -r win-x64 -p:PublishAot=true -o out
```

Use `linux-x64` on Linux, and `src/Encode` for the encoder. This makes a small native program that starts at once. It
has to be made on the system it is for, needs a processor with AVX2 (Intel since 2013, AMD since 2015), and the
[C++ build tools](https://aka.ms/nativeaot-prerequisites) have to be installed.

Without those tools, and from any system, make a larger file (about 20 MB), which takes a few tenths of a second more to
start:

```sh
dotnet publish src/Decode -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:PublishTrimmed=true -p:PublishReadyToRun=true -o out
```

## Speed

The table at the top compares the versions.

The first slots after the start of a program take longer, about half a second, because .NET compiles the code while it
runs. Native programs do not have this delay. Most of the time goes into Fourier transforms.

## Tests

```sh
dotnet test -c Release
```

The 54 recordings are decoded at each depth, with and without `--refine-fix`, and compared with the output of express8c.
Other tests cover every form of message, the programs and their exit codes. Tested on Linux x64, also with the AVX2, AVX
and all other vector instructions switched off, and with the Windows build under Wine.

## License and credits

Copyright (C) 2026 Leo, LY1H. License: [GPL v3](LICENSE), without any warranty.

express8net is based on [express8c](https://github.com/Ulterior/express8c), which is based on
[express8](https://codeberg.org/hydrogen18/express8) by Eric Urban and, through it, on
[WSJT-X](https://wsjt.sourceforge.io) by Joe Taylor, K1JT, and the WSJT Development Group. The Fourier transforms are
those of [NumSharp](https://github.com/SciSharp/NumSharp). Copies and modified versions must keep the credits in
[NOTICE](NOTICE).
