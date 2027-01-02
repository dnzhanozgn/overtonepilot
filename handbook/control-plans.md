---
when: Building a plan with many Live steps, mixing several tools, index bookkeeping after adding tracks or devices, or continuing after a partial or failed plan.
---
# Building a plan that runs to the end

Order of work. Read once, then write in this order: new tracks and returns, devices and sounds, device settings, clips and notes, placement in the Arrangement, mixer and sends, automation, locators. Each step then finds what it needs already there.

Indexes. All of them start at zero and describe the set as it stands at that step, not at the start.
- create_track with index -1 appends, so nothing before it moves. Prefer that. An index in the middle shifts every later track by one.
- duplicate_track puts the copy right after the source and shifts the rest.
- A return added with create_track gets the next number: with A and B in the set, the new one is index 2 and its send key is "2".
- A device without a position lands at the end of the chain. Count what is there and what the plan added.
- Delete from the highest index down.

Which tool:
- Mixer, name, colour, routing: set_track_settings, all fields of a track in one call.
- Built-in device by name: insert_device. Presets, kits, samples, plug-ins: search_browser, then load_browser_item.
- All settings of a device: one set_device_parameter with values.
- Clip already in the Arrangement: copy_arrangement_clip, move_arrangement_clip, set_arrangement_clip. Session clip: duplicate_to_arrangement.

What can be undone: settings, routing, a device's place in its own chain, and whatever the plan itself added, as long as the user has not touched it since. What cannot: deleting, replacing a sample, recalling a variation, moving a device to another track, overwriting old automation. Put such a step in only when the job needs it and name it in the reply.

Size. Eighty actions is the limit. Split big jobs at a musical border, such as sounds first and arrangement next, and put the rest in next.

When a plan stops halfway: read the real state first. Steps marked verified are done, so never repeat them. A step with an unknown result may have happened: look before doing it again. A value that changed in the meantime belongs to the user, so plan from the new value. A refused step fails again in the same form; change the approach.

Check before sending: does every index point at the right thing at that moment, is each name one that was read, and would the set still play if only half of it ran?
