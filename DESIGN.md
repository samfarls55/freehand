---
name: Freehand
description: Native Windows dictation interface in the logo-aligned retheme of the Compact structure.
colors:
  chassis: "#12110F"
  panel: "#1C1A17"
  cap: "#27241F"
  seam: "#2F2B26"
  ink: "#EEE8DC"
  muted: "#A39B8E"
  record: "#F0645A"
  accent: "#E3DCCB"
  accent-ink: "#12110F"
  attention: "#E4B66C"
  wash: "#191714"
typography:
  empty:
    fontFamily: "Spectral, serif"
    fontSize: "26px"
    fontStyle: "italic"
  transcript:
    fontFamily: "Spectral, serif"
    fontSize: "18px"
    lineHeight: "30px"
  day:
    fontFamily: "Spectral, serif"
    fontSize: "17px"
    fontStyle: "italic"
  body:
    fontFamily: "Segoe UI Variable, Segoe UI, sans-serif"
    fontSize: "15px"
  control:
    fontFamily: "Segoe UI Variable, Segoe UI, sans-serif"
    fontSize: "14px"
  label:
    fontFamily: "Segoe UI Variable, Segoe UI, sans-serif"
    fontSize: "13px"
  timer:
    fontFamily: "Cascadia Mono, Consolas, monospace"
    fontSize: "13px"
  time:
    fontFamily: "Cascadia Mono, Consolas, monospace"
    fontSize: "12px"
rounded:
  chip: "2px"
  field: "10px"
  row: "12px"
  panel: "14px"
  control: "19px"
  status: "22px"
spacing:
  hair: "2px"
  tight: "4px"
  snug: "8px"
  base: "12px"
  roomy: "16px"
  wide: "24px"
  panel: "32px"
  gutter: "44px"
components:
  button-primary:
    backgroundColor: "{colors.accent}"
    textColor: "{colors.accent-ink}"
    typography: "{typography.control}"
    rounded: "{rounded.control}"
    padding: "8px 12px"
    height: "38px"
  button-secondary:
    backgroundColor: "{colors.panel}"
    textColor: "{colors.ink}"
    typography: "{typography.control}"
    rounded: "{rounded.control}"
    padding: "8px 12px"
    height: "38px"
  button-quiet:
    backgroundColor: "transparent"
    textColor: "{colors.muted}"
    typography: "{typography.control}"
    rounded: "{rounded.control}"
    padding: "8px 12px"
  button-quiet-hover:
    backgroundColor: "{colors.cap}"
  button-disabled:
    backgroundColor: "{colors.cap}"
    textColor: "{colors.muted}"
    rounded: "{rounded.control}"
  segment-selected:
    backgroundColor: "{colors.accent}"
    textColor: "{colors.accent-ink}"
    rounded: "{rounded.control}"
  search:
    backgroundColor: "{colors.panel}"
    textColor: "{colors.ink}"
    typography: "{typography.body}"
    rounded: "{rounded.field}"
    height: "38px"
  navigation-tab:
    backgroundColor: "transparent"
    textColor: "{colors.muted}"
    typography: "{typography.control}"
  navigation-tab-selected:
    textColor: "{colors.ink}"
  tab-swash:
    backgroundColor: "{colors.accent}"
    width: "46px"
  keycap:
    backgroundColor: "{colors.panel}"
    textColor: "{colors.ink}"
    typography: "{typography.label}"
    rounded: "8px"
    padding: "0 8px"
    height: "26px"
  toggle-on:
    backgroundColor: "{colors.accent}"
    textColor: "{colors.chassis}"
    rounded: "12px"
    width: "44px"
    height: "24px"
  toggle-off:
    backgroundColor: "{colors.seam}"
    textColor: "{colors.muted}"
    rounded: "12px"
    width: "44px"
    height: "24px"
  record-pill:
    backgroundColor: "{colors.panel}"
    textColor: "{colors.ink}"
    typography: "{typography.control}"
    rounded: "24px"
    height: "48px"
  record-pill-live:
    backgroundColor: "{colors.record} at 12%"
    textColor: "{colors.record}"
  day-heading:
    textColor: "{colors.muted}"
    typography: "{typography.day}"
  transcript-row:
    textColor: "{colors.ink}"
    typography: "{typography.transcript}"
    rounded: "{rounded.row}"
    padding: "14px 12px"
  transcript-row-hover:
    backgroundColor: "{colors.wash}"
  settings-group:
    backgroundColor: "{colors.panel}"
    rounded: "{rounded.panel}"
    padding: "4px 20px"
  model-progress:
    backgroundColor: "{colors.seam}"
    textColor: "{colors.accent}"
    rounded: "{rounded.chip}"
    height: "{spacing.tight}"
  feedback:
    backgroundColor: "{colors.panel}"
    rounded: "{rounded.panel}"
    padding: "16px"
  recording-indicator:
    backgroundColor: "{colors.chassis}"
    textColor: "{colors.ink}"
    rounded: "{rounded.status}"
    width: "208px"
    height: "44px"
