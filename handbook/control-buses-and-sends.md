---
when: Creating return tracks, sends, drum or vocal buses, routing tracks into each other, or the user asks to group tracks.
---
# Returns, sends and buses in Live

A shared space on a return:
1. create_track with kind return and a plain name such as "Room". Live adds the letter itself.
2. insert_device with track_type return and the new index. Time effects run 100 percent wet.
3. An EQ behind it: cut below 200-300 Hz, soften above 6-8 kHz.
4. set_track_settings on each source with sends: {"2": 0.4}. The key is the return number from zero and the value is the raw send from 0 to 1, where the top is full level. Start between 0.25 and 0.5.

All of this fits into one plan: returns first, then their devices, then the sends. Undo takes the sends, the devices and the return away again, as long as nobody has used it since.

Before adding one, look at what exists. Most templates already carry a reverb and a delay. Two spaces are enough for most songs: a short one for glue and a long one for depth.

A bus without a group: Pilot cannot create a group track or fold tracks into one. It can build the same signal path:
1. create_track kind audio, named "Drum Bus".
2. set_track_settings on that track with monitoring 0, which is In (1 is Auto, 2 is Off), so that it passes signal without being armed.
3. On every source, output_routing_type with the name of the bus.
4. Bus devices on the new track.
Say that this is a routed bus, and that the user can still select the tracks and press Ctrl+G for a real group. If a group already exists, put the devices on the group track itself.

Watch for:
- Sources that go to a bus no longer reach the master directly. A bus with monitoring Off is silent. This is the first thing to check when drums vanish.
- Sends of the sources still go to the returns; the bus fader does not pull those down.
- Never route a track into itself or in a circle.
- Solo on a source may also need the bus to be heard.

A MIDI track can only go to an audio bus once it has an instrument.

Routing names have to be ones that Live offers. get_track_info with include_routing lists them. The plain track name is enough when it is unique.

Gain: several tracks add up. Start the bus at 0 dB and take level from the sources. 1-2 dB of glue on a drum bus is normal.

Check: mute the bus. Everything that belongs to it should go silent, and nothing else.
