# Transcript cleanup

Freehand tidies each transcript with fixed rules in `src/Freehand.Core/DictationCleanup.cs`.
It runs in the app process after dictionary correction and number formatting, before the
single text insertion. There is no model, worker, download or network call.

## What it removes

- Fillers: um, uh, er, ah, hmm, and soft fillers such as "you know", "I mean" and "like"
  where they carry no meaning.
- Stutters and repeated words: "the the report", "I, I think". Deliberate repeats such as
  "very, very" or "no, no, no" stay.
- False starts: "I was, I went to the store" keeps "I went to the store".
- Spoken self-corrections: "Friday, sorry, Monday" keeps "Monday".

It also rejoins file names and domains the recognizer split ("agents. md"), tidies commas
and capitalizes sentence starts.

Cleanup only deletes words. The one exception is expanding "wanna" and "gonna" to
"want to" and "going to". It never adds a word you did not say.

## Dictionary replacements are protected

Cleanup never sees dictionary replacements. Each one is swapped for a placeholder before
cleanup and restored byte for byte afterwards, so a replacement that looks like a filler or
a stutter is kept exactly. If a placeholder does not survive, Freehand delivers the
uncleaned transcript instead.

## The setting

**Clean up dictated text** in Settings turns cleanup on or off. It is on by default. The
setting applies from the next recording.

When cleanup changes the text, **Copy original** in the main window and in history returns
the transcript from before cleanup. History saves both versions only when history is on.

## Changing the rules

`tests/Freehand.Core.Tests/dictation-cleanup-vectors.json` specifies the expected output for
each input. Change the vectors first, then the rules, and run the Core tests.
