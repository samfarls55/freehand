# Dictation replay evaluator

This tool runs the real `DictationEngine` and the selected application's native
speech worker. Capture replays a WAV file and injection counts delivery calls.
It does not record a microphone, own the global hotkey, or type into another app.

## Headless benchmark

One command measures accuracy on the own-voice test set that `tools/Freehand.Recorder`
writes to `%LOCALAPPDATA%\Freehand\test-set`:

```powershell
pwsh -File scripts/benchmark.ps1                 # tuning clips
pwsh -File scripts/benchmark.ps1 -Split held-out # or all
```

It builds this checkout's app and evaluator, finds the pinned CPU model, and replays the
split faster than real time through the real engine and the app's speech worker. It creates
no window or tray icon, claims no single-instance lock, arms no key, and never touches the
clipboard, `SendInput` or the microphone. The worker uses a data directory inside the run
folder, so the installed Freehand can keep running.

Final delivered text is scored against `cleanedReference` when a clip has one, otherwise
against `reference`. Raw recognition is scored against the verbatim `reference`. Both use the
frozen scorer below, run from an owned virtual environment in `artifacts/scorer-env` with the
pinned packages. The script rebuilds it when `requirements-normalization.txt` changes and runs
the scorer's self-test before every benchmark. Silence clips (empty reference) are kept out of
the word error rate; any text they produce is a failure.

The console shows accuracy per category and overall, with pass or fail against 0.995. The
JSON report goes to ignored `artifacts/benchmark/<time>-<split>/report.json` and omits text
unless `-IncludeText` is given. The exit code is non-zero when the accuracy gate fails or any
clip errors. Use `-TestSet`, `-App`, `-ModelSource` or `-Dotnet` to override the defaults.

After the accuracy phase the benchmark replays clips at recording speed, so segments decode
during recording as in real use, with the speech worker already loaded. The default subset is
every spoken clip over 10 seconds plus the 30 longest shorter clips, which keeps the whole run
near 15 minutes. `-Full` replays every spoken clip at recording speed.

- **Latency** is push-to-talk release to the complete transcript reaching delivery. A clip
  belongs to the smallest class that holds it: up to 10, 30 or 60 seconds. Each class reports
  the median, the 95th percentile by nearest rank and the slowest trial, and gates the 95th
  percentile plus the delivery reserve at 500, 1000 and 1500 ms. Longer clips are reported only.
- **Memory** is the highest simultaneous sum of speech worker working sets and shared GPU memory,
  sampled every 10 ms from before the model loads to the end of the run, plus the interface
  allowance, gated at 700,000,000 bytes. The allowance stands in for the whole desktop
  process, so the benchmark's own process is reported and not added. When it peaks above the
  allowance, the report warns without gating: the engine's memory may have grown. Dedicated VRAM and private
  commit are reported and never gated. GPU gauges come from the app's PDH reader. Missing GPU
  telemetry while a GPU model is active fails the memory gate.

The paste and the desktop interface can't be measured without a window. Their reserves live in
[`reserves.json`](reserves.json) with the date, build and runs that produced them. Recalibrate
them with one desktop delivery benchmark run when delivery or the desktop interface changes.
The exit code is non-zero when any gate fails.

The report records the conditions of the run: the app's build, the speech model with its
profile, segment length and decoder setting, the GPU (from `nvidia-smi`), AC or battery power,
and whether another Freehand process was running when it started. On battery, latency gates
are marked not counted and don't fail the run, because a laptop GPU slows down on battery.

To see whether a change helped or hurt, pass an earlier report:

```powershell
pwsh -File scripts/benchmark.ps1 -Compare artifacts/benchmark/<time>-tuning/report.json
```

The console and the JSON `Comparison` then show the earlier value, the new value, the change
and better, worse or same for every gate both reports carry (overall accuracy, each latency
class, memory) and for accuracy in each category. A report from a different split or a
different test set (its manifest hashes differ) is refused before any clip is replayed, with
exit code 2.

### Candidate speech models

`-Candidate` picks the speech model, so a bake-off needs no code changes between runs:

| Candidate | Manifest | Runtime |
|---|---|---|
| `parakeet-tdt-110m-cpu` (default) | `packaging/model-manifest.json` | sherpa-onnx, CPU |
| `qwen3-asr-1.7b-q4` | `packaging/accuracy-model-manifest.json` | transcribe.cpp, Vulkan |
| `qwen3-asr-1.7b-q8` | `packaging/candidates/qwen3-asr-1.7b-q8.json` | transcribe.cpp, Vulkan |
| `parakeet-tdt-0.6b-v2-q8` | `packaging/candidates/parakeet-tdt-0.6b-v2-q8.json` | transcribe.cpp, Vulkan |

```powershell
pwsh -File scripts/benchmark.ps1 -Candidate qwen3-asr-1.7b-q8 -MaxSegmentSeconds 20
pwsh -File scripts/benchmark.ps1 -Candidate qwen3-asr-1.7b-q8 -Dictionary "$env:LOCALAPPDATA/Freehand/dictionary.txt"
```

