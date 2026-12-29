# ADR-0001: Stack, and pinning RailReaderCore to published NuGet packages

**Status:** accepted · **Date:** 2026-11-17 · **Amended:** 2026-11-18 (pin moved to 0.90.0, then 0.91.0), 2026-11-19 (0.93.0); see below

## Decision

C#/.NET 10, Avalonia 12.2.2 and SkiaSharp 3.119.4, consuming RailReaderCore as
**published NuGet packages pinned to 0.89.0** rather than as a source submodule.

## Context

The brief asked for a real published package if one exists, and a reproducible
source reference otherwise. Two facts settled it:

- `RailReader.Core`, `.Pdfium`, `.Analysis`, `.Ocr.RapidOcr`, `.Vlm.OpenAI` and
  `RailReader.Renderer.Skia` are all published at **0.89.0** on nuget.org.
- The upstream repository HEAD at the time of writing is
  `e7d41208454dcd4d25ab4a778309f6e483f1c953` — **the same commit**
  `docs/Rail Narrator implementation investigation.md` inspected, whose
  `VersionPrefix` is 0.89.0.

So the published package and the investigated source are the same snapshot. That
removes the usual reason to prefer a submodule (needing unreleased fixes).

SkiaSharp is pinned to 3.119.4 because `RailReader.Renderer.Skia` declares
`SkiaSharp 3.119.*`; picking a different minor would risk two native binaries in
the output directory.

## Consequences

- Restoring is reproducible and needs no network access to GitHub at build time.
- Every third-party version lives in one file, `Directory.Packages.props`, so
  "the build is reproducible" is checkable by reading it.
- Core cannot be modified. Where an additive seam would have been convenient, an
  application-side adapter was written instead — which the brief prefers anyway.

## Verified

`dotnet restore` across all 14 projects reports no version conflicts.
`RailReader.Core.Analysis` resolves ONNX Runtime **1.31.1** while `KokoroSharp`
alone resolves **1.22.0**; the combined application unifies on 1.31.1. That
combination is not assumed safe — `tools/RailNarrator.Smoke speak --provider
kokoro` exercises KokoroSharp inference in a process that also loads
RailReaderCore, and it runs.

## Amendment 2026-11-18: pin moved to 0.90.0

All six packages were moved to **0.90.0**, published from upstream commit
`b8b9dcfb4db84aa317032ed05c2f7f7077465b4a`. Upstream lists three fixes since 0.89.0 and no
public API changes:

