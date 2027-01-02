---
when: Setting up sidechain compression or ducking in Live: kick against bass, vocal over pads, ducked reverb, or choosing the trigger source.
---
# Setting up a sidechain

Pilot can choose the source itself on devices that show an audio input through the control interface. Compressor does. If another device has no such field when read, use Compressor, or tell the user which menu to set.

Steps in one plan:
1. Put Compressor on the track that should step back: insert_device, last in the chain or right before the limiter.
2. set_device_routing with field input_routing_type and the name of the trigger track. Live may write the name with its number in front, such as "1-Kick"; the plain track name is enough when it is unique.
3. set_device_routing with field input_routing_channel for the tap: Pre FX for the raw hit, Post FX after the trigger's devices, Post Mixer after its fader. Pre FX keeps the duck steady when the user rides the kick.
4. set_device_parameter with values: turn the sidechain switch on, then ratio, attack, release, threshold. Routing without the switch does nothing. Read the exact names with get_device_parameters or describe_device.

The trigger must make sound: a MIDI track without an instrument is missing from the list, so load its sound before the routing step.

The order matters: source before tap, because the list of taps depends on the source. get_device_routing shows the current choice and every option. It works on normal tracks, not on returns or the master.

Starting values, chosen without hearing:
- Kick against bass: ratio 4:1, attack 0.5-3 ms, release 60-120 ms, 3-6 dB of reduction. At 120 BPM a sixteenth is 125 ms; release should end before the next bass note.
- Audible pumping: ratio up to 10:1, release close to an eighth note.
- Pad under vocal: ratio 2:1, attack 10-20 ms, release 150-250 ms, 1-3 dB.
- Sidechain EQ: for a full drum loop as trigger, low-pass the detector near 120 Hz so that only the kick drives it.

Threshold depends on the level of the trigger, which Pilot cannot hear. Say it is a start and read the gain reduction while it plays.

Full drum loop, no separate kick: duplicate the track or add a short MIDI kick, set its output to Sends Only through set_track_settings, and use that as the trigger.

Before any of this: check whether kick and bass really overlap. Shortening a bass note is often cleaner than a compressor.

Check: bypass it. If only the level changed and not the clarity, the sidechain is not solving the problem.
