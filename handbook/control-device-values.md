---
when: Setting device parameters exactly in Live: units, raw values, EQ Eight bands, hidden defaults, switches, or values that refuse to change.
---
# Setting device values exactly

Read, then write. get_device_parameters gives names, raw ranges and the displayed value. On a big synth use query, such as "filter" or "env", to keep it short. For a device that the plan will add, describe_device gives the usual names.

Two ways to write a value:
- Text with the unit, such as "250 Hz", "-3 dB", "90 ms", "4:1" or "25L". Live finds the matching position. Best for anything with a curve.
- A raw number inside the range. Many knobs run from 0 to 1 and are not linear: half is not half the frequency. Use raw only for switches, choices, or a value read from the device.
Choices take their exact label.

Put all settings of a device into one call with values. It is faster, and the sound never passes through a half-set state.

Order inside one device: switch on, choose type or mode, then set the amounts. A type change can rename or reset what follows.

EQ Eight:
- Names carry the band and the curve: "1 Filter On A", "1 Filter Type A", "1 Frequency A", "1 Gain A", "1 Q A". Curve A is left or mid when the mode is not Stereo, and B the other side.
- A band that is off ignores its values. Turn it on in the same call.
- Gain does nothing on cut filters and notches.
- Use bands in order of frequency, so that the user can read the curve.

Common traps:
- Dry/Wet at 100 percent on a track insert is a mistake for reverb and delay, and right on a return.
- A sync switch decides whether a delay uses note values or milliseconds. Set it before the time.
- Makeup or auto gain hides what a compressor does. Match levels by hand.
- A new Limiter or Glue has its own default ceiling or threshold. Look at it even when you do not change it.
- A mapped macro locks the parameter it controls. Turn the macro instead.
- An automated parameter is refused. Change the envelope.
- Plug-ins show only the parameters that were made available in Live, sometimes without units. Read the displayed text after the change.

set_device_enabled bypasses a device. Use it for comparison rather than deleting.

Steps that suit mixing: 0.5-1 dB for balance, 1-3 dB for EQ, and a factor of 1.5 for times. If a move of this size makes no difference, the problem lies elsewhere.

Check: read the displayed values that came back. They are what Live did, not what was asked.
