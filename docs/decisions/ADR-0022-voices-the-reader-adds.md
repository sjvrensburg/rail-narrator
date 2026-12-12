# ADR-0022: Voices the reader adds to Phonon

**Status:** accepted · **Date:** 2026-12-11 · **Keeps:** ADR-0009 (Phonon through Gradium's C library as published, no patch of ours) and ADR-0019 (a release reads aloud as installed; the model folder it carries is read-only)

## Decision

A reader can add a voice they made in [Gradium Studio](https://studio.gradium.ai/) to Phonon, from
*Settings* ▸ *Speech* ▸ *Voices you added to Phonon*, by dropping the file on the main window, or
with `rail-narrator voice add`. The voice is listed in the toolbar after a restart.

- **The file is checked before anything is copied** (`PhononVoiceFile`, Infrastructure): a
  safetensors header of at most 64 kB in a file of at most 16 MB, one tensor, `speaker_wavs` (as
  Studio writes it) or `emb`, F32, of two or three dimensions (one voice), its data inside the
  file. A voice whose `sig` metadata names another model than the one installed (read from the
  model's own `default-voice.safetensors`), or whose width differs from that voice's, is refused
  with a reason. A file that names no model is accepted when the next step passes.
- **The library tries it** (`AddedVoices.AddAsync`, App): a handle of its own is opened on a
  folder holding the model and this one voice, must list it, and must speak a sentence in it
  that is not silent. The handle is freed at once; the one reading aloud is untouched.
- **The added voices are kept apart from the model** (`AddedVoiceStore`), in
  `$XDG_DATA_HOME/rail-narrator/phonon/added-voices/` (`%LOCALAPPDATA%` on Windows): each file as
  `added-<16 hex of its SHA-256>.safetensors`, listed in `voices.json` with the reader's name,
  accent and gender, the file it came from and when. Written whole and moved into place; a list
  that cannot be parsed is set aside and the store starts again.
- **A voice's id is its content.** `added-<digest>` is the name Gradium's library knows it by, the
  voice in settings and in the audio's cache key. The same file added again is the same voice
  (renamed); a changed file is another voice, so audio made in one is never replayed as another;
  a renamed voice keeps its audio. No cache key or version constant changed.
- **The library is given each added voice by file** (`PhononProviderSettings.ExtraVoices`, since
  12 December 2026; see *Since xn-ptts v0.8.5* below): the model folder is opened as it is, and
  each added voice is registered with `ptts_add_voice(handle, id, path)` from the reader's folder.
  A voice the library refuses is not listed, the model's own voices speak, and the reader is told
  which voice and why in the library's words (a note in the window, a `note:` line from
  `rail-narrator narrate`). The provider's revision, which keys cached audio, is computed from
  the library and the model as before; added voices are no part of it.
- **Added and removed voices apply after a restart**, which the Settings dialogue offers as it
  does for an engine change (the maintainer's choice; a live reload of the voice list was
  considered and left out). Removing the voice in use sets the voice back to the default.

## Why

Gradium Studio is how Gradium offers voice cloning (gradium-ai/xn-ptts#323: "we only offer voice
cloning through our studio website"). Its download is a voice of exactly the kind Phonon's
catalog voices are: `<id>.<sig>@<epoch>.safetensors` holding one `speaker_wavs` tensor
`[1, 512, 125]` F32 with `sig: ba7a5a45, epoch: 300` metadata, as every one of the 25 voices a
release carries. Dropped into the model folder's `voices/`, the library lists it and speaks it
(measured 2026-12-11 with the smoke tool: real-time factor 0.06 to 0.11, as Maeve).

But `ptts_new` takes voices only from the checkpoint folder (`voices/`, `embeddings/` and
`default-voice.safetensors`; `ptts::loader::checkpoint_voices`, the same at v0.7.1, v0.8.4 and on
`main`), and a release's checkpoint folder is beside the application, read-only in an AppImage
and in `Program Files`, and replaced by an update. A reader's voice therefore needs a folder of
its own, and the library needs to be shown it.

### Alternatives

- **Copy the reader's voice into the model folder.** Works only for a build from source; a
  release's folder is read-only and an update replaces it.
- **Copy the whole model into the reader's own folder and add voices there.** `PhononModel.Locate`
  prefers the reader's folder when it holds the whole model, so the copy would then shadow every
  later release's model for good.
- **Patch the library to take a voice from a file.** Against ADR-0009: the application builds
  nothing of Gradium's and carries no patch.
- **Ask Gradium.** Done: gradium-ai/xn-ptts#441 asks for `ptts_add_voice(handle, name, path)` or
  more voice folders for `ptts_new`, and says that Rail Narrator uses a second voices folder and a
  folder of links meanwhile. Answered in xn-ptts v0.8.5 with `ptts_add_voice`; see below.

## Since xn-ptts v0.8.5 (12 December 2026)

Until v0.8.5 the library read voices only from the checkpoint folder, so Rail Narrator showed it
a folder of links (`PhononVoiceFolder`: under `$XDG_CACHE_HOME/rail-narrator/phonon-voices/`, links
to the model's files and voices and to the added ones, copies where links were refused, a merged
`voices.tsv`, named by a digest of what it held; `PhononProviderSettings.LoadDirectory` was what
`ptts_new` was given). Gradium answered gradium-ai/xn-ptts#441 with
`bool ptts_add_voice(PttsHandle *h, const char *name, const char *path)` (xn-ptts#445, v0.8.5):
a voice file from anywhere, listed by `ptts_voices` and chosen with `ptts_set_voice`; a file made
for another model is refused from its `sig` and `epoch`.

- `PhononVoiceFolder` and `LoadDirectory` are gone. The trial of a new voice opens the model and
  adds the one file; it no longer builds a folder (or, on Windows without links, copies the
  model).
- The folder of links left in the cache is deleted at the next start; it held links and copies
  only.
- The voice's id, the store, the checks before the trial and the audio key are as they were, so
  audio made in an added voice through the folder is found again (measured below).
- A library built before v0.8.5 has no `ptts_add_voice`. Only a build from source that was not
  set up again can have one (a release carries its own library): it speaks in the model's
  voices, refuses to add a voice, and says that `tools/setup-phonon.sh` builds the newer one.
- Voices are still listed after a restart. `ptts_add_voice` would allow adding one to the open
  handle; that was the maintainer's choice above and is not reopened here.

Measured on the reference machine with the library built from v0.8.5 (commit `8ca8cb0b`):

- `rail-narrator voice add` with a catalog voice's file standing for a Studio voice: 0.62 s, trial
  included. A README and the name "Maeve" refused as before. A file with no `sig` metadata added,
  with the note that it names no model: listed and spoken by the library.
- `rail-narrator narrate --voice added-…` on the website's sample note: 27 passages in the added
  voice, no note. Narrated again after the narration was deleted: every passage from the cache
  (2 s), so the key is the same.
- The real-runtime tests (`RAIL_NARRATOR_PHONON_DIR`): an added voice listed under the reader's
  name and spoken with no fallback warning, the revision equal to a provider without it; a file
  with another model's `sig` and a file that is gone both refused with a reason, neither listed,
  the passage spoken in Maeve with a warning naming the voice.
- With the v0.8.4 library from the 0.1.20 AppImage: `voice add` refused with the reason above;
  `narrate` in an added voice says the voice could not be loaded and why.

Not verified: the window (the note for a refused voice, adding and removing in Settings) was not
driven again after this change; Windows.

## Measured (2026-12-11, reference machine)

- `rail-narrator voice add` with the Studio voice: header check, digest, trial in the library
  (model loaded and one sentence spoken) and copy in 0.63 s.
- Refused: a README (not safetensors), a name already Phonon's ("Maeve"); the same file again
  renamed the voice rather than adding a second.
- `rail-narrator narrate` on a three-passage fixture with `--voice added-35717f6840e47476`: spoken
  in the added voice, no fallback warning. The window, opened afterwards on the same document in
  the same voice, took all three passages from that narration's cache: the audio key is the same
  through the folder of links as without it.
- In the window (Xvfb, X11): the file chosen with the GTK dialogue, named, added, *Restart now*,
  the voice listed as "Studio (British, female; added)" among the British voices, chosen and
  played; removed, with the voice setting back to the default.

## Not verified

- Windows: nobody has added a voice on Windows.
- Dropping a file on the window (XTEST cannot drag between applications); the handler is the PDF
  drop's with a second extension.
- An `emb` voice: accepted by the checks in tests, never tried in the library. (A voice that
  names no model was tried on 12 December 2026, above.)
- How a Studio voice sounds over a whole paper, or beside the catalog voices.
