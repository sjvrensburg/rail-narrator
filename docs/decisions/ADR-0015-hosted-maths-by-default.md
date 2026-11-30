# ADR-0015: A hosted language model for maths by default

**Status:** accepted · **Date:** 2026-11-30 · **Follows:** ADR-0010 (Claude for maths)

## Decision

The maintainer decided (2026-11-30) that maths should default to a hosted language model, Claude
or OpenAI, with pointers for setting it up. A reader who runs a local model is trusted to find the
OpenAI-compatible settings; a guide for local models can come later.

- **Claude is the default** for a new installation (`MathLlmProvider` = `Anthropic`). Choosing it
  is already the configuration (ADR-0010), so only a key is needed. Without one, the first
  passage with maths says once in the status bar "Claude needs an API key, and none is set", with
  the button to Settings ▸ Maths, and maths falls back as it does with no model.
- **OpenAI is a service of its own** (`LlmProvider.OpenAi`), beside Claude: the OpenAI-compatible
  clients with OpenAI's address and `gpt-6.2-sol` when none are given, and `OPENAI_API_KEY` when no
  key is stored or named. The vision model may use it too, through Core's `OpenAIVlmClient`, which
  goes through OpenAI's SDK and already sends OpenAI's fields.
- **None is a choice** (`LlmProvider.None`): nothing is asked and nothing is missed. The set-up
  window's "No language model" saves it.
- **A settings file keeps its meaning.** The provider is stored, so the default reaches only a new
  installation; a file from before the provider was a setting (no `MathLlmProvider` in it), or one
  that exists but cannot be read, is still read as an OpenAI-compatible server, the default it was
  written under. Reading Claude
  into it would send a local model's reader's pages to Anthropic.
- **Pointers.** The endpoint editor lists Claude, OpenAI, another OpenAI-compatible server and
  None, in that order, and links the chosen hosted service's key page (Anthropic's console at
  `platform.claude.com/settings/keys`, OpenAI's at `platform.openai.com/api-keys`;
  `ProjectLinks`). The set-up window opens on using a language model, Claude unless another is
  chosen, and its summary says when no key is set and where one is made. `docs/maths.md` and the
  README lead with the hosted services.

## OpenAI's own API

Probed on 2026-11-30 with requests that were refused (which cost nothing):

| Sent to `gpt-5.5` and `gpt-6.2-sol` | OpenAI's answer |
|---|---|
| `max_tokens` | 400: "Unsupported parameter: 'max_tokens' … Use 'max_completion_tokens' instead." |
| `temperature: 0.2` | 400: "Unsupported value: 'temperature' does not support 0.2 … Only the default (1)" |
| `chat_template_kwargs` | 400: "Unknown parameter: 'chat_template_kwargs'." |
| `reasoning_effort: none` or `minimal` (`gpt-6.2-sol`) | 400: supported values are low, medium, high and xhigh |

The OpenAI-compatible interpreter sent `max_tokens` and a temperature to every endpoint, and took
a 400 while images were attached to mean a model that cannot see, so every request to OpenAI
failed, and images were dropped on the way. Now:

- **To OpenAI** (the service chosen, `MathEndpointSettings.OpenAiFields`, so through a gateway too;
  or OpenAI's own address, `OpenAiPlatform.Is`) the interpreter sends
  `max_completion_tokens`, no temperature, and `reasoning_effort` in place of the thinking switch:
  low where another endpoint would be told not to think, medium where it may, as for Claude. The
  budget is Claude's 16,000 tokens, because reasoning counts in it. The verbaliser (older reading
  modes) sends the same fields with a low effort.
- **Any endpoint** that refuses `max_tokens` (naming `max_completion_tokens`), the temperature or
  the effort is asked again without it, inside the request and before the images fallback sees the
  refusal, and the change is remembered. A refusal that names none of them still means "no images".

`gpt-6.2-sol` is OpenAI's model guide's balance of capability and cost on that date ($2 / $10 per
million tokens in and out; images accepted). `gpt-5`, `o3`, `gpt-4o` and `gpt-4.1` are announced
for shutdown between December 2026 and January 2027.

## Measured

`rail-narrator-mathbench` on page 5 of the GARCH paper (Heron, the formula model, evidence both,
thinking for equations) through `gpt-6.2-sol`: all 19 maths passages interpreted, two after a
repair, none read by rule; median 1.9 s a passage, longest 6.0 s; no image refused. One slip seen
in reading: "theta sub thirty-one" for θ₃₁, which the passage before read as "three one". Not yet
run on a whole paper, nor through the window.

## Not decided here

- Which of Claude and OpenAI reads maths better, or for less, over a whole paper: one page of
  OpenAI against ADR-0010's whole paper of Claude is no comparison.
- A guide for local models.
