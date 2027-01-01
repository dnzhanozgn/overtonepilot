---
when: Red meters, clipping, export level, fader ranges, latency, CPU load, dither or sample-rate questions in Live.
---
# How Live treats audio

Known facts, so you can answer without guessing:

- Tracks run in floating point. A red track meter does not mean damage by itself; the signal can be turned down later with nothing lost. Damage happens at the audio interface, in an integer export, and in devices that react to level.
- Panning is constant power: centre is 0 dB, hard left or right gains up to 3 dB. After wide panning, peaks can rise with no fader moved.
- Bypassed devices leave the sound untouched, yet a device with lookahead still holds its delay so that timing stays aligned.
- Splitting a clip costs nothing. Consolidating writes a new file. Freezing renders 32-bit files.
- Complex and Complex Pro always change the sound, even at the original tempo. The other warp modes are clean when a clip runs at its own tempo with no groove and no transposition.
- Applying a groove makes a warped audio clip play non-neutrally, which matters for full mixes, not for hats.
- Dither once, on the final reduction to 16-bit. Render at 32-bit if more processing follows.

Export checklist: right start and end, tail included, no solo left on, master chain as intended, sample rate equal to the project, normalise off.

Latency: Live compensates device delay automatically. Playing live still feels the delay of the slowest path, so remove heavy lookahead and linear-phase plugins while recording and add them later.

CPU: freeze before you give up quality. Oversampled saturators, convolution reverb and Complex Pro are the usual cost.

Fader numbers in Live's interface are not dB: 0.85 is unity. To change by a known amount of dB, set a Utility's gain, which is in dB, and keep the fader for the user's balance.
