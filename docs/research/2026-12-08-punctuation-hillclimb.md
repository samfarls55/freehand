# Punctuation hill climb

Planned December 8, 2026, and run December 8 and 9. Results and the log are at the end. Work still open is in #69.

Freehand writes a sentence break where the speaker pauses to think: "inside that top card. Should pull up
their page", "a look through of? What we could address". This plan builds a punctuation **scorecard**,
scores Freehand against public recordings of unscripted speech and Sam's own dictation, and then
**hill climbs** the text and speech settings that decide punctuation, keeping a change only when the
scorecard improves.

## Goal

Measured on Sam's own-voice held-out set (Phase 6). The baseline is a hand count of Sam's 39 dictations of
10 seconds or more from December 4 to 8, 2026 (about 2,000 words); Phase 6 measures it properly.

| Measure | Baseline | Goal |
|---|---:|---:|
| Dictations of 10 s or more with any false break | about 40% | **10% or less** |
| False breaks per 100 words | about 1.0 | 0.25 or less |

The first row is the target. On the public sets, which aren't Sam's voice, the goal is at least 50% fewer false
breaks than the Phase 3 baseline.

Every candidate also stays inside these **limits**:

- Missed breaks per 100 words rise by no more than 0.25 over the baseline, so deleting periods can't win.
- Final word accuracy falls by no more than 0.2 points on any set.
- The benchmark's latency and memory gates pass.

If Phases 4 and 5 end short of the goal, freeze the best candidate, run Phase 6, and report how far it got. Sam
decides whether to ship partial progress or try a bigger change, such as a separate punctuation model.

