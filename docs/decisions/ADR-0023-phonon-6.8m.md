# ADR-0023: phonon-6.8m-en is the model a release carries

**Status:** accepted · **Date:** 2026-12-16 · **Amends:** ADR-0009 (which Phonon model) and ADR-0019 (everything a release carries is Apache-2.0)

## Decision

A release carries Gradium's `phonon-6.8m-en` in place of `phonon-31m-en`, in `phonon-6.8m-en/`
beside the application, with the same 25 catalog voices, on xn-ptts v0.9.0 (the release that added
the model). Decided by the operator on 16 December 2026 after reading real documents with a
package built from this branch: it sounded good and was noticeably quicker to respond while the
machine was busy.

## What it changes

- **Licence.** The model is CC BY-NC 4.0: it may not be used commercially. Its voices and
  everything else a release carries stay Apache-2.0. The application says so where it names the
  model (Settings ▸ Speech, the download's notice, the package's README and
  `THIRD-PARTY-NOTICES.txt`, with the licence text in `licenses/`). Whether the restriction
  reaches audio made with the model (a saved narration, an M4B) is not settled by the licence's
  text and was not looked into further.
- **The gate.** The model's files are given on Hugging Face only to an account that has accepted
  its terms. The model card adds no terms to the licence; the form the operator accepted was not
  seen by the author of this note. A package build asks with `HF_TOKEN` (a repository secret in
  CI, which a pull request from a fork is not given, so its package build fails); the download in
  the application asks with the reader's own token from the environment and otherwise explains.
  A release still downloads nothing.
- **Voices.** The model's voices are in the format of the 31m's (`speaker_wavs` `[1, 512, 125]`,
  `ba7a5a45@300`), so the catalog voices and a voice made in Gradium Studio (ADR-0022) are used
  as before.
- **A reader's own copy of the 31m** (`phonon/phonon-31m-en` in the data directory, from an
  earlier download or `tools/setup-phonon.sh`) is no longer looked for; `PhononModelDirectory`
  in settings still names any model folder, the 31m among them (the reader's steps:
  `docs/voice-model.md`). Changed on 31 December 2026: see *The larger model, for a reader who wants
  it*. Every cached clip is spoken
  again once, since the model is in the audio's revision.

## The larger model, for a reader who wants it

31 December 2026, asked for by the operator, who holds the 31m to be the higher-quality of the two.
*Settings* ▸ *Speech* ▸ *Voice model* offers it beside the small one, which stays the default. It is
downloaded only from there (71 MB with the voices; Apache-2.0 and not gated), can be stopped, and is
saved as the choice once every file is checked, so choosing it and going no further changes nothing.
`PhononModel.Choose` decides which folder is used: one named by hand while it holds a model, else the
larger when chosen and whole, else the small one; what was asked for and is missing is said, and the
small model speaks meanwhile. Not offered: Gradium's 40m models (gated, no commercial use) and the
4.5m and 13m.

## Measured

On the reference machine, 16 December 2026, **while it was busy with other work** (load average
about 80 on 32 threads), so none of these is a clean speed:

| The same 25 passages of a paper (about 225 s of speech), Maeve, 4 threads | Wall | Processor time (user) |
|---|---|---|
| `phonon-31m-en` | 99 to 101 s (0.44 of real time) | 133 s |
| `phonon-6.8m-en` | 55 s in one run, 14 s in another | 54 s |

- The 31m was about seven times slower than ADR-0009 measured it on an idle machine (0.061). On a
  busy machine synthesis is what a reader waits for after a click, which is the case for a
  smaller model.
- The operator heard both sets of 25 passages and could barely tell them apart.
- The real-runtime tests passed against the 6.8m (`status.md` item 159).
- A package built on the reference machine, run as a fresh install on the website's sample note:
  22 passages, 2 minutes of audio, spoken in about 4 s, all 22 with word timing.
- The operator's trial on real documents is a judgement by ear and by feel, not a measurement.

## Not measured

Speed on an idle machine; pronunciation and prosody over a whole paper; the word aligner's
timing on its audio; Windows; a processor without AVX2.