- analysis: duplicate prose blocks are dropped in post-processing (upstream #216). This is
  the one that reaches narration: a duplicated block would be read twice.
- export: each region is exported once, and blocks whose text is not emitted no longer claim
  characters (#214). Rail Narrator does not use Core's Markdown export.
- annotations: `CreatedUtc` is stamped without an author (#213). Rail Narrator stores no
  annotations (`NullAnnotationStore`).

ONNX Runtime still resolves to 1.31.1 and SkiaSharp to 3.119.4. The Core assembly version
moved from 0.89.0.0 to 0.90.0.0, and `ServiceRegistry.ExtractionBackendFingerprint` folds that
into the extraction cache key, so snapshots made with 0.89.0 are not reused.
`ExtractorVersions.Current` is unchanged, because the application's own extractor did not change.

**Verified:** the build has 0 warnings. All 383 tests pass with every opt-in integration
enabled (real Kokoro, the PP-DocLayoutV3 layout model, MFA alignment, and silent output to a
real device), and `rail-narrator-smoke all` passes.
**Not measured:** the effect of the duplicate-block fix on a real document's narration.

## Amendment 2026-11-18: pin moved to 0.91.0

All seven RailReaderCore packages were moved to **0.91.0**, published from upstream commit
`f666eeade270f473ae7d4cceb662c3262bca0a73` (tag `v0.91.0`; the commit is the one recorded in the
package's nuspec). Upstream's change is dependencies: ONNX Runtime 1.31 → **1.32** (resolves
1.32.0) and the WebGPU plugin EP 0.5 → **0.6** (0.6.0), which ORT 1.32 is matched with, plus
OpenAI 2.15.0 for the VLM package. Upstream re-measured both layout models on the GPU against the
CPU (identical blocks on every page) on the same RTX A2000 as this project's laptop.

The application now resolves ONNX Runtime 1.32.0 throughout (KokoroSharp, built against 1.22.0,
still runs on it), the plugin 0.6.0, and SkiaSharp 3.119.4. The Core assembly version moves to
0.91.0.0 and is folded into the extraction cache key, so 0.90.0 snapshots are not reused.

**Verified:** the build has 0 warnings; all 470 tests pass with the opt-in integrations enabled
(real Kokoro, the PP-DocLayoutV3 layout model on the CPU and on the GPU, MFA alignment including
generated pronunciations, and Kokoro on WebGPU); only the real-audio-device test was left off.
Rechecked for ADR-0007 on plugin 0.6: stock Kokoro models (int64 `tokens`) still abort the process
on WebGPU, the fp16 export still gives NaN samples, and the converted fp32 model still gives real
audio at RTF 0.26–0.28, so the conversion and the fp32 choice stand.

## Amendment 2026-11-19: pin moved to 0.93.0

All seven RailReaderCore packages were moved to **0.93.0**, published from upstream commit
`5b89cb310c43d2f96c650dbdb7e27d125dc60042` (tag `v0.93.0`, as recorded in the package's nuspec).
0.92.0 changed only the Markdown export, which this application does not use. 0.93.0 answers the
two requests this project raised:

- **#222, region rendering.** Maths crops are rendered as a region (`RenderRegionPixmap`) instead
  of a whole page at the crop's scale: an 80 pt equation no longer costs an 8192 px page raster.
  The crops are not byte-identical to the old ones (measured; the whole-page render scaled its two
  axes a hair apart), so maths answers cached against old crops are asked for again once; the
  reader chose this over keeping the whole-page render. With the page no longer held to 8192 px,
  a narrow equation's crop gets the full width asked for (1024 px, where it had 828).
- **#223, XY-cut++ ordering.** Surveyed through this application's adapter with Heron INT8 on the
  CPU (`tools/RailNarrator.OrderSurvey`, OCR off) over the same 767 pages of 49 PDFs (the five
  econometrics papers of `local_lev_test/external papers` and the 44 of the RailDLA corpus, up to
  20 pages each): blocks read after the nearest content block directly below them fell from 13 to
  1 of 1,129 headings and from 107 to 6 of 7,141 other blocks.

Dependencies are unchanged from 0.91.0 (ONNX Runtime 1.32.0, WebGPU plugin 0.6.0), so ADR-0006 and
ADR-0007 stand. The Core assembly versions are part of the extraction cache key
(`ServiceRegistry.ExtractionBackendFingerprint`), so 0.91.0 snapshots are not reused and
`ExtractorVersions.Current` needs no bump.

**Verified:** the build has 0 warnings; all 562 tests pass with the opt-in integrations enabled
(real Kokoro on the CPU and on WebGPU, Heron and PP-DocLayoutV3 through the adapter on the CPU and
the GPU, MFA alignment); only the real-audio-device test was left off.

## Amendment 2026-11-19: pin moved to 0.94.0

All seven RailReaderCore packages were moved to **0.94.0**, published from upstream commit
`9cf331bde5be8951677afb41d5a6c537cd83c1bb` (tag `v0.94.0`, as recorded in the package's nuspec),
and an eighth, `RailReader.Core.Vlm.Anthropic`, was added at the same version. 0.94.0 holds two
changes:

- **`RailReader.Core.Vlm.Anthropic`**: an `IVlmService` for Claude over Anthropic's .NET SDK,
  chosen by `VlmEndpointConfig.Provider`. This application uses it for the vision transcriber when
  the reader chooses Claude there (ADR-0010).
- **#228, VLM block crops rendered as regions.** No effect here: this application does not call
  `BlockCropRenderer`, and its own maths crops have been regions since 0.93.0.

The three requests this project depends on (#222 region rendering, #223 XY-cut++ ordering, #225
re-inserted blocks following their own column) were already in 0.93.0.

The third-party dependencies of the seven packages are unchanged from 0.93.0 (compared from their
nuspecs), so ADR-0006 and ADR-0007 stand. The Core assembly versions are part of the extraction
cache key, so 0.93.0 snapshots are not reused and `ExtractorVersions.Current` needs no bump.

**Verified:** the build has 0 warnings and the default suite passes. The order survey
(`tools/RailNarrator.OrderSurvey`, Heron INT8 on the CPU, OCR off) gives the same output on 0.93.0
and 0.94.0, finding for finding: 1 of 94 headings and 0 of 762 other blocks read after the block
below them, over 92 pages of the five econometrics papers of `local_lev_test/external papers`. The
44 RailDLA papers of the 0.93.0 survey were not on the machine. The Pdf suite passes with its
opt-in integrations on (Heron and PP-DocLayoutV3 through the adapter, on the CPU and on the
Radeon 8060S through WebGPU). *Not run against 0.94.0:* real Kokoro, MFA alignment and the
real-audio-device test, none of which touches Core.

## Amendment 2026-11-30: pin moved to 0.95.0

All eight RailReaderCore packages were moved to **0.95.0**, published from upstream commit
`c89197a64dd5c2f544012206887c5d0351bec37e` (tag `v0.95.0`, as recorded in the package's nuspec).
0.95.0 holds one change, asked for by this project (RailReaderCore#230, #231, from issue #97 item
3): **mathabx maths extracts as its symbols** in both text backends. arXiv embeds the mathabx fonts
without a usable ToUnicode, so their glyphs came out under the T1 encoding's names ("“" for "=",
"p…q" for brackets); Core now maps each glyph of those fonts to the symbol mathabx draws, one
character for one, so offsets and character boxes are unchanged and nothing here needed changing.
A font with a real ToUnicode is left alone.

The third-party dependencies of the eight packages are unchanged from 0.94.0 (compared from their
nuspecs). The Core assembly versions are part of the extraction cache key, so 0.94.0 snapshots are
not reused and `ExtractorVersions.Current` needs no bump.

**Verified:** the build has 0 warnings and the default suite passes (1037 passed, 17 skipped). The
order survey (`tools/RailNarrator.OrderSurvey`, Heron INT8 on the CPU) gives the same output on
0.94.0 and 0.95.0, finding for finding, apart from the version string: 1 of 192 headings and 0 of
1,767 other blocks read after the block below them, over 197 pages of 11 documents (the five
econometrics papers of `local_lev_test/external papers`, the GARCH paper and five arXiv papers of
issue #97, two of them set in mathabx). On arXiv 1905.06528 page 5, through
`rail-narrator-interpret-export`, "J “ rlog2 minpN1, N2q ´ 3s" now reads "J = ⌈log2 min(N1, N2) − 3⌉".
*Seen, not fixed:* on that page the line holding a fraction reads "pi= σi fori=1,...,L", without
the spaces the old placeholders had around them; Core's map is one for one, so the spacing is
decided here (word boundaries, ADR-0005).

## Amendment 2026-11-30 (later): pin moved to 0.96.0

All eight packages were moved to **0.96.0**, published from upstream commit
`0866740b4429baef70873bb231c0a892b6011b61` (tag `v0.96.0`). Its one change (RailReaderCore#232):
`RailReader.Core.Vlm.Anthropic` drops Anthropic's .NET SDK for an HTTP transport of its own, so that
it works under NativeAOT. The requests it sends are unchanged. Two things reach this application:

- Its package no longer depends on `Anthropic`. This application still uses that SDK directly for
  maths interpretation (ADR-0010), at the version it pinned (13.10.0), which no longer has to match
  Core's.
- For the vision endpoint, Claude's key is read from `ANTHROPIC_API_KEY` or `ANTHROPIC_AUTH_TOKEN`
  when none is given, and no longer from an `ant auth login` profile. The vision editor's key status
  says so (the maths endpoint, on the SDK, still finds a profile). Settings ▸ Maths ▸ Test for the
  vision endpoint still asks through the SDK, which would accept a profile Core then does not use.

Text extraction is unchanged. **Verified:** the build has 0 warnings and the default suite passes
(1037 passed, 17 skipped); the order survey on 0.96.0 is identical to 0.95.0 apart from the
version string (197 pages, 11 documents). Against Anthropic's real API (2026-11-30): the five
opt-in `ClaudeIntegrationTests` pass, among them Core's client transcribing a crop with no key given
(found in `ANTHROPIC_API_KEY`); and through `VlmMathTranscriber` as the application builds it, a key
given explicitly with the variable removed transcribes equation (1) of the website's sample as
`\hat{y}_{t+1} = \lambda y_t + (1 - \lambda)\, \hat{y}_t. \tag{1}`, while a wrong key and no key at all
leave the endpoint unavailable with "Invalid or missing API key", the key in no message.

## Amendment 2026-12-03: pin moved to 0.99.0

All eight packages were moved to **0.99.0**, published from upstream commit
`500f5627c08a1882a075a1f8a2473797cf6a54dd` (tag `v0.99.0`). The changes since 0.96.0:

- 0.97.0: Markdown export reports failed VLM calls and stops after repeated connection failures
  (RailReaderCore#234). Rail Narrator does not use the export.
- 0.98.0: an opt-in PP-DocLayoutV4 layout analyzer (`LayoutModelArchitecture`, `LayoutAnalyzerFactory`,
  `LayoutModelRegistry`). Nothing here selects it: `LayoutModelResolver` still chooses Heron or
  PP-DocLayoutV3, so reading is unchanged until a decision to offer it is made.
- 0.99.0: the export prefers V4 when installed.

**Verified:** the build has 0 warnings and the default suite passes (1160 passed, 17 skipped).
**Not run:** the order survey and the opt-in model tests, which need the models.

## Amendment 2026-12-04: pin moved to 0.101.0

All eight packages were moved to **0.101.0**, published from upstream commit
`4b6a2832540ddbd59cfc98a28378e8927b0997b0` (tag `v0.101.0`). Both releases add API only. The
changes since 0.99.0:

- 0.100.0: a block counts as nested, and is dropped, when at least 95 % of its area lies inside a
  larger block (before: every edge within 2 pt of the outer box). This runs inside every layout
  analyzer, so it reaches the reading with no change here.
- 0.100.0: screenshot collapse (labels inside an embedded bitmap become one figure). It needs
  the bitmap bounds passed to `BlockPostProcessor.PostProcess`; the adapter passes none, so it is
  not in use.
- 0.101.0: page geometry, upright OCR and straightened crops from PP-DocLayoutV4, which is not
  used here.

**Verified:** the build has 0 warnings and the default suite passes (1218 passed); with the models,
`LayoutModelTests`, `HeronModelTests` and the two WebGPU tests pass. The order survey (18 PDFs,
276 pages, 20 pages each at most) is unchanged in what it measures: Heron 1 of 324 headings and
0 of 2021 other blocks read after the block below them, PP-DocLayoutV3 0 of 315 and 3 of 2247,
the same findings as on 0.99.0. Every block on those pages was compared between the versions:
five fewer in all, on four pages.

- PP-DocLayoutV3, `Rcpp-jss-2011` p. 12: a line of code detected again inside its code block is
  gone, and the block is one.
- PP-DocLayoutV3, `diagram` p. 3: a table of R output detected inside a code block is folded
  into it, and the block keeps its full height.
- Heron, `forecast` JSS 2008 p. 17: two pieces of console output are one block, which now also
  covers output that no block held before. The two lines of prose above the output, held by no
  block on 0.99.0, are inside that block now and still not read.
- Heron, `dang_ullah_2022` p. 10: of two charts side by side, Heron's box for the left one spans
  both, so the right chart and its title ("One Step Ahead Volatility ARCH Forecasts", labelled a
  heading) are dropped as nested; the left chart's title is still read. A loss, but of a chart's
  own title.

## Amendment 2026-12-28: pin moved to 0.102.0, Avalonia to 12.2.2

All eight packages were moved to **0.102.0**, published from upstream commit
`97e8da26ed4b675835a8b41af9a18c5b7cc7d69d` (tag `v0.102.0`). Neither change since 0.101.0 reaches
the reading: Core's own registry gives Heron's FP32 file on a processor without VNNI
(RailReaderCore#243; `LayoutModelFiles` chooses the file here), and its Markdown export keeps the
hyphen of a compound split at a line end (#244; the export is not used).

Avalonia moved from 12.1.6 to **12.2.2**.

**Verified:** 0 warnings; the default suite passes (1362 by the runner's count, 21 skipped); with
the models, the aligner, formula, PP-DocLayoutV4, PP-DocLayoutV3 and Heron tests pass, Heron and
PP-DocLayoutV3 on the GPU too. The scripts of 10 PDFs (50 pages, 6 each at most) are the same as on
0.101.0 under PP-DocLayoutV4 and Heron INT8. In the headless window: a page read with its words
highlighted, Pause, Settings, the sidebar, and the script list following the reading and seeking on
a click and an arrow key.
**Not run:** Windows, and the rest of the window (annotations, file dialogues, dark mode).

## Amendment 2026-12-28: pin moved to 0.107.1

All eight packages were moved to **0.107.1**, published from upstream commit
`ef15666b17f5c7a80aee3e45bbff3ffb91c0bdaf` (tag `v0.107.1`), for issue #159. What reaches this
application since 0.102.0: PDFium goes from 147 to 162; the INT8 layout models are right on a
processor without VNNI (RailReaderCore#253, not measured here), so the choice of file is unchanged;
and a pen mark of one point is read and kept (#254), so ADR-0024's check for it is gone.

**0.104.0 was tried and passed over.** PDFium 162 gives a space a box with no height, which Core's
line detection skips; a subscript's comma then became a line of its own and was read inside a
sentence ("not asymptotically , , efficient"). A workaround here gave spaces their height back.
Core's own measurement on 859 PDFs (RailReaderCore#259) showed that to be wrong: it changed the lines
of 533 blocks of 35,903, where PDFium 162 had changed 61. Core 0.105.0 joins such a sliver to its
line instead, the workaround was never merged, and `CoreLineDetectionTests` holds the case.

**Measured** on 13 papers, 277 pages, PP-DocLayoutV4 INT8 (546,740 letters in each):

| | 0.102.0 | 0.104.0 with the workaround | 0.105.0 | 0.107.1 |
|---|---|---|---|---|
| letters in no line | 1,014 | 901 | 825 | 825 |
| hats standing alone in a sentence | 84 | not counted | not counted | 44 |

With the fix of 0.106.0, which left the scripts of the first 12 pages of each paper as on 0.105.0,
the hats were 104; 0.107.0 gives an accent back to its letter (RailReaderCore#262), and
0.107.1 keeps a subscript's comma from going to the line below (#264), which 0.107.0 had begun.

The pages are drawn slightly differently, so the layout model draws some blocks differently, for
better and worse: four pages gain text (two captions among it) and two lose a clause each, one of
them "(iii) the bandwidths h1 and h2 in (2.2) satisfy", which is not read. In the scripts of the
first 6 pages of each, what else changed is mostly spaces inside maths ("(Y , X)" is now "(Y,X)").
One
sentence has a subscript's comma it did not have ("is a , concave function"). No U+FFFF was seen; it is handled and tested on made-up text only.

**Maths is interpreted again.** A cached answer is found by the picture of the passage, among other
things, and on the first 6 pages of each paper (78) none is drawn to the same pixels by both versions.
So the first reading after the upgrade asks the model once more for each passage with maths.

**Verified:** 0 warnings; the default suite passes (1382 by the runner's count, 21 skipped); with the
models, the aligner, formula, PP-DocLayoutV4, PP-DocLayoutV3 and Heron tests pass, Heron and
PP-DocLayoutV3 on the GPU too; no heading is read after the text below it, as before. In the headless
window a page with annotations was played with its words highlighted.
**Not run:** Windows; PP-DocLayoutV4 on the GPU (its FP32 file is not on this machine); a processor
without VNNI.

## Amendment 2026-12-28: pin moved to 0.107.2

All eight packages were moved to **0.107.2**, published from upstream commit
`fff8e7e4538988d6bb395539ac400aa71a243750` (tag `v0.107.2`). Its one change is in line detection: a low
mark goes to the line of the character next to it in the text, if the two are level
(RailReaderCore#266), so the comma of a low subscript no longer joins the line below in tight text.

**Measured** on the same 13 papers and 277 pages, against 0.107.1: the letters in no line (825), the
lines (10,219) and the hats standing alone (44) are the same. Four sentences changed, each losing a
comma that was not theirs; "is a , concave function" is now read as printed. No other line of the
scripts differs.

**Verified:** 0 warnings; the default suite passes (1382 by the runner's count, 21 skipped); the
aligner, formula, PP-DocLayoutV4, PP-DocLayoutV3 and Heron tests pass with the models; a page was
played in the headless window with its words highlighted. **Not run:** as for 0.107.1.

## Amendment 2026-12-28: pin moved to 0.108.0

All eight packages were moved to **0.108.0**, published from upstream commit
`38681de4db448456c9aafa98b90c705ea88aeb8e` (tag `v0.108.0`), which answers RailReaderCore#268, filed from
here with 46 pages of open papers as examples. In tightly set text an accent goes to the line of the
letter under it, and superscripts standing clear of their letters no longer form a line of their own.
A line of prose of which the layout model boxed only the formula ("where Δ = … and") becomes a text
block over the whole line, so its words are read.

**Measured** with PP-DocLayoutV4 INT8 against 0.107.2, on the same 13 papers (277 pages) and on the 46
pages of the issue:

| | 0.107.2 | 0.108.0 |
|---|---|---|
| 13 papers: letters in no line | 825 | 717 |
| 13 papers: accents in prose on another line than their letter | 53 | 0 |
| 13 papers: hats standing alone in a sentence | 44 | 12 |
| 46 pages: accents in prose, captions and footnotes on another line | 50 | 0 |
| 46 pages: lines of prose in no block | 20 | 0 |

The clauses lost with 0.107.1 are read again. The changed sentences of both sets were read through: they
read as printed or nearer to it, but for one matrix, no better than before, and a figure's axis label
("rift scale"), of which more is read but not all. Such a line is no longer an `InlineMath` block, so
that its sentence is flagged as maths rests on the unit builder's own detection; every recovered line
with a formula was flagged. With PP-DocLayoutV3 the 46 pages had 7 lines in no block and now have none.

**Verified:** 0 warnings; the default suite passes (1382 by the runner's count, 21 skipped); the
aligner, formula, PP-DocLayoutV4, PP-DocLayoutV3 and Heron tests pass with the models; a page was
played in the headless window with its words highlighted. **Not run:** as for 0.107.1.

## Amendment 2026-12-29: pin moved to 0.109.0

All eight packages were moved to **0.109.0**, published from upstream commit
`c2b21cbee4e14de4886f669b0b62e30761f23de0` (tag `v0.109.0`). It adds pictures as annotations
(`ImageAnnotation`, a `/Stamp` with RailReader's mark) and changes nothing in extraction. Stamps of
other programs are still neither read nor changed.

Core's reader now returns such pictures, so they reach the application without its asking, and four
things were changed for them. `ReviewAnnotationJson.Clone` shares a picture's bytes, because Core's
renderer keeps the decoded picture by that array and the page is drawn from copies: with copied bytes
every change on the page would decode it again. The eraser passes over a picture, as Core's does;
before, rubbing out a pen mark on one could have deleted the picture. The select tool moves and
resizes one, since Core draws the handles. A picture takes no colour. Rail Narrator has no tool to
place a picture.

An `annotations.json` holding a picture cannot be read by 0.1.26 or earlier, which would set the
file aside.

**Measured** with PP-DocLayoutV4 INT8 against 0.108.0 on 9 papers (269 pages, at most 40 of each): the
scripts are the same, line for line, and so are the counts of blocks and units.

**Verified:** 0 warnings; the default suite passes (1389 by the runner's count, 21 skipped); the
aligner, formula, PP-DocLayoutV4, PP-DocLayoutV3 and Heron tests pass with the models; pictures were
erased around, resized, moved and right-clicked in the headless window. **Not run:** as for 0.107.1,
and playback in the window, whose code and input are unchanged.
