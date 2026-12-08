# ADR-0018: Word timing from Cohere Transcribe's alignment heads

**Status:** accepted · **Date:** 2026-12-08 · **Follows:** ADR-0004 (alignment policy) · **Supersedes:** ADR-0013 (engine word timing)

## Decision

The word aligner is the alignment heads of Cohere Transcribe 2 Nano, run in process on ONNX
Runtime (`CohereForcedAligner`, an `IForcedAligner`), and it is the one source of word timing, for
every voice, with no choice of source to offer the reader.

Made in steps. The first added the aligner beside the Montreal Forced Aligner. The second removed
MFA (its worker, settings and set-up script), the engines' own word timing (ADR-0013: Phonon's
attention with the patch carried against Gradium's library, and the offer of Kokoro's timed
export) and the setting that chose between them: the coordinator no longer takes word cues from
an engine, and Gradium's library is built as published. The third put the aligner's files in every
release: hosted on Hugging Face as the recipe writes them, fetched by the package builds
(`tools/fetch-word-aligner.sh`, a pinned revision and a SHA-256 per file) into `cohere-aligner/`
beside the application, where it looks when the reader's models directory has none. The
in-process Kokoro engine was removed the same day, and the voice and the layout model joined
the aligner in a release (ADR-0019). Without the files (a build
from the source code that has not fetched them) a passage is highlighted whole.

Timings an engine or MFA gave to audio already in a reader's cache, and those in a narration
saved with a document, are shown as recorded (`TimingProvenance.ModelAttention` and
`NativeDuration` remain for that); a cached passage is measured again by the aligner when it is
next prepared. Phonon's audio is made again once, because its revision named the timing recipe.

- **Only the encoder is used.** Given the transcript, the model times words from two heads on its
  encoder: a score for every label each 80 ms, read at layer 8, and a score for "a word starts" and
  "a word ends" each 10 ms, read at layer 18. The decoder, its cache initialiser and encoder layers
  19 to 24 are never read, so `tools/cohere-aligner-model.py` leaves them out. What remains gives the
  whole export's outputs bit for bit.
- **The files** come from the ONNX export `whisperian/cohere-transcribe-2.0-nano-onnx`, pinned by
  revision and SHA-256 in that tool. Its linear layers are in 4 bits; the rest was in 32 and is
  stored in 16 and widened when the graph loads (the weights were trained in 16: the largest
  difference is 3e-8). 231 MB (the cut alone is 326 MB, the whole export 546 MB); 187 MB compressed.
  Apache-2.0, as the model is.
- **The method is the reference's** (Hugging Face Transformers' implementation for Cohere ASR V2):
  the best path through the transcript's labels (`CtcWordPath.LabelSpans`), then each word's edges
  moved to the likeliest boundaries within 0.48 s of the path's, words at least 60 ms long
  (`PlaceWordBoundaries`). The labels are the model's own byte-pair vocabulary
  (`AlignmentTokenizer`); the features are its log-mel frontend from its own tables
  (`LogMelFrontend`). Tests hold each to the reference in Python
  (`tools/cohere-aligner-fixtures.py`).
- **No dictionary.** A character the vocabulary lacks is its UTF-8 bytes, each a label. Nothing is
  refused for want of a pronunciation.
