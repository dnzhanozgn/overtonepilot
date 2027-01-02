<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/Overtone-Pilot.png">
    <img src="assets/Overtone-Pilot-Light-UI.png" alt="Overtone Pilot" width="520">
  </picture>
</p>

<p align="center"><b>The sound engineer sitting next to you in Ableton Live.</b></p>

<p align="center"><a href="https://github.com/dnzhanozgn/overtonepilot/releases/latest/download/OvertonePilot-Setup.exe"><img src="assets/download.svg" alt="Download for Windows" height="60"></a><br>
<sub>Free and open source · Windows 10 or 11 · Ableton Live 11 or 12 Suite</sub><br>
You can also download it from the <a href="https://dnzhanozgn.github.io/overtone/"><b>official site</b></a>.</p>

<p align="center"><a href="README.tr.md">Türkçe</a> · <a href="https://dnzhanozgn.github.io/overtone/"><b>Website</b></a> · <a href="#getting-started">Getting started</a> · <a href="CONTRIBUTING.md">Contributing</a> · <a href="https://discord.gg/TgUDGkwETA"><b>Discord</b></a> · <a href="mailto:contact@beyondiqlabs.com">contact@beyondiqlabs.com</a></p>

Overtone Pilot is a Windows desktop assistant for mixing, mastering and arrangement. It reads your open Live set, talks it through with you like an experienced engineer, and shows a clear plan. You approve it, Pilot carries it out in Live and checks the result.

> "The chorus is too full. Separate the kick and bass a little, but keep the drum groove. Show me what you'll do first."

You are the captain. Pilot doesn't add musical ideas you didn't ask for, and when you say "arrange my project" it works only with your own clips.

<p align="center"><img src="docs/welcome.png" alt="Pilot's welcome screen: Review my project, Arrange my project, Review my mix, Build a mastering chain" width="440"></p>

## What it can do

- **Review your project.** It looks at tracks, clips, notes, devices and arrangement, then tells you what works and what it would fix first.
- **Mix and master.** It loads and sets Live's devices, adjusts pan, sends and parameters, and builds complete chains.
- **Arrange.** It copies, moves and mutes your clips to shape intros, builds, drops and endings.
- **Listen.** It can play a section in Live and have it heard by an audio model, then relate that to your tracks.
- **Measure.** LUFS, true peak, RMS, crest factor, spectral balance, stereo width and phase correlation, plus loudness-matched A/B.
- **Add new parts when you ask.** With Suno connected it generates real audio. Without it, Pilot writes the part as MIDI.
- **Look things up.** It has built-in guides on mixing, mastering, genres and Live, and searches the books you add to your own library.
- **Take it by voice.** Press the microphone and talk. Say "undo", "stop" or, when one plan is open, "apply". Needs a Gemini key.
- **Keep you company.** Minimise it and Mono, the studio cat, stays on screen and dances to your tempo.

The interface comes in 11 languages, and Pilot replies in the language you write in.

## You stay in control

- Pilot writes to your set only after you approve a plan. Listening to a section needs no approval: it plays that section and records it on a temporary track.
- It re-reads the set right before every change and stops if something moved.
- Undo restores only what Pilot changed. Steps that can't be undone are marked before you approve.
- Locked tracks are never touched.
- Each message shows exactly what was sent to the model. Audio never goes to Claude; a mono copy goes to Google only when you connect Gemini and Pilot listens. Your voice goes there to be turned into text only after you press the microphone.
- Your API keys stay in Windows Credential Manager.

## What you need

