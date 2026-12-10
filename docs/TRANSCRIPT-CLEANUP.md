# Transcript cleanup

Cleanup is the last step of transcript finishing (`src/Freehand.Core/TranscriptFinishing.cs`),
which runs dictionary correction, number formatting and then cleanup, in the app process,
before the single text insertion. Cleanup tidies the transcript in two passes:

1. `src/Freehand.Core/CleanupTagger.cs` runs a small ELECTRA model (14M parameters,
   27 MB fp16, embedded in Freehand.Core) that marks the words cleanup can delete. A
   deletion is kept only when the words around it show it is safe: a filler, a stutter
   that repeats the next words, a restart, or a correction whose repair replaces every
   content word it removes. Anything else stays.

   The same pass also predicts the mark that should follow each word: none, a comma, a
   sentence break or a question mark. Where that differs from the transcript's mark with a
   probability of at least 0.9, the punctuation repair changes the mark before any word is
   deleted. Removing a break lowercases the next word unless it is "I", a contraction of
   "I", a name with an inner capital or a placeholder; adding one capitalizes it. The last
   word's mark is left alone, and a `!` stays a `!` where a break is predicted.
2. The fixed rules in `src/Freehand.Core/DictationCleanup.cs` catch what the model missed
   and tidy punctuation.

There is no worker, download or network call. The model loads in the background at startup
(about 80 ms, about 120 MB) and takes about 40 ms for a ten-second transcript and 135 ms for
a sixty-second one.

## What it removes

- Fillers: um, uh, er, ah, hmm, and soft fillers such as "you know", "I mean" and "like"
  where they carry no meaning. A unit after a number ("5 mm"), an all-caps acronym ("the ER")
  and "like" before a quantity ("for like 30 minutes") stay.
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

## Changing the rules or the model

`tests/Freehand.Core.Tests/dictation-cleanup-vectors.json` specifies the rules' expected
output for each input. Change the vectors first, then the rules, and run the Core tests.

The model is trained and exported by the scripts in
[`tools/Freehand.CleanupTagger`](../tools/Freehand.CleanupTagger/README.md).
`train_punct_head.py` trains the punctuation output on the deletion model's frozen encoder,
and `export_weights.py --punctuation` adds it to the file. `export_weights.py` writes
`src/Freehand.Core/Resources/cleanup-tagger.bin` and
`tests/Freehand.Core.Tests/cleanup-tagger-vectors.json`, which checks the C# tokenizer and
forward pass against PyTorch. `cleanup-pipeline-vectors.json` holds the reference output of
model plus rules on the synthetic cleanup sets; regenerate it with `tag_eval.py` after
changing either. `TranscriptFinishingTests` covers how correction, number formatting and
cleanup combine.
