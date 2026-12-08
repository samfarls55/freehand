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
