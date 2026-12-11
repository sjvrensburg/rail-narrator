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
- **The library opens a folder that holds both** (`PhononVoiceFolder`, the stopgap below):
  without added voices, the model folder as before; with them, a folder under
  `$XDG_CACHE_HOME/rail-narrator/phonon-voices/` of links to the model folder's files and voices
  and to the added voices, with a `voices.tsv` that names each added voice in a fourth column.
  It is named by a digest of everything it is made from, so a change makes a new one and a
  folder another running copy has open is never rebuilt under it. Links are symbolic; where the
  system refuses them (Windows without Developer Mode) they are copies. The provider's revision,
  which keys cached audio, is still computed from the model folder itself
  (`PhononProviderSettings.LoadDirectory` is only what `ptts_new` is given).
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
  folder of links meanwhile. When the C API offers either, `PhononVoiceFolder` goes and the
  provider registers the added voices itself.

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

- Windows: the copy fallback is tested with a stand-in linker only; nobody has added a voice on
  Windows, where the trial and the folder each copy the 65 MB model once.
- Dropping a file on the window (XTEST cannot drag between applications); the handler is the PDF
  drop's with a second extension.
- A voice that names no model, or an `emb` voice: accepted by the checks in tests, never tried in
  the library.
- How a Studio voice sounds over a whole paper, or beside the catalog voices.
