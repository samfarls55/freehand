# Freehand

<!-- impeccable:product-schema 1 -->

## Platform

Windows desktop, built with C#/.NET 10 and Avalonia.

Impeccable's platform schema does not include Windows desktop. This is a native
desktop application. Do not apply web, iOS, or Android platform assumptions to it.

## Users

Design for Sam as a daily user first. Other Windows users are a later audience.
Sam values simple processes, clear controls, and fewer steps between speaking and
getting text into the application he is using.

## Product purpose

Hold a global push-to-talk key, speak, and release to insert the transcript at the
caret in another application. Freehand handles recording, local transcription,
dictionary corrections, and delivery.

## Operating context

Freehand stays in the Windows tray during normal use. Its main window is for
transcript history, dictionary entries, and settings. The recording indicator is
part of everyday use and must provide feedback without taking focus from the
application receiving the text.

The default push-to-talk key is Right Ctrl. Closing the main window keeps Freehand
running. Explicit Quit shuts it down.

## Capabilities and constraints

- Local English speech recognition uses Parakeet TDT 110M through sherpa-onnx on the CPU.
  The installer includes the speech model and runtime. Dictation works offline. Freehand
  needs no GPU.
- On a discrete GPU, Settings offers Qwen3-ASR 1.7B, a more accurate GPU model, as one
  download into the data profile. It is too large for the installer, which ships only its
  Vulkan runtime. The download verifies every file's size and SHA-256 hash and installs the
  model's license and notice files. The CPU model serves dictation until then, and again if
  the GPU model fails to load.
- Transcripts appear after the user releases the key. The current product does not
  provide a live text stream while the user speaks.
- History supports search, copying, deletion, and bounded pages.
- The dictionary supports terms and explicit correction pairs. A term biases
  recognition and is written as saved however it is heard: split, hyphenated,
  cased differently, or plural. Preserve the shared correction contract.
- Settings include the hotkey, automatic text insertion, history, Windows login
  startup, and the idle timeout for releasing the speech model.
- Preserve recordings that can be retried and transcripts that could not be
  inserted. Recovery must provide clear Retry, Discard, or Copy actions.
- Keep capture, keyboard hooks, and SendInput delivery in the Windows platform
  project. A visual redesign does not change the speech or delivery architecture.
- Keep the existing stack and pinned dependencies. Production interface styling
  remains centralized in the design tokens.

## Brand commitments

The product is named Freehand. Sam requested a refined replacement for the current
recorder appearance on October 22, 2026. The cassette and field-recorder styling is
an anti-reference for this exploration. That request supersedes earlier directions
to retain that appearance.

Cut taglines, helper text, and redundant secondary labels. Make the layout explain
the controls. Keep necessary field labels, status feedback, and recovery actions.

Sam selected Compact on October 22, 2026 after the image concepts and browser
prototype. The native implementation now uses its dark graphite window, centered
text tabs, single transcript column, and inline actions. Windows retains its title
bar and native controls. On November 19, 2026, Sam asked for the interface to match
the logo and drop filler text. The Compact structure remains, rethemed in the logo's
black and cream. DESIGN.md records the implemented visual system.

## Evidence on hand

- README.md describes the shipped workflow and current capabilities.
- docs/windows-implementation.md describes dictation, recovery, delivery, and
  installation as built.
- docs/development.md describes development, verification, local installation,
  and publication as separate operations.
- src/Freehand.App/Views contains the main window, history, dictionary, settings,
  dictionary editor, and recording indicator.
- src/Freehand.App/Design/DesignTokens.cs and CompactTheme.cs centralize the native
  Compact palette, typography, geometry, and Fluent control styling. SettingsView
  is shared by the main Settings tab and tray settings window.
- .impeccable/mocks/decision/compact.png and the browser prototype record Sam's
  approved direction. DESIGN.md records how the native app adapts the prototype.
- Sam confirmed the primary audience and tray-first workflow in this conversation.

## Product principles

- Keep routine dictation in the background and preserve the user's focus.
- Make recording, processing, and failures distinguishable at a glance.
- Make history, dictionary changes, and settings easy to find when needed.
- Preserve recoverable work and provide a concrete action when something fails.
- Prefer a simpler solution that improves use, maintenance, and agent navigation.

## Implementation status

The native app implements the Compact structure in the logo-aligned retheme that
DESIGN.md records. Merging application changes to `main` publishes a release that
installed copies can discover, as docs/development.md describes. The hands-on
check with a physical microphone, hotkey, and foreground delivery on the GPU model
is open in #34.
