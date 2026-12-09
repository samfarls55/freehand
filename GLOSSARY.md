# Freehand

Freehand turns speech held behind a push-to-talk key into text typed at the caret on Windows.

## Language

**Transcript finishing**:
Turning what the speech model heard into the text Freehand delivers: dictionary corrections, number formatting, and optional cleanup.
_Avoid_: Post-processing, cleanup pipeline

**Protected range**:
Text that came from a dictionary entry, which number formatting and cleanup leave exactly as written.
_Avoid_: Literal span, replacement range

**Placeholder**:
The word that stands in for a protected range while cleanup runs, so cleanup can't change or delete it.
_Avoid_: Mask, token

**Punctuation repair**:
The cleanup step that changes a word's following mark (none, comma, sentence break, question mark) where the cleanup model is confident the speech model got it wrong.
_Avoid_: Punctuation fix, re-punctuation

**Continuation decoding**:
Decoding all the audio so far each time a segment completes, with the transcript so far (minus its last eight words, whose marks were chosen with little audio after them) forced as the start of the model's answer, so the model writes only what follows.
_Avoid_: Re-decoding, prefix decoding

**False break**:
A sentence break (period, `?` or `!`) where the speaker didn't end a sentence, usually at a pause or a segment cut.
_Avoid_: Spurious period
