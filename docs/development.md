# Developing Rail Narrator

How the project is built, tested, laid out and released. For what Rail Narrator does and how to
install it, see the [README](../README.md). What is verified, and how it was measured, is in
[status.md](status.md); the design is in [architecture.md](architecture.md) and the decisions,
each with its measurement, in [decisions/](decisions/). [CLAUDE.md](../CLAUDE.md) is the working
guide for coding agents and is as useful to a person.

Built on [RailReaderCore](https://github.com/sjvrensburg/RailReaderCore) for PDF
rendering, layout, reading order and OCR. Nothing in Core's PDF stack is replaced.

```
PDF ──► RailReaderCore extraction ──► source anchors + reading units
     ──► narration plan (source-linked script)
     ──► TTS clips with known sample counts
     ──► playback media clock (frames the device actually presented)
     ──► highlights + follow camera
```

The two mappings that matter are kept separate, because conflating them is how a
reader confidently highlights the wrong text:

```
audio sample position ──► spoken script range
spoken script range   ──► original PDF source anchors
```

## Build, test and run from source

Needs the .NET 10 SDK (pinned by `global.json`) and `libportaudio.so.2`.

```bash
dotnet build RailNarrator.slnx -c Release
dotnet test RailNarrator.slnx -c Release          # needs no GPU, network, model or sound card

# What a release carries beside the application, a build from source fetches once (each file
# checked by SHA-256; see docs/model-manifest.json). Nothing is fetched implicitly.
tools/setup-phonon.sh                # the speech engine: builds its library (needs git and a Rust toolchain), fetches the model and voices; ADR-0009
bash tools/fetch-layout-model.sh     # the layout model (PP-DocLayoutV4 INT8, 63 MB), into the models directory
bash tools/fetch-word-aligner.sh     # the word aligner (231 MB), for word-by-word highlighting; ADR-0018

# Run (a PDF on the command line is loaded, never auto-played)
dotnet run --project src/RailNarrator.App -c Release -- path/to/document.pdf
```

Without the aligner's files a passage is highlighted whole; see
[word highlighting](word-highlighting.md). Without the layout model every block is read as text.

## Headless verification harness

`rail-narrator-smoke` supplies headless extraction and synthesis checks; tests also
cover alignment and native audio playback. It needs
no display and no sound card for most commands.

```bash
dotnet build tools/RailNarrator.Smoke -c Release
S=tools/RailNarrator.Smoke/bin/Release/net10.0/rail-narrator-smoke

$S fixture twocol /tmp/twocol.pdf    # write a synthetic PDF with known geometry
$S extract /tmp/twocol.pdf           # dump coverage, blocks, lines, char boxes
$S plan    /tmp/twocol.pdf           # extract + plan; dump the spoken script and links
$S audio                             # enumerate devices, measure the media clock
P=~/.local/share/rail-narrator/phonon   # where tools/setup-phonon.sh installed Phonon (or set RAIL_NARRATOR_PHONON_DIR)
$S providers --phonon-dir $P
$S speak /tmp/twocol.pdf --provider phonon --phonon-dir $P --out /tmp/wav
$S all --phonon-dir $P               # whole chain, printed pass/fail summary
```

## Layout

| Project | Responsibility | Depends on |
|---|---|---|
| `RailNarrator.Domain` | Anchors, reading units, plans, source maps, cue scheduling, playback state, follow policy, caching keys | *nothing* |
| `RailNarrator.Pdf` | RailReaderCore adapter: extraction snapshots, page rasters rendered off the UI thread, coordinate transforms, hit-testing, overlays | Core, SkiaSharp |
| `RailNarrator.Speech` | Phonon (Gradium's C library), ZONOS3 and OpenAI-speech-route adapters, the word aligner (Cohere Transcribe's alignment heads on ONNX Runtime), PCM/WAV codecs | Domain |
| `RailNarrator.Audio` | Output device, resampling, pitch-preserving speed, media clock | Domain |
| `RailNarrator.Inference` | Maths interpretation (page image + context → words), transcription, verbalisation, validation, local rule reader; over an OpenAI-compatible endpoint or Claude; the formula model in-process | Domain, Core.Vlm, Anthropic SDK, ONNX Runtime, SkiaSharp |
| `RailNarrator.Infrastructure` | XDG settings, caches, model manifest and downloads, sidecar lifecycle | Domain |
| `RailNarrator.App` | Avalonia views, commands, Skia-backed PDF surface | all of the above |

`RailNarrator.Domain` has no dependencies. Its tests run without a GPU, network,
model or sound card.

## Design decisions

Recorded in `docs/decisions/`, each with the measurement that drove it:

- **[ADR-0001](decisions/ADR-0001-stack-and-core-pin.md)** — stack, and why RailReaderCore is pinned to published packages (0.105.0)
- **[ADR-0002](decisions/ADR-0002-speech-provider.md)** — Kokoro default, ZONOS3 alternative; both measured, neither inert (in-process Kokoro removed by ADR-0019)
- **[ADR-0003](decisions/ADR-0003-audio-backend.md)** — PortAudio callback DAC timestamps and the presented-frame clock
- **[ADR-0004](decisions/ADR-0004-alignment-policy.md)** — local word alignment with validated sentence/equation fallback
- **[ADR-0005](decisions/ADR-0005-geometry-and-word-spacing.md)** — coordinate frames, and why word boundaries need both the text layer and the geometry
- **[ADR-0006](decisions/ADR-0006-layout-on-the-gpu.md)** — layout analysis on the GPU when one is usable (about twice as fast on a 24-page chapter), the CPU otherwise
- **[ADR-0007](decisions/ADR-0007-kokoro-on-the-gpu.md)** — superseded by ADR-0019: Kokoro on the GPU through WebGPU (Vulkan), never CUDA or ROCm; fp32 with int32 tokens, every clip checked, CPU fallback
- **[ADR-0008](decisions/ADR-0008-heron-layout-model.md)** — superseded as the default by ADR-0020: Docling Heron as the layout model (FP32 on the GPU, INT8 on the CPU, XY-cut++ order), references found by their heading; 1.5–2.4× faster than PP-DocLayoutV3
- **[ADR-0009](decisions/ADR-0009-phonon-speech-engine.md)** — Phonon (Gradium, Apache 2.0) as a second speech engine through Gradium's C library: real-time factor 0.061 against Kokoro's 0.224 on the same CPU, word alignment 34/40 passages against 35/40; Maeve by default
- **[ADR-0010](decisions/ADR-0010-claude-for-maths.md)** — Claude as an option for both maths endpoints, beside any OpenAI-compatible one: Core's client for the vision model, Anthropic's .NET SDK for interpretation; tested against a stubbed transport and, on one drawn equation, the real API
- **[ADR-0011](decisions/ADR-0011-formula-model.md)** — PP-FormulaNet_plus-M as a formula model for display equations, in-process on the CPU: its LaTeX given to the language model with or in place of the page image, read by rule when there is no interpretation, and checked against the page's text layer; 80 equations of one paper in 72 s, 15 of them compared with the page
- **[ADR-0012](decisions/ADR-0012-saved-narration.md)** — a whole document narrated once to a file beside the PDF (script, Opus audio, timings) and played from it with no model and no engine; an M4B audiobook with chapters from it
- **[ADR-0013](decisions/ADR-0013-engine-word-timing.md)** — superseded by ADR-0018: word timing from the speech engine itself, beside the aligner (Phonon from the attention head that follows its text, Kokoro from its phoneme durations)
- **[ADR-0014](decisions/ADR-0014-review-annotations.md)** — review annotations: pause, note what was just read, carry on; RailReader2's tools through Core's model, kept by content hash, exported as Markdown, an annotated copy or RailReader2 JSON, and carried to a revised PDF by the words they are on
- **[ADR-0024](decisions/ADR-0024-annotations-in-the-pdf.md)** — the reader's annotations written into their own PDF, asked once for each document; a document's id is the hash of its bytes as first seen, so it stays the same document
- **[ADR-0015](decisions/ADR-0015-hosted-maths-by-default.md)** — a hosted language model for maths by default: Claude for a new installation, OpenAI a service of its own, None a choice
- **[ADR-0018](decisions/ADR-0018-cohere-word-aligner.md)** — one word aligner for every voice: the alignment heads of Cohere Transcribe 2 Nano, encoder only, in process; no dictionary to fall outside of; MFA and the engines' own word timing removed
- **[ADR-0019](decisions/ADR-0019-reads-aloud-as-installed.md)** — a release reads aloud as installed: it carries Phonon's model and voices (70 MB), the INT8 layout model (PP-DocLayoutV4 since ADR-0020, 63 MB) and the word aligner beside the application, each looked for after the reader's own; in-process Kokoro removed (104.6 MB out of the package, 2,035 lines out of the source), Phonon the one engine in process
- **[ADR-0020](decisions/ADR-0020-pp-doclayout-v4.md)** — PP-DocLayoutV4 as the layout model: comparable to Heron on 44 papers (0 headings out of order in either, scripts within 1 % in length; titles, references, footnotes and equation numbers found by the model), and its INT8 file reads the same on a processor without VNNI, where Heron's finds no equation or caption; a stamp set sideways in the margin (arXiv's) is not read
- **[ADR-0021](decisions/ADR-0021-following-a-paraphrase.md)** — a passage of maths said in other words followed on the page: the words it keeps of the page (the longest common subsequence with its printed reading, in runs of six letters or more) linked to those words and timed by the aligner, what it says between them shown as the region between; an equation alone highlighted whole
- **[ADR-0017](decisions/ADR-0017-loudness-and-joins.md)** — one loudness and clean joins for any engine: a BS.1770 gain to −23 LUFS, 10 ms run-in and fades, a 500 ms least pause; by default both for a speech server, loudness for Phonon, neither for Kokoro and ZONOS3
- **[ADR-0016](decisions/ADR-0016-openai-speech-route.md)** — any server with OpenAI's `/v1/audio/speech` as the voice: contract fields only, WAV read by its header, no `speed`, voices from settings

