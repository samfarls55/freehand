# Accuracy hill climb

## Own-voice speech model bake-off, December 4, 2026

Spec #23, ticket #31. Every model ran through `scripts/benchmark.ps1` at build `b247bc3` on Sam's own-voice test set (tuning `manifest.json`, held-out `manifest-heldout.json`), with the frozen scorer `freehand-content-preserving-en-v1`, on AC power, with no dictionary unless stated. Reports live in ignored `artifacts/benchmark/` and omit text.

### Tuning (tuning split only)

Final-text accuracy on 119 spoken tuning clips (2,109 words) for each maximum segment length, from `-AccuracyOnly` sweeps. The CPU baseline at its shipped 15 seconds scored 93.98% (#30).

| Segment | Qwen3-ASR 1.7B Q4_K_M | Qwen3-ASR 1.7B Q8_0 | Parakeet TDT 0.6B v2 Q8_0 |
|---:|---:|---:|---:|
| 6 s | 94.69% | 94.93% | 93.84% |
| 7 s | 95.35% | 95.45% | |
| 8 s | 95.59% | 95.92% | |
| 9 s | 95.50% | 95.59% | 94.83% |
| 15 s | 95.59% | 95.73% | 94.78% |
| 20 s | | | 94.97% |
| 30 s | 95.83% | 95.92% | 95.12% |
| 60 s | | | 95.12% |

Full tuning runs with the recording-speed phase (gated 95th percentile, delivery reserve 65 ms included):

| Run | 10 s class | 30 s class | 60 s class | Memory gated | Result |
|---|---:|---:|---:|---:|---|
| Q4, 8 s | 489 ms | 585 ms | 570 ms | 588 MB | passes |
| Q4, 9 s (#30) | 513 ms | 554 ms | 636 ms | 620 MB | fails 10 s |
| Q8, 6 s | 578 ms | 531 ms | 627 ms | 585 MB | fails 10 s |
| Q8, 7 s | 541 ms | 634 ms | 706 ms | 586 MB | fails 10 s |
| Q8, 8 s | 548 ms | 660 ms | 658 ms | 585 MB | fails 10 s |
| Parakeet v2, 30 s | 341 ms | 548 ms | 556 ms | 573 MB | passes |

Longer segments help accuracy. On the Qwen models every clip of 10 seconds or less that fits in one segment decodes after release, so the 10-second class sets the limit. Q4 passes at 8 seconds and fails at 9. Q8 fails at every length tried; its 10-second results (541-578 ms) do not improve with shorter segments, so it keeps its most accurate length. Both Qwen models produced text on the silence clip `silence-03` at every setting; Parakeet v2 never did.

The only decoder setting the manifests carry is the Qwen decoder context. It stays at 1024: it bounds decoder tokens, and 30-second segments, which need the most, scored best with it. Parakeet TDT has no decoder context.

### Frozen settings

Frozen and committed before any held-out run. Each gets exactly one held-out run.

| Candidate | Maximum segment | Decoder context |
|---|---:|---:|
| Parakeet TDT 110M, CPU (shipped baseline, untuned) | 15 s | none |
| Qwen3-ASR 1.7B Q4_K_M | 8 s | 1024 |
| Qwen3-ASR 1.7B Q8_0 | 8 s | 1024 |
| Parakeet TDT 0.6B v2 Q8_0 | 30 s | none |

### Held-out results

One run per frozen candidate on the 37 held-out clips (36 spoken, 609 words, one silence clip), `-Split held-out`, build `99e6e01`, AC power. Latency is the gated 95th percentile including the 65 ms delivery reserve; memory includes the 345 MB interface allowance.

| Candidate | Final accuracy | Errors | Raw | 10 s | 30 s | 60 s | Memory | VRAM | Outcome |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|
| Parakeet TDT 110M, CPU, 15 s | 91.63% | 51 | 92.23% | 228 ms | 345 ms | 344 ms | 676 MB | 0 | baseline |
| **Qwen3-ASR 1.7B Q4_K_M, 8 s** | **96.39%** | **22** | 96.12% | 467 ms | 503 ms | 390 ms | 591 MB | 1.72 GB | **winner** |
| Qwen3-ASR 1.7B Q8_0, 8 s | 96.06% | 24 | 95.79% | **531 ms** | 514 ms | 445 ms | 585 MB | 2.59 GB | dropped: 10 s latency |
| Parakeet TDT 0.6B v2 Q8_0, 30 s | 92.61% | 45 | 92.72% | 280 ms | 572 ms | 491 ms | 570 MB | 0.93 GB | passes gates |

No candidate produced text on the held-out silence clip. None reached the 99.5% target.

Report SHA-256 (`artifacts/benchmark/<run>/report.json`):

| Run | SHA-256 |
|---|---|
| CPU, `20261204-205623-held-out` | `3683fde4ae45579febd200e28d71dacac7cdb15f0c57ec3c311d9d4a556040e1` |
| Q4, `20261204-210023-held-out` | `f590a5d5ad76d9b6eb7d217cbf2f61f7034248ba244b057bee5a299b0c506bc4` |
| Q8, `20261204-210437-held-out` | `30164ab7d8940e7aab0f565897035386817a0efb704e25b599e4818a257aa033` |
| Parakeet v2, `20261204-210855-held-out` | `79e853596436def2e7f04644746017b9662dff31dd361a81adeadc33ed83af72` |

### Decision

**Qwen3-ASR 1.7B Q4_K_M with 8-second segments and decoder context 1024 replaces the CPU model on machines with a discrete Vulkan GPU.** It is the most accurate candidate left after the gates, and its error reduction against the CPU baseline on the held-out clips excludes zero.

Paired clip bootstrap of final-text errors against the CPU baseline (`Freehand.Evaluation bootstrap`, 36 spoken clips, 10,000 resamples, seed 20261030, 95% interval by nearest rank):

| Candidate | Errors removed | Relative | Per word | 95% interval, per word |
|---|---:|---:|---:|---|
| **Q4, 8 s** | 29 (51 to 22) | 56.9% | 4.76 points | **2.11 to 10.59 points** |
| Q8, 8 s (dropped) | 27 | 52.9% | 4.43 points | 1.80 to 10.16 points |
| Parakeet v2, 30 s | 6 | 11.8% | 0.99 points | -0.61 to 3.52 points |

The winner's segment length and decoder context are in `packaging/accuracy-model-manifest.json`. The CPU model, its 15-second segments and every non-GPU machine are unchanged.

### Dictionary bias on the winner

Sam's dictionary (`%LOCALAPPDATA%\Freehand\dictionary.txt`, 3 entries, SHA-256 `9AF85CF4CEDEEE335F896C0D2A8AB75BD672E5D0C8DC5CFE9DA5C5D8072A1435`) names terms that occur in two clips, `names-06` (tuning) and `names-16` (held-out). Both ran with the dictionary off and on through `-TestSet` on a folder holding only those clips, `-AccuracyOnly`, after the decision; nothing was tuned on them.

| Run | Dictionary-term clips (20 words) | Tuning split (2,109 words) |
|---|---:|---:|
| Dictionary off | 18/20, 2 substitutions, both on dictionary terms | 93 errors, 95.59% |
| Dictionary on | **20/20** | 93 errors, 95.59% |

Raw recognition also went from 2 errors to 0, so the bias phrases fixed the terms, not the corrections. On the whole tuning split the dictionary moved one error from `edges` to `technical` and changed nothing else. Bias phrases help on the GPU model. With only two term clips this shows the mechanism works; it is not a measured rate. Reports: off `60ad5f6a779f073f0ef0309e174152f81657c8607d9ec85b93133ea8883403a0`, on `f1eef4d7f33d78d6bbc710f37fedc18cfe796810b0838a709825f97d50517c22`, tuning on `8b51e4c4815db40940a37b4945844d106bf250588ef653aa2d509bf57ede389e`.

### Remaining errors on the winner

Held-out, final text, by category:

| Category | Clips | Words | Sub | Del | Ins | Accuracy |
|---|---:|---:|---:|---:|---:|---:|
| contrast | 3 | 20 | 0 | 1 | 0 | 95.00% |
| disfluency | 3 | 16 | 2 | 0 | 1 | 81.25% |
| edges | 2 | 11 | 1 | 1 | 0 | 81.82% |
| homophones | 3 | 23 | 0 | 0 | 0 | 100.00% |
| names | 4 | 34 | 2 | 0 | 0 | 94.12% |
| numbers | 5 | 48 | 2 | 2 | 1 | 89.58% |
| say-fast | 1 | 11 | 0 | 0 | 0 | 100.00% |
| say-quietly | 1 | 7 | 0 | 0 | 0 | 100.00% |
| short | 3 | 5 | 0 | 0 | 0 | 100.00% |
| sixty-seconds | 1 | 164 | 0 | 0 | 0 | 100.00% |
| technical | 5 | 40 | 1 | 0 | 0 | 97.50% |
| ten-seconds | 3 | 68 | 3 | 1 | 0 | 94.12% |
| thirty-seconds | 2 | 162 | 0 | 2 | 2 | 97.53% |
| **overall** | **36** | **609** | **11** | **7** | **4** | **96.39%** |

By kind, the 22 errors are:

- **Function words and contractions (10).** Small words dropped, added or swapped, and contractions expanded or collapsed. Most sit in the longer clips. The model reads fluently and smooths what was said.
- **Spoken versus written form (6).** Times, currency, units and language names come out in spoken form, or a symbol loses its spacing. These are formatting misses on correct recognition, in the numbers, technical and disfluency categories.
- **Product names (3).** Two product names misheard in two clips. The dictionary fixes them when the names are in it.
- **Acoustic misrecognition (3).** One clip with swapped and misheard words.

Two further notes for a fine-tuning spec. The 8-second segments cut long dictations mid-sentence, and the model then punctuates each segment as its own sentence; the scorer ignores punctuation, so this does not show in the accuracy figures. Both Qwen models produced text on the tuning silence clip `silence-03` at every setting; the held-out silence clip stayed empty.

### Silence fix and product configuration, ticket #32

`silence-03` is digital silence with two clicks of about 50 ms. Parakeet on the CPU writes nothing for it, because the CPU path has no speech detector and the model stays silent. On the GPU path the Silero detector normalizes each segment's loudness first, which boosted the silent tail about 400,000 times and the clicks 19 times; both passed and Qwen wrote a word for each. The engine now drops digitally silent segments before any model sees them, and the detector discards detections of 250 ms or less (Silero's default, was 0). The shortest one-word dictations detect at about 350 ms.

Product configuration (Qwen3-ASR 1.7B Q4_K_M, 8 s, decoder context 1024), `scripts/benchmark.ps1 -Candidate qwen3-asr-1.7b-q4`, AC power. Latency is the 95th percentile plus the 65 ms delivery reserve.

| Run | Build | Final accuracy | Silence with text | 10 s | 30 s | 60 s | Memory |
|---|---|---:|---:|---:|---:|---:|---:|
| Tuning | `d567882` | 95.59% | 0 of 3 | **506 ms** | 603 ms | 614 ms | 590 MB |
| Held-out | `b7f8a7b` | 96.39% | 0 of 1 | 462 ms | 507 ms | 396 ms | 590 MB |
| Tuning, repeat | `b7f8a7b` | 95.59% | 0 of 3 | 488 ms | 568 ms | 654 ms | 590 MB |

Accuracy is unchanged from the bake-off on both splits. The first tuning run missed the 10-second gate by 6 ms. These clips decode in one segment after release on the same release path as the bake-off, and per-clip times moved by up to 100 ms in both directions between runs (median +7 ms), so the miss is run-to-run variation. The 10-second class has little margin on this model.

### Held-out exposure after the decision

Each frozen candidate was to get exactly one held-out run. The winner had two more held-out exposures after the decision: the second held-out run above, after the silence fix (`b7f8a7b`), and the held-out clip `names-16` in the dictionary off and on check. Neither tuned anything: the silence fix targets digitally silent segments, which no spoken held-out clip contains, and the dictionary check changed no setting. Held-out accuracy stayed at 96.39%. The decision did not change.

### Open risk: the 10-second latency margin

The GPU model clears the 500 ms gate for 10-second dictations by a few tens of milliseconds, with the 65 ms delivery reserve included: held-out 467 ms in the bake-off and 462 ms after the silence fix. On the tuning split the product configuration measured 506 ms (a fail) and then 488 ms. Run-to-run variation is about the size of the margin, so an ordinary run can fail the gate. The gate stays at 500 ms. Whether to accept this margin, buy more with a shorter segment or a smaller decoder context, or change the gate is Sam's decision at #34.

## Public-speech hill climb, October 30, 2026

Development status, October 30, 2026. Frozen source `b270da9`, **Qwen3-ASR 1.7B Q4_K_M**, scored **2.7173% normalized WER on the main fresh LibriSpeech 400** and **5.7823% on the separate fresh FLEURS 50**. The unchanged scorer gives **3.0955% across all 450**, with zero operational failures. The secondary set missed 5%; the candidate does not establish under 5% across every dataset or Sam's conversational dictation. Its complete desktop performance run passed the provisional ready-state latency and system RAM limits. On those same 450 recordings, the CPU baseline scored 4.1658%: the candidate made 102 fewer errors, a 25.69% reduction (paired recording bootstrap 95% interval 16.21–34.91%).

The working limits are **650,000,000 bytes of system RAM** and **700 ms from release to complete text receipt**. The new GPU policy applies that latency budget after the app reports ready; model startup is measured separately. The original fresh-worker 700 ms failure remains unresolved and recorded. These are provisional engineering limits: Wispr Flow has not been measured on this laptop, and Sam's microphone accuracy is unmeasured. See the [accuracy plan](2026-10-29-dictation-accuracy-plan.md).

## Current candidate and readiness policy

The candidate uses pinned transcribe.cpp 0.4.1 **freehand-read2**, English, four CPU threads, context 1024, and AUTO discrete Vulkan selection with a device check. Nine-second maximum segments retain quiet-boundary selection and permit recognition while recording continues. Silero tests speech presence using a normalized copy, leaving the original ASR waveform uncropped. Software UI rendering and noncomposite ReadyToRun reduce memory and startup work. The public CPU profile retains lazy loading, five-minute idle unloading, and 15-second segments.

The GPU profile loads the actual speech worker before enabling the hotkey and keeps that worker resident. In the full run, worker and model loading took **1,677.5778 ms** and app readiness **2,075.891 ms**. These costs are outside the ready-state release budget; they are not removed from the report or counted as solved fresh-worker latency. The same worker served all four ready recordings.

Startup performs a one-second zero-input native warmup and discards its output. During an active dictation job, a separate serialized loop immediately runs the same zero-input preparation, then waits **500 ms after completion** before the next run. Capture never awaits it. Preparation can complete during recognition or delivery after release and stops when the job becomes idle. It bypasses the VAD guard only for zero-input preparation; real recognition retains normal VAD, unchanged PCM, and reset native state. No preparation text enters the delivery path.

The bounded copied-worker cadence experiment measured **294.1–298.5 ms** final 8-second recognition, including interval cancellation/in-flight drain. Preparation consumed about 19% of the capture window in elapsed native calls, versus about 14% for the one-second cadence. Those percentages are not GPU utilization or measured energy. The full desktop counters provide the separate policy check: successful preparations during each ready job were **2/6/14/17**, while all four measured 15-second idle intervals recorded **zero** preparations.

Read2 retains the bounded Windows CRT reader and reuses the loader's validated GGUF metadata instead of parsing a second tensor catalog. Catalog order, names, types, dimensions, and all 224 native transcript outputs matched read1; native Open saved about **40 ms**. The selected native DLL SHA is `6211252584ae7a478a9b8850bb1bab49e7479ff1c39847dfd53dfb7871bd9d34`. This does not establish a fixed whole-worker startup saving.

Delivery still uses paired Unicode key-down/key-up `SendInput` events. The clipboard remains untouched. Deterministic formatting preserves ambiguous comma-separated number phrases instead of partly rewriting them into text such as `17,89`.

## Frozen accuracy evidence

The frozen metric, `freehand-content-preserving-en-v1`, is unchanged. It uses pinned Whisper normalization while retaining fillers, bracketed spoken content, signs, currency, and percentages. Equivalent number formats count as correct; wrong words, changed numbers, missing negation, omissions, and additions remain errors. Literal scores remain separate.

| Qwen 1.7 evaluation | Result | Status |
|---|---:|---|
| 224 development clips, selected active-job policy | Final 192/4,687 = 4.0964%; literal 240/4,654 = 5.1569% | Selection pass; zero operational failures |
| Reused FLEURS 300, selected active-job policy | Final 313/6,733 = 4.6487%; literal 380/6,688 = 5.6818% | Validation pass; reused data; zero operational failures |
| Fresh LibriSpeech 400 | Raw/final normalized 227/8,354 = 2.7173%; literal raw 250/8,321, final 271/8,321 | Main fresh gate passed; zero operational failures |
| Separate fresh FLEURS 50 | Raw/final normalized 68/1,176 = 5.7823%; literal raw 81/1,171, final 76/1,171 | Secondary set failed 5%; zero operational failures |
| All 450 fresh clips, descriptive combined result | Final normalized 295/9,530 = 3.0955%; literal 347/9,492 = 3.6557% | Observed combined mean; does not erase the secondary miss |
| CPU baseline, same LibriSpeech 400 | Final 314/8,354 = 3.7587% | Candidate: 87 fewer errors; 27.71% relative reduction |
| CPU baseline, same FLEURS 50 | Final 83/1,176 = 7.0578% | Candidate: 15 fewer errors; 18.07% relative reduction; both exceed 5% |
| CPU baseline, descriptive 450 | Final 397/9,530 = 4.1658% | Candidate: 102 fewer errors; 25.69% relative reduction |

The package and scorer were frozen before either fresh evaluation. Freeze SHA is `8fc35eb68f27a45b48d7443c6db62daec23d1b2cd6bad5d181c00ab3966f3ae8`; the manifest pins source `b270da9`, model, native runtime, package, and scoring policy. Fresh results were recorded from aggregates before reading individual errors. Neither candidate nor scorer changed after these results, and there is no post-result tuning of this frozen candidate.

The retained CPU baseline uses the exact `4606ae1` worker and the same selected-policy evaluator, formatter and frozen scorer, with its original 15-second CPU segmentation. Both baseline replays had zero operational failures. Paired whole-recording bootstrap intervals use 10,000 resamples and seed 20261030; they describe recording sampling variation and do not model shared speakers. The 400-set relative-reduction interval is 16.50–38.19%; the 50-set interval is 2.27–34.72%.

The **5.7823% secondary FLEURS result is the main accuracy limitation**. The main LibriSpeech gate and observed combined mean are under 5%, while the separate secondary dataset is above it. General conversational WER for Sam remains unmeasured.

The previous frozen Qwen 0.6B Q6 candidate failed its independent FLEURS 300 evaluation: final **354/6,733 = 5.2577%**, raw 355/6,733 = 5.2725%, with zero operational failures. The exact package and reports remain under `work/accuracy-core/frozen-qwen06-seg9-read1-v2`; freeze SHA is `d50145024617055d87187798294902748c3f987877595de9fb8aca06fd827583`. On the same prompts and metric, the 110M CPU baseline scored **434/6,733 = 6.4459%**. Q6 reduced errors by 18.43%, with a paired interval of 9.15–27.05%, but still failed acceptance.

An earlier Parakeet v2 candidate failed its one 104-prompt holdout at **114/2,226 = 5.1213%**. Those clips were then explicitly promoted into the 224-clip development set. The failed Q6 FLEURS 300 is now reused validation for Qwen 1.7. No individual errors from that 300 were inspected to choose or tune Qwen 1.7; it had already been screened on the older development data.

Before freezing, the selected policy remained under 5% on old 224 and used FLEURS 300 and passed the complete desktop gates. One subsequent fresh evaluation used these pinned sets:

- **LibriSpeech TEST 400:** 200 test-clean + 200 test-other recordings, 8,321 literal words, 73 speakers. Manifest SHA `e6e4830a66852770083cfd18e7373f5f865cce13cd1778ceea4fdcbee006103c`. This is the main fresh accuracy gate.
- **Separate FLEURS TEST 50:** manifest SHA `ad6ccdda6ba111511209ca1029c3d9526d2a1d57c50c29097d34893a320f7f07`. Report its secondary result separately.

Both fresh sets were evaluated once against the frozen candidate. LibriSpeech differs from FLEURS; its result is not directly comparable FLEURS evidence. The table preserves both separate results. The combined 450 mean is descriptive and does not replace either dataset result. The used FLEURS 300 validation gate also passed, addressing some dataset shift without making that reused set independent.

## Desktop evidence

| Source / policy | Result | Interpretation |
|---|---|---|
| `b270da9`, resident worker + active-job preparation, full run | Ready 1/3/8/10-second delivery 143.8078/254.8326/588.8067/488.4077 ms; warm 407.609 ms median / 482.5428 ms p95 / 547.4339 ms max; RAM 436,228,096 B | Complete ready-state performance gate passed |
| `07769af`, resident worker without active preparation | 8-second delivery after idle 820.81 ms, including 558.97 ms recognition | Residency alone failed; retained evidence |
| Qwen 1.7, forced-fresh read2 worker | About 965 ms in the retained failed diagnostic | Original fresh-worker budget remains unsolved |
| `7d29409`, Qwen 1.7 read1, one-second startup warmup | Cold 1-second 723.024 ms; warm maximum 471.962 ms; RAM 420,655,104 B | Failed cold latency; all 26 workers/recovery/unload controls passed |
| Frozen Q6, streamed desktop | Warm 372.1 ms median / 448.2 ms p95 / 537.5 ms max; cold 321.1/406.4/441.8 ms; RAM 426,655,744 B | Performance pass belongs to Q6, whose independent accuracy failed |
| Q6 immediate-chunk stress | 50th warm delivery 788.5 ms despite recognition 217.9 ms | Retained failure; headless burst stress remains available |

The full report preserves one prepared worker PID across all four ready recordings, with real capture scheduling and exact `SendInput` character receipt. Its sampler began **1,054.7214 ms after launch**, while initialization was still incomplete. Earlier UI/startup allocations may precede that sampling boundary. Recorded peak dedicated VRAM was **1,719,873,536 bytes** and shared GPU memory **33,886,208 bytes**. Shared GPU bytes are included in conservative system RAM; dedicated VRAM and private commit remain separate. See [GPU accounting](../gpu-memory-accounting.md).

All **50 warm ten-second recordings and four ready recordings after idle** met the 700 ms complete-delivery limit, and measured RAM stayed below 650,000,000 bytes. Separate crash recovery, timeout retention, and 20 unload-cycle controls also passed; those failure/reload controls are not a claim of 700 ms delivery. All **24 owned workers exited**, with zero orphans. Ready-only and forced-fresh cold-only modes were separate diagnostics. The full report retains startup duration, sampling scope, residency, per-job preparation counts, and zero idle preparation counts. This proves the measured ready-state budget, not a universal fresh-worker 700 ms bound.

The benchmark uses the actual Avalonia composition and its tracked published worker, an owned Windows EDIT control, and real `SendInput`. Recordings arrive in 50 ms chunks so progressive decoding can run before release. Timestamps measure character receipt, not compositor paint. RAM is the highest simultaneous desktop-plus-worker working set plus shared GPU bytes, conservatively permitting double counting. Fixture replay does not establish physical microphone, physical Right Ctrl, or delivery into Sam's real applications. Direct Wispr Flow parity is unmeasured.

## Selection history and verification

| Alternative | Evidence | Outcome |
|---|---|---|
| Current 110M CPU runtime | 6.42% normalized on original 120; 6.4459% on FLEURS 300 | Above accuracy target |
| Parakeet v2 Q4 Vulkan | Desktop pass; independent 104 at 5.1213% | Failed independent accuracy |
| Qwen 0.6B Q6, stock reader | Cold delivery reached 1,132 ms | Reader bottleneck corrected |
| Qwen 0.6B Q6, 8-second segments | Final 240/4,687 = 5.1205% | Rejected accuracy regression |
| Earlier Qwen 1.7 Q4, 9-second warmup | Cold 1-second 731.6 ms; warm burst maximum 760.6 ms | Failed performance; preserved |
| Shorter zero-input preparation | 100 ms input gave no reliable latency or compute saving | Rejected; selected preparation input remains one second |

Current source passes the strict Release build with warnings as errors, **319 .NET tests**, and published CPU and GPU preview self-tests. The active-preparation changes are recorded in `fb0ae24`, `2e8d56d`, `62851a6`, and `b270da9`; `b270da9` fixes the evaluator's active-job scope so preparation stops between jobs. Native read2 is `ad64ea0`. Earlier **45 script tests** and **three isolated update checks** passed; their update code is unchanged. The 1.7B NOTICE and model/runtime/source/output hashes are preserved.

The published GPU executable also passed five hide/reopen and tray Settings cycles followed by explicit Quit after the final accuracy tests.

The isolated preview launcher is `artifacts/accuracy-preview/Start Freehand Accuracy.cmd`. Its profile and data remain separate from the installed app. The normal installation has not been updated; nothing has been pushed, merged, or published. The public default remains the 110M CPU model. Sam still needs to test a real microphone, Right Ctrl, and foreground text fields under the [development workflow](../development.md).

