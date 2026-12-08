# ADR-0019: A release reads aloud as installed, and Phonon is the one engine in process

**Status:** accepted · **Date:** 2026-12-08 · **Supersedes:** ADR-0007 (Kokoro on the GPU) and the Kokoro half of ADR-0002 · **Amends:** ADR-0008 (the layout model "when installed"), ADR-0009 (Phonon as a second engine), ADR-0018 (what a release carries)

## Decision

Two things, decided together by the operator on 8 December 2026, while the application has one
reader and a drastic change costs no one else anything.

1. **In-process Kokoro is removed.** `KokoroTtsProvider`, its CPU and WebGPU runners, the phoneme
   duration timing, the 54 voices a release carried, the `KokoroSharp.CPU` package and the
   settings (`KokoroModelPath`, `KokoroVoicesDirectory`, `KokoroVoiceId`, `KokoroAcceleration`,
   `KokoroGpuModelPath`) are gone, with their tests, the conversion scripts and the downloads in
   the application. Phonon is the one engine that runs in process. A reader who wants Kokoro
   serves it through the speech route (ADR-0016), as any other voice. `SpeechProviderId` `auto`,
   an empty id and an id no longer known (`kokoro`) all mean Phonon, and a settings file that
   still holds the removed settings loads.
2. **A release carries what reading aloud needs.** Beside the application, in folders of their
   own, all Apache-2.0, each file checked by SHA-256 when the package is built:

   | Folder | What | Size | Fetched by |
   |---|---|---|---|
   | `phonon-31m-en/` | Phonon's model and its 25 voices | 70 MB (voices 7 MB) | `tools/setup-phonon.sh`, `PHONON_MODEL_ONLY=1` |
   | `layout/` | Docling Heron with an INT8 backbone | 69 MB | `tools/fetch-layout-model.sh` |
   | `cohere-aligner/` | the word aligner (ADR-0018) | 231 MB | `tools/fetch-word-aligner.sh` |

   Phonon's runtime was carried already. The application looks in the reader's own directories
   first and in these folders after (`PhononModel.Locate`, `LayoutModelResolver.DefaultDirectories`,
   `ServiceRegistry.WordAlignerDirectory`), so a model the reader installed, the FP32 layout
   model for a GPU among them, is the one used. The application still fetches nothing by itself.
   The package build does the fetching (`add_bundled_models` in `packaging/common.sh`;
   `WITH_MODELS=yes` in the workflows).

Not carried: the formula model (594 MB; ADR-0011 measured its speed and its transcriptions, and
did not show that it improves interpretation), the FP32 layout model (164 MB, for a GPU),
PP-DocLayoutV3, and anything a reader's own server runs.

## Why

A reader who installed 0.1.16 met a set-up window, chose between two voices they had not heard,
and waited for three downloads before a page could be read. Every one of those choices had a
recommended answer that nearly everyone should take. Carrying the recommended answers removes the
window from a first start and leaves it, under Help, for the one question that has no default:
how maths is read.

Kokoro goes because Phonon does the same work better here and carrying two engines doubled what
had to be kept right: two sets of voices and settings, a GPU path with its own model conversion
and output check (ADR-0007), a second timing source already retired (ADR-0018), and a package of
its own. ADR-0009 measured Phonon at a real-time factor of 0.061 against Kokoro's 0.224 on the
same CPU.

## Measured

- **Kokoro cost more in a package than its model.** Removing it took 72 files and 104.6 MB out of
  the Linux tree with no model in it: `MisakiSharp.dll` (its pronunciation dictionaries) 69 MB,
  the voices 28 MB, NumSharp, NAudio and OpenTK the rest. In the source: 2,035 lines removed from
  `src`, `tests` and `tools` against 182 added.
- **The package grew by less than the models.** The Linux tree was 515 MB with the aligner and
  Kokoro's parts (ADR-0018's build, without Phonon's library) and is 563 MB with Phonon's library
  (11 MB), its model, the layout model and the aligner. As a zstd archive: 356.5 MB then, 380.1 MB
  now.
