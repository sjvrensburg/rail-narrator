# ADR-0016: A speech server through OpenAI's speech route

**Status:** accepted · **Date:** 2026-12-03 · **Follows:** ADR-0002 (speech provider)

## Decision

Any server that answers OpenAI's `POST /v1/audio/speech` can be the voice, through one adapter,
`OpenAiSpeechTtsProvider` (provider id `openai-speech`). It is registered only when an address, a
model and at least one voice are set (`OpenAiSpeechBaseUrl`, `OpenAiSpeechModel`,
`OpenAiSpeechVoices`), so the engine list never offers it unconfigured. A key is the stored
`OpenAiSpeechApiKey`, else the variable `OpenAiSpeechApiKeyEnvVar` names, else, at OpenAI's own
address only, `OPENAI_API_KEY`, as for maths.

- **Only the contract's fields are sent:** `model`, `input`, `voice`, `response_format`. Nothing
  server-specific, so one adapter serves OpenAI, ZONOS3, Kokoro-FastAPI and the rest alike.
- **WAV, never `pcm`.** The audio's rate and sample format are read from the WAV header.
- **No `speed`.** The provider reports no synthesis rate; speed stays a time-stretch in the audio
  engine, as for every engine.
- **No timings.** The contract has none. Words are highlighted only through the aligner; without
  it each passage is one cue, as ADR-0004 requires.
- **Voices come from settings**, comma-separated, the first the default; the reader's choice in
  the toolbar is kept as `OpenAiSpeechVoiceId`. The contract has no route that lists voices.
- **The audio's revision is the server and the model** (`openai-speech/<host:port><path>/<model>`),
  never the key, so another server or model is other audio in the cache. A server that changes
  the model behind the same name is not seen.
- **Each clip is shaped before it is cached** (`ClipShaping`, added 4 December 2026): leading
  silence trimmed to 10 ms before the speech, one gain to −23 LUFS (BS.1770, at most ±12 dB, no
  sample raised above −1.5 dBFS), 10 ms raised-cosine fades at both ends, and at least 200 ms of
  pause after; a longer pause of the server's own is kept. No sample moves in time before the
  speech starts, so no cue moves. The shaping is in the revision (`ClipShape.Revision`), so a change
  makes the audio again. `OpenAiSpeechEvenLoudness` (on by default) turns off the gain only.
- **Failures are said by status and host.** A refused key, quota or server error never carries
  the response body; a rejected request (400, 422) carries the server's detail, which names what
  to fix ("unknown voice 'nope'"), with the key taken out should the server echo it.

## Why WAV and no `speed`: what a real server answered

ZONOS3's `zonos3-server` (the operator's build, CPU, 3 December 2026), asked through its
OpenAI-compatible route:

| Request | Answer |
|---|---|
| `response_format: "wav"` | 200, `audio/wav`, 44.1 kHz 16-bit mono |
| `response_format: "pcm"` | 200, `audio/pcm`, **44.1 kHz float32** (`X-Audio-*` headers only) |
| `speed: 1.0` | **422**: "validation failed for additional property 'speed'" |
| `voice: "nope"` | 400: "unknown voice 'nope'" |
| `model: "other"` | 200: any model name is accepted |
| `response_format: "mp3"` | 422: not in its enum |

OpenAI documents its `pcm` as 24 kHz 16-bit with nothing in the response to say so. ZONOS3's is
44.1 kHz float32 under the same name. Reading one as the other plays noise or shifts every cue in
time, so the format that states itself is the one asked for. A WAV written by a streaming server
with its sizes unset (`0xFFFFFFFF`) is read to the end of the body (`WavCodec.Parse`).

## Why the level is set here: what the server's own fields did

Ten passages through ZONOS3's route, once each (4 December 2026), integrated loudness by passage:

| Sent | Mean | Spread |
|---|---|---|
| The contract's fields | −24.7 LUFS | 5.6 LU |
| + `condition_values: {loudness: -18}` | −22.9 LUFS | 5.4 LU |
| + `decoder: "full_mr"` | −25.1 LUFS | 3.8 LU |
| + both | −24.5 LUFS | 4.1 LU |
| The contract's fields, then `ClipShaping` | −23.0 LUFS | 0.1 LU (16 passages) |

The route accepts all of `/v2/generate`'s generation fields, but the loudness condition moved the
level and not the spread, and OpenAI's own API refuses fields it does not know. A gain set from a
measurement works for every server. The same clips ended with 0 to 227 ms of pause and one stopped
mid-sound: played back to back, passages ran together with a click, which the fades and the
minimum pause remove.

## Consequences

- For ZONOS3 the native adapter (ADR-0002) is still the better choice for the sound. Through the
  generic route the server uses its default decoder (`keep2_plain`, which the operator heard as
  having an "edge"). Before the shaping, two pages of the GARCH paper came out between −28.0 and
  −19.3 LUFS by passage (8.7 LU); with it, within 0.1 LU.
- The level is one gain per clip: a passage that fades within itself still does.
- The voice list shows the configured ids as they are: the contract gives a voice no name.
- Measurements are in `docs/status.md`, "A speech server through OpenAI's speech route".
