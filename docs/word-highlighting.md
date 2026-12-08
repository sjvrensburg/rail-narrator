# Word highlighting

English prose is highlighted word by word from timing measured on the audio that is played. One
model does this for every voice (ADR-0018): the alignment heads of Cohere Transcribe 2 Nano, run
in the application's own process from the model's encoder alone. It is given the script that was
spoken and the final, trimmed PCM that is cached and played, and returns where each word lies.
There is no pronunciation dictionary, so no passage is refused for a token such as "ggplot2",
"25th" or "1c".

Equations, and sentences whose maths is read in other words than the page's, keep whole-passage
highlighting: their spoken words do not correspond one to one to the printed symbols.

Speech engines no longer time their own words, and the Montreal Forced Aligner is no longer used.
Timing that an engine or MFA gave to audio already in the cache, or in a narration saved with a
document, is still shown.

## The model's files

A release of Rail Narrator carries the model: six files (231 MB, Apache-2.0) in `cohere-aligner`
beside the application, with a notice of where they come from and the licence. There is nothing
to install. The application looks first in `cohere-aligner` in the models directory
(`~/.local/share/rail-narrator/models/cohere-aligner`), so a copy put there is the one used.

Running from the source code, fetch them into the models directory:

```bash
bash tools/fetch-word-aligner.sh
```

That downloads the files from a pinned revision of their repository on Hugging Face and checks
each against its SHA-256. The package builds run the same script. Restart Rail Narrator
afterwards. Without the files every passage is highlighted whole, and Settings ▸ Reading says so.
`WordHighlighting: false` in the settings selects whole-passage highlighting even when cached
word cues exist.

The hosted files were made by `tools/cohere-aligner-model.py` (needs Python with `onnx` and
`numpy`), which anyone can run to make them again: it downloads about 260 MB from a pinned
revision of `whisperian/cohere-transcribe-2.0-nano-onnx`, checks each file against its SHA-256,
removes the parts of the model that alignment never reads, stores in 16 bits the weights that
export stores in 32, and writes the same bytes.

## What the application does

- Loads the model once (one to two seconds) while the reader is still looking at the page, and
  times each passage after it is synthesised, off the playback path: a passage plays as soon as
  it is spoken and its word timing attaches when it arrives.
- Matches every word to its ordered UTF-16 range in the spoken script
  (`SpokenWord.Tokenize`), then follows the source mappings to individual PDF word rectangles.
  Repeated words, ligatures, dehyphenation and expanded numbers retain their source links.
- Writes each word in the model's own vocabulary of word pieces; a character the vocabulary
  lacks is its bytes. Nothing is refused for want of a pronunciation.
- Cuts a passage longer than 35 s (the model's length) at the quietest tenth of a second of its
  last five, and joins the pieces' scores before the words are placed.
- Requires a time for every word, valid ordered intervals and known anchors
  (`TimedCueValidator`). The model gives no usable confidence, so confidence is left unknown
  rather than invented.
- Times a passage of maths said in other words too, when it keeps words of the page
  (ADR-0021): those words are linked to the page's words, and what it says between two of them
  to the part of the page between them, shown as one region while it is said. A paraphrase that
  keeps no word of the page (an equation alone) is highlighted whole and not timed.
- Falls back to whole-passage highlighting when the files are missing or alignment fails.
  Playback remains available and the timing status shows the reason. It never spreads words
  evenly across a clip.
- Keys alignment by PCM hash, spoken-script hash and the aligner's revision (its pipeline version
  and the digest of its files' description). A new aligner revision realigns cached speech
  without synthesising it again. PCM hash checking also detects a same-length replacement of
  cached audio.
- Reads PortAudio's callback DAC timestamps and stream clock to estimate the presented content
  position. Underrun silence does not advance that position. WSOLA carries an output-to-source
  map through speed changes. Highlights refresh on animation frames; camera movement is
  throttled separately.

English integers and decimals are expanded before synthesis so the words the engine speaks are
the words the aligner is given.

## What it cannot do

- **It cannot tell that the audio does not speak the script.** It places whatever words it is
  given. A word the engine skipped or misread still gets a time (measured: a replaced word
  scores inside the range of untouched passages). MFA did not check this either.
- **Words spoken unlike their spelling** ("kW", "CAPM", "Sect.") and spoken numbers are where it
  was seen to differ most from another aligner.
- English only is the application's rule, not the model's.

## Verification and remaining accuracy work

Measured on 8 December 2026 (ADR-0018 has the detail): on 495 cached passages of this
application's narration (61 minutes, Phonon and Kokoro) every passage was aligned, with word
starts a median 10 ms from MFA's and 95 to 97.5 % within 50 ms; MFA, run again on 195 of them,
aligned 138. That is agreement between two aligners, not accuracy. On an independent benchmark
against boundaries placed by people (Olewave's FA-Bench) the model's mean boundary error is
20.8 ms and MFA's 27.2 ms.

Run the model-free suite with `dotnet test RailNarrator.slnx -c Release`. To run the real model:

```bash
RAIL_NARRATOR_ALIGNER_MODEL=~/.local/share/rail-narrator/models/cohere-aligner \
  dotnet test tests/RailNarrator.Speech.Tests -c Release --filter FullyQualifiedName~CohereAlignerTests
RN_AUDIO_INTEGRATION=1 dotnet test tests/RailNarrator.Audio.Tests -c Release \
  --filter FullyQualifiedName~DeviceIntegrationTests
```

The first holds the model's features, labels and a real passage's word times to the reference in
Python, and the files to the digests the fetch script pins; the pull-request checks run it on the
packaged copy on Windows and Linux. The second uses silent PCM on a real output device and checks pause, seek, speed changes
and final drain. Normal runs skip both.

No end-to-end millisecond accuracy bound is claimed. Manually label word onsets in a varied
speech corpus and measure median, p95 and worst alignment error; then use output loopback and
display capture to measure the audible-to-visible offset at several speeds and on different
devices. WSOLA overlaps multiple source regions, so its weighted source map is a correspondence
estimate. Device timestamp quality, compositor delay and display refresh also remain part of the
error budget.