- **It reads as installed.** The packaged application, in a profile with empty configuration,
  data, cache and state directories, narrated a two-column PDF with `narrate`: 6 passages, 14 s
  of audio in 16 s, voice Maeve on Phonon, the layout model run on the CPU, 6 of 6 passages with
  word timing. Nothing was downloaded and nothing was written beside the application. Started
  on a virtual display with a PDF and another empty profile, it opened the main window with the
  document and Maeve in the voice list, not the set-up window.
- **Tests.** The solution builds with 0 warnings and the suites pass (`docs/status.md`, item 146,
  has the counts). `PhononModelTests` and `LayoutModelResolverTests` cover which folder is used;
  `LayoutBundleTests` holds the layout script to the file the application downloads, as
  `PhononModelTests` and `CohereAlignerTests` hold the other two scripts.

## Considered

- **A small selection of voices** rather than all 25. The voices are 7 MB of the 70; choosing
  among them would save a few megabytes and make the list in a release differ from the one
  `tools/setup-phonon.sh` and the application's own download give. All are carried.
- **Downloading at first start** in place of carrying. That is the set-up window again with the
  questions hidden, and a first start that fails without a network.
- **PP-DocLayoutV4** as the carried layout model. RailReaderCore 0.101.0 runs it (INT8 64 MB,
  FP32 136 MB, model-supplied reading order, and the classes Heron lacks: references and equation
  numbers). The adapter does not offer it yet, and which of the two gives the better reading here
  has not been measured; the carried file is one script's change when it has.
- **Keeping Kokoro's settings** so that an old settings file selects it through the speech route.
  A server needs an address the old settings never had.

## Not done, and risks

- **The carried layout model reads differently on a processor without VNNI.** *Settled by
  ADR-0020, the same day: both models were measured as INT8 and FP32 on such a processor, and
  the release carries PP-DocLayoutV4's INT8 file, which holds there. As it was found:* Found by
  the pull request's workflow. On the Linux runner (AMD EPYC 7763: AVX2, no VNNI) the INT8 file found no
  display equation on the website's sample note and made 8 headings and 15 text blocks of it; on
  the machine this was written on (AVX-VNNI) the same file gives 3 display equations, 6 headings
  and 9 text blocks, exactly as the FP32 export does. A synthetic two-column page that plans to
  6 passages here planned to none there. One real page and one runner: enough to say the INT8
  file's output depends on the processor, not how often or how badly. The note was still read
  (25 passages, all word-timed), with its equations as prose. This is the file the application
  has recommended since ADR-0008, so the release is no worse than a set-up download was, but it
  is now what every reader gets. To settle with the choice between Heron and PP-DocLayoutV4:
  compare INT8 and FP32 of each on such a processor, and carry FP32, an INT8 export that does
  not saturate there, or choose by processor.
- **Little seen in the window.** The first start was watched as far as the main window opening.
  Settings, the Models and endpoints menu and set-up from Help without Kokoro's entries were
  built and not looked at, and nothing was played in the window.
- **Windows.** The Windows package and installer with the three folders are built and checked by
  the pull-request workflow only; Phonon has not spoken on Windows before that workflow's
  "A fresh install reads aloud" step.
- **A read-only folder.** The folders are read in place, and in an AppImage they are inside a
  read-only image. With the three folders made read-only in the unpacked tree the same narration
  ran and was timed 6 of 6; a mounted AppImage is checked by the pull-request workflow, not here.
- **A reader's own half-finished download** of Phonon in the data directory is passed over for
  the carried model (`PhononModel.Locate` needs every file and the voice list). A complete older
  copy there is used before the carried one, and will be until it is removed: when the pinned
  model revision next changes, that rule needs a version to compare.
- **Releases depend on Hugging Face three times over** when they are built (ADR-0018 has the
  mitigation: digests here, `HF_ENDPOINT` for a mirror).
- **Audio made with Kokoro** in a reader's cache is never asked for again (the engine's revision
  is in the key) and is not removed. Narrations saved with documents and the website's samples
  recorded with Kokoro still play: they carry their own audio.
- **The website and the release notes** still describe 0.1.16: two engines and a set-up window
  at first start. They change with the release.