---

# Design system: Freehand

## Overview

**Creative North Star: "From the same hand as the mark"**

Freehand's native Avalonia interface looks like it came from the same hand as
its logo: a soft cream cursive f on warm black. The window is the logo's black,
raised surfaces are a half-step warmer, and one cream accent carries every
selection, primary action, toggle, and focus. Controls are soft pills. The f
mark sits at the left of the header, and a filled swash cut from the f's
crossbar draws itself under the selected tab. Windows keeps its title bar and
window controls, and the application requests the dark Fluent theme.

Words the user said or wrote are set in Spectral, a reading serif; everything
the application says is set in the Windows UI face. History reads like a
journal: days are italic headings, times sit in a monospace gutter, and row
actions appear only when a row is hovered or focused.

The layout carries the meaning, so the copy stays short. There are no page
titles, counts, entry-type labels, or helper lines. Search opens each tab, with
that tab's actions beside it, and transcript text takes the remaining space.
Red still means recording and amber still means attention.

History. Sam selected the Compact structure on October 22, 2026. The approved
[decision image](.impeccable/mocks/decision/compact.png) and
[browser prototype](src/Freehand.App/Prototypes/Compact/index.html) record that
approval; the prototype remains a throwaway interaction study. On November 19,
2026, Sam approved a retheme of that structure toward the logo ("Retheme + cut
copy", "Cream from the logo"), which replaced the graphite and sage palette,
the waveform and wordmark, and the page headings. On December 5, 2026, Sam asked
for a much stronger interface; that pass kept the palette and structure and
added the Spectral reading face, day-grouped history, hover-revealed actions,
the outlined Record dock, keycaps, and motion. Code classes keep the Compact
name (`CompactTheme`, `compact-*` captures). The cassette and field-recorder
appearance remains the confirmed anti-reference.

This file describes the implemented native system. Apply these values through
[DesignTokens.cs](src/Freehand.App/Design/DesignTokens.cs) and
[CompactTheme.cs](src/Freehand.App/Design/CompactTheme.cs). Code owns rendering;
keep this specification and [.impeccable/design.json](.impeccable/design.json) in
sync with it.

| Area | Source under `src/Freehand.App` |
| --- | --- |
| Tokens and controls | `Design/DesignTokens.cs`, `Design/CompactTheme.cs`, `Views/Panels.cs` |
| Main window | `Views/MainWindow.cs` owns navigation, recording controls, and engine feedback |
| History | `Views/TranscriptionsView.cs` uses the persistent store, search, Copy, deletion, and bounded pages |
| Dictionary | `Views/DictionaryView.cs` uses the dictionary file and an owner-modal editor |
| Settings | `Views/SettingsView.cs` shares persisted controls between the main tab and `Views/SettingsWindow.cs` |
| Tray dictation | `Views/StatusIndicator.cs`, `Controls/Lamp.cs`, and `Controls/DictationActivity.cs` show nonactivating activity and attention |

The native app adapts the prototype: its inline editor is an owner-modal window,
and its sample history loader is Older and Newer over real store pages. It does
not add the prototype's simulated Undo, receiving field, or demo outcome controls.

**Key Characteristics:**
- Warm black ground with warm cream ink; no cool grays.
- One cream accent, used for selection, primary actions, toggles, focus, and the swash.
- Spectral for the user's words, Segoe UI Variable for the interface.
- Pill buttons, 10-DIP fields, 12-DIP rows, 14-DIP groups.
- The f mark is the only brand element; there is no wordmark.
- No page titles or filler copy; search is the first row.

## Colors

The palette is the logo's: warm black, a slightly raised warm panel, and cream.

| Token | Use |
| --- | --- |
| chassis | Main window, dialogs, floating dictation indicator, and toggle knobs when on |
| wash | Hovered history and dictionary rows, one half-step above chassis |
| panel | Search and text fields, ordinary buttons, the Record pill, keycaps, settings groups, and feedback |
| cap | Ordinary and quiet button hover, pressed, and disabled fills; field hover |
| seam | One-DIP header and row dividers, field borders, the keycap outline, the indicator outline, and the toggle track when off |
| ink | Main text, the selected tab, transcripts, and recording-level bars |
| muted | Timestamps, inactive tabs, quiet actions, placeholders, group headings, the toggle knob when off, a keycap's Left or Right, and the unlit lamp |
| accent | Primary pills, selected segments, toggle fills, focus borders, carets, text selection, the tab swash, and processing dots |
| accent-ink | Text on cream fills and selected text |
| record | Active recording lamp, the main-window recording label, and the live Record outline and 12% tint |
| attention | Recovery, capture failure, empty speech, delivery failure, model problems, validation, and the feedback lamp |

**The One Cream Rule.** Cream is the only accent. Anything chosen, primary, or
focused is cream; everything else is warm black, warm panel, ink, or muted.

**The Status Pair Rule.** Red and amber appear only as state, always paired with
text and, where one exists, an action. Attention feedback in the main window has
a one-DIP amber border and amber message; ordinary transcript availability has
no border.

## Typography

Two faces divide the voice. Spectral, bundled under `Assets/Fonts` with its OFL
license, sets what the user said or wrote: transcripts at 18 DIPs on a 30-DIP
line, dictionary entries, the latest transcript in recovery feedback, and the
dictionary editor's fields. Its italic sets day headings and settings group
headings at 17 DIPs and empty states at 26 DIPs. A correction's heard phrase is
italic and muted.

The Windows UI family sets every control, label, and status. The selected tab is
semibold. Field labels use the 13-DIP label size in muted. Cascadia Mono sets the
12-DIP history times and the 13-DIP recording timer. There is no display or
title level.

The frontmatter uses `px` strings for portability. In this native specification,
they serialize Avalonia device-independent pixels, or DIPs. Windows display
scaling determines the physical pixels.

**The No Filler Rule.** Use sentence case and keep text that names a control,
reports a state, or explains a recovery action. Cut page titles, counts,
entry-type labels, taglines, and helper lines that repeat what the layout shows.

## Layout

The main window defaults to 880 by 700 DIPs with a 720 by 520 minimum. The header
places the 30-DIP f mark at left, inset 40 DIPs, and History, Dictionary, and
Settings tabs at the center with 4 DIPs between them. A one-DIP seam closes the
header. The native title bar sits above it.

Content has 44-DIP side gutters; scroll viewers span the full window so the
scrollbar sits at the window edge, outside the gutter. Each list tab opens with
its search row: 24 DIPs above, 12 below, the field filling the width and the
tab's actions docked right with 8 DIPs between them. History puts its overflow menu there; Dictionary puts
Add entry and an overflow menu holding Open dictionary.txt. History groups rows
under day headings (Today, Yesterday, a weekday within the week, then the date),
each a Spectral italic label followed by a seam to the right edge. A history row
puts its time in a 76-DIP monospace column and its text beside it; actions sit
at the right. Older and Newer sit
right-aligned under the list and appear only when another page exists. Settings
scroll as one column of groups, 24 DIPs apart, with 24 DIPs above and below.

The footer centers the Record pill and shows the push-to-talk key as keycaps at
the right. The tray Settings window reuses SettingsView in a 640 by 700 window,
with a 540-DIP minimum width. The dictionary editor is a 500-DIP-wide owner-modal
window whose height follows its content. The quit dialog is 440 DIPs wide with
its actions right-aligned. There are no responsive breakpoints.

## Elevation & Depth

The application is flat. Depth is tonal steps (chassis, wash, panel) and one-DIP
seams. It adds no custom shadow to rows, groups, feedback, the Record pill, or the
floating indicator. A lit lamp carries a flat 20% halo of its color. Native Fluent templates and Windows own their standard focus,
menu, and window behavior.

## Shapes

Buttons are pills (radius half the 38-DIP control height). Fields and the keycap
use 10 DIPs, keycaps 8 DIPs with a two-DIP bottom edge, list rows 12 DIPs, settings
groups and feedback 14 DIPs, and the Record pill and floating indicator are full
capsules. History and dictionary rows have no dividers; their 12-DIP hover wash
extends 12 DIPs into the gutter so the text stays on the gutter line. Recording-level bars use the 2-DIP chip radius.

The f mark is a shipping raster, `Assets/brand-mark.png`, derived from
`Assets/app-icon.png` and drawn at 30 DIPs with high-quality interpolation. The
tab swash is authored vector geometry taken from the f's crossbar: a filled cream
stroke 46 DIPs wide that tapers at the left and ends in a rounded terminal at the
right. Search, overflow, and the recording-level bars are also vector geometry.
Arrow keycaps use bold [Phosphor](https://phosphoricons.com) arrows (MIT,
`Assets/Icons/Phosphor-LICENSE.txt`) and the Windows key uses the four-pane Windows
logo, both drawn as vector paths on one shared scale. Never set key symbols as Unicode
text.

**The Crossbar Rule.** The swash marks the selected tab and nothing else. It is
filled, not stroked, and never becomes a generic underline.

## Components

Buttons have a 38-DIP minimum height and pill corners. Primary buttons are cream
with warm black text and stay cream when hovered or pressed. Ordinary buttons use
the panel fill and quiet buttons are transparent with muted text; both use the cap
fill when hovered or pressed. Disabled buttons use the cap fill, muted text, 45%
opacity, and native disabled semantics. Do not leave an invalid Save entry or
unavailable Record action looking active. In the quit dialog, Keep running is
primary and Discard and quit is quiet.

TextBox controls have panel fills, seam borders, muted placeholders, a cap fill
and muted border on hover, and cream focus borders and carets. Selected text is
cream with warm black text. Toggles are a filled 44 by 24 track with an 18-DIP knob
inset 3 DIPs: a cream track with a warm black knob when on, a seam track with a muted
knob when off. The off knob turns ink on hover. The knob slides over 200 ms while the
track and knob colors crossfade over 140 ms. Fluent controls provide input, toggle, combo
box, numeric input, expander, menu, and keyboard behavior. Keep icon buttons and
unlabeled toggles named for accessibility.

History rows show the time, selectable transcript text, a quiet Copy, and an
overflow menu. Copy and overflow stay hidden until the row is hovered or holds
keyboard focus, and fade in over 140 ms. Copy briefly becomes Copied. Deletion
uses the existing store directly. An empty history shows the f mark at 64 DIPs
and "Hold [keycaps] and speak" in Spectral italic, so the first screen teaches
the shortcut.

Dictionary rows show the entry in Spectral at transcript size. A correction shows
the heard phrase in muted italic, a muted arrow, and the written phrase in ink; a
saved term shows only the written phrase. Disabled entries drop to 50% opacity.
Each row keeps its enable toggle visible at the far right; Edit and the overflow
menu reveal on hover or focus. The modal editor's Term and Correction choice
is a segmented pair whose selected segment is cream; switching keeps the current
fields. Save stays disabled until the required fields contain text. Warnings use
amber.

Settings groups are panel cards with a muted Spectral italic heading above. Rows
place the label at left and the control at right, separated by one-DIP seams. Model status sits right-aligned
on the model's name row, muted when healthy and amber when attention is needed,
and the model's folder, repair and log actions collapse into a Manage expander.
On a PC with a discrete GPU, a GPU model row sits under the name row. Absent, it
names the GPU model beside a cream Download button with the size. Downloading, it
reads "Downloading" and the model's name, a plain Cancel replaces the button, and a
four-DIP cream progress bar on a seam track runs beneath. A failed download names
the model and "download failed" in amber beside a cream Retry. When the installed
GPU model doesn't load, the row names it in amber with no action. The CPU model's
idle release row shows only while the CPU model is served.

Shortcuts are drawn as keycaps, one per key, wherever they appear: the
push-to-talk field, the footer, and the empty history line. They follow the Windows
convention (Ctrl+Alt+Del, as Microsoft's style guide, VS Code, and PowerToys write it):
keys are named in text and a muted plus joins the caps of a combination. The plus
trails its key, so a wrapped line ends on it. Each cap is twice the label size tall and
shows "Left" or "Right" in muted for sided modifiers, then the key's name in ink. Only
the Windows key (its four-pane logo, before the name) and the arrows (the arrow alone)
draw a symbol; Mac modifier symbols are not used.

The push-to-talk field is a transparent button holding the saved keycaps, warming
on hover. Selecting it outlines it in cream while it listens, records
simultaneous keys, and saves after every key is released.
Cancel appears beneath the field during capture, so Escape and Tab can be bound.
Long combinations wrap within 250 DIPs in the field. The footer shows one keycap per key, clips
long combinations at its column edge, and exposes the full shortcut on hover. Capture pauses dictation and
cancels when the view or window closes or hides.

The Record pill is a 48-DIP outlined capsule holding the lamp, the label, sixteen
live level bars, and the monospace timer. Its outline is seam at rest and muted on
hover. While recording, the outline turns red, the fill takes a 12% red tint, the
lamp lights red, and the label turns red. Older level bars fade toward the left
so the trace reads as speech moving through time.

Recovery and attention feedback leads with an amber lamp beside its message.

The floating dictation indicator remains nonactivating and outside the taskbar.
It is a chassis capsule with a seam outline, 208 by 44 DIPs during activity, and
widens to 288 DIPs for attention. Recording has a red lamp and seven ink bars
driven by microphone levels. Processing has a cream lamp and three cream dots
advanced every 180 milliseconds; this timer runs only while the indicator is
visible and processing. Attention uses an amber lamp. Idle attention notices last
three seconds; retained-recording recovery stays available in Freehand. Keep
monitor-aware, scaling-aware placement above the work area edge.

The main window presents Retry and Discard for retained audio, Retry for capture
failure, and a primary Copy when a transcript is available for recovery. It also
exposes the latest transcript when history is disabled. Keep these actions
connected to the existing engine.

## Motion

Motion marks a change of place, never decoration. Selecting a tab draws its
swash left to right over 320 ms with a cubic ease-out, like the pen stroke it
came from, while the previous swash fades. A newly shown section settles in over
220 ms, rising 6 DIPs from transparent. Row hover washes and action reveals take
140 ms. A row at rest holds the wash at zero alpha, so the hover only fades in and never
passes through a lighter color. Status timers keep their existing cadence.

## Do's and Don'ts

- Do keep routine dictation in the tray and preserve the receiving app's focus.
- Do use native tokens and Fluent controls when adding or changing a view.
- Do set the user's words in Spectral and the interface in Segoe UI Variable.
- Do use cream for every selected, primary, or focused state, and nothing else.
- Do pair red recording and amber attention with explicit text.
- Do preserve real history, dictionary, settings, and recovery behavior.
- Don't add page titles, counts, type labels, taglines, or helper lines.
- Don't add a wordmark or a second brand mark beside the f.
- Don't reintroduce graphite, sage, or other cool neutrals.
- Don't add recorder textures, bevels, decorative labels, or browser demo controls.
- Don't treat a headless capture as hardware validation, installation, or publication.