Follow the phases in order. Each step ends on a **done when** line; a step is finished only when that line is
true. Record every result in the [log](#log) at the bottom of this file as you go.

## Why the earlier fixes didn't move it

- The benchmark's scorer, `freehand-content-preserving-en-v1`, ignores punctuation. A change that adds sentence
  breaks passes every gate.
- The own-voice test set is read aloud. Read speech has none of the mid-sentence thinking pauses that cause the
  errors.
- Each rule in `SpeechPauses.Join` was written from one bad transcript and checked against vectors written from
  that transcript. Word lists can't decide whether "card." ends a sentence; only the words after it can.

## Rules for the whole climb

- **The scorecard is the judge.** A change stays only when it lowers the tuning score. Hand-written vectors
  still guard behavior, but they don't justify a change.
- **Tuning and held-out.** Tune only on tuning clips. **Freeze** a candidate (commit it, record its hashes)
  before its held-out run. Each frozen candidate gets exactly one held-out run. Never read held-out transcripts
  or errors before the run that freezes the decision.
- **Data stays out of Git.** The repository is public. Audio, transcripts, piece caches and reports with text
  live under `DATA` = `C:/dev/wispr_flow_clone/artifacts/punctuation/`, in the main clone, because a worktree
  holds no ignored files. Reports committed or quoted in docs carry numbers only.
- **Licenses.** Train only on CC0 or CC BY data and on generated text. Non-commercial and test-only datasets
  (Earnings-22, SponSpeech) are for scoring on this machine only.
- **Headless.** Use `benchmark.ps1`, `verify.ps1` and the evaluator. Never set `FREEHAND_DESKTOP_TESTS`.
- **Shared caches.** In a worktree, pass the main clone's downloads to the benchmark so nothing downloads or
  builds twice:
  `-ModelSource C:/dev/wispr_flow_clone/artifacts/model-cache/qwen3-asr-1.7b`
  `-RuntimeSource C:/dev/wispr_flow_clone/artifacts/native-cache/transcribe-0.4.1-freehand-read2`
- **Python.** Data preparation and tagger training run in WSL with the environment the cleanup tagger was
  trained in: `. /mnt/c/dev/wispr_flow_clone/work/lean/tune/env.sh`. The frozen scorers run in
  `artifacts/scorer-env`, which `benchmark.ps1` owns.
- **Sam's steps** come only at the start (S1) and the end (E1, E2).

## Sam's steps at the start

- **S1.** In Freehand's Settings, turn on **Save recordings for tuning** (`SaveRecordings`). Each dictation is
  saved to `%LOCALAPPDATA%\Freehand\tuning` as a WAV file plus a line in `recordings.jsonl`. Phase 6 needs about
  a week of normal dictation.
- **S2.** Approve this plan. GigaSpeech is left out by default because access is gated behind a form; say so if
  you want it.

## Phase 0: set up

1. Work on a branch from `punctuation-hillclimb-plan`, which holds this plan. If your session didn't start in
   such a worktree, create one:
   `git -C C:/dev/wispr_flow_clone worktree add .worktrees/punctuation-climb -b punctuation-climb punctuation-hillclimb-plan`.
   Read `AGENTS.md`, `docs/development.md` and `docs/transcript-cleanup.md` there.
2. File a spec issue on `samfarls55/freehand` that links this file, with one sub-issue per phase (0 to 6). Record
   the parent and child relationships with GitHub's sub-issue feature.
3. Move the cleanup tagger's training code into the repository. Copy `gen.py`, `train_tagger.py`, `tag_eval.py`
   and `export_weights.py` from `C:/dev/wispr_flow_clone/work/lean/tagger/` to a new tracked folder
   `tools/Freehand.CleanupTagger/`. Replace hard-coded `/mnt/c/...` paths and `sed`-edited constants with
   command-line arguments. Leave training data out; add a `README.md` naming each source, its license and where
   to download it. Update `docs/transcript-cleanup.md` to point at the new folder.
4. Find the checkpoint the app ships: run the moved `export_weights.py` on each folder in
   `work/lean/tagger/models/` and compare the output's SHA-256 with `src/Freehand.Core/Resources/cleanup-tagger.bin`.

**Done when** the spec issue exists, the moved scripts run from the worktree, and one checkpoint exports a file
byte-identical to the shipped `cleanup-tagger.bin`. Record that checkpoint's path in the log.

## Phase 1: data

All clips must be 16 kHz mono PCM16 WAV (what `Program.ReadWave` accepts). Every set uses the existing test-set
manifest format, `{"clips": [{"id", "audioPath", "reference", "sha256", "category", "heldOut"}]}`, split into
`manifest.json` (tuning) and `manifest-heldout.json`, so `benchmark.ps1 -TestSet <folder>` runs it unchanged.

1. **Earnings-22** (scoring only; CC BY-SA 4.0, published as a test set). Download it from Hugging Face
   (`distil-whisper/earnings22`). Write the dataset revision, its fields and a sample row into the log.
   - Confirm the transcripts carry punctuation and capitals on 20 rows. If they don't, stop and report.
   - Build clips of 10 to 60 seconds. Each clip is consecutive chunks of one call, starting and ending at a
     reference sentence end. Slice the clip from the full call audio using the chunk timestamps, so the pauses
     between chunks stay in. If the dataset has no timestamps, use single chunks of 6 seconds or more instead
     and note it in the log.
   - Split by call, never by clip, with seed `20261208`: about 60% of calls to tuning and 40% to held-out.
     Target 300 tuning clips and 150 held-out clips. Category `earnings22`.
   - Write to `DATA/earnings22/`.
2. **VoxPopuli English** (training; CC0, plus the European Parliament's legal notice). Check 50 rows of
   `raw_text` for punctuation and capitals. If both are present, take about 20 hours of the `train` split into
   `DATA/voxpopuli/` for Phase 4. If not, drop it and note why.
3. **SponSpeech** (scoring only; podcast speech made for punctuation work, non-commercial license). Check the
   repository the paper names, `github.com/GitHubAccountAnonymous/PR`. If it is live and its terms allow local
   evaluation, build `DATA/sponspeech/` the same way as Earnings-22, with category `sponspeech`. If not, note it
   and continue without it.
4. Add a **Data** section to this file: each source, revision, license, clip counts per split, hours, and the
   SHA-256 of each manifest.

**Done when** `benchmark.ps1 -Candidate qwen3-asr-1.7b-q4 -TestSet DATA/earnings22 -AccuracyOnly` completes on the
tuning split with zero clip failures, no call appears in both splits, and the Data section is filled in.

## Data

Built December 8, 2026, under `DATA` (`C:/dev/wispr_flow_clone/artifacts/punctuation/`) by the scripts in
`tools/Freehand.Punctuation/`. Clips are 16 kHz mono PCM16 WAV.

| Set | Source and revision | License | Split | Clips | Calls or speakers | Hours | Manifest SHA-256 |
|---|---|---|---|---:|---:|---:|---|
| Earnings-22 | `distil-whisper/earnings22` `0a034f9ed86d33a3859d9025d3e621cf243773ab`, configs `chunked` (text and timestamps) and `full` (call audio) | CC BY-SA 4.0, scoring only | tuning | 298 | 75 calls | 2.948 | `ce8e5f2bf59345bb04316404dad9d1c98456f70200eb06cd2c531b11ca7a734a` |
| | | | held-out | 150 | 50 calls | 1.476 | `63afaa2d2696328b07ccddbba7a48f9a6a8899396e3425f8ece2ae7a2090b38c` |
| VoxPopuli English | `facebook/voxpopuli` `42f01879c780b4a2e90ec0b4f616c2ece526e4f1`, `en/train` shards 0 and 1 | CC0, plus the European Parliament's legal notice | training | 6,629 | 458 speakers | 20.395 | `11fb65c09f56ab517c37b8da371415bb0dbccec322eede834e62c151a984e1de` |
| SponSpeech | Not built: `storage.googleapis.com/sponspeech/sponspeech.tar.gz`, the only download the repository names, returns 403, and the repository states no terms for the data | – | – | – | – | – | – |

- **Earnings-22.** The chunked transcripts carry punctuation and capitals (checked on 20 rows, all punctuated and
  capitalized). A clip is consecutive chunks of one call, 10 to 60 seconds, starting after a chunk that ends a
  sentence and ending on `.` or `?`, sliced from the full call audio so the pauses between chunks stay in. The
  padded chunk edges are trimmed where they overlap a neighbouring chunk. A gap over 3 seconds ends a clip.
  Chunks with a tag (`<inaudible>`, `<crosstalk>`, `<laugh>`) or a trail-off (`…`) have no trustworthy
  reference, so no clip contains one. Calls were split 60/40 with seed `20261208`; no call is in both splits.
  Clips are picked round-robin across calls. `reference` is the verbatim transcript; `cleanedReference`, which
  final text is scored against, drops the fillers cleanup deletes (uh, um, uhm, er, ah, hmm, mm) and cut-off words
  ending in `-`. Calls recorded at 22.05 kHz were resampled with soxr. Two tuning clips,
  `e22-4463693-0173` and `e22-4470595-0408`, were dropped because the GPU model's native inference fails on them
  every time (issue #70), leaving 298 tuning clips with 25,576 reference words; held-out holds 12,425.
- **VoxPopuli.** `raw_text` carries punctuation and capitals (48 of 50 rows punctuated, 50 of 50 capitalized).
  Gold transcripts only, segments of 3 seconds or more, shuffled with seed `20261208`, about 20 hours.

## Phase 2: the scorecard

1. Add `tools/Freehand.Evaluation/score_punctuation.py` with metric name `freehand-punctuation-en-v1`:
   - **Tokens.** Split text on whitespace. Strip closing quotes and brackets from each token's end. Its **mark**
     is its trailing run of `. , ? ! ; :`. Its **key** is its letters and digits, NFC-normalized and lowercased.
   - **Classes.** `.` and `!` are BREAK. `?` is QUESTION, which also counts as a break. `,`, `;` and `:` are COMMA.
     Anything else is NONE.
   - **Alignment.** Align reference keys to output keys with the same edit-distance tie order as
     `score_reports.py`. Score only the gap after each matched word pair, and skip the last word of the clip.
   - **Counts per clip.**
     - `falseBreaks`: output has a break where the reference has NONE or COMMA.
     - `missedBreaks`: reference has a break where the output has NONE or COMMA.
     - `questionErrors`: both have a break, and exactly one of them is QUESTION.
     - `commaErrors`: COMMA on one side and NONE on the other.
     - `capitalErrors`: matched words whose first letters are both letters but differ in case.
   - **Punctuation error score (PES)**, lower is better:
     `PES = 100 * (2*falseBreaks + missedBreaks + questionErrors + 0.5*commaErrors + capitalErrors) / referenceWords`.
     False breaks weigh double because they are the complaint. Comma style varies by transcriber, so commas
     weigh half.
   - Also report `falseBreaksPer100`, `missedBreaksPer100`, break precision, recall and F1, comma F1, and
     `clipsWithFalseBreak`: the share of clips of 10 seconds or more with at least one false break, the
     [goal](#goal)'s target.
2. Give it a `--selftest` with fixed cases, run by `benchmark.ps1` before every run like the word scorer's.
   Include at least these, with expected counts:
   - reference `Look at the top card and it should open.`, output `Look at the top card. And it should open.`
     → `falseBreaks` 1, `capitalErrors` 1.
   - reference `Can you look through what we could fix?`, output `Can you look through? What we could fix?`
     → `falseBreaks` 1, `capitalErrors` 1.
   - reference `It works. Ship it.`, output `It works, ship it.` → `missedBreaks` 1, `capitalErrors` 1.
   - identical texts → every count 0.
3. Add a `punctuation` section to the benchmark report, for raw and final text, per clip and overall, and a
   punctuation table to the console output. It reports only; it is not a gate.
4. Extend `Freehand.Evaluation bootstrap` with `--metric punctuation`, resampling clips and comparing each clip's
   PES numerator per reference word, with the existing seed and resample defaults.
5. Freeze the scorer: record `score_punctuation.py`'s SHA-256 in the log. From here on, any change to it
   restarts Phase 3's baseline.

**Done when** the self-test passes, `verify.ps1` passes, a benchmark run prints the punctuation table, and the
scorer's hash is in the log.

## Phase 3: piece cache and text replay

The speech model is the slow part. Decode each clip once per speech setting, save what the model returned for
every piece, and replay the text stages from that **piece cache** in seconds.

1. Expose the ordered list of `(Text, IsBridge)` pieces that `DictationEngine.DecodeAsync` hands to
   `SpeechPauses.Join`, through a hook only the evaluator uses. With `--include-text`, the benchmark writes one
   JSON line per clip to `pieces.jsonl` in its run folder: clip id, pieces, raw text, final text.
2. Add `Freehand.Evaluation replay-text PIECES.jsonl --test-set FOLDER --split tuning|held-out --output FOLDER`.
   It runs `SpeechPauses.Join`, then `TranscriptFinishing.Finish` with an empty dictionary and cleanup on, then
   both scorers, and writes a report in the benchmark's format. Add
   `[assembly: InternalsVisibleTo("Freehand.Evaluation")]` to `Freehand.Core`.
3. Run the **baseline**: `benchmark.ps1 -Candidate qwen3-asr-1.7b-q4 -TestSet DATA/earnings22 -AccuracyOnly
   -IncludeText` (and the same for SponSpeech if built). Keep the run folder; its `pieces.jsonl` is the baseline
   piece cache.

**Done when** `replay-text` on the baseline cache reproduces the benchmark's final text byte for byte on every
clip, and the baseline PES, false breaks per 100 words and word accuracy are in the log.

**Checkpoint.** If baseline `falseBreaksPer100` on Earnings-22 tuning is below 0.5, the public speech doesn't
reproduce the problem. Stop, report the numbers, and wait for Phase 6's own-voice set before climbing.

## Phase 4: text-only climb

Every iteration is one change, replayed on the tuning piece cache. Add one log row per iteration. Keep the
change when PES falls by at least 1% relative and final word accuracy doesn't fall; otherwise revert it. End the
phase after five discarded changes in a row or 25 iterations.

1. **Remove rules.** Remove one at a time and measure: the `CannotEnd` period drop, the `Continues` and
   `IsFragment` drop, the comma-to-period splice rule (`Splices`), and the bridge `Stitch`. Delete each one the
   scorecard doesn't support, with its vectors.
2. **Teach the cleanup tagger punctuation.** Add a second output to the ELECTRA tagger: for each word, the mark
   that should follow it, one of NONE, COMMA, BREAK, QUESTION. Its input is the transcript as the speech model
   punctuated it, as now.
   - **Training data**, generated by a new mode of `tools/Freehand.CleanupTagger/gen.py`:
     - Fluent punctuated text (Taskmaster-2 and Disfl-QA as now, plus VoxPopuli `raw_text` if Phase 1 kept it)
       with injected errors. Inject false breaks (a period or `?`, capitalizing the next word), commas at
       pauses, and comma splices. Match where false breaks are injected (the word before and the word after) to
       the false breaks counted in the Earnings-22 tuning baseline. Leave at least 40% of examples untouched, so
       the model learns to keep correct punctuation.
     - Real pairs: VoxPopuli training audio decoded through the GPU pipeline and `Join`, aligned to `raw_text`,
       labeled with the reference mark after each matched word.
   - **Training.** First train only a new linear head (256 to 4 outputs) on the frozen shipped checkpoint, so
     deletion behavior can't change. If PES gains stall, try training the encoder too, as a separate iteration,
     with both losses. That variant passes only if the cleanup vectors, `cleanup-pipeline-vectors.json` and the
     deletion scores on `C:/dev/wispr_flow_clone/work/lean/cleanup-sets` stay where they were.
   - **Runtime.** `export_weights.py` writes the head as `punctuation_classifier` and bumps the `FHTG` format
     version. `CleanupTagger` runs the encoder once and returns both outputs. Extend
     `cleanup-tagger-vectors.json` to check the new output against PyTorch.
   - **Applying it.** The repair runs inside cleanup, on the masked text, before the rules. It changes a word's
     mark only when the predicted mark differs and its probability is at least the threshold `T`. When it
     removes a break, it lowercases the next word unless that word is `I` or starts with `I'`, has a capital after
     its first letter, or is a placeholder. When it adds a break, it capitalizes the next word. Make sure the
     rules' sentence-start capitalization doesn't undo a removal. A `!` stays a `!` when BREAK is predicted.
3. **Tune.** Sweep `T` from 0.5 to 0.95 in steps of 0.05. Then try the injection mix and the share of untouched
   examples, one change per iteration.

**Done when** the phase's stop rule fires, every kept change is committed with its log row, and `verify.ps1`
passes.

## Phase 5: speech-side climb

These settings change what the model hears, so each one needs a new decode of the tuning set and a new piece
cache, then a replay with the best text settings from Phase 4. A candidate here must also pass the normal
latency and memory gates: run `benchmark.ps1 -Candidate qwen3-asr-1.7b-q4` on the own-voice tuning set without
`-AccuracyOnly`. Use the same keep rule and log rows as Phase 4.

1. **Context from the previous segment.** For every segment after the first, pass the end of the transcript so
   far (up to 200 characters, ending on a word) as the run's `prompt`. Qwen3-ASR supports a context prompt but
   not a transcript prefix (see transcribe.cpp's `docs/prompting.md`). Bridges get no prompt. Guard against an
   echo: if the output starts with the prompt's text, decode again without it, as `EchoesVocabulary` does for the
   dictionary. Dictionary terms and the context share the system message, so check the dictionary clips
   (`names-06`, `names-16`) still come out right.
2. **Pause length.** `SpeechPauses.KeptPauseFrames` is 25 frames (0.5 s). Try 10, 15, 20 and 35.
3. **Bridges off.** If the context prompt makes bridges redundant, remove them. That also removes a decode at
   every cut.

**Done when** each lever has a log row with its PES and gate results, and the kept settings are committed.

## Phase 6: freeze, held-out, own voice

1. **Freeze.** Commit the candidate. In the log, record the commit SHA, the SHA-256 of `cleanup-tagger.bin`,
   `T`, the speech settings, and both scorers' hashes.
2. **Public held-out.** Run the benchmark once on `main` (the baseline) and once on the candidate, on each public
   held-out split. Run `Freehand.Evaluation bootstrap --metric punctuation` on each pair.
3. **Own-voice set.** Build `DATA/own-voice/` from `%LOCALAPPDATA%\Freehand\tuning`. Take every recording of
   8 seconds or more; you need at least 40. If there are fewer, report the count and wait. All clips are
   held-out (`manifest-heldout.json`) and category `own-dictation`. Draft each reference from the recording's
   final text: fix punctuation and capitals, fix a word only when you are sure it was misheard, and mark any
   doubtful word with `[?]`. Write `DATA/own-voice/review.md` listing each clip's audio file and draft
   reference, with the `[?]` marks first.
4. **E1, Sam's step.** Sam reviews `review.md`, listens where marked, and corrects the references.
5. Run the baseline and the candidate once each on the own-voice set, and bootstrap.
6. **Adopt the candidate** only when every condition holds:
   - On Earnings-22 held-out, the 95% bootstrap interval for the PES reduction excludes zero.
   - On the own-voice set, PES is lower, and the interval doesn't show a loss.
   - It stays inside the [limits](#goal).

   Then report it against the goal: met, or how far short.
7. **Write it up.** Add the results tables to this file. Update `docs/transcript-cleanup.md` for the punctuation
   repair and `GLOSSARY.md` if a new term appears. Run `verify.ps1`. Report to Sam with before and after numbers
   per set and a few public-set examples.
8. **E2, Sam's step.** Sam decides whether to open a pull request and ship. Merging to `main` publishes a release
   (see `docs/development.md`).

**Done when** the candidate is adopted or rejected by the conditions in step 6, the results are recorded here,
and Sam has the report.

## Results

Phase 6, December 8, 2026. Baseline: `8afda85`, text stages as on `main`. Candidate: `76709f7`, the i5 punctuation
head with repair at `T` = 0.90; speech settings unchanged. Phases 4 and 5 kept nothing else.

| Set | Run | PES | False breaks /100 | Missed breaks /100 | Final word accuracy | Clips of 10 s or more with a false break |
|---|---|---:|---:|---:|---:|---:|
| Earnings-22 held-out (150 clips) | baseline | 10.51 | 1.87 | 1.02 | 85.20% | 76.7% |
| | candidate | 10.37 | 1.70 | 1.11 | 85.25% | 73.3% |
| Earnings-22 tuning (298 clips, replay) | baseline | 11.98 | 2.15 | 1.18 | 86.32% | 79.5% |
| | candidate | 11.62 | 1.92 | 1.24 | 86.43% | 77.1% |
| Own-voice tuning (119 clips) | baseline | 3.97 | 0.69 | 0.39 | 95.45% | 60.0% of 10 |
| | candidate | 3.97 | 0.69 | 0.39 | 95.45% | 60.0% of 10 |
| Own-voice held-out | – | not built: `%LOCALAPPDATA%\Freehand\tuning` holds 0 recordings, 40 needed | | | | |

One held-out clip, `e22-4351517-0087`, fails in both runs with the native error of #70 and scores as empty.

**Bootstrap, Earnings-22 held-out** (paired by clip, 10,000 resamples, seed 20261030):

| Metric | Baseline errors | Candidate errors | Relative reduction | 95% interval, per 100 words | Excludes zero |
|---|---:|---:|---:|---|---|
| Punctuation (PES numerator) | 1,246.5 | 1,230.5 | 1.3% | −0.07 to +0.35 | no |
| Words | 1,789 | 1,783 | 0.3% | −0.03 to +0.13 | no |

**Adoption: rejected.** The first condition fails: the interval for the PES reduction on Earnings-22 held-out
includes zero. No own-voice result can change that, and the own-voice held-out set can't be built yet.

**Against the goal:**

- Own voice: not measured. On the own-voice tuning set the candidate changes nothing: PES, false breaks and the
  share of long clips with a false break are the same as the baseline's.
- Public sets: false breaks fall 9% on Earnings-22 held-out (1.87 to 1.70 per 100) and 11% on tuning, against a
  goal of 50%.
- Limits: all held. Missed breaks rise 0.09 per 100 (held-out) and 0.06 (tuning), under 0.25. Word accuracy rises
  on every set. Memory passes (596 MB of 700). The 10-second latency gate fails for both baseline and candidate
  (506 ms against 500, the same in the same session), the run-to-run margin
  [2026-10-29-accuracy-hillclimb.md](2026-10-29-accuracy-hillclimb.md) records.

**What the climb learned:**

- The text-only head is capped by its frozen encoder: data mix, untouched share, real pairs and `T` all moved PES
  by under 1%. Training the encoder too cut tuning PES 4.7% (i10) but moved deletion; holding deletion still
  while training the encoder is the open lever.
- 383 of the baseline's 512 raw false breaks sit at the 8-second segment cuts. The context prompt barely moved
  them and adds a native failure (#70); bridges remain essential.
- Shorter kept pauses (0.2 s) helped Earnings-22 but hurt Sam's own-voice tuning set and made a silence clip
  produce text.
- On held-out the repair lowercases an initial after a removed break ("J. P. Morgan" became "J p. Morgan"), and
  changed punctuation can keep a filler the baseline deleted ("credit card I mean, would").

## Log

Add a row per baseline, iteration, freeze and held-out run. PES and the per-100 rates are on the tuning split
unless the change column says otherwise.

| # | Date | Phase | Change | Set | PES | False breaks /100 | Missed breaks /100 | Word accuracy | Kept |
|---:|---|---|---|---|---:|---:|---:|---:|---|
| 1 | 2026-12-08 | 0 | Setup. Spec issue #62, phases #63 to #69. Scripts moved to `tools/Freehand.CleanupTagger`. Shipped checkpoint: `C:/dev/wispr_flow_clone/work/lean/tagger/models/v2` exports a byte-identical `cleanup-tagger.bin` (SHA-256 `3cf67f1a45338efc6f164b392d72d5872587fca5579ebafc9e7d392ff4c301de`) and the same parity vectors | – | – | – | – | – | – |
| 2 | 2026-12-08 | 1 | Data. Earnings-22 revision `0a034f9e…73ab`, chunked fields `file_id, segment_id, transcription, start_ts, end_ts` (57,391 chunks, 125 calls); sample row: call 4483589, segment 483, 3089.46–3091.54 s, "But happy with what we've been seeing here." Timestamps exist, so clips span consecutive chunks. VoxPopuli kept. SponSpeech dropped (download 403). See [Data](#data) | – | – | – | – | – | – |
| 3 | 2026-12-08 | 2 | Scorer frozen: `score_punctuation.py` SHA-256 `33b68fbeb001d59ed9b052953e61eec071d8786521906a266e5c2fb6ebfe4793` (self-test passes, `verify.ps1` passes) | – | – | – | – | – | – |
| 4 | 2026-12-08 | 3 | Baseline, branch `punctuation-climb` at `49469bd` (text stages as on `main`). Piece cache `DATA/runs/e22-tuning-baseline/pieces.jsonl`; `replay-text` reproduces raw and final text on 298 of 298 clips. Raw text: PES 11.82, 2.00 false and 1.11 missed per 100. Clips of 10 s or more with a false break: 79.5%. Checkpoint passes (2.15 ≥ 0.5) | Earnings-22 tuning | 11.98 | 2.15 | 1.18 | 86.32% | – |
| 5 | 2026-12-08 | 4 | i1: remove the `CannotEnd` period drop | Earnings-22 tuning | 12.202 | 2.240 | 1.180 | 86.34% | no |
| 6 | 2026-12-08 | 4 | i2: remove the `Continues`/`IsFragment` drop | Earnings-22 tuning | 11.990 | 2.157 | 1.180 | 86.32% | no |
| 7 | 2026-12-08 | 4 | i3: remove the comma-to-period splice rule (`Splices`). −0.57%, under the 1% bar; the scorecard gives the rule no support either | Earnings-22 tuning | 11.911 | 2.124 | 1.188 | 86.32% | no |
| 8 | 2026-12-08 | 4 | i4: remove the bridge `Stitch` | Earnings-22 tuning | 16.322 | 3.687 | 1.142 | 86.35% | no |
| 9 | 2026-12-08 | 4 | i5: punctuation head (256→4, frozen shipped encoder), 200k synthetic examples (60/25/15 false break/comma/splice, 40% untouched, false breaks placed by the tuning baseline's neighbouring words), 1 epoch; repair at T = 0.90 | Earnings-22 tuning | 11.623 | 1.922 | 1.237 | 86.43% | yes |
| 10 | 2026-12-08 | 4 | i6: sweep `T` on the i5 head. PES by `T` (0.50 to 0.95): 11.897, 11.689, 11.567, 11.497, 11.427, 11.513, 11.579, 11.546, 11.623, 11.738. The low point, `T` = 0.70 (shown), puts missed breaks 0.35 per 100 over the baseline, past the 0.25 limit; the best `T` inside the limit, 0.85 (11.546, 1.839 false, 1.291 missed), falls 0.66%, under the 1% bar. `T` stays 0.90 | Earnings-22 tuning | 11.427 | 1.588 | 1.534 | 86.54% | no |
| 11 | 2026-12-08 | 4 | i7: head trained with 60% untouched examples (was 40%), `T` = 0.90 | Earnings-22 tuning | 11.656 | 1.934 | 1.241 | 86.43% | no |
| 12 | 2026-12-08 | 4 | i8: head trained with an 80/10/10 injection mix (was 60/25/15), `T` = 0.90. −0.09%, and word accuracy falls 0.004 points | Earnings-22 tuning | 11.612 | 1.901 | 1.254 | 86.43% | no |
| 13 | 2026-12-08 | 4 | i9: head trained on the i5 synthetic set plus real pairs (6,627 VoxPopuli training clips decoded through the GPU pipeline and `Join`, aligned to `raw_text`, 167,528 labeled words, repeated five times), `T` = 0.90 | Earnings-22 tuning | 11.658 | 1.934 | 1.237 | 86.43% | no |
| 14 | 2026-12-08 | 4 | i10: encoder trained with the head (`tools/Freehand.CleanupTagger/train_joint.py`: punctuation loss on the i5 synthetic set, deletion held by distilling the shipped model's deletion output on those rows and 100k keep/delete training rows; head starts from i5), `T` = 0.90. PES falls 4.7%, but word accuracy falls 0.10 points and deletion moves: cleanup-set meaning errors go from 0 to 3 (test), 4 (real) and 1 (holdout-final), and correct outputs from 96.7/93.0/95.1/92.7/90.7% to 95.0/92.5/94.6/93.3/89.3% (dev/test/real/holdout-tune/holdout-final). Fails both the keep rule and the encoder variant's condition. Fifth discard in a row: Phase 4 ends with i5 (`T` = 0.90) | Earnings-22 tuning | 11.080 | 1.860 | 1.134 | 86.33% | no |
| 15 | 2026-12-08 | 5 | s1: context prompt. Each segment after the first gets the transcript so far (last 200 characters, whole words, closing punctuation left off) as Qwen3-ASR's context, with an echo guard; `Join` drops a cut's period when the next segment starts in lowercase. New decode `DATA/runs/e22-tuning-context`, replayed with i5 at `T` = 0.90 (against 11.623). One clip (`e22-4471961-0200`) now fails with the native error of #70 and comes back empty; without it, i5 scores 11.575 and the context prompt 11.552 (−0.2%) with word accuracy 86.44% → 86.35%. Gates not run: discarded on PES. Diff kept at `DATA/runs/e22-tuning-context/context-prompt.patch` | Earnings-22 tuning | 11.519 | 1.819 | 1.336 | 86.10% | no |
| 16 | 2026-12-08 | 5 | s3: bridges off. Replay of the baseline piece cache without its bridge pieces (segments decode the same either way without the context prompt), i5 at `T` = 0.90. Gates not run: discarded on PES | Earnings-22 tuning | 15.071 | 3.139 | 1.204 | 86.45% | no |
| 17 | 2026-12-08 | 5 | s2: pause length, a new decode per value (`DATA/runs/e22-tuning-pause{10,15,20,35}`), i5 at `T` = 0.90. PES at 10/15/20/35 frames: 11.449, 11.534, 11.501, 11.538; word accuracy 86.48, 86.36, 86.42, 86.39%. A second decode at 25 frames matches the baseline cache on all 298 clips (11.623), so decodes are deterministic and the differences are real. 10 frames (shown) passes the keep rule on Earnings-22, but its gate run on the own-voice tuning set fails where the baseline's passes: `silence-03` produces text. It also scores worse there (final PES 4.12 against 3.97, false breaks 0.74 against 0.69 per 100; raw 4.76 against 4.39). 10 s latency p95 + reserve is 510 ms against the baseline's 506 ms in the same session: both fail the 500 ms gate, the known run-to-run margin. Memory passes (596 MB). 20 frames falls 1.05% but loses word accuracy. Pauses stay 25 frames | Earnings-22 tuning | 11.449 | 1.864 | 1.233 | 86.48% | no |
| 18 | 2026-12-08 | 6 | Freeze. Candidate: commit `76709f7` (i5 punctuation head, repair at `T` = 0.90). `cleanup-tagger.bin` SHA-256 `015215f451e5a953139670806d5a2d43ea412fb1c80843f2ca1f18c6daf0e121`. Speech settings as on `main`: Qwen3-ASR 1.7B Q4, pauses kept at 25 frames, bridges on, no context prompt. Word scorer `score_reports.py` SHA-256 `99d9a2694f1308b0ace16282268dc5f9a73a5bffd0c853fee19f07fd982f7235`; punctuation scorer `score_punctuation.py` SHA-256 `33b68fbeb001d59ed9b052953e61eec071d8786521906a266e5c2fb6ebfe4793`. Baseline: `8afda85` (text stages as on `main`) | – | – | – | – | – | – |
| 19 | 2026-12-08 | 6 | Public held-out, baseline `8afda85` (one run). `e22-4351517-0087` fails (#70) | Earnings-22 held-out | 10.51 | 1.87 | 1.02 | 85.20% | – |
| 20 | 2026-12-08 | 6 | Public held-out, candidate `76709f7` (one run). Bootstrap PES reduction 1.3%, 95% interval −0.07 to +0.35 per 100 words: includes zero, so the candidate is rejected. Own-voice set not built: 0 recordings of the 40 needed. See [Results](#results) | Earnings-22 held-out | 10.37 | 1.70 | 1.11 | 85.25% | rejected |
| 21 | 2026-12-08 | 7 | c1: continuation decoding. Native runtime `freehand-read3` forces a transcript prefix after Qwen3-ASR's `language English<asr_text>`. Each time segments arrive, `DictationEngine.ContinueAsync` re-decodes all the audio so far (pauses shortened, 90 s windows) with the transcript so far minus its last word as the prefix; the model writes only what follows. No bridges, so no cut ever ends a sentence. Segments that queue during a pass decode together. `DecoderContext` 2048 (1024 failed on clips near 60 s). Decode `DATA/runs/e22-tuning-continue`, i5 at `T` = 0.90, against i5's 11.623: false breaks −65%, missed −33%, word accuracy +0.81 points; clips of 10 s or more with a false break 77.1% → 37.7%. A whole-clip decode, the ceiling for removing cuts, scores 6.861. Own-voice tuning gate run: PES 3.97 → 2.32, false breaks 0.69 → 0.39 per 100, missed 0.39 → 0.10, final word accuracy 95.45% → 95.73%, 2 of 10 long clips with a false break (was 6); latency p95 + reserve 519 / 832 / 1,164 ms at 10 / 30 / 60 s (main: 506 / 557 / 830), memory 624 MB; `silence` 0 of 3 produce text | Earnings-22 tuning | 7.102 | 0.681 | 0.833 | 87.24% | yes |
| 22 | 2026-12-08 | 7 | c2: break penalty. Native runtime `freehand-read5` adds a run parameter that subtracts `BreakPenalty` (model manifest) from the logit of every token made only of `.`, `?` and `!`, so the model writes a break only when it is sure. A penalized decode that loops on repeated speech ("sure, sure, sure") stops early; that segment decodes again without the penalty. Earnings-22 PES / false / missed per 100 and own-voice false per 100 with long clips with a false break, by penalty: 0: 7.185 / 0.689 / 0.874, 0.39, 2 of 10; 2: 6.997 / 0.371 / 1.258, 0.30, 1 of 10; 2.25: 7.090 / 0.359 / 1.324, 0.25, 0 of 10; 2.5: 7.191 / 0.313 / 1.415 and, run again, 7.197 / 0.330 / 1.427, 0.25, 0 of 10; 3: 7.418 / 0.289 / 1.596, 0.20, 0 of 10. Continuation passes take whatever segments have queued, so pass boundaries follow GPU timing: 50 of 298 clips decode differently between two runs at penalty 0, and missed breaks move about 0.04 per 100 run to run. 3 crosses the missed-break limit (1.43) and 2.5 sits on it; 2.25 keeps a 0.11 margin and meets the own-voice goal on the tuning set. Lowering the repair threshold on penalized text raises missed breaks (the head mostly removes breaks), and turning repair off leaves them near 1.5 at penalty 3 | Earnings-22 tuning | 7.090 | 0.359 | 1.324 | 87.08% | yes |
| 23 | 2026-12-08 | 6 | Freeze again. Candidate: commit `b40b3d8` (continuation decoding, `BreakPenalty` 2.25, native runtime `freehand-read5`, `DecoderContext` 2048; i5 punctuation head with repair at `T` = 0.90). `cleanup-tagger.bin` SHA-256 `015215f451e5a953139670806d5a2d43ea412fb1c80843f2ca1f18c6daf0e121`. Pauses kept at 25 frames, 8 s segments, no bridges, no context prompt. Scorers unchanged (`score_reports.py` `99d9a269…7235`, `score_punctuation.py` `33b68fbe…4793`). Own-voice tuning gate run: final word accuracy 95.69% (baseline 95.45%); latency p95 + reserve 450 / 577 / 1,160 ms at 10 / 30 / 60 s, all pass; memory 625 MB, pass; `silence` 0 of 3 produce text. Baseline: `8afda85`, held-out run of row 19 | Own-voice tuning | 2.00 | 0.25 | 0.15 | 95.69% | – |
| 24 | 2026-12-08 | 6 | Public held-out, candidate `17b20fd` (one run), against row 19's baseline. Bootstrap PES reduction 39.3%, 95% interval +3.32 to +4.95 per 100 words: excludes zero. Words: 9.4% fewer errors, interval −0.23 to +3.35 per 100. False breaks −85%. Missed breaks rise 0.27 per 100 (0.265 with each run's failed clip left out), past the 0.25 limit: the candidate is rejected. 47 of its 153 missed breaks come before "and" (", and" where the transcriber wrote ". And"). `e22-4466718-0377` fails (a repetition loop, #70); the baseline's failed clip `e22-4351517-0087` decodes | Earnings-22 held-out | 6.38 | 0.28 | 1.29 | 86.59% | rejected |
| 25 | 2026-12-08 | 7 | After the freeze: a decode that stops on a repetition loop or its budget keeps the text heard so far instead of failing the dictation, once a retry without the penalty loops too. `e22-4466718-0377` now returns its first sentences instead of nothing; `e22-4351517-0087` decodes in full. Not measured on held-out | – | – | – | – | – | – |
| 26 | 2026-12-08 | 7 | New bar (Sam): on Earnings-22, false breaks 0.15 or less and missed 0.80 or less per 100, break F1 0.85, PES 5.0, word accuracy 87.5%; own voice 0.10 false and missed; no lost audio; latency 400 / 1,000 ms at 10 / 60 s. A second held-out set, `manifest-heldout2.json` (200 clips, 16,632 words, from the 50 held-out calls, no chunk shared with the first), for one look at the end. Not decoded | – | – | – | – | – | – |
| 27 | 2026-12-08 | 7 | c3: one continuation pass per segment instead of one per batch of queued segments. Two decodes now match on 298 of 298 clips. Missed breaks rise (more passes, each settling words whose marks were chosen with little audio after them) | Earnings-22 tuning | 7.504 | 0.359 | 1.505 | 87.12% | yes |
| 28 | 2026-12-08 | 7 | c4: leave the last N words open for the next pass (was 1). PES / false / missed / word accuracy at N = 4, 8, 16: 7.222 / 0.355 / 1.394 / 87.39%; 7.090 / 0.351 / 1.336 / 87.23%; 7.011 / 0.351 / 1.295 / 86.95%. 8 kept; 16 loses word accuracy | Earnings-22 tuning | 7.090 | 0.351 | 1.336 | 87.23% | yes |
| 29 | 2026-12-08 | 7 | c5: break lookahead (native `freehand-read6`). Where a sentence end and the best other token are within 4 logits, decode 3 tokens after each and keep the higher total log-probability. PES / false / missed at penalty 0, 1, 2.25: 7.042 / 0.656 / 0.862; 6.882 / 0.478 / 1.035; 7.036 / 0.346 / 1.328. Against 7.090 at 2.25 without it, −0.7%, for a rewritten decode loop and a logits readback every step. Discarded; the runtime stays `freehand-read5` | Earnings-22 tuning | 7.036 | 0.346 | 1.328 | 87.27% | no |
| 30 | 2026-12-08 | 7 | c6: second opinions on the remaining breaks, offline. (a) A break before every "and", "so" and "but": false breaks 0.35 → 2.72 per 100, own voice 0.25 → 3.65; most commas there are right. (b) Qwen3-1.7B scores the clip with '.' and with ',' at every gap the speech model marked, and overrides the speech model past a threshold in either direction: the best setting moves false plus missed from 1.311 to 1.291 per 100 (scorer's own word count; −1.5%), and own voice by one error. With penalty, lookahead and a separate language model all stopping near the same total, the remaining Earnings-22 disagreements look like transcriber style rather than errors a model can learn without training on Earnings-22. Discarded | Earnings-22 tuning | – | – | – | – | no |
| 31 | 2026-12-08 | 7 | c7: continue past a decode loop. When the retry without the penalty loops too, decode again with the text heard so far as the prefix, up to three times. `e22-4466718-0377` decodes to the end (word accuracy on it and `e22-4351517-0087` 58% → 76%) | debug clips | – | – | – | – | yes |
| 32 | 2026-12-09 | 7 | Latency baseline for the new bar, own-voice gate at recording speed: p95 plus the 65 ms reserve 448 / 721 / 1,313 ms at 10 / 30 / 60 s. A pass spends about 8 ms per word it writes; a 22-word pass on 5 s of audio is 250 ms of decoding and 28 ms of encoding, and short clips decode everything at release | own voice | 1.85 | 0.25 | 0.10 | 95.73% | – |
| 33 | 2026-12-09 | 7 | d1: drafts (native `freehand-read7`). The worker keeps its last transcript and passes what it wrote past the new prefix as a `draft`; native forces it after the prefix in the prefill batch and keeps each token while it is the greedy choice. An 8-word draft saves about 85 ms a pass; the text is unchanged | own voice, latency clips | – | – | – | 97.73% | yes |
| 34 | 2026-12-09 | 7 | d2: drafting passes. Pieces of at most 2 s; a pass settles text once 6 s have come since the last, and at release; between, while no audio waits, a pass decodes and drops its text so the worker has a fresh draft. Earnings-22, which queues every piece, at settle 6 s: PES / false / missed / word accuracy 7.141 / 0.355 / 1.365 / 87.10%; one pass over each whole clip instead, 7.14 / 0.36 / 1.35 / 86.99%. The settle schedule no longer affects latency, and fewer settles don't help | Earnings-22 tuning | 7.141 | 0.355 | 1.365 | 87.10% | yes |
| 35 | 2026-12-09 | 7 | d3: what drafting passes exposed. The speech-presence check ran over all the audio each pass (about 2 ms a second of audio), now skipped once a prefix exists; the GPU warm-up ran between passes and at release, now only after a second without a decode; native takes the draft argmax on the GPU (`freehand-read8`) and stops a run between decoder steps on request (`freehand-read9`), and the engine aborts a drafting pass when more audio arrives or the recording ends. Also fixed: a window held up to 90 s, but a worker rejects more than 60 s, so a dictation with over a minute of speech failed; the window is now 60 s. Own-voice gate: 354 / 416 / 656 ms, memory 632 MB. Word accuracy is 3 words lower over 2,109; 17 clips changed both ways, short ones too, because the draft rides in the prefill batch and the GPU rounds that batch differently | own voice | 1.95 | 0.25 | 0.10 | 95.59% | yes |
| 36 | 2026-12-09 | 7 | Cleanup's mark repair removes some real breaks on Earnings-22 ("usage. As mentioned" becomes "usage as mentioned"). Its threshold at 0.9 / 0.95 / 0.98 / off: PES 7.141 / 7.055 / 7.053 / 6.937, false 0.355 / 0.367 / 0.379 / 0.388, missed 1.365 / 1.332 / 1.332 / 1.324, word accuracy 87.10% / 87.07% / 87.00% / 86.87%. It removes 0.09 false breaks per 100 on own voice. Kept at 0.9 | Earnings-22 tuning | 7.141 | 0.355 | 1.365 | 87.10% | no |
| 37 | 2026-12-09 | 7 | The one look at held-out 2 (200 clips, 16,248 scored words), baseline `c55d3d9` on read5 then the candidate `5db2e93` on read9. Baseline final: PES 7.15, false 0.50, missed 1.34, break F1 0.728, word accuracy 86.34%, a false break in 30.0% of clips. Candidate final: PES 7.11, false 0.46, missed 1.39, break F1 0.729, word accuracy 86.64%, 27.5% of clips. No clip lost audio in either. The candidate holds; the Earnings-22 bar (0.15 / 0.80 / 0.85 / 5.0 / 87.5%) stays out of reach without training on speech like it | held-out 2 | 7.11 | 0.46 | 1.39 | 86.64% | yes |
| 38 | 2026-12-09 | 7 | e0: the speech model rebuilt from Qwen's own weights (`Qwen/Qwen3-ASR-1.7B`, converted with transcribe.cpp's `convert-qwen3_asr.py`, `transcribe-quantize` Q4_K_M) scores as the shipped GGUF does (7.141 / 0.355 / 1.365 / 87.10%), so a fine-tuned model can ship the same way. Earnings-22 tuning at settle 6 s | Earnings-22 tuning | 7.10 | 0.36 | 1.32 | 86.99% | – |
| 39 | 2026-12-09 | 7 | e1: LoRA on the speech model's decoder (rank 16, attention and MLP, encoder frozen, 1 epoch, lr 1e-4) over 2,786 AMI clips (CC BY 4.0: `edinburghcstr/ami` headset audio with the punctuated AMI manual annotations 1.6.2, one speaker, 4-25 s from sentence start to sentence end, fillers and cut-off words dropped; 8.3 h) and 2,786 VoxPopuli clips. False breaks fall to 0.08 because the model writes far fewer breaks; missed 3.01, break F1 0.33; insertions double from repetition loops and spelling shifts to British ("centre"); 136 clips worse, 84 better. Discarded. Scripts and adapter in `DATA/runs/e1-asr-lora` | Earnings-22 tuning | 9.93 | 0.08 | 3.01 | 83.57% | no |
