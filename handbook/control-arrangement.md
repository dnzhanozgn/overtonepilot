---
when: Moving, copying, muting or cutting Arrangement clips, building sections from the user's clips, or placing Session clips on the timeline.
---
# Working on the Arrangement timeline

Time is in beats from zero. In 4/4, bar N starts at (N-1)*4, so bar 17 is beat 64. In other meters use the beats per bar of that section.

Read first: the project data lists the clips. read_clips gives one track with gain, transpose, warp, loop and mute, and the notes of a clip when asked. Use the clip's real start and end, not the grid you expect.

Copying with the bridge connected:
- copy_arrangement_clip with count and every lays down a row in one call. An 8-beat loop for 16 bars is count 8, every 8.
- Leave overwrite off unless replacing that range is the point.
- move_arrangement_clip stays on its own track.
- A clip with a loop longer than the gap spills over the next section. Check its length against the border.

Taking a layer out: set_arrangement_clip with muted. The clip stays, turns grey and comes back with one click. Delete only clips that Pilot placed or the user named.

Session clips: duplicate_to_arrangement writes over whatever lies in the target range, like tape. Check that the range is empty. Automation drawn in the Session clip goes along and becomes track automation, and taking the clip back later may leave that line behind.

A new MIDI part straight on the timeline: create_arrangement_clip needs free space and Live 12. write_arrangement_notes adds to a clip or, with replace, rewrites it.

Building a form from what exists:
1. Find the fullest section. That is the chorus or drop.
2. Everything before it is that section with layers removed. Mute per section, not per bar.
3. Change one thing every 8 bars: a layer enters, leaves or changes register.
4. Leave a hole of one beat to one bar before the biggest entry. Shorten or mute, do not add.
5. End with fewer layers than the peak.
6. Put create_locator at each border, with a name on Live 12.

Session playback can hide the timeline: when a track plays a Session clip, its Arrangement clips stay silent until transport back_to_arranger. If the user says nothing changed, look at that first.

Check: do the borders of all tracks meet at the same beats, and is any clip left hanging into the next section?
