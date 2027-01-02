---
when: Building or editing racks in Live: parallel chains, Drum Rack pads, choke groups, layered instruments, macros or settings of devices inside a rack.
---
# Racks, chains and pads

Read before you touch: get_rack_info lists the chains, the devices in each chain and the filled pads. Every address inside a rack comes from it. It works on normal tracks.

Addresses: device_index is the rack in the track. chain_index is the chain and chain_device_index the device in that chain. Give all three to get_device_parameters and set_device_parameter.

A parallel chain:
1. insert_device "Audio Effect Rack" on the track.
2. insert_rack_chain twice, named Dry and Wet. Whether a new empty rack already holds a chain depends on the version, so for exact numbers finish this stage first, read the rack, and fill it in the next stage.
3. insert_device with rack_index and chain_index puts a device into that chain. Leave the dry chain empty or give it a Utility only.
4. Blend with a Utility at the end of the wet chain, starting 10-12 dB down.

Need this only once? A send to a return, or the Dry/Wet knob of the device, does the same job with one step.

Drum Rack:
- Pads are MIDI notes: 36 is C1, the usual kick; 38 snare, 42 closed hat, 46 open hat.
- set_drum_pad mutes, solos or renames a filled pad. An empty pad is refused.
- insert_rack_chain takes in_note, out_note and choke_group. Closed and open hat share a choke group, so one cuts the other.
- Each pad is a chain, so its level and effects can be set on their own. Fix one loud hat there instead of compressing the kit.
- A ready kit from search_browser with load_browser_item is nearly always faster than building one.

Variations: rack_variation stores, recalls or randomizes the macros. Recall and randomize move many values at once and Pilot cannot take them back. Store the present state first.

Macros can be turned like any parameter, usually "Macro 1" and so on or by their given names. Pilot cannot map a parameter to a macro. Say so and describe the mapping in one sentence.

Undo: a rack that the plan built goes away as a whole. A chain or device added to the user's own rack stays, so say that before doing it.

Check: with the wet chain muted, is the dry sound exactly what it was before?
