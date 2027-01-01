---
when: LUFS targets, streaming loudness, true peak, dither, codecs or delivery formats.
---
# Loudness and delivery

There is no required loudness for music on streaming services. They turn tracks up or down to their own playback level, so the target is a playback fact and not a mastering order. Services change their numbers. Do not quote one as certain unless a source in the library or the user gives it, and say that it may have changed.

What stays true:
- Integrated loudness is measured over the whole song. Short-term is 3 seconds, momentary is 400 ms.
- Turning a loud master down does not bring its transients back. A master that is only loud loses that advantage after normalisation.
- A master a little louder than the playback level is common and fine if it still moves. Let the genre and the song decide.
- Lossy encoding adds peaks. A ceiling of -1 dBTP protects most masters, and -2 dBTP is safer for very loud ones.
- Broadcast in Europe is different: EBU R 128 sets a real target, -23 LUFS with a maximum of -1 dBTP.
- An album keeps its song-to-song balance. Do not set every song to the same number.

Dither once, at the very end, only when reducing to 16-bit. Do not dither a file that will be processed again.

Deliver 24-bit WAV at the session rate unless the distributor asks for something else. Do not upsample.

If only part of the file was measured, say so. Never present a section value as the song's integrated loudness.
