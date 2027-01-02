---
when: Drawing, replacing or clearing automation in Live: filter sweeps, risers, volume rides, send throws or evolving device settings.
---
# Writing automation in Live

What is possible: write_automation draws one device parameter inside one Session clip. It cannot draw on an Arrangement clip or lane, on the channel fader, pan or sends, or on a device inside a rack chain. Say this plainly when asked for one of those and offer the route below.

Routes around the limits:
- Volume ride: add Utility and automate its Gain. The fader stays free for balance.
- Pan or width: Utility Balance or Stereo Width.
- Send throw: put the delay or reverb on the track itself and automate Dry/Wet, or keep the throw on its own track that plays one hit.
- Arrangement: draw it in the Session clip, then place that clip with duplicate_to_arrangement. Live turns its automation into track automation. Tell the user to look at the lane once, because Pilot does not read it back.

Steps:
1. get_device_parameters for the exact name, native minimum and maximum. Points use native values, not Hz or dB.
2. read_automation to see whether an envelope already exists. Writing replaces the whole envelope of that parameter, and the old one cannot be brought back. Leave it alone unless the user wants it changed.
3. Put every point of a parameter in one call. Two calls for the same parameter in one clip are refused.
4. Times are beats from the start of the clip and stay inside it. Start at 0.01 rather than 0 unless this Live allows zero.

Shapes: mode points holds each value until the next point, which suits gates, mutes and switches. Mode ramp joins the points in small steps; step_length 0.0625 is smooth enough for most sweeps, and a longer clip needs a larger step. Add a middle point to bend a ramp: for a slow start, keep the halfway value near a quarter of the range. Parameters with fixed choices need whole numbers.

Good starting values: a filter opens over 8 bars with most of the movement in the last two. A wash rises from 0 to about a third, then drops to 0 on the downbeat. A ride moves 1-2 dB, rarely more.

A looping clip repeats its envelope. For a rise over 8 bars the clip must be 8 bars long.

If a knob refuses to move or jumps back, it is automated. Change the envelope, not the knob.

Check: does the last point leave the sound where the next section needs it?