Each manifest pins its files by source repository, revision, exact size and SHA-256, and names
its license and notice files. A GPU candidate downloads its files once into the ignored
`artifacts/model-cache/<DirectoryName>`, checks every size and hash, and copies the license and
notice files beside them. It runs on this checkout's build with the pinned transcribe.cpp
runtime from `tools/Freehand.Native` (built once with Git, CMake, Ninja and the VS C++ Build
Tools, then verified each run; `-RuntimeSource` names an existing cache) and the same
`GGML_VK_*` settings as the GPU accuracy profile. Without a discrete Vulkan GPU the run stops
with that message before any clip is replayed. It never runs on the CPU.

For setting sweeps on the tuning split, `-AccuracyOnly` skips the replay at recording speed,
so no latency class is gated. Confirm the chosen settings with one full run before freezing them.

To test whether a candidate beats a baseline on the same clips, run a paired clip bootstrap of
final-text errors on their two reports:

```powershell
dotnet tools/Freehand.Evaluation/bin/Release/net10.0/Freehand.Evaluation.dll bootstrap BASELINE.json CANDIDATE.json --seed 20261030 --resamples 10000
```

It prints the errors removed per reference word, its 95% interval (2.5th and 97.5th
percentiles by nearest rank), whether the interval excludes zero, and the seed and resample count.
Silence clips are left out. Reports that score different clips are refused.

`-MaxSegmentSeconds` (1-60) overrides the manifest's segment length. `-Dictionary` applies a
dictionary file's terms as bias and its corrections, as the app does; without it the run has no
dictionary. The report records the candidate, its segment length and the dictionary file's
path, SHA-256 and entry count, so runs with bias on and off compare on the same clips.

Prepare 60 public English read-speech clips with pinned source and audio hashes:

```powershell
python scripts/prepare-dictation-fixtures.py --count 60
```

