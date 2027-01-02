---
when: Editing notes in Live: fixing timing, velocity or pitch, doubling or cutting clips, humanizing, transposing, or writing requested MIDI.
---
# Editing MIDI in Live

Two places, two sets of tools. Session clips: write_clip_notation, edit_notes, clip_operation, transform_clip. Arrangement clips: write_arrangement_notes and create_arrangement_clip, with the bridge. Read the notes first, with read_clips or read_clip_notation.

Smallest edit wins:
- One wrong note: edit_notes with remove (pitch and start) and add. The rest stays untouched.
- Timing: clip_operation quantize with amount 0.5-0.7 keeps the feel; 1.0 is a machine. Use the triplet grid for swung parts.
- Octave or key: transform_clip transpose, in semitones. Never transpose a drum clip, since that changes the sounds.
- Velocity: rewrite only the affected notes. Hats want a pattern such as 90, 55, 75, 50, and kicks stay within 5.
- Humanize: timing 0.01-0.02 beats, velocity 5-10. Not on kick or sub.
- Longer phrase: duplicate_loop, then change the last bar.

transform_clip can write to dest_clip_index, an empty slot on the same track. That keeps the original for comparison.

Notation for write_clip_notation: bar|beat, then pitches, then d for length in beats, v for velocity, p for chance. For example "1|1 C3 E3 G3 d2 v80" and "1|2.5 chat d0.25 v60". Drum names kick, snare, clap, chat, ohat work. C3 is 60. Without replace false it overwrites the whole clip.

Times inside a clip start at zero wherever the clip sits on the timeline. An 8-bar clip in 4/4 ends at beat 32; a note past the end is never heard.

Before writing anything new: does the user want a new part? If not, edit and arrange only. If yes, read the key, the chords and the free register first, and open midi-writing.

A MIDI clip is silent without an instrument. On a new track, load the sound before the notes, and check that the notes lie in its range. In a Drum Rack only the filled pads sound.

Note lengths matter as much as timing: short bass notes make room for the kick, and overlapping notes trigger glide in mono sounds.

Check: does the last note end inside the loop, and does bar one still feel like the start?
