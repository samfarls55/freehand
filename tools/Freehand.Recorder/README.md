# Personal test-set recorder

Records Sam reading the prompts in `prompts.json`, so Freehand's accuracy can be
scored on his own voice and microphone. Audio comes from the Windows default
communications microphone through `WasapiAudioCapture`, the same 16 kHz mono
float32 path the dictation engine receives. Takes are saved unchanged: no gain,
normalization, noise removal or trimming.

```powershell
pwsh -File scripts/record-test-set.ps1
```

`-Folder PATH` saves somewhere other than `%LOCALAPPDATA%\Freehand\test-set`.
`-Dotnet PATH` selects the SDK, as in the other scripts.

Space starts and stops a take. After a take, K keeps it, R redoes it, S skips the
prompt and Q quits. The recorder warns when a take clipped, is near silent, or is
shorter than the prompt could be said. Reopening resumes at the first unrecorded
prompt. Prompts appear in a fixed shuffled order so each sitting mixes categories.

## Output

The folder holds `clips/<id>.wav` (16 kHz mono float32) and two evaluator
manifests: `manifest.json` for tuning and `manifest-heldout.json` for held-out
prompts. Never tune on the held-out manifest. Each clip has the evaluator's `id`,
`audioPath`, `reference` and `sha256`, plus `category`, `heldOut`, and for
scripted disfluencies `cleanedReference`. The evaluator ignores the extra fields.

`reference` is the written form of exactly what was said, so it scores raw ASR.
For disfluency prompts it keeps the fillers and false starts; `cleanedReference`
is the text cleanup should produce.

The folder is private. Keep it out of the repository.

```powershell
pwsh -File scripts/evaluate-dictation.ps1 `
  -App "$env:LOCALAPPDATA/Programs/Freehand/Freehand.App.exe" `
  -Manifest "$env:LOCALAPPDATA/Freehand/test-set/manifest.json" `
  -Output work/accuracy-evaluation/personal.json -IncludeText
```

## Prompts

Each prompt has an `id`, a `category`, the `text` to read, optional `cleaned`
text, and `heldOut`. Every fourth prompt in each category is held out. Category
names say how to read a prompt: `say-quietly`, `say-fast`, and `silence` (record
a few seconds without speaking; the reference is empty). The `ten-seconds`,
`thirty-seconds` and `sixty-seconds` passages cover the latency targets and run
past the engine's 15-second segment cuts.

Changing a prompt's text does not change takes already recorded: each manifest
keeps the reference it was recorded with. Give a changed prompt a new id to
record it again.
