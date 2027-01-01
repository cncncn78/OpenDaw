# NOTICE

OpenDaw 1.7.11 is a derivative work built on **OpenUtau 0.1.576.0**.

- Upstream project: OpenUtau — https://github.com/openutau/OpenUtau
- Upstream tag: `0.1.576`
- Upstream commit: `bc194b6fe4897427a73066390b286e11205fd10f`
- Upstream license: MIT (Copyright (c) 2014 StAkira). The upstream MIT text is kept as `LICENSE.txt`.
- OpenDaw's application icon is the original OpenUtau 0.1.576 asset.

## No bundled third-party content

The clean OpenDaw release contains **only** the OpenDaw application, the 10 built-in synthesizers, the runtime libraries needed to run, and licenses/notices, plus empty data-folder placeholders.

- **No** VST3 / VST2 plug-ins, SoundFonts, voicebanks, resamplers, wavtools, demo projects, demo audio, documentation or test fixtures are bundled or redistributed.
- The user installs their own instruments in `Instruments/` and voices in `Singers/`, and is responsible for complying with their licenses.
- Local development fixtures (if present in a developer checkout) are not part of any release asset; no third-party plugin, SoundFont, voicebank or demo is installed by the installer or included in `OpenDaw-1.4.0-win-x64.zip` / `OpenDaw-1.4.0-win-x64-setup.exe`.
- The built-in synthesizers are OpenDaw's own code.

## OpenDaw modifications

