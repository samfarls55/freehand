# The Windows speech models

The Windows installer includes NVIDIA Parakeet TDT 110M, exported to ONNX and
quantized to int8. This CPU model runs English dictation locally through sherpa-onnx.
The packaged app needs no model download or model service. On a PC with a discrete GPU,
Settings can download the GPU model, Qwen3-ASR 1.7B Q4_K_M, which runs through
transcribe.cpp on Vulkan and replaces the CPU model when it loads.

The CPU model's runtime is pinned to sherpa-onnx 2.0.0. Its NeMo feature extractor
matches the model's additive log-zero guard, improving recognition of quiet
speech without changing model weights. The packaged self-test covers quiet
speech and silence. See [the accuracy validation](research/2026-10-29-accuracy-validation.md) for
paired results and their limits.

## Installed files

The model lives beside the installed executable in `models/parakeet-110m`.
**Open speech folder** in Settings opens the resolved path, and the model status
distinguishes **installed** from **loaded**. An unloaded CPU model is normal. It loads
when you dictate and unloads after five idle minutes by default. The GPU model loads
before the dictation key is armed and stays loaded.

| Asset | Exact bytes |
|---|---:|
| `encoder.int8.onnx` | 131,113,202 |
| `decoder.int8.onnx` | 3,955,863 |
| `joiner.int8.onnx` | 1,411,403 |
| `tokens.txt` | 9,953 |

`packaging/model-manifest.json` records each SHA-256 hash, the 80-feature encoder
configuration, and the pinned upstream archive. The archive SHA-256 is
`f628312e9fdf8686374cb01a69425c41732529d540860311f16f37cbc32cfe9b`.
The installer validates its payload and
the model. The app rechecks assets when file metadata changes; routine dictation does
not rehash the model. Repair always verifies the full model.

If Settings has a custom model path, that path is used explicitly. **Use bundled speech model**
returns to the installed assets. **Repair speech model** runs the saved installer again,
which restores missing or damaged files. Settings, dictionary, and history
are preserved.

## Developer configuration

Preserve these CPU model settings when changing speech code:

```text
Sample rate:     16000 Hz
Audio:           owned mono float32 samples
Features:        80
Model type:      nemo_transducer
Provider:        cpu, with speech-cpu.config
Threads:         4
Decoding:        modified_beam_search
Active paths:    2
Blank penalty:  0
Modeling unit:  bpe
Hotword score:  1.5
```

Native loading and inference run only in the app-owned worker. The desktop app never
loads the recognizer. Two decoding paths gave a modest word-error reduction in the public
speech comparison, with little additional memory. Wider searches and a positive blank
penalty did not improve the selected configuration. See
[the October 22 performance analysis](research/2026-10-22-performance-analysis.md)
for the measurements and their limits.

Recordings are split into pieces of at most 15 seconds, favoring
pauses scored over 200 ms. Completed pieces decode while capture continues. The model
reads a long pause, or the end of a piece, as the end of a sentence. Pauses between words
are shortened to half a second before decoding. After each cut, a bridge across it also
decodes: the last two seconds of speech before the cut and the first two seconds of audio
after it. The cut usually falls in a pause, so the bridge keeps only a quarter second of
the pause on each side. Without that, a thinking pause left the bridge only a fragment of
the last word, and it could not read through. Where
it reads straight through the cut, the period ending
the earlier piece is dropped. A period the words around it rule out, after "to" or "the",
or before a short clause starting "when" or "because", is dropped wherever it falls. The GPU
model writes a comma at a pause between sentences. A comma between two clauses that each open
with a subject pronoun ("filling it in, I just said") becomes a period. Release
drains capture and finishes the tail before correcting and inserting the whole transcript.
One retained recording supports retry without repeating delivery.

The GPU model skips bridges and uses continuation decoding, on pieces of at most two
seconds. Once six seconds of audio have come since the last settling pass, and at release,
it decodes all the audio so far again, up to 60 seconds at a time (the most a worker
accepts), and is handed the transcript so far minus its last eight words as the start of
its answer. It writes only what follows, so no cut ends a sentence, and it hears every word
with everything said before it. The model manifest's `BreakPenalty` lowers the score of
sentence-end marks while the model decodes, so it ends a sentence only when it is sure
rather than at every pause. Held back like this, it can loop on repeated speech ("sure,
sure, sure"); the audio decodes again without the penalty, then continues from what it
heard.

Between settling passes, while no more audio waits, a drafting pass decodes the audio so
far and the engine drops its text. The worker keeps the last transcript and hands what it
wrote past the next prefix to native as a draft. Native checks the draft's tokens in the
prefill batch and keeps them while each is the model's own greedy choice, so the result
is the same as without the draft, and release leaves only the last moments to write. A
drafting pass still running when more audio arrives or the recording ends is aborted:
the client sends `abort` with the request's id, and native stops between decoder steps.
The text never depends on timing, only the speed does.

Dictionary bias phrases cross the authenticated worker pipe with each request.
For the CPU model, the worker creates a fresh native context graph for that
request, using enabled terms and correction targets. Clearing or editing the
dictionary changes the next recording without reloading model weights. Literal corrections still run
after all segments are joined.

The shipped `parakeet-110m.bpe.vocab` is NVIDIA's unchanged 10,962-byte tokenizer
vocabulary, extracted from the original model at revision
`431a349f3051ab85c22b9b7a2741b5fe77065665`. All 1,024 pieces match the pinned
`tokens.txt` in order. The worker verifies its SHA-256 before native loading.
Keep this file beside the executable. The pinned .NET wrapper omits the native
per-stream hotword method, so a small SafeHandle binding calls the existing C
API without changing package versions or reflecting into private handles.

English number and currency formatting runs once in Core on the complete
transcript, after dictionary correction. It protects literal replacements and
saved terms and uses invariant culture. Its examples and exclusions are in
`shared/text-normalization-test-vectors.json`. This managed pass does not use
`RuleFsts` or `RuleFars`: those require separate compatible English grammar
assets, which the pinned speech model does not include. No additional inference
model or native runtime is added.

The published `speech-cpu.config` disables ONNX Runtime's CPU memory arena so temporary
inference allocations are released after each request. Memory-pattern planning stays
enabled. The 15-second segment limit bounds temporary memory. The smaller model replaced
the 0.6B v2 model.
Keep this configuration file beside the executable when copying a build.

For source builds, place the same pinned assets under the output directory's
`models/parakeet-110m`, or use the release script.
The `%LOCALAPPDATA%\Freehand\models\parakeet-110m` cache may be reused at build time.
Packaged operation uses the installed assets independently of that folder.

An old custom path to 0.6B v2 assets fails verification. Select **Use bundled speech model**
after installing this build. The previous installed app remains unchanged until deployment.

## Troubleshooting

| Symptom | Action |
|---|---|
| Model installed, unloaded | Start dictation; this is the normal idle state. |
| Custom path unavailable | Select **Use bundled speech model** in Settings. |
| Bundled asset verification fails | Choose **Repair speech model** to run the saved installer again. |
| No audio heard | Check the microphone connection and Windows desktop microphone access. |
| Worker fails twice | Choose **Retry** or **Discard** for the retained recording. |
| Text delivery incomplete | Check the target and use **Copy**; automatic delivery will not repeat. |

Settings can open the local diagnostic log folder. Logs contain state and timing metadata,
not audio or transcript text. Machine measurements and their limits are recorded in
[the October 9 verification record](research/2026-10-09-windows-verification.md).

The model's attribution and CC-BY-4.0 identification are included in
`THIRD-PARTY-NOTICES.txt` in the installation, along with dependency notices under `licenses`.