## Building a release

Releases are built by `.github/workflows/release.yml` when a `v*` tag is pushed: the Linux
archive and AppImage on Ubuntu 22.04 (so the bundled native libraries need no newer glibc than
that; `packaging/check-glibc.sh` enforces 2.35), the Windows zip and installer on Windows, all with
Phonon's runtime, and a GitHub release with them and their SHA-256 sums. The notes come from
`docs/releases/<tag>.md`, which must exist. Before tagging, bump `VersionPrefix` in
`Directory.Build.props` and add a `<release>` to
`packaging/io.github.sjvrensburg.RailNarrator.metainfo.xml`. `.github/workflows/packages.yml`
builds the same packages for every pull request and tries them: the AppImage is run, and the
installer is installed, run and uninstalled.

Locally:

```bash
./packaging/build-release.sh          # self-contained linux-x64 archive (COMPRESS=gz for .tar.gz)
./packaging/build-windows.sh          # self-contained win-x64 folder and zip (and the installer, with Inno Setup)
./packaging/build-appimage.sh         # the AppImage, from build-release.sh's staging tree
```

The Linux archive is an FHS-shaped tree (`usr/bin`, `usr/lib/rail-narrator`,
`usr/share/applications`) with a relocatable launcher, `rail-narrator.desktop` with
`MimeType=application/pdf`, and `NATIVE-DEPENDENCIES.txt`. On Windows (Git Bash, with CMake, MSVC
and cargo) `build-windows.sh` also builds PortAudio v19.7.0 from a pinned commit and Phonon's
`ptts_ffi.dll`; on Linux it cross-publishes the .NET part only. The Windows folder holds
`rail-narrator.exe` and `rail-narrator-cli.exe`, the console program for `narrate`, `export` and `voice`,
which a GUI executable cannot serve on Windows. `.github/workflows/windows.yml` builds, tests and
packages on a Windows runner for every pull request.

