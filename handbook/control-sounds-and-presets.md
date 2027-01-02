---
when: Finding and loading sounds in Live: instruments, presets, kits, samples or plug-ins from the user's own library.
---
# Finding and loading sounds

Start from the role, not the device. Say what the part has to do: register, length, attack, width. Then search for that.

Searching:
- search_browser matches display names, not descriptions. "Warm pad for the verse" finds nothing; "pad", "warm" or "juno" do. Run two or three short words at once.
- category narrows it: instruments, sounds, drums, audio_effects, plugins, user_library, packs, samples.
- If the answer says partial, the search was not complete. Use a narrower category before saying a sound is missing.
- browse_library walks the folders when the name is unknown.
- Only names that came back exist. Do not promise a pack that the user may not own.

Loading:
- load_browser_item with the returned item. Instrument, kit or sample goes to a MIDI track, an effect to any track.
- One instrument per MIDI track. Loading a second one replaces or stacks depending on the item, so for a new sound use a new track and leave the user's alone.
- A plug-in loads with its default sound. Pilot can pick one of its listed programs through set_plugin_state when get_plugin_info shows any. Many plug-ins keep presets in their own window; then name the kind of preset to look for.
- Built-in devices need no search: insert_device with the name.

Choosing a built-in instrument: Drift for warm, simple analog parts. Wavetable for moving modern pads and basses. Operator for clean sub, bells and FM. Analog for classic leads. Simpler for anything from a sample. Electric for electric piano, Tension for strings, Collision for mallets. Meld, in Live 12 Suite, for textures. Several of these belong to Suite only.

After loading: get_device_parameters, then shape three things in one call: filter, amp envelope, level. Presets are loud, wide and wet to impress alone. Turn down the built-in reverb and narrow the bass.

Fit test before keeping it: does it leave the register of the vocal or lead free, does its tail end before the next chord, is its low end needed at all?

Previewing with preview_browser makes sound from Live. Use it only when the user wants to hear choices.

Check: if the part works with a plain sound, the preset is decoration. If it does not, change the notes before you try preset number five.