- **Tracks and instruments:** Audio / Vocal / Instrument track kinds; typed track creation, header rows, icons and badges; instrument library with 10 native built-in instruments; native instrument synthesizer (subtractive, FM / electric piano, additive / organ, pluck, pad, bass, bell; ADSR, filter, pitch points, PITD, vibrato, UTAU flags, DYN/VOL/ATK/DEC/GEN/BRE/LPF/MOD/SHFT/SHFC/NORM curves and per-note expressions); instrument picker and settings/flags dialog; transport/mix integration through the existing `MixPlanner` / `RenderEngine` path.
- **Hosting:** in-process VST3 hosting via Vst3HostSharp (`Vst3Pont.dll`); 64-bit VST2 hosting via PluginUI.Host; SoundFont hosting via MeltySynth. Installed instruments are loaded from the dedicated `Instruments/` folder only; plug-in editors/presets/parameter automation are not implemented; VST2/SF2 receive VEL and DYN (VST3 also initial tuning/SHFT); pitch points, PITD, vibrato and flags apply to built-in synths only.
- **Project format:** `.odpx` (plain-text USTX YAML schema) as the default extension; legacy `.ustx` still opens/imports; `.odpx` auto file association (never `.ustx`); "Save as OpenUtau Project (.ustx, no Instrument tracks)" export that keeps Vocal/Audio tracks and Vocal settings.
- **Editing rules:** PIT selection rule (`NotePitchEditPolicy`); overlapping Instrument notes are not errors; Instrument tracks hide/reject Auto Legato, Fix overlapping notes and Bake Pitch while Vocal tracks keep them; Instrument tracks only show expressions/parameters their selected source consumes (Vocal keeps all).
- **Track properties and type swap:** full Instrument / Vocal properties dialogs; in-place undoable Vocal ↔ Instrument conversion that keeps notes and both sides' settings; right-click conversion entries.
- **UI and branding:** OpenDaw product/assembly name, version, window title, welcome page and splash wordmark; original OpenUtau icon; upstream update check disabled. Internal code namespaces remain `OpenUtau.*`.
- **Fixes:** stereo hosted-instrument mix channel count; per-track export includes audio wave parts; `.ust` export `Project=` path follows the project extension; render no longer disposes a superseded `CancellationTokenSource` while an old render task may still read its token.
- **Playback scheduling, VST state/preset persistence and audio recording (1.7.11):** (1) Playback passes now render whichever of the vocal/instrument groups has work covering or nearest the playhead first; instrument parts and missing chunks are ordered by RenderPriority; render-thread notifications are dispatched on the UI scheduler with coalesced WaveformReady (removing the "not on main thread" log spam); completed whole-part PCM is cached before a cancellation break; render pass/first-audio timing is logged. (2) `UTrack.InstrumentState` (base64 VST3 component state or VST2 .fxp/.fxb image) is stored in .odpx, included in the render hash (HashVersion 4 -> 5) and applied before rendering; the Instrument properties dialog gains Load/Save/Clear preset buttons (.vstpreset for VST3 with moduleinfo CID validation; .fxp/.fxb for VST2); state changes and instrument changes are undoable. Plugin editor windows are still not implemented. (3) A Record button in the transport captures the default input device to a 44.1 kHz/16-bit stereo WAV under <data>/Recordings; stopping creates a new Audio track with a UWavePart at the record-start playhead tick (one undo step). No input-device selection or monitoring yet.
- **1.7.9 follow-up (1.7.10):** actually fix the Instrument properties hints (the 1.7.9 text replacement missed because the original strings contained corrupted middle-dot bytes) so instrument tracks no longer advertise PITD / Pitch Point / Draw Pitch and describe VEL as a drawable, note-onset-sampled curve; filter the top Batch menu with NoteBatchEditPolicy as well as the context menu; remove the dead InstrumentRenderer.EvaluatePitchPoints method and update an outdated UI-test comment. No render semantics change (cache hash version stays 4).
- **1.7.8 regression fix (1.7.9):** instrument-render cache hash version bumped 3 -> 4 so PCM cached by 1.7.7/1.7.8 (rendered with instrument PITD/anchor pitch, or before the VEL curve took effect) is ignored and re-rendered; old-version disk entries are covered by a test. Instrument tracks now resolve expression support from their own piano-roll descriptor list (so a leftover vocal renderer cannot wrongly mark VEL unsupported); pitch/ShowFinalPitch keyboard toggles and pitch-anchor hover cursor are disabled on instrument tracks; Instrument properties hints and README no longer instruct users to draw PITD/anchor pitch on instrument tracks. No changes to ARA/IX sound (still not implemented).
- **Instrument tracks: remove anchor pitch, make VEL a drawable curve (1.7.8):** PITD is no longer offered on instrument tracks; the built-in instrument renderer ignores PITD and per-note pitch anchor points (pitch = tone + tuning + tone-shift expressions only). The piano roll hides/disables pitch anchor tools, pitch/final-pitch display/overlays, pitch overwrite, pitch-anchor lock and BakePitch/LoadRenderedPitch/ResetPitchBends on instrument tracks (hosted VST3/VST2/SF2 never supported them). VEL on instrument tracks is now a selectable, drawable curve lane (0..200, default 100; the per-note VEL property in Note Properties remains). Built-in, VST3, VST2 and SoundFont renderers read the VEL curve at note onset (drawn curve wins, else per-note VEL, else 100); DYN remains the post-mix level curve. Tests: InstrumentVelocityCurveTest 3, InstrumentExpressionPolicyTest 7, NoteBatchEditPolicyTest 4; cache/chunk/isolation suites remain green.
- **Persistent render daemon and VST3 host cache (1.7.7):** the instrument render worker is now a process-wide daemon shared across render passes; it reloads the snapshot file only when it changes and keeps VST3 host instances cached (keyed by instrument/preset/parameters/tempo/signatures/project end, max 8, LRU) across chunks, parts and passes, so repeated edits/replay do not re-instantiate plug-ins. Project snapshot/session creation is deferred until a cache miss; crash isolation is preserved (a dead worker is restarted by the next request). Inspired by open-source DAW designs: Tracktion Engine's persistent plugin graph/FreezePoint/offline Renderer, Ardour's resident Processor chain, LMMS resident instruments, and the ARA2 host implementations in Tracktion Engine (`plugins/ARA`, `playback/graph/tracktion_ARANode`) and JUCE (`ARAHostModel`). **ARA Bridge is not implemented in this release:** OpenDaw remains a managed VST3 host with no ARA2 host/document/audio-access/transport layer; Instrument X therefore still produces no audio. Completing ARA Bridge requires a native ARA2 host component (and possibly an IX ARA plug-in build) and is scoped as a future major-version effort, not a patch.
- **Note-group chunk cache inside a part (1.7.6):** instrument parts are further split DiffSinger-style into note-group chunks at rests (any gap splits; no preference merge), with long/dense runs capped at 8 s / 64 notes; notes crossing a boundary stay whole and overlapping tails are summed when the part PCM is assembled. Each chunk has its own content hash and cache entry (memory + `Cache\instrument-pcm`, `HashVersion=3`); editing one chunk's notes invalidates only that chunk, other chunks stay cached. VST3 chunks (including Instrument X) share one plug-in instance for all missing chunks in a worker request; other sources render chunk-by-chunk. Chunk hashes still include the part-wide curves, so DYN/expression edits invalidate all chunks of the part. Single-chunk parts keep the 1.7.5 whole-part disk cache path. `InstrumentChunkTest` 5, `InstrumentDiskCacheTest` 3, `InstrumentRenderCacheTest` 3, `InstrumentXSupportTest` 5 pass.
- **Per-part instrument disk cache (1.7.5):** every instrument part ("分片") is still rendered as its own content-addressed job, and its PCM is now persisted under `Cache\instrument-pcm` as `<hash>.f32` + `<hash>.json` in addition to the in-memory LRU. The hash covers instrument/preset/parameters/automation/tempo/signatures/notes/curves/source stamp/project end and the cache format version (`HashVersion=2`). After an app restart or project reopen, unchanged parts load from disk and skip VST3/IX/VST2/SF2/built-in rendering; a changed part re-renders only itself. Disk budget defaults to 1 GB and evicts least-recently-written entries; cache write failures never fail playback/export; clearing the cache/Cache folder removes it. Chunking is at part granularity: editing a note still re-renders that whole part (not sub-part slices). `InstrumentDiskCacheTest` 3 (persist/reload after memory clear, corrupt/stale entry ignored, budget eviction); `InstrumentRenderCacheTest` 3 and `InstrumentXSupportTest` 5 remain green.
- **Instrument X state sync, tempo/ppq and render worker reuse (1.7.4):** Instrument X is a pre-rendering VST3 instrument that keeps its own project/notes in plug-in state and does not consume host MIDI; OpenDaw now offers an installed-expansion timbre selector (`UTrack.InstrumentPreset`), patches the plug-in state before rendering with the chosen expansion (`mainRef.database`), the project tempo map (`time.tempo`, ticks converted to blicks), time signature, host sample rate, `renderEnabled=true` and `araBridgeEnabled=false`, while preserving the opaque JUCE suffix. VST3 note events now carry `ppqPosition` (previously 0) and instrument rendering uses the VST3 offline process mode; Instrument X's MIDI-CC pseudo parameters are hidden from the properties dialog; the VST3 attribute probe timeout is raised to 5000 ms so Instrument X is listed reliably. Instrument rendering now uses one persistent worker server per render pass (`--instrument-worker-server`) that parses the snapshot once; a crash still fails only the current part and a fresh worker is started for the next, so crash isolation is preserved. Instrument X's own editor/ARA Bridge is not hosted by OpenDaw in this release; audio rendering still depends on the plug-in's own state/transport/license behavior.
- **Audio/MIDI export to C: / protected folders (1.7.3):** WAV mixdown export, per-track WAV export and MIDI export previously wrote directly from the low-integrity editor process to the chosen path, so exporting to C: user folders or other protected locations failed even though project Save worked. All three now write a temp file in the app's writable Backups folder (`.export-*.wav` / `.export-midi-*.mid`), then call `Ustx.CopyFileToTarget`: direct copy when permitted, otherwise the same elevated `OpenDaw.exe --elevated-save <temp> <target>` helper (UAC) copies the file (creating the target directory and clearing a read-only attribute if needed). Project Save/Save As/`.ustx` export already use this helper; normal desktop/unprotected folders keep the direct-copy path. Autosave still falls back to Backups; DiffSinger multi-file script export is not routed through the helper in this release. Verified by `ElevatedSaveTest` (conditional) copying a temp WAV and exporting MIDI to `C:\Users\Lenovo\Downloads` via the helper.
- **Isolated instrument rendering (1.7.2):** each instrument part is rendered in a separate `OpenDaw.exe --instrument-worker <request>` process instead of the editor process. The main process writes a project snapshot once per render pass; the worker loads it, renders one part (built-in synth, SF2, VST3 or VST2), writes raw float32 PCM + a JSON response under the app Cache and exits. The worker never starts Avalonia, audio, the effect scan or the single-instance guard. If a plug-in/worker crashes, times out (180 s) or produces no response, the main process marks only that part failed and logs a warning; other parts use fresh workers, playback/export continues and the editor stays alive. The next render starts a new worker. In-process rendering remains only when no OpenDaw worker executable exists (tests/other hosts, or `OPENDAW_DISABLE_INSTRUMENT_ISOLATION=1`). `InstrumentIsolationTest` 3 (worker render, simulated crash + recovery, RenderMixdown publishes worker PCM). Note: instrument scanning/parameter dialogs/effect processing still run in the main process; only instrument rendering is isolated in this release.
- **Saving to C: / protected folders (1.7.1):** in low-integrity/sandboxed sessions (where Edge/QQ/OpenDaw run as Low integrity, e.g. this machine) Windows denies direct writes to C: user folders (Desktop/Documents/Downloads) and other ordinary folders, so saving previously only left a recovery copy in the app's Backups folder. `Ustx.Save` now tries the normal direct write first; on `UnauthorizedAccessException` it serializes to `Backups\.elevated-save-*.tmp`, launches the same `OpenDaw.exe` elevated (`--elevated-save <temp> <target>`, UAC), whose only job is to copy the file to the chosen target and exit (no UI/single-instance check), then marks the project saved with that path. Cancelling UAC still falls back to the existing recovery-copy error. Normal environments keep the direct-write path unchanged. Autosave still falls back to `Backups` when the project folder is not writable (no UAC prompt every 30 s). Verified on this machine by saving to C:\Users\Lenovo\Downloads via the elevated helper.
- **Effect-track crash/hang fix (1.7.0):** opening the Effect Track dialog no longer scans/loads third-party VST effects on the UI thread (synchronous VST3/VST2 probing could freeze/crash the app). Built-in EQ/compressor/reverb appear immediately; VST3/VST2 effects are scanned on a background thread and appended asynchronously through `EffectManager.Changed`; slow/crashing VST3 plugins fail inside the isolated probe process and never block the dialog. The single-instance guard also ignores stale exited, windowless or non-responding instances, so the app can be reopened after a crash/hang instead of being locked out by the old process.
- **Single-instance fix (1.7.0):** the single-instance guard now ignores other processes that have already exited (a terminated process can linger in the process list while an old handle is open, e.g. right after a forced update). This prevents a stale exited `OpenDaw` entry from making the updated app log `Process OpenDaw already open. Exiting.` and never showing a window.
- **Effect tracks (1.7.0):** fourth track kind `Effects`: creation requires choosing a target (audio/vocal/instrument only; effect tracks never target effect tracks); one effect track runs a serial chain of built-in EQ/compressor/reverb and hosted VST3/VST2 audio effects, applied to the target in playback (`RenderMixdown`) and export (`RenderMixdown` + `RenderTracks`); multiple effect tracks on one target run in project track order; effect tracks are silent themselves; disabled chains/muted tracks/invalid targets bypass. Undoable `TrackChangeEffectSettingsCommand`; Effect Track dialog + track header FX entry; `.odpx` fields `effect_target_track_no`, `effect_chain`. Built-in processors use the existing `BiquadEQ`/`SimpleCompressor`/`Freeverb` DSP; VST3 effects are activated with input+output audio buses and processed in 256-frame blocks; VST2 effects use `GetInput`/`Process`/`GetOutput`.
- **Empty new project + manual track creation (1.7.0):** `Ustx.Create()` creates no tracks; all four kinds (audio/vocal/instrument/effects) are added manually from the track adder. Existing projects/templates keep their tracks. Tests use `TestProject`/`MainWindowTest` helpers for legacy three-track fixtures.
- **All-notes playback highlight (1.7.0):** playback highlights every note sounding at the current tick (chords/stacked notes together), not just one note, via `NotesViewModel.FindVoiceNotesAtTick` and multi-note sets in `NotesCanvas`.
- **Project extension `.odpx` (1.7.0):** `.odp` collides with presentation formats, so saving/autosave/backup/recovery/file association/dialogs/installer now use `.odpx`; legacy `.odp` projects and legacy `.odp` autosave/backup files remain readable; `.ustx` remains legacy/export only and is not associated.
- **MIDI GM instrument mapping (1.6.6, adapted from PR #1):** new-project MIDI import uses `MidiWriter.LoadProjectWithInstruments` (called by `Formats.ReadProject` for `.mid`): tracks with a Program Change (and optional Bank Select CC0) are mapped to the first playable SoundFont's matching `bank:patch` preset as Instrument tracks (channel 10 → GM percussion bank 128); only existing presets are used; other tracks stay Vocal. `ReadTrackProgram` exposes channel/bank/patch. The legacy `LoadProject` (used by tests/existing callers) keeps Vocal tracks; MIDI tempo-map import already existed in the mainline. Pattern adapted from PR #1's `MidiInstrumentImportTest`, not a whole-branch merge; `.dnx`/branding/tree replacement were not merged.
- **SoundFont preset selection (1.6.5, adapted from PR #1 / ZTwine's DAWNOU proposal):** SF2 instruments can select a preset (`bank:patch`) in the Instrument properties dialog; presets are cached per file+timestamp, stored as `instrument_preset` in `.odpx`, included in the instrument render hash, undoable (`TrackChangeInstrumentPresetCommand`), cleared/restored with instrument changes, and applied at render time through MeltySynth MIDI Bank Select/Program Change (bank 128 uses GM percussion channel 10). Only the preset-selection feature was adapted to the current OpenUtau-based architecture; the PR's `.dnx` format, branding and full-tree replacement were not merged. MIDI tempo import already existed in the mainline; MIDI ProgramChange→GM preset mapping remains a follow-up.
- **Instrument-only VST filtering (1.6.4):** the instrument picker and system auto-detection now list only real instrument sources. VST3 with `moduleinfo.json` is classified by `Classes[].Sub Categories` (`Instrument`/`Synth` kept, `Fx` skipped). VST3 without moduleinfo is classified by a factory class probe (`Vst3PluginInfo.PluginType == VstInstrument`, non-Fx-only, `CanLoadVst`), run in parallel with a 1.5 s hard timeout so a hanging plug-in cannot stall scanning; results cached per path+timestamp. VST2 uses category/subcategory metadata. Effects, ARA-only bridges and unloadable modules are not added to `InstrumentManager.Instruments`; built-in/SF2 are unchanged. Local result: system entries 10 -> 4 (AGML, VOCALOID VSTi, XStudio Bridge, Ample Guitar M Lite); filtered Graillon 3 (Fx), Vocoflex, VOCALOIDBridge (OnlyARA), SynthV variants (load failure/timeout); scan ~3.1 s. XStudio Bridge stays because its factory class reports `VstInstrument`. Technical metadata/class classification, not a name filter; no third-party content is bundled.
- **Copy notes between parts (1.6.3):** the part right-click menu (timeline) now has a "Copy notes to part..." submenu listing every other voice part (track name, part name, start time). Choosing a target deep-copies all notes of the source part into the target as one undoable `CopyNotesToPartCommand`: the source part and its notes stay untouched, existing target notes remain, and the target part expands (using the same bar-snap rule as adding notes) only when a copied note would fall outside it. Per-note data copied: position, duration, tone, lyric, tuning, pitch points, vibrato, note expressions, phoneme overrides/indexes. Part-level curves, masked curves and parameter automation are not copied. Undo removes only the copies and restores the target's previous duration. The submenu reports disabled hints when the source has no notes or there is no other part.
- **Ample Sound chord compatibility (1.6.2):** Ample Sound plug-ins (AGML, Ample Guitar M Lite, etc., VST3/VST2) expose `Auto Legato` with default 0.5; with stacked chord notes that default swallows notes (only ~one note of a three-note chord rendered) and adds legato processing overhead. OpenDaw now defaults `Auto Legato` to 0 for Ample Sound instruments: `InstrumentParameterService.ApplyCompatibilityDefaults` reports the default as 0 with an explanatory status, and both VST hosts set the plug-in parameter to 0 before rendering unless the project stores an explicit `instrument_params` value for it (explicit values and automation still win). Verified locally on VST2 Ample Guitar M Lite and VST3 AGML with `[55,59,62]` versus the sum of single notes (chord/sum correlation 0.878→0.960 and 0.885→0.956). This is a compatibility workaround for the plug-in's own default; it does not modify the plug-in. Whole-part rendering of large sample libraries still takes seconds; built-in synths remain near-instant.
- **Instrument parameter automation envelopes (1.6.1):** VST3/VST2 native parameters can be automated over project time. `UTrack.InstrumentAutomation` stores per-parameter lanes of `{position tick, value 0..1}` points in `.odpx` as `instrument_automation`; the new `InstrumentAutomationDialog` (Instrument properties → Edit automation...) edits them on an automation canvas (add/drag/delete points, clear lane). Envelopes are piecewise linear with first/last-value hold; a lane with no points falls back to the static parameter/default. VST hosts apply the envelope at each 256-sample block boundary (~5.8 ms, not sample-accurate), and automation is part of the render-hash cache key. OK commits one undoable `TrackChangeInstrumentAutomationCommand`; changing the instrument clears automation and undo restores it. Built-in synths (Flags/curves) and SF2 (fixed bank 0/program 0) have no native VST parameters and show an explanatory message instead. Plug-in editors and preset browsers remain unimplemented.
- **System instrument detection (1.6.0):** OpenDaw now auto-detects instruments installed in standard Windows VST3/VST2/SoundFont folders (and extra roots from OPENDAW_SYSTEM_INSTRUMENT_ROOTS) in addition to its own `Instruments/` folder. Detected entries are read-only references to their original locations (`system · hosted`, `vst3sys:`/`vst2sys:`/`sf2sys:` ids), deduplicated by physical path and never copied into the app or release. No third-party instrument is bundled or redistributed; installing/copying into `Instruments/` remains an explicit user action.
- **Instrument parameters (1.5.0):** VST3/VST2 native parameters are enumerated from the hosted plug-in (hidden/read-only/program-change/bypass entries skipped), edited in the Instrument properties dialog (normalized 0..1 sliders, reset), stored per track as non-default `instrument_params` in `.odpx`, applied before offline rendering, and included in the content hash that invalidates cached instrument PCM. Changing the instrument clears old parameters (undo restores them). Built-in synth parameters remain Flags/curves; SF2 stays on bank 0 / program 0 with no continuous parameters. Plug-in editors, presets and parameter automation envelopes are not implemented.
- **Save resilience (1.4.4):** a failed Save writes a recovery copy into the app's Backups folder and reports the path plus a permissions/Controlled-folder-access hint; autosave falls back to the Backups folder when the project folder is not writable and only marks the project autosaved on success.
- **Saving/recovery (1.4.3):** opening an `*-autosave.odpx` / `*-backup.odpx` file recovers the original project path (or an untitled project if the original is gone) instead of keeping the autosave path; a recovered project is treated as unsaved; a failed save no longer marks the project saved or changes its path.
- **Editing (1.4.2):** Instrument tracks no longer auto-shorten/move other notes when a new note is drawn over them or an edge is dragged into a neighbour; Vocal tracks keep the original monophonic auto-trim.
- **Performance (1.4.1):** instrument parts are content-addressed and rendered PCM is cached in the `MixPlanner` and in a shared bounded LRU cache, so unchanged VST3/VST2/SF2/built-in parts are not re-rendered for playback, export or later passes. The caching/cancellation design was informed by the DAWNOU reference source (no DAWNOU code is included).

The full change history is in the repository commits. Earlier 1.0–1.4 iteration notes referenced development fixtures, a demo song and third-party content that are **not** part of the clean release.

## License of OpenDaw's original additions — MITNC-1.0

`LICENSE-MIT-NO-CLAUDE.md` contains the **MIT + NO CLAUDE License (MITNC-1.0)**, adapted from [the-shop/mitnc](https://github.com/the-shop/mitnc) (Copyright (c) 2026 The Shop), with the copyright line set to "OpenDaw contributors". It is a source-available license that grants MIT-style permissions **except** to Anthropic, PBC and its affiliates/agents (the "Excluded Party"), and reserves rights against them; see the file for the complete terms.

Scope: it is added for OpenDaw's original additions (track kinds, instrument synthesis, hosting integrations, properties dialogs, project features, etc.). It does **not** replace or restrict the MIT license of upstream OpenUtau code (which remains in `LICENSE.txt`), and it does not apply to third-party instruments, voicebanks, resamplers, wavtools or libraries, which remain under their own licenses.

- GitHub branch root `LICENSE` = MITNC-1.0; upstream MIT is kept in `LICENSE.txt`.
- The app package includes `LICENSE` (MIT: upstream OpenUtau + OpenDaw modifications) and `LICENSE-MIT-NO-CLAUDE.md` (MITNC-1.0).

## Third-party libraries

OpenDaw uses the same NuGet dependencies as OpenUtau 0.1.576.0 (Avalonia, ReactiveUI, NAudio, YamlDotNet, onnxruntime, etc.) plus **Vst3HostSharp 1.0.568-r** (MIT), **PluginUI.Host 0.5.0 / PluginUI.Host.Vst2 0.5.0** (MIT) and **MeltySynth 2.4.1** (MIT). Their licenses and notices apply; see the published output and NuGet package metadata.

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