- **A passage longer than 35 s** (the model's length) is cut at the quietest tenth of a second of
  its last five, on a label frame, and its scores are joined before the words are placed.

## Why

- MFA is a multi-gigabyte environment installed from the source code, on Linux only, that takes 10
  to 25 s to start and refuses any passage holding a token its dictionary and G2P model cannot
  pronounce. Of 1,304 cached passages that speak their source word for word, 53 had no word timing,
  and 52 of those were that refusal: "1c", "3a", "25th", "ggplot2", "ERA5", "1980s", "ɛ", "www",
  "universität", a footnote mark run into its word ("countries1").
- On an independent benchmark against human-placed boundaries (Olewave's FA-Bench, TIMIT and
  Buckeye, read 2026-12-08), given the reference transcript: Cohere Transcribe 2.0 Nano word F1 at
  20 ms 0.714 and mean boundary error 20.8 ms; Montreal Forced Aligner 0.658 and 27.2 ms. (The
  benchmark's maker sells an aligner of its own, shown unranked; the speech is human, not
  synthetic; MFA was run there with another acoustic model than ours.) MFA is therefore not a
  reference to hold the new aligner to, only another aligner to compare with.

## Measured (2026-12-08, i7-12700H laptop, the Python reference; 495 cached passages, 61 min, 8,948 words)

| | Cohere, encoder only | MFA 3.3.9 | Phonon's attention (ADR-0013) |
|---|---|---|---|
| Passages aligned | 495 of 495 | 138 of the 195 run again | (not run again) |
| Word starts against MFA: mean, median | 11 to 19 ms, 10 ms | | 32 ms, 24 ms |
| Within 50 ms / 100 ms of MFA | 95 to 97.5 % / 97.6 to 99.1 % | | 84.5 % / 97.9 % |
| Time, of the audio's length | 0.12 to 0.17 on four threads | 0.12 | none of its own |
| Start-up | 1 to 2 s | 10 to 25 s | |

The ranges are over three groups: 200 Phonon passages and 100 Kokoro passages against the MFA
timing stored with them, and 142 Phonon passages against MFA run again (129 aligned), where
Phonon's own timing is from.

- **Agreement, not accuracy.** The two aligners are a median 10 ms apart, less than either's error
  against people on the benchmark. Where they differ by more than 200 ms (32 of 438 passages have
  such a word, the worst about 1 s) Phonon's timing is nearer Cohere's 17 times and MFA's 7. In the
  passages read, these were words spoken otherwise than written ("kW", "CAPM", "Sect.") and spoken
  numbers; MFA looked wrong in some and Cohere in at least one ("point three").
- **The tokens MFA refused.** On the 53 passages, every one aligned. Against MFA given a guess at
  how each refused token was spoken ("25th" as "twenty fifth", "ggplot2" as "g g plot two"), those
  tokens' starts are a median 10 ms away and 96 % within 100 ms (53 tokens).
- **Long passages.** Three passages joined into one of 47 to 59 s (six of them), aligned whole in
  two pieces: word starts a mean 2.9 ms from the same passages aligned alone, 99.9 % within 100 ms.
- **The port.** `CohereForcedAligner` on a real passage of Phonon's: every word edge where the
  Python reference puts it, to the millisecond; its features within 5e-7 of the reference's.
  Through the application (`narrate`, isolated directories, Phonon, word timing from the aligner):
  5 of 5 passages word-timed, "ggplot2", "ERA5", "25th" and "1980s" among them; 9 s waiting for the
  aligner for 35 s of audio while Phonon was speaking on the same processor.
- **Where the time goes.** The encoder is about 85 %; in it the 4-bit linear layers (`MatMulNBits`)
  are 63 % and the convolutions 17 %. More than four threads bought nothing.

## Tried and not taken

- **The label head alone** (encoder layers 1 to 8, 175 MB, 0.09 of real time): starts a mean 30 ms
  from MFA and 87.7 % within 50 ms, which is where Phonon's attention is. The boundary head is what
  buys the precision.
- **A confidence from the label scores**, to refuse a wrong timing. For each word, the worst of its
  labels' best log-probabilities in its frames (one column of the head's output, an id no
  transcript uses, is far above the rest in every frame and was left out). Untouched passages'
  least confident word: −7 to −51. A word replaced by another: −20 to −58 at the change. Three
  spoken words missing from the script: −1 to −28. Low confidence did not go with disagreement
  with MFA (1 to 2 % at every threshold, the base rate). The label head is not a recogniser: a
  frame's best label is often not the spoken one. So the aligner places whatever script it is
  given, and says so in `CtcWordPath`.

## Not done, and risks

- **Nothing checks that the audio speaks the script.** MFA did not either (its refusals were the
  dictionary's and, three times in the cache, a beam it could not keep to), so this is no worse;
  but with the engines' own timing gone there is no second measurement to compare with.
- **A release carries a model, and is larger for it.** The rule was that no model is bundled, with
  Kokoro's voices the one exception. The aligner's files are the second: every voice's word
  highlighting needs them, only this application reads them, and a download offered at set-up
  would be one more choice for a feature that was the engine's own before. The Linux archive
  built here was 357 MB with them (zstd, without Phonon's library), against 156 to 188 MB for the
  packages of 0.1.16; the files compress to about 190 MB. A reader who updates downloads them
  again with each release, except through the AppImage's zsync, which fetches only what changed.
- **Releases depend on Hugging Face being reachable** when they are built, as they already do on
  GitHub for Gradium's sources. The digests are in this repository, so the files can be hosted
  elsewhere (`HF_ENDPOINT` names a mirror) or made again with the recipe, and a file that is not
  the pinned one stops the build.
- **English only is still the coordinator's rule** (`AlignAssetAsync`), from the MFA model. The
  Cohere model times fourteen languages; its card says word timing was evaluated on English,
  French and Dutch.
- **Letters as symbols.** The engine is given "eh sub tee" for "a sub t" (`LetterNames.ForSpeech`)
  and the aligner the script's "a" and "t", as MFA was. Not measured apart.
- **Faster**: an export with the linear layers in 8 or 16 bits rather than 4, and the GPU through
  WebGPU as layout uses it, were not tried.
- Voices measured: Phonon's Maeve and Kokoro's voices in the cache. The model is days old, and the
  export is one person's.
- Not seen or listened to in the application's window.
