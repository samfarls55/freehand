# Working on Freehand for Windows

This project contains the Windows implementation of Freehand. Speech recognition uses
Parakeet through sherpa-onnx on the CPU, or Qwen3-ASR through transcribe.cpp on a discrete
Vulkan GPU. The solution, source, and tests are at the project root.
Read [README.md](README.md) for build commands and
[docs/PARAKEET-WINDOWS.md](docs/PARAKEET-WINDOWS.md) for model setup.

For development, local installation updates, or public releases, read and follow
[docs/DEVELOPMENT.md](docs/DEVELOPMENT.md). Report source changes, installed updates,
and GitHub publication separately.

## Agent skills

### Issue tracker

Issues and specs live in this repo's GitHub Issues. See `docs/agents/issue-tracker.md`.

### Triage labels

The five default labels: `needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context: `GLOSSARY.md` and `docs/adr/` at the repo root. See `docs/agents/domain.md`.

## Preserve the behavior contract

`shared/dictionary-test-vectors.json` specifies dictionary correction behavior.
Change the vectors first when changing correction semantics, then update the implementation
and run the dictionary tests. Preserve NFC normalization, culture-invariant matching,
literal replacements, whole-word boundaries, and longest-trigger-first ordering.

## Keep the platform boundary

Keep capture, keyboard hooks, and text injection in `Freehand.Platform.Windows`.
Keep orchestration, retries, and device recovery behind interfaces in the other projects.
The platform project targets `net10.0-windows`; the other projects target `net10.0`.

`Freehand.App` loads the platform assembly by reflection. Preserve its MSBuild copy and
publish targets, the assembly resolver, and the explicit NAudio package reference in the
app. A startup self-test must exercise the published executable after packaging changes.

## Preserve the Windows configuration

- Right Ctrl is the default push-to-talk key. Observe the key without swallowing it.
- Audio reaching the transcriber is owned, 16 kHz mono float32 data.
- Insert text at the caret with one clipboard paste: the paste shortcut is sent through
  `SendInput`, the transcript stays out of Clipboard History and cloud sync, and the
  previous clipboard is restored. Fall back to paced `SendInput` typing when the clipboard
  can't be preserved. Per-character typing corrupted text in Notepad on Sam's machine.
  UI Automation is not a substitute.
- Keep native model loading and inference off the keyboard hook thread.
- Dispatch background transcript updates onto Avalonia's UI thread.
- The CPU model, Parakeet TDT 110M, uses CPU inference, four threads, 80 features,
  `nemo_transducer` and 15-second segments. `packaging/model-manifest.json` pins it. It ships
  in the installer and is served on every PC without the GPU model.
- The GPU model, Qwen3-ASR 1.7B Q4_K_M, uses the pinned transcribe.cpp Vulkan runtime on a
  discrete GPU, four threads, decoder context 2048, 2-second pieces, break penalty 2.25 and the
  Silero speech detector. It decodes by continuation: each pass hears up to 60 seconds of audio
  and continues the transcript so far, settling text every 6 seconds and at release.
  `packaging/accuracy-model-manifest.json` pins it. It is served when it is installed
  in the data profile's `models/qwen3-asr-1.7b` and loads; it loads before the key is armed and
  stays loaded. A failed load falls back to the CPU model for that session. No setting chooses.
- Preserve the versions in `Directory.Packages.props` unless updating dependencies is
  part of the requested work. sherpa-onnx provides its own ONNX Runtime.

## Keep the Compact design

Use the tokens in `src/Freehand.App/Design/DesignTokens.cs` for interface styling.
Follow [DESIGN.md](DESIGN.md) for the logo-aligned interface: the logo's black ground, the f mark,
text tabs, readable transcript rows, and cream actions. Red indicates recording;
amber indicates attention. Keep dictation in the tray and preserve native Windows controls.

## Verify the affected behavior

Use `dotnet build Freehand.sln -c Release --no-incremental -warnaserror` for compiler and
analyzer validation. Run the existing tests after behavior changes. For speech, cleanup,
formatting, and performance changes, run the headless benchmark `pwsh -File ./scripts/benchmark.ps1`
and report its accuracy, latency, and memory gates. It replays the own-voice test set and opens no window. Use the published
executable's `--selftest` for packaging checks and `--performance-check OUTPUT` for speech
performance. These checks and `verify.ps1` are headless; verify with them. Never open a
development preview (`dev.ps1`, `dev-accuracy.ps1`) or run the desktop delivery benchmark on
Sam's machine unless Sam asks. They, the app's other windowed modes, and the tests that take over
the desktop refuse to start without `FREEHAND_DESKTOP_TESTS=1`. Never set it on Sam's machine;
CI runs them. Hardware claims require an actual microphone,
physical hotkey, and delivery into a foreground text field.

## Migration baseline

The Windows source was moved into this folder on October 8, 2026. Its existing local
fixes were retained. The source origin and upstream commit are recorded in
[docs/ORIGIN.md](docs/ORIGIN.md). Earlier development history is retained locally
outside the public repository history.

The shared dictionary vectors were copied so the original checkout keeps its contract.
This project now maintains its own copy. Migration hashes and the original local changes
are saved under `work/`.
