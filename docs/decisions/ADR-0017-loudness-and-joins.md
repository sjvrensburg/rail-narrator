# ADR-0017: One loudness and clean joins, for any speech engine

**Status:** accepted · **Date:** 2026-12-04 · **Follows:** ADR-0016 (speech server), ADR-0003 (gapless playback)

## Decision

Every engine speaks a passage at a time with no regard to the one before, and the passages are
played back to back without a gap (ADR-0003). Two things are therefore done to an engine's clips
before they are cached, for any engine, by `ShapedTtsProvider` around the engine the registry
chose (`ServiceRegistry.ShapeFor`, `ClipShape.For`, `ClipShaping`):

- **Even loudness** (`EvenLoudness`): one gain per clip to −23 LUFS, measured by ITU-R BS.1770-4
  (`LoudnessMeter`: K-weighting for the clip's own rate, 400 ms blocks, absolute and relative gates),
  at most ±12 dB and never raising a sample above −1.5 dBFS. One gain keeps the speech's own rise
  and fall within a passage.
- **Smooth joins** (`SmoothJoins`): leading silence cut back to 10 ms before the first sample above
  0.005 (a soft onset kept), 10 ms raised-cosine fades at both ends, and at least
  `PauseBetweenPassagesMs` (500 ms) of silence after; a longer pause of the engine's own is kept.

Both are in Settings ▸ Speech, *Between passages*, and apply after a restart. Each setting is
nullable: until the reader chooses, each engine gets what it was measured to need
(`ClipShape.DefaultsFor`): **both for a speech server** (`openai-speech`), **loudness only for
Phonon**, and **neither for Kokoro and ZONOS3's native adapter**, whose cached audio and sound are
then exactly as before. The reader's choice holds for every engine. The dialogue resolves
"Automatic" as start-up does (`ServiceRegistry.ResolveProviderId`).

- **The shape is in the audio's revision** (`<engine revision>+shape2:lufs-23,runin10,fade10,pause500`;
  loudness alone is `…+shape2:lufs-23,ends-as-made`),
  so changing it makes the audio again; an engine with nothing to shape is not wrapped and keeps the
  revision, and the cache, it always had. A saved narration plays as recorded.
- **A passage is shaped whole.** A passage longer than the engine takes in one request is spoken
  in pieces; the wrapper splits and joins it itself (`NarrationCoordinator.SynthesizeInPiecesAsync`,
  the coordinator's own splitting) and reports no limit, so the pieces are shaped once, together.
  Shaped piece by piece, a long passage had a pause, fades and a step in level mid-sentence.
- **Loudness alone touches only the level.** Nothing is trimmed, faded or added: a soft onset under
  the threshold (a breath, an "sh") is part of the word. Version 1 trimmed it.
- **The pause is measured after the gain**, so low noise at a clip's end that the gain raised above
  the threshold is not counted as silence; the full pause is added after it.
- **No cue moves.** The gain and fades change no sample's time; the pause is added after the last
  sample. What is trimmed from the start moves an engine's own word timings back by as much, so
  each still marks its word (Phonon, measured below: every timing identical with and without).
- **The speech server is built without its own trim** when the joins are smoothed, so the run-in is
  kept. Phonon and Kokoro keep theirs: their timings are computed around it.
- **Words are timed after the shaping.** The aligner times the clip as cached, so its timings belong
  to the shaped audio.

## Measurements

The GARCH paper's first two pages (25 passages; 16 for the smoke run), integrated loudness by
passage with ffmpeg's `ebur128`:

| Engine | As made | Pause after a passage | Shaped |
|---|---|---|---|
| ZONOS3 through OpenAI's route | −28.0 to −19.3 LUFS (8.7 LU); ten other passages 5.6 LU | 0 to 227 ms; a clip could stop mid-sound (0.033) | −23.0 to −23.1 LUFS; every clip starting and ending on a zero sample |
| Phonon (Maeve) | −28.1 to −22.3 LUFS (5.8 LU) | 512 to 725 ms (median 573); clean ends | −23.0 LUFS for all 25; 25 of 25 passages still word-timed, every timing and length unchanged |

Server-side remedies for ZONOS3 (its route takes `/v2/generate`'s fields; ten passages, once each):
its loudness condition 5.4 LU, its full-size decoder 3.8 LU, both 4.1 LU. They also cannot be sent
to OpenAI's API. A measured gain works for any engine.

The meter reads a 997 Hz sine at −20 dB as −23.0 LUFS at 48, 44.1 and 24 kHz (BS.1770's reference),
and a 100 Hz plus 6 kHz signal as ffmpeg does, gated and ungated (`ClipShapingTests`).

## Why these defaults

The pause is 500 ms because that is about what Phonon, the default engine, leaves on its own; the
first choice, 200 ms, was a guess and padded every ZONOS3 passage to exactly that. Phonon spreads
5.8 LU, so its loudness is evened by default (the operator's decision, 4 December 2026): every
reader's cached Phonon audio is made again once, at about 16 times real time. Its joins are left
alone: its own pauses and ends need nothing. Kokoro has not been measured (not installed on the
reference machine), so nothing is done to it by default.

## Consequences

- A very short clip measured whole reads quieter than −23 LUFS (0.42 s of speech and its 200 ms
  pause read −24.9): the pause is in the measurement, not the speech.
- A passage that fades within itself still does.
- Word-by-word highlighting with an engine that times no words of its own (a speech server, ZONOS3,
  Kokoro without its timing model) needs the aligner, which is engine-agnostic. Settings ▸ Reading
  says whether it is installed, and the first sound of a run with such an engine and no aligner
  shows one notice ("passages are highlighted whole").
