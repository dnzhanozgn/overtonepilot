---
when: Choosing or setting Live's own devices: Limiter, Roar, Saturator, Drum Buss, Auto Filter, Utility, Echo, Hybrid Reverb, EQ Eight or Auto Shift.
---
# What Live's devices really do

Always read the device in the set, since versions differ. These points save mistakes.

- Limiter (12.1 and later): ceiling modes Standard, Soft Clip and True Peak. Lookahead 1.5, 3 or 6 ms: shorter is louder and distorts bass sooner. Maximize swaps the ceiling for a threshold, so one control makes it louder. Link decides how far both sides move together. Live 11 has none of these modes and works on sample peaks.
- Saturator: Analog Clip and Digital Clip clip, Soft Sine is gentle, Sinoid Fold is an effect, Bass Shaper in Live 12 suits low end. The output clip stage holds the output level. Hi-Quality in the context menu lowers aliasing. Match the output by hand.
- Roar (Live 12 Suite): up to three stages, in routings such as serial, parallel, multiband, mid-side and feedback. Multiband lets you dirty the mids and leave the sub clean. Feedback is an instrument, so keep its amount low.
- Drum Buss: Transients works above 100 Hz; positive adds sustain, negative tightens, both add attack. Boom is a tuned resonance, so set its note. Its compressor is fixed.
- Auto Filter: redesigned in 12.2 with more filter types and a sidechain with its own filter.
- Utility: Bass Mono from 50 to 500 Hz with an audition button, gain from silence to +35 dB, separate polarity per side.
- EQ Eight: Stereo, L/R or M/S. Oversampling smooths high bands. Adaptive Q narrows as gain grows. Cut filters come in 12 and 48 dB per octave.
- Gate: Return sets the gap between opening and closing and cures chatter. Floor at -10 to -20 dB sounds more natural than silence.
- Echo: has ducking built in, so a delay can step back under its source with no routing.
- Hybrid Reverb: convolution and algorithm in series, in parallel, or either alone, with an EQ. Convolution costs CPU.
- Auto Shift (Live 12.1 and later): live pitch correction with scale, formant and a latency read-out.
- Compressor and Glue: sidechain can listen Pre FX, Post FX or Post Mixer.

Edition matters: several of these are missing in Intro and Lite.
