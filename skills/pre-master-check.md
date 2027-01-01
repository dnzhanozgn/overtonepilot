---
when: The user asks if the mix is ready for mastering, or about headroom, dynamics or export settings.
---
# Before mastering

This is a read-only job. It needs an audio file. Without a bounce, ask for one and do not guess.

What to measure and how to read it:
- True peak: under about -1 dBTP, comfortable is -3 to -6. The amount is not magic: an unclipped 32-bit float file can simply be turned down. Clipping that is already printed cannot.
- Integrated loudness of the whole file only. Never average section values and call it integrated.
- Crest factor and loudness range: is there still movement for the mastering stage to shape? A limiter on the mix bus that takes more than 1-2 dB should come off for the export, but keep a version with it as a reference for the feel.
- Bands: compare with a reference the user likes in the same style, not with a universal curve.
- Correlation and mono: look for long negative stretches, check the low end first.

What to listen for, and ask the user: is the lead always audible at low volume? Does the low end stay even from note to note? Do the esses jump out? Do the quiet parts have clicks or noise?

Fix in the mix, not in mastering: a buried vocal, a kick and bass fight, one harsh synth. Mastering changes everything at once.

Export: 24-bit or 32-bit float WAV, the project's sample rate, no normalisation, no dither unless you go to 16-bit, leave the tail and a moment of silence at the start.

Give a verdict: ready, ready with one fix, or not yet. Then the reason with the number and its range.