The preparation script downloads the 171 MB FLEURS English dev archive into
ignored `work/accuracy-evaluation`. The source is Google FLEURS at revision
`70bb2e84b976b7e960aa89f1c648e09c59f894dd`, licensed CC-BY-4.0.
See [the dataset card](https://huggingface.co/datasets/google/fleurs).
FLEURS is read speech. These tests do not establish conversational accuracy or
accuracy on a particular person's microphone.

Use `--offset 60 --count 60` to prepare a separate untouched set from TSV rows
60-119. It writes `manifest-60-119.json` beside the original manifest and reuses
the verified archive. No model or settings should be tuned on that second set.

Run the installed baseline and candidate separately against the same manifest:

```powershell
pwsh -File scripts/evaluate-dictation.ps1 `
  -App "$env:LOCALAPPDATA/Programs/Freehand/Freehand.App.exe" `
  -Manifest work/accuracy-evaluation/fleurs-en-us/manifest.json `
  -Output work/accuracy-evaluation/baseline.json `
  -Gains '1,0.1' -Repeat 3

pwsh -File scripts/evaluate-dictation.ps1 `
  -App artifacts/publish/Freehand.App.exe `
  -Manifest work/accuracy-evaluation/fleurs-en-us/manifest.json `
  -Output work/accuracy-evaluation/candidate.json `
  -Gains '1,0.1' -Repeat 3
```

Use `-Dotnet` for a locally installed SDK. `-ModelSource` selects the same pinned
110M assets explicitly. Gains below one test attenuation and must be reported
separately from native recordings. Copies falling below the engine's silence
threshold can bypass recognition; this is visible in RMS and empty-output scores.

Default accelerated replay measures accuracy and reports its timing mode.
`-Realtime` feeds chunks at recording speed to exercise decode overlap.
It schedules chunks against a monotonic clock and records capture duration and
drift separately so scheduler overhead cannot silently stretch the recording.
`-Cold` resets and loads the worker before every recording and records loading
separately. It is not a cold key-release-to-delivery measurement. Use the app's
graphical benchmark for visible delivery and desktop memory.

Reports contain per-clip substitutions, deletions, insertions and aggregate WER
for raw ASR and final formatted text. Scoring ignores punctuation and case and
removes apostrophes. It does not equate digit and word forms of numbers, so final
formatting WER needs interpretation. It never treats formatting WER as raw ASR
quality. Warm repeat scores should match; repeated text is not independent audio.

Keep final evaluation prompts separate from tuning prompts. Different speakers
can read the same FLEURS reference, so splitting adjacent TSV rows does not
guarantee independent prompts. Exclude both prompt IDs and exact reference text
already present in the tuning set before selecting new evaluation recordings.

The memory sampler records simultaneous sums for the evaluator and its worker,
including loading. It excludes Avalonia UI and other Freehand instances. Working
sets may double-count shared pages. These figures do not establish whole-app RAM
or Wispr Flow parity. Transcript text is omitted unless `-IncludeText` is supplied.

Each trial records the engine's transcript cleanup outcome and time. With text
included, the report retains the transcript from before cleanup separately.

Simultaneous memory samples include the evaluator and ASR worker, including
initialization and inference. On Linux, private
commit is omitted because process private memory does not establish the Windows
commit metric. A research-only Linux native runtime may be selected through the
inherited loader path without changing production packages; retain its exact
version, source and hashes beside the report. The resulting replay still excludes
desktop UI, real microphone/hotkey activity and physical foreground delivery.
It cannot certify Windows whole-app RAM or the complete delivery SLA.

Memory reports retain host and ASR working sets at the sampled total peak, plus
each component's separate maximum. The separate maxima may occur at different
instants and must not be added to create a synthetic total.
Per-trial allocation and GC counters are read before capture and after completed
timing, without forcing collection. Managed heap size is an estimate, and the
committed GC byte count describes the last collection. These host-only diagnostics
explain allocation trends; they do not replace process working-set sampling.
The final report includes the highest simultaneous snapshot observed by either
the global or per-trial monitor; their sampling phases can catch different brief
peaks. Earlier instrumented control reports retain both values separately.

The current Linux observer samples every 10 ms with cached `/proc/PID/statm`
descriptors and stack-based UTF-8 parsing. A worker-generation identity closes
the previous descriptor on replacement, including numeric PID reuse. Its
self-test checks the resident count against `Process.WorkingSet64` and verifies
missing/replaced process handling. Earlier preliminary reports used 5 ms
`System.Diagnostics.Process` sampling, which allocates and parses more data.
Keep those reports labeled with their original observer; a difference after
changing observers is a measurement experiment until independently confirmed.
Windows evaluator sampling and the application's native Windows memory counters
are unchanged.

Linux research can additionally select `--portable-worker`. This launches the
evaluator's own research entry point, which calls the same `SpeechWorker` and
native ASR implementation. The positional `APP` argument is then a reference
artifact; its app host is not the launched worker. The report labels this mode
and hashes the actual research worker assembly. The wrapper logs provided and
child-observed parent start ticks without logging pipe names or secrets. It
requires the same parent PID and bounds any timestamp discrepancy to two seconds,
then passes the child's timestamp observation to the worker's exact parent-handle
check. This handles cross-process Linux boot-time timestamp rounding. It does
not change the application's Windows process ownership or native launcher.
This option is rejected on other platforms. Retain its diagnostic and native
library hashes with results, and compare baseline and candidates in the same mode.

Each recording stops waiting when the engine finishes, awaits a manual retry, or
stops. A separate after-release deadline defaults to 180 seconds and can be set
with `-CompletionTimeoutSeconds`. A failed or expired trial is recorded in
`Failures` and the command exits unsuccessfully after writing its report. This
deadline bounds a broken evaluation; it is not the product latency target.

Personal recordings can use a local manifest with a `clips` array. Each entry
needs `id`, `audioPath`, `reference`, and optionally `sha256`. Audio must be 16 kHz
mono PCM16 or float32 WAV. Keep private audio and transcripts in ignored folders.
`tools/Freehand.Recorder` records such a set.
Use an empty reference for silence controls. Their word error rate is undefined,
so the report omits it and still reports insertions. Digital silence also omits
RMS dBFS because its logarithmic level is undefined.

The scoring self-test runs without a model:

```powershell
dotnet run --project tools/Freehand.Evaluation -c Release -- --selftest
```

For the accuracy acceptance score, rescore saved reports with the standalone
Python CLI. It equates number formats while preserving bracketed spoken words,
fillers, negation, numeric signs, percentages, and currency. It retains the
original literal score separately and never changes dictation output.

```powershell
python -m venv work/wer-env
work/wer-env/Scripts/python -m pip install -r tools/Freehand.Evaluation/requirements-normalization.txt
work/wer-env/Scripts/python tools/Freehand.Evaluation/score_reports.py --selftest
work/wer-env/Scripts/python tools/Freehand.Evaluation/score_reports.py `
  work/accuracy-evaluation/candidate.json `
  work/accuracy-evaluation/candidate-heldout.json `
  --max-word-error-rate 0.05 --output work/accuracy-evaluation/normalized.json
```

The inputs must include reference and transcript text. Generate the replay report
with `-IncludeText`; the scoring CLI omits that text from its output by default.
It selects gain 1/repeat 0, uses `RawText` or native-worker `Text`, and aggregates
the supplied reports. Use `--gain`, `--repeat`, `--text-field FinalText`, or
`--include-text` when explicitly needed. Exactly 5%, undefined WER, or recorded
trial failures fail the normalized gate. Keep latency and whole-app RAM gates
separate, and compare baseline and candidate with this same scoring metric.
Known literal-threshold failures from a configured legacy literal gate are
counted separately; operational or unrecognized failures still fail evaluation.

The CLI vendors unmodified OpenAI Whisper normalizer source at revision
`86098128c0b4f24f0e2aa2994de830614b474227`, with its MIT license. It verifies the
source hashes in `normalization/source.json` and records them, the wrapper hash,
dependency versions, input hashes, and exact S/D/I counts in each result.
The wrapper preserves words that the official default normalizer deletes, and
protects numeric signs and word-adjacent percent symbols before normalization.
