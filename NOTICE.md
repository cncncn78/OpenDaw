# NOTICE

OpenDaw 1.4.0 is a derivative work built on **OpenUtau 0.1.576.0**.

- Upstream project: OpenUtau — https://github.com/openutau/OpenUtau
- Upstream tag: `0.1.576`
- Upstream commit: `bc194b6fe4897427a73066390b286e11205fd10f`
- Upstream license: MIT (Copyright (c) 2014 StAkira). The upstream `LICENSE.txt` is reproduced at repository root `LICENSE.txt`.
- OpenDaw's application icon (`OpenUtau/Assets/open-utau.ico`) is the original OpenUtau 0.1.576 asset, restored at the user's request.

## OpenDaw modifications

### 1.0.0 (first delivery)

- New track kinds: Audio, Vocal, Instrument; typed track creation, header rows, icons, badges and add-track UI.
- Instrument library (`InstrumentManager`): 10 native built-in instruments.
- Native instrument synthesizer (`InstrumentRenderer`): subtractive, FM / electric piano, additive / organ, pluck, pad, bass and bell engines; ADSR, filter, pitch points, PITD, vibrato, UTAU-style flags (`g B H A D S R V P`), DYN/VOL/ATK/DEC/GEN/BRE/LPF/MOD/SHFT/SHFC/NORM curves and per-note expressions.
- Instrument picker and instrument settings / flags dialog; note-property and piano-roll adaptations for instrument tracks.
- Transport integration: instrument parts are synthesized and published as whole-part PCM slots into the existing `MixPlanner` / `RenderEngine` path.
- Project format additions: `track_type`, `instrument_id`, `instrument_flags`; migration of old projects.
- Branding: OpenDaw product/assembly name, version, window title, welcome page, icon and splash wordmark. Internal code namespaces remain `OpenUtau.*`.

### 1.1.0 (feedback iteration)

- **PIT selection rule:** per-note pitch parameters (pitch points / note pitch curves) require the target note to be selected when several notes share the clicked time; a solo note at that time stays directly editable and is selected on click. The original "Lock editing of unselected notes / Pitch Points" preference turns the rule off. Implemented in `NotePitchEditPolicy`, wired into `NotesViewModelHitTest` and `PianoRoll`.
- **Dedicated Instruments folder:** `PathManager.InstrumentsPath` (`<data>/Instruments`) is a sibling of `Singers` / `Resamplers` / `Wavtools` / `Dependencies` / `Plugins`. Only this folder is scanned; system VST3 folders and another OpenUtau installation are not scanned or linked. The picker's `Install VST3...` copies user-supplied `.vst3` bundles into `Instruments/VST3`.
- **Overlapping instrument notes:** `UNote.Validate` no longer marks overlaps as errors on Instrument tracks (chords, unison stacks, crossing notes keep the normal note colour). Vocal tracks still report monophonic overlap errors.
- **Original icon:** the OpenUtau 0.1.576 `open-utau.ico` was restored; the generated OpenDaw icon and `opendaw.png` were removed.
- **Real VST3 instrument hosting:** in-process VST3 hosting via the MIT-licensed **Vst3HostSharp 1.0.568-r** NuGet package and its native `Vst3Pont.dll`. Installed VST3 instruments in `Instruments/VST3` are loaded, activated, fed sample-accurate note on/off events (velocity, initial tuning / SHFT), rendered offline as stereo float32 at 44.1 kHz, with the DYN curve applied to the mixed plug-in output, and registered into the existing `MixPlanner` / `RenderEngine` slot pipeline for playback, mixdown, track export, pre-render and waveform projection. Host calls are serialized because the bridge's native state is process-global. VST3 audio effects are rejected; VST2 and SoundFont entries remain metadata-only; plug-in editors/presets and pitch curves/flags on VST3 are not implemented.
- **Self-contained data directory:** no directory junctions are used. `dist/OpenDaw/Singers`, `Resamplers`, `Wavtools`, `Dependencies` and `Plugins` are empty folders with install notes; the user installs voicebanks, resamplers, wavtools and VST3 plug-ins. The earlier 1.0.0 delivery linked those folders to the locally installed OpenUtau; that has been removed.
- Version bumped to 1.1.0; OpenDaw still disables the upstream OpenUtau update check at startup (`UpdaterDialog.CheckForUpdateEnabled = false`).

