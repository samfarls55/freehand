# Windows loading runtime

The accuracy preview builds transcribe.cpp 0.4.1 with two loading changes. Windows
uses the binary CRT reader for the same tensor offsets, byte counts and bounded
16 MiB staging buffer. Qwen builds its empty tensor catalog from the GGUF metadata
already validated by the loader, avoiding a second parse. Tensor order, names,
types, dimensions and storage layout are preserved. Recognition graph math,
tokenization and decoding are unchanged.

The small CMake seam links against the official GGML DLLs instead of rebuilding
them. There are no hint, upload or diagnostic patches.

`freehand-read9` changes decoding. First, Qwen3-ASR honors the run's transcript
`prefix`. The prefix's tokens are forced after the `language English<asr_text>`
envelope, so the model continues that text and returns only what follows it. The
batched path, which doesn't force a prefix, falls back to single runs when one is
set. Transcription uses it to decode a recording by continuation (see
`DictationEngine.ContinueAsync`). Second, a new trailing run parameter,
`break_penalty`, is subtracted from the logit of every token made only of `.`, `?`
and `!`, at the first token and every step, so the model writes a sentence break only
when it is sure. The model manifest's `BreakPenalty` sets it; 0 leaves decoding
unchanged. Older callers' `struct_size` leaves it at 0.

It also speeds decoding without changing it. A run's `draft`, text the model will likely
write after the prefix, is forced after it in the prefill batch. The prefill keeps the
logits of the draft positions and takes their argmax on the GPU, break penalty included.
Draft tokens are kept while each is the model's greedy choice, and the decode continues
from the first that isn't. Qwen3-ASR also polls the session's abort callback between
decoder steps, so a caller can stop a run whose text it no longer needs; the text so far
stays readable and the run returns `TRANSCRIBE_ERR_ABORTED`.

[source-manifest.json](source-manifest.json) pins the upstream source archive and
the combined reader/catalog/CMake/prefix/penalty/draft/abort patch. The [runtime manifest](../../packaging/accuracy-runtime-manifest.json)
pins the official archive, 12 GGML DLLs and all four license files. Its
`transcribe.dll` entry identifies the selected evaluated build. A fresh local
source build may have a different PE hash because of toolchain and build paths.
`native-build.json` records the exact resulting DLL and copied payload hashes.

Fresh preparation needs PowerShell 7, Windows tar, Git, CMake, Ninja and Visual
Studio x64 C++ Build Tools:

```powershell
pwsh -File tools/Freehand.Native/prepare.ps1 `
  -OutputDirectory artifacts/native-cache/transcribe-0.4.1-freehand-read9
```

`-CMake` and `-Ninja` accept explicit executable paths. `-SourceArchive` and
`-RuntimeArchive` accept existing downloads, which are still checksum-verified.
The helper uses fresh attempt directories and builds only `transcribe.dll` with
two jobs. It preserves failed attempts for diagnosis.
Extraction omits one upstream editor-instruction symlink that Windows tar
cannot create; it is unrelated to the native build inputs.

Reuse verifies the source/archive/patch pins and every recorded output before
resolving compiler tools. The official GGML and license hashes must still match
the checked-in pins. Stock `transcribe.dll` is rejected as the reader variant.
Use `-VerifyOnly` to validate an existing cache without building or downloading.
Earlier `freehand-read1` and `freehand-read2` caches remain separate and are not overwritten.

The catalog change was checked against all 709 tensors of the selected Qwen 1.7B
model and preserved byte-identical native transcripts on 224 prior selection
recordings. Allocation-failure, malformed-model, Unicode-path and cleanup controls
cover the metadata allocation boundary. These controls do not establish a new
independent accuracy or whole-app performance result.

`scripts/dev-accuracy.ps1` requires this record for both its default cache and
an explicit `-RuntimeSource`. It copies the record into the preview and records
the exact packaged DLL hashes and build-record hash in `accuracy-build.json`.
Model accuracy and whole-app performance still require the measured published
executable; a successful source build alone does not establish either gate.