Both carry what reading aloud needs, so a release works as installed (ADR-0019): Phonon's runtime
and, in folders beside the application, its model and 25 voices (`phonon-6.8m-en/`, 22 MB, from
`tools/setup-phonon.sh` with `PHONON_MODEL_ONLY=1` and, the model being gated on Hugging Face,
`HF_TOKEN` set to a token of an account that has accepted its terms; ADR-0023), the layout model (`layout/`, PP-DocLayoutV4
INT8, 63 MB, `tools/fetch-layout-model.sh`) and the word aligner's files (`cohere-aligner/`,
231 MB, `tools/fetch-word-aligner.sh`; ADR-0018), all Apache-2.0 but Phonon's model (CC BY-NC 4.0,
no commercial use) and each file checked by SHA-256;
and the licence, `THIRD-PARTY-NOTICES.txt` and `licenses/`. The application looks in the reader's
own directories first and in these folders after. The formula model and the layout model for a GPU
are not included. `WITH_MODELS=no` builds a package without the three folders, and
`ALIGNER_DIR=<directory>` starts the aligner's from a copy already on the machine. ffmpeg is never bundled on any platform:
audiobook export runs the ffmpeg the reader installed, so its licence binds no one here.

## The website

`site/` is the project's website (<https://sjvrensburg.github.io/rail-narrator/>), plain HTML and
CSS in RailReader2's Folio style (`system.css` is RailReader2's, unchanged; `style.css` is its
`style.css` with this site's parts added). `.github/workflows/pages.yml` publishes it to GitHub
Pages when `site/` changes on `main`; the repository's Pages source must be *GitHub Actions*. To
look at it locally, serve `site/` with a server that honours Range requests (Python's
`http.server` does not, and an MP3 cannot then be seeked).

Its audio samples are real saved narrations of a note written for the site, and its player draws
the highlight from their saved timings by the app's rules; `site/samples/README.md` says how each
was made and how to make them again. A change to how the app reads or highlights is a reason to
remake them, and its screenshots (`site/img/`), taken from the app with the headless harness above.

## Known limitations (technical)

See `docs/status.md` for the full list. The headline items:

- Word-by-word highlighting comes from one word aligner for every voice (Cohere Transcribe's
  alignment heads, ADR-0018), whose files a release carries. Without them (a build from the source
  code that has not fetched them) the highlight covers the whole passage. It has no dictionary, so no word is refused, and no
  confidence, so it cannot tell that the audio does not speak the script.
- Acoustic word-boundary error and audible-to-visible latency still need corpus
  and loopback measurements; no millisecond accuracy guarantee is claimed.
- Real audible playback and the full GUI interaction loop have not been verified by
  a human; the audio path is verified by measurement and by a controllable fake device.
- Scanned-document OCR is wired and wired to real PP-OCRv5 models, but has not been
  exercised against a real scan.
- Continuous-scroll mode is not implemented; the surface shows one page at a time,
  though `PageTransform` already carries the page-offset terms it would need.