### 1.2.0 (VST2 + SoundFont hosting)

- **VST2 instrument hosting:** 64-bit VST2 `.dll` modules installed by the user in `Instruments/VST` are hosted in-process through **PluginUI.Host 0.5.0 + PluginUI.Host.Vst2 0.5.0** (MIT, Copyright (c) 2026 asm8086). `Vst2BundleInspector` reads metadata via `Vst2Hosting.Describe`; `Vst2InstrumentHost` sends sample-accurate MIDI Note On/Off (velocity, note-offs before note-ons at the same sample) and renders 256-frame stereo float32 blocks; `DYN` is applied to the mixed output; the same `InstrumentRenderer` / `RenderEngine` / `MixPlanner` path is used. 32-bit VST2 modules and VST2 effects are rejected; shell modules expose only their first plug-in.
- **SoundFont hosting:** `.sf2` banks installed in `Instruments/SoundFonts` are synthesized in-process through **MeltySynth 2.4.1** (MIT, Copyright (C) 2021 Nobuaki Tanaka; includes TinySoundFont, SFZero and C# Synth components). `SoundFontInstrumentRenderer` renders at 32-frame block boundaries, sends note on/off and velocity, uses bank 0 / program 0, stereo output, reverb/chorus, DYN curve; same pipeline.
- **Unified install:** the picker's `Install...` copies `.vst3` bundles/files, loadable 64-bit VST2 `.dll` modules and `.sf2` banks from a selected folder into `Instruments/VST3`, `Instruments/VST`, `Instruments/SoundFonts`; skipped files are reported. No linking of any kind. `VST · hosted` and `SF2 · hosted` labels; unavailable/effect entries are labelled `not an instrument` or `unavailable`.
- **Boundaries kept:** no plug-in editor/preset/parameter automation; VST2/SF2 receive VEL and DYN only (VST3 also initial tuning/SHFT); PITD, pitch points, vibrato and flags apply to the built-in synths only; no 32-bit VST2; SF2 preset fixed to bank 0 / program 0; VST3/VST2 run in-process and can crash the host.
- Version bumped to 1.2.0; `CETCompat=false` set in the application and test executables as recommended by PluginUI.Host for VST2 hosts.
- **Test fixtures only (not in `dist`):** `tools/vsttest/dexed/` (Dexed 1.1.1 VST3, GPLv3), `tools/vsttest/dexed-vst2/Dexed.dll` (Dexed 0.9.1 x64 VST2, GPLv3), `tools/vsttest/sf2/TimGM6mb.sf2` (TimGM6mb, GPL, COPYING included). They exist solely for automated verification and local testing; the user installs their own plugins and banks.

### 1.3.0 (track properties, song demo, stereo mix fix, MITNC-1.0)

- **Track properties editor for Instrument and Vocal tracks:** the track header gear button and the new right-click `Properties...` item open a full properties dialog. Instrument tracks: track name, color, volume (dB), pan, instrument source (Built-in / hosted VST3 / VST2 / SF2) and UTAU flags (string plus sliders). Vocal tracks: track name, color, volume, pan, singer, phonemizer, renderer, resampler / wavtool (Classic) and expression graph; selecting a singer brings in its saved/default phonemizer and a compatible renderer. Changes apply together, are undoable where backed by commands, update the header, and trigger re-render. The existing `Instrument Flags...` entry remains and opens the same instrument properties / flags dialog; vocal tracks can open their properties before a singer is chosen.
- **Stereo hosted-instrument mix fix:** `InstrumentRenderer.GetChannels` reports 1 channel for built-in synths and 2 for hosted VST3/VST2/SF2. `InstrumentPartRequest.channels` now feeds the `MixPlanner.SlotSpec`, so stereo PCM is mixed as interleaved stereo instead of being treated as a mono slot (which previously doubled its duration and collapsed the channels in playback, mixdown and stems). `RenderTracks` (per-track export) now also includes audio wave parts, and respects the real channel count for instrument tracks.
- **Song demo:** `Demo/OpenDaw-Song.ustx` — "Dawn Guitar" ("夜明けのギター"), 120 BPM, 16 bars, ~33.6 s, C–Am–F–G, seven tracks: rendered drums audio loop, whisper Japanese CVVC vocal (47 notes / 82 phonemes / 4 phrases, zero phoneme errors, Worldline-R), SONFORM Facet 0.4.0 electric-guitar VST3, TimGM6mb SF2 piano, Dexed 1.1.1 VST3 pad, built-in Sub Bass and Crystal Bell. Full mix `OpenDaw-Song.wav` (peak 0.7902, RMS 0.0991), pre-fader stems, drum loop, `OpenDaw-Song-README.md` and `OpenDaw-Song-LICENSE.md`.
- **Free instruments installed for the demo (their own licenses, not OpenDaw code):** SONFORM Facet 0.4.0 (AGPL-3.0, WTdusk; license + 0.4.0 `Source.zip` included under `Instruments/`), Dexed 1.1.1 (GPLv3, Digital Suburban / asb2m10), TimGM6mb (GPL, Tim Brechbill); license texts in `Instruments/Licenses/`. The user-provided `whisper` Japanese CVVC voicebank was copied into `Singers/whisper` so the song vocal plays out of the box; its own terms apply, and its `character.txt` display name was set to `whisper` (audio/oto data untouched).
- **MIT + NO CLAUDE License (MITNC-1.0):** `LICENSE-MIT-NO-CLAUDE.md` added at the repository root and in `dist/OpenDaw/` (text adapted from the-shop/mitnc; Copyright (c) 2026 OpenDaw contributors). It is added for OpenDaw's original additions and the original song demo. Upstream OpenUtau code and portions derived from it remain under the MIT License in `LICENSE.txt`; the repository root `LICENSE` is the MITNC-1.0 text. Third-party instruments, voicebanks and libraries keep their own licenses and are not covered by MITNC-1.0.
- Version bumped to 1.3.0 (after 1.2.0). The 1.2.0 VST3/VST2/SF2 hosting, PIT rules, overlap colours, original icon and self-contained data folder are unchanged.

### 1.4.0 (Vocal <-> Instrument track type swap)

- **Track type swapping in properties:** the Vocal Properties and Instrument Properties dialogs now expose a **Track type** chooser (`Vocal track` / `Instrument track`). Applying it converts the existing track in place via the new undoable `TrackChangeTypeCommand`; the track is not recreated and its `UVoicePart`s (notes, timing, tone, lyrics, curves) are untouched.
- **Both sides' settings are preserved:** Vocal settings (singer, phonemizer, renderer, resampler/wavtool, expression graph) and Instrument settings (instrument id, flags) remain on the track, so switching back restores the previous singer/renderer or instrument/flags. Converting a track to Instrument when no instrument was selected assigns `builtin.velvet-ep`; undo restores the previous empty id. Audio tracks are never converted.
- **Header refresh:** `TrackHeader.RefreshTypeLayout` re-evaluates the singer/phonemizer/renderer vs instrument/source/flags row visibility when `TracksRefreshEvent` fires, so the track icon (`VOX` ↔ `INST`), rows and settings entry switch immediately; `PianorollRefreshEvent` and pre-render are triggered as well.
- **Right-click shortcuts:** the track context menu offers `Convert to Instrument Track` on Vocal tracks and `Convert to Vocal Track` on Instrument tracks (one undoable step, hidden for Audio and rejected in the handler).
- **Notes:** lyrics are not rewritten; instrument notes usually carry tone-name lyrics and need lyrics/singer/phonemizer editing after converting to Vocal. The dialog closes after applying; reopen Properties to edit the other kind's specific fields. Volume/pan remain direct values (outside the undo stack), as before.
- Version bumped to 1.4.0; the 1.3.0 properties editor, song demo, stereo mix fix, MITNC-1.0, demo instruments and whisper remain.

## Bundled third-party content

`dist/OpenDaw` includes the following free third-party content so that the bundled song demo plays out of the box, plus the additionally installed acoustic drum kit. None of it is OpenDaw application code, and none is licensed under OpenDaw's MIT or MITNC-1.0 terms; each keeps its own license, included under `Instruments/Licenses/`:

- `Instruments/VST3/SONFORM Facet.vst3` — SONFORM Facet 0.4.0, Copyright WTdusk, **AGPL-3.0**; upstream https://github.com/WTdusk/sonform-facet; corresponding source `Instruments/SONFORM-Facet-0.4.0-Source.zip` and `Instruments/Licenses/SONFORM-Facet-README.md`.
- `Instruments/VST3/Dexed.vst3` — Dexed 1.1.1, Digital Suburban / asb2m10, **GPLv3**; upstream https://github.com/asb2m10/dexed; license in `Instruments/Licenses/Dexed-GPL-3.0.txt`.
- `Instruments/SoundFonts/TimGM6mb.sf2` — TimGM6mb, Copyright Tim Brechbill, **GPL**; upstream https://github.com/arbruijn/TimGM6mb; license in `Instruments/Licenses/TimGM6mb-COPYING.txt`.
- `Instruments/SoundFonts/MuseScore_General-Drums-0.2.sf2` — MuseScore General Drums 0.2, **MIT**; a drum-only SoundFont derived from MuseScore_General.sf2 (adaptation by S. Christian Collins, Copyright (c) 2018-19; FluidR3 by Frank Wen, Copyright (c) 2000-02; FluidR3Mono by Michael Cowgill, Copyright (c) 2014-17; additional acknowledgements in the license file). Release source: https://github.com/gaumondp/drumpersona-kits/releases/tag/musescore-general-drums-0.2 (upstream project: https://github.com/musescore/MuseScore_General). License and full attribution: `Instruments/Licenses/MuseScore_General_License.md`. It is not used by the bundled song; it is installed as an optional drum kit (default Standard kit, GM drum map; 37 drum presets included, no preset selector in OpenDaw).
- `Singers/whisper/` — user-provided Japanese CVVC voicebank copied from `D:\ec\AAAAAutau\OpenUtau\Singers\whisper`. No separate license file came with it; its own terms apply. Remove it if you do not have redistribution rights.

The rest of the content is not redistributed:

- No other singer voicebanks, resamplers, wavtools, dependencies or legacy plug-ins are bundled in `dist/OpenDaw`; those folders are empty with README notes (except `Singers/whisper` and the three demo instruments above).
- No VST2 modules are installed in `dist/OpenDaw/Instruments/VST`; the VST2 Dexed 0.9.1 module exists only as a local test fixture under `tools/vsttest/dexed-vst2/`.
- Test-only fixtures under `tools/vsttest/` (`dexed/` Dexed 1.1.1 VST3; `dexed-vst2/Dexed.dll` Dexed 0.9.1 x64 VST2, GPLv3; `sf2/TimGM6mb.sf2`), `tools/sonform-0.4.0/` and `tools/drums/` (MuseScore General Drums 0.2 SF2 + license) are source-tree copies for automated verification, the song builder and reinstall; Dexed VST3, TimGM6mb, SONFORM Facet and MuseScore General Drums are also the exact files installed in `dist`.
- `Vst3Pont.dll`, `ProbeVst3_win.exe` and `Vst3HostSharp.dll` are the native/managed components of the MIT-licensed Vst3HostSharp package and are included as part of OpenDaw's VST3 hosting feature.
- `PluginUI.Host.dll`, `PluginUI.Host.Vst2.dll` (MIT, Copyright (c) 2026 asm8086) and `MeltySynth.dll` (MIT, Copyright (C) 2021 Nobuaki Tanaka and others) are included as part of OpenDaw's VST2 and SoundFont hosting features.

## License of OpenDaw's original additions — MITNC-1.0

`LICENSE-MIT-NO-CLAUDE.md` contains the **MIT + NO CLAUDE License (MITNC-1.0)**, adapted from [the-shop/mitnc](https://github.com/the-shop/mitnc) (Copyright (c) 2026 The Shop), with the copyright line set to "OpenDaw contributors". It is a source-available license that grants MIT-style permissions **except** to Anthropic, PBC and its affiliates/agents (the "Excluded Party"), and reserves rights against them; see the file for the complete terms.

Scope: it is added for OpenDaw's original additions (track kinds, instrument synthesis, hosting integrations, properties dialogs, etc.) and for the original song demo in `demo/` and dist `Demo/` (`OpenDaw-Song-*`). It does **not** replace or restrict the MIT license of upstream OpenUtau code (which remains in `LICENSE.txt`; the repository root `LICENSE` is this MITNC-1.0 text), and it does not apply to third-party instruments, voicebanks, resamplers, wavtools or libraries, which remain under their own licenses. The MITNC-1.0 text is a standalone license and does not incorporate the MIT text; upstream MIT notices and permissions are preserved.

## Third-party libraries

## Third-party libraries

OpenDaw uses the same NuGet dependencies as OpenUtau 0.1.576.0 (Avalonia, ReactiveUI, NAudio, YamlDotNet, onnxruntime, etc.) plus **Vst3HostSharp 1.0.568-r** (MIT, https://github.com/cuikp/Vst3HostSharp, package author "cuip"). Their licenses and notices apply; see the published output and NuGet package metadata.

### Vst3HostSharp — MIT

```
MIT License

Copyright (c) cuip (cuikp) / Vst3HostSharp contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

(Upstream's repository license file uses placeholder `[year] [fullname]`; copyright is attributed here to the package author. The native `Vst3Pont.dll` / `ProbeVst3_win.exe` binaries come from the Vst3HostSharp NuGet package.)

### PluginUI.Host / PluginUI.Host.Vst2 — MIT

```
MIT License

Copyright (c) 2026 asm8086

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### MeltySynth — MIT

```
MIT License

C# Synth (http://csharpsynthproject.codeplex.com):
Copyright (C) 2014 Alex Veltsistas

TinySoundFont (https://github.com/schellingb/TinySoundFont):
Copyright (C) 2017, 2018 Bernhard Schelling
Based on SFZero, Copyright (C) 2012 Steve Folta (https://github.com/stevefolta/SFZero)

MeltySynth:
Copyright (C) 2021 Nobuaki Tanaka

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies
of the Software, and to permit persons to whom the Software is furnished to do
so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### Test fixtures

- **Dexed 1.1.1** (VST3) and **Dexed 0.9.1** (VST2 DLL) are GPLv3; source is available at https://github.com/asb2m10/dexed. The VST3 build is installed in `dist/OpenDaw/Instruments/VST3/Dexed.vst3` for the song demo (license in `Instruments/Licenses/`); the VST2 0.9.1 module is test-only under `tools/vsttest/dexed-vst2/` and is not in `dist/`.
- **TimGM6mb** SoundFont is GPL; COPYING is included in `tools/vsttest/sf2/` and `dist/OpenDaw/Instruments/Licenses/TimGM6mb-COPYING.txt`; the same bank is installed in `dist/OpenDaw/Instruments/SoundFonts/TimGM6mb.sf2` for the song demo; upstream: https://github.com/arbruijn/TimGM6mb (Tim Brechbill).
- **SONFORM Facet 0.4.0** (VST3) is AGPL-3.0, Copyright WTdusk; upstream https://github.com/WTdusk/sonform-facet. Installed in `dist/OpenDaw/Instruments/VST3/SONFORM Facet.vst3` with `Instruments/Licenses/SONFORM-Facet-AGPL-3.0.md`, README and `Instruments/SONFORM-Facet-0.4.0-Source.zip`; the source tree copy lives under `tools/sonform-0.4.0/`.