| | |
|---|---|
| **Windows x64** | Windows 10 or 11 |
| **Ableton Live Suite** | 11 or 12. [Some features need 12](#live-11) |
| **Claude API key** | Your own key. Needed for chat and plans |
| **Gemini API key** | Optional. Lets Pilot hear your music and your voice |
| **Suno Pro or Premier** | Optional. Generates new sounds |

API usage is billed to you by each provider.

## Getting started

1. Download **[OvertonePilot-Setup.exe](https://github.com/dnzhanozgn/overtonepilot/releases/latest/download/OvertonePilot-Setup.exe)**.
2. Open it and choose **Install**. It installs for your account only and needs neither administrator rights nor .NET.
3. Pilot is in the Start menu. To update, run the new setup file. To remove it, use **Settings > Apps** in Windows.

Prefer a portable copy? Every [release](https://github.com/dnzhanozgn/overtonepilot/releases/latest) also has a ZIP.

The app is not code-signed yet, so Windows SmartScreen may warn you. If you downloaded it from the release page and want to run it, choose **More info**, then **Run anyway**. The release page lists the file's SHA-256.

### Connect Live

Pilot brings everything Live needs and puts it in place by itself. You do one thing, once: in Live, open the settings with **Ctrl+,** and, under MIDI, select **OvertonePilot** in an empty **Control Surface** row. If Live was already open when you first started Pilot, close and reopen it first.

Then add your Claude key under **Connections** in Pilot. That window always tells you the next step.

Without Live running, you can still open, measure and compare WAV files.

The [Turkish README](README.tr.md) is the full manual for now. Translating it would be a great first contribution.

### Live 11

Pilot runs in Live 11 Suite and tells you when it is connected to it. These features need Live 12:

| Feature | Needs |
|---|---|
| Naming locators, opening an empty MIDI clip right in the Arrangement | Live 12 |
| Placing audio files and Suno sounds in your project | Live 12.0.5 |
| Moving devices, adding rack chains, inserting a device at a chosen spot | Live 12.3 |
| Swapping the sample in Simpler | Live 12.4 |

In Live 11, Pilot adds new devices to the end of the chain and writes new parts as MIDI.

### Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/dnzhanozgn/overtonepilot.git
cd overtonepilot
powershell -ExecutionPolicy Bypass -File .\build.ps1 -SkipTests
.\publish\win-x64\OvertonePilot.exe
```

## The work behind it

Pilot started from a simple wish: an assistant that feels like a real engineer in the room, not a robot with a beat generator. Getting there meant listening to what felt wrong and fixing it, version after version, in the middle of real music sessions.

What went into it so far:

- **432 automated tests**, plus 19 for the Live bridge, covering renamed tracks, locked targets, partial failures, timeouts and selective undo.
- **About 19,000 lines** of app, bridge and test code.
- **49 engineering guides**, from kick and bass to phase, groove, mastering and working in Live.
- **11 interface languages.**
- **Measured speed work.** Checking a three-option plan dropped from 1.15 to 0.37 seconds on a real Live set.
- **Mono**, drawn pose by pose, with idle moves and a dance that follows the tempo.
- Many rounds on details you may never notice, such as a plus sign half a pixel off centre.

Overtone Pilot is designed and directed by Denizhan Özgün at BeyondIQ Labs and developed together with Claude Code. It stands on the work of others too: every open-source project it uses is credited in [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES.txt).

## Join the community

Come and talk mixing, arrangement and Pilot with us on **[Discord](https://discord.gg/TgUDGkwETA)**. Ask questions, share what you are working on, suggest ideas and tell us what feels off.

## Project status

Pilot is young and under active testing. Save your set before you apply large plans, and tell us when something feels off.

## Contributing

Bug reports, ideas, code, translations and engineering know-how are all welcome. You don't need to be a programmer: the guides in `skills` and `handbook` are plain text. Start with [CONTRIBUTING.md](CONTRIBUTING.md), open an issue, ask on [Discord](https://discord.gg/TgUDGkwETA), or write to [contact@beyondiqlabs.com](mailto:contact@beyondiqlabs.com).

## License

[MIT](LICENSE). Overtone Pilot is made by BeyondIQ Labs. It is an independent project, not affiliated with or endorsed by Ableton, Anthropic, Google or Suno.
