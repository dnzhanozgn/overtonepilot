---
when: Changing audio clips in Live: clip gain, transpose, warp mode, tempo fit, loop points, slicing into Simpler or importing a file.
---
# Audio clips in Live

Session clip: set_clip_settings. Arrangement clip: set_arrangement_clip, with the bridge. Both take gain, pitch_coarse, pitch_fine, warping, warp_mode, looping and loop points. Read with read_clips first; the values show what the user already did.

Gain is a raw number from 0 to 1, not decibels. Read the present value and move in small steps. Use it to even out clips before the compressor, and leave the fader for the mix. Exact decibels: Utility on the track.

Warp modes by number:
- 0 Beats: drums and percussion.
- 1 Tones: single voices and bass lines.
- 2 Texture: pads and noise.
- 3 Re-Pitch: speed and pitch move together like vinyl.
- 4 Complex: full loops.
- 6 Complex Pro: full mixes and vocals, heavy on CPU.
Changing tempo by more than about 10 percent is audible in every mode. Drums survive best in Beats.

Warping off means the file ignores the tempo. That is right for one-shots and for a vocal recorded at this tempo.

Transpose: pitch_coarse in semitones, pitch_fine in cents. Within two semitones most sounds stay natural. With Re-Pitch or with warping off, the length changes too, so check the clip's end afterwards.

Warp markers: edit_warp_markers, only when the user complains about timing. Read the markers, move as few as possible, and keep the first one fixed. One marker per drifting phrase is better than one per beat.

Loop points are in beats from the start of the clip when it is warped. Set loop_end after loop_start, and keep the length at whole bars for anything that repeats.

Importing: create_clip with audio_path places a file on an audio track in an empty Session slot. It needs Live 12.0.5 and a path that was given by the user or by a tool, never a guessed one. Then duplicate_to_arrangement.

Playing a sample from notes: load it on a MIDI track, where it opens in Simpler. set_simpler_playback_mode: 0 Classic for pitched playing, 1 One-Shot for hits, 2 Slicing for loops. Slices start at C1 and go up by key. replace_simpler_sample keeps the device but the old sample is gone.

Pilot cannot draw fades, consolidate, reverse, freeze or separate stems. Name the command in Live and where it is.

Check: loop it against the kick for four bars. Flams mean warp, and a click at the border means a loop point away from silence.
