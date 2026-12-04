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
- **No timings.** The contract has none. Words are highlighted only through the aligner, which
  times any engine's clips (21 of 25 passages of two pages through ZONOS3; the rest held a word it
  could not pronounce); without it each passage is one cue, as ADR-0004 requires.
- **Voices come from settings**, comma-separated, the first the default; the reader's choice in
  the toolbar is kept as `OpenAiSpeechVoiceId`. The contract has no route that lists voices.
- **The audio's revision is the server and the model** (`openai-speech/<host:port><path>/<model>`),
  never the key, so another server or model is other audio in the cache. A server that changes
  the model behind the same name is not seen.
- **Its clips are evened out by default** (ADR-0017): one loudness for every passage, fades at both
  ends and a pause after each, as for any engine, but on until the reader chooses otherwise.
- **Failures are said by status and host.** A refused key, quota or server error never carries
  the response body; a rejected request (400, 422) carries the server's detail, which names what
  to fix ("unknown voice 'nope'"), with anything key-like taken out (the key, its last eight
  characters, an `sk-` or bearer token, a long run of key characters) should the server echo it.
- **`GET /models` decides only what it can.** A 404 (no such route) or a 403 (a key allowed to
  speak but not to list models, as an OpenAI project key restricted to audio) is taken as usable;
  a key refused outright is then said by the first passage.
- **The answer is read within the request timeout.** The client's own timeout ends with the
  headers; a server that sent them and stalled fails the passage as an error, not a cancellation
  (which the coordinator would take for a seek).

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

OpenAI's own API (`gpt-4o-mini-tts`, 4 December 2026) answers `wav` with a streamed WAV, both
sizes `0xFFFFFFFF`, 24 kHz 16-bit mono. Once in twelve passages it answered a whole sentence with
0.3 s of near silence, which the same text never repeated: a silent answer is asked for again once,
and silence twice fails the passage rather than being cached as its audio. A rejection is said in
the server's own sentence (OpenAI's `error.message`, a FastAPI `detail`), not its JSON.

OpenAI documents its `pcm` as 24 kHz 16-bit with nothing in the response to say so. ZONOS3's is
44.1 kHz float32 under the same name. Reading one as the other plays noise or shifts every cue in
time, so the format that states itself is the one asked for. A WAV written by a streaming server
with its sizes unset (`0xFFFFFFFF`) is read to the end of the body (`WavCodec.Parse`).

## Why the level is set in the application: what the server's own fields did

Ten passages through ZONOS3's route, once each (4 December 2026), integrated loudness by passage:

| Sent | Mean | Spread |
|---|---|---|
| The contract's fields | −24.7 LUFS | 5.6 LU |
| + `condition_values: {loudness: -18}` | −22.9 LUFS | 5.4 LU |
| + `decoder: "full_mr"` | −25.1 LUFS | 3.8 LU |
| + both | −24.5 LUFS | 4.1 LU |
| The contract's fields, then shaped (ADR-0017) | −23.0 LUFS | 0.1 LU (16 passages) |

The route accepts all of `/v2/generate`'s generation fields, but the loudness condition moved the
level and not the spread, and OpenAI's own API refuses fields it does not know. A gain set from a
measurement works for every server. The same clips ended with 0 to 227 ms of pause and one stopped
mid-sound: played back to back, passages ran together with a click, which the fades and the
minimum pause remove.

## Consequences

- For ZONOS3 the native adapter (ADR-0002) is still the better choice for the sound. Through the
  generic route the server uses its default decoder (`keep2_plain`, which the operator heard as
  having an "edge"). Before the shaping, two pages of the GARCH paper came out between −28.0 and
  −19.3 LUFS by passage (8.7 LU); with it (ADR-0017), within 0.1 LU.
- The level is one gain per clip: a passage that fades within itself still does.
- The voice list shows the configured ids as they are: the contract gives a voice no name.
- Measurements are in `docs/status.md`, "A speech server through OpenAI's speech route".
