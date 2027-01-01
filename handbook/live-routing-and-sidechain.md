---
when: Sidechain routing, ghost triggers, return tracks, resampling, parallel chains, racks or group signal flow in Live.
---
# Routing in Live

Sidechain source points: Pre FX takes the raw signal, Post FX after the track's devices, Post Mixer after fader and mute. Use Pre or Post FX when a fader ride must not change the ducking.

Ghost trigger: a track with a short, steady kick whose output is set to Sends Only. Nobody hears it, every sidechain follows it, and the pumping continues in a break without the real kick.

Returns:
- Time effects 100 percent wet.
- Send is post-fader by default, so the space follows the fader. Pre-fader keeps the tail while the dry part fades, which is how you push something into the distance.
- EQ before the reverb for what goes in, after it for what comes out.
- Sends from return to return are off at first to avoid feedback.
- A reverb on a return ducked by the source track keeps clarity.

Parallel without returns: an Audio Effect Rack with a dry chain and a wet chain. Latency is compensated between chains. Put a Utility in each chain for the blend and for polarity.

Groups sum their children. Group devices hit the sum, so moving one child fader changes how hard the group compressor works. Balance first, glue after.

Macros: one macro may move several parameters, with its own range for each. Good rack design gives the user four meaningful controls rather than sixteen.

Mid/side: EQ Eight in M/S mode, or a rack with two Utility devices, one set to mid and one to side.

Resampling as commitment: print a sound once it is right, then edit it as audio. It frees CPU and ends endless tweaking. Keep the original track, turned off.

What Pilot can and cannot verify: it can see devices, parameters and many routings. If a routing choice cannot be read back, say exactly which field to choose in which device.
