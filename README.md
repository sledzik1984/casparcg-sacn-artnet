# CasparCG DMX Bridge

A Windows application that controls CasparCG from a lighting desk over sACN (E1.31) and Art-Net. Media addressing follows the Disguise d3 model: banks (folders) and slots (files), numbered 001–254.

## Goals

- Control CasparCG playback from a lighting desk (DMX over sACN / Art-Net).
- Bank = folder, slot = file. The number comes from the name prefix.
- The bridge is an AMCP client, so it can run on a different machine than Caspar.

## Media naming

```
001_some_folder/
    001_file.mp4
    002_file2.mp4
002_another_folder/
    001_next_file.mp4
    002_and_one_more.mp4
```

- Number regex: `^(\d{1,3})_` (folders and files).
- Range 1–254. 0 = none / no change. 255 is reserved.
- Files and folders without a prefix are ignored and reported.
- Only `<bank folder>/<clip>` counts: files in the media root or in sub-folders of a bank are ignored and reported.
- Duplicate numbers are a conflict and are reported. The first one in alphabetical order wins.
- Caspar strips extensions in `CLS`, so `001_clip.mp4` and `001_clip.mov` in one folder are the same clip to Caspar. This is reported as a slot conflict.

## Architecture

```
Desk (sACN / Art-Net)
        │ UDP
        ▼
┌───────────────────────────┐
│ DMX input                 │  sACN: priorities, multi-source
│  - sACN receiver          │  Art-Net: 15-bit port-address
│  - Art-Net receiver       │  shared merger (priority, HTP, timeouts)
└─────────────┬─────────────┘
              ▼
┌───────────────────────────┐
│ Layer controller          │  one fixture → one Caspar layer
│  - change detection       │  debounce, edge triggering
└─────────────┬─────────────┘
              ▼
┌───────────────────────────┐        ┌──────────────────────┐
│ Media index               │◄───────│ CLS                  │
│  bank/slot → clip         │        │ (polling: planned)   │
└─────────────┬─────────────┘        └──────────────────────┘
              ▼
┌───────────────────────────┐
│ AMCP client (TCP 5250)    │  PLAY / LOAD / LOADBG / PAUSE / RESUME / STOP / CLEAR / CALL / MIXER
└─────────────┬─────────────┘
              ▼
          CasparCG
```

## Channel map (per layer, 25 channels)

| Ch | Function | Values |
|----|----------|--------|
| 1 | Bank | 0 = no change, 1–254 |
| 2 | Slot | 0 = no change, 1–254 |
| 3 | Transport | 0–9 no change · 10–49 play · 50–89 pause · 90–129 stop · 130–169 clear · 170–209 play once · 210–255 reserved (no change) |
| 4 | Opacity | 0–255 → 0–1 · 0 holds play / play once (see Behaviour) |
| 5 | Volume | 0–255 → 0–1 |
| 6 | Loop | 0–127 off · 128–255 on |
| 7 | Fade time | × 0.1 s (0 = cut, 255 = 25.5 s) |
| 8–9 | Pos X (16 bit) | 32768 = centre, ±1 screen width, higher = right |
| 10–11 | Pos Y (16 bit) | 32768 = centre, ±1 screen height, higher = up |
| 12–13 | Scale (16 bit) | 0–400 %, 16384 = 100 % |
| 14–15 | Rotation (16 bit) | ±180°, 32768 = 0° |
| 16 | Saturation | 0 = greyscale · 128 = 100 % · 255 ≈ 200 % (oversaturated) |
| 17 | Blend mode | steps of 8, see below · 232–255 reserved (normal) |
| 18–19 | Crop left (16 bit) | part cut away from the left: 0 = none, 65535 = all |
| 20–21 | Crop top (16 bit) | same, from the top |
| 22–23 | Crop right (16 bit) | same, from the right |
| 24–25 | Crop bottom (16 bit) | same, from the bottom |

**Blend mode** (channel 17, `MIXER ch-l BLEND`, Caspar's order; the mode is sent only when it changes):

| DMX | Mode | DMX | Mode |
|---|---|---|---|
| 0–7 | `normal` | 8–15 | `lighten` |
| 16–23 | `darken` | 24–31 | `multiply` |
| 32–39 | `average` | 40–47 | `add` |
| 48–55 | `subtract` | 56–63 | `difference` |
| 64–71 | `negation` | 72–79 | `exclusion` |
| 80–87 | `screen` | 88–95 | `overlay` |
| 96–103 | `soft_light` | 104–111 | `hard_light` |
| 112–119 | `color_dodge` | 120–127 | `color_burn` |
| 128–135 | `linear_dodge` | 136–143 | `linear_burn` |
| 144–151 | `linear_light` | 152–159 | `vivid_light` |
| 160–167 | `pin_light` | 168–175 | `hard_mix` |
| 176–183 | `reflect` | 184–191 | `glow` |
| 192–199 | `phoenix` | 200–207 | `contrast` |
| 208–215 | `saturation` | 216–223 | `color` |
| 224–231 | `luminosity` | 232–255 | reserved (`normal`) |

16-bit channels are coarse, fine. Reserved values (transport 210–255, blend 232–255) keep room for later features without changing the 25-channel footprint.

**Recommended desk defaults:** Opacity 255, Volume 255, Pos X/Y 32768, Scale 16384, Rotation 32768, Saturation 128. With everything at 0 the layer is transparent, scaled to 0, moved off screen and greyscale. A layer can opt out of MIXER control with `controlMixer: false`.

One fixture = one layer (Caspar channel + layer number). The number of fixtures is configurable; each has its own protocol, universe and start address.

### GDTF fixture (grandMA3 and other desks)

`CasparCG_DMX_Bridge@Layer.gdtf` describes one layer (mode `25ch`). It is attached to every [release](https://github.com/sledzik1984/casparcg-sacn-artnet/releases), saved from the application (Settings → Export GDTF…) or written with `CasparBridge.Cli gdtf`. It is generated from the same code as the bridge, so ranges always match.

| Ch | GDTF attribute | Notes |
|----|----------------|-------|
| 1 / 2 | `MediaFolder1` / `MediaContent1` | named sets "Bank 001" … "Bank 254", "Slot 001" …, snap |
| 3 | `Playmode` | sets No change, Play, Pause, Stop, Clear, Play once, Reserved; snap |
| 4 | `Dimmer` | opacity; reacts to the grand master; highlight 255 |
| 5 | `VideoSoundVolume1` | default 255 |
| 6 | `Control1` (Loop) | sets Off / On; snap |
| 7 | `Control2` (Fade time) | 0–25.5 s |
| 8–11 | `XYZ_X`, `XYZ_Y` | default centre |
| 12–13 | `Scale_XYZ` | default 100 % |
| 14–15 | `Rot_Z` | default 0° |
| 16 | `VideoSaturation` | default 128 (100 %) |
| 17 | `VideoBlendMode` | one named set per Caspar blend mode; snap |
| 18–25 | `Blade1A` … `Blade4A` | crop left, top, right, bottom |

Defaults are the neutral values above, so a freshly patched fixture shows the clip as it is once the dimmer is up. Bank, slot, transport, loop and blend snap (no fading through intermediate values). GDTF DataVersion 1.1; the fixture type ID stays the same across versions.

## Behaviour

- **Debounce:** bank, slot and transport zone must be stable together for N ms (`debounceMs`, default 100), so intermediate values do not fire the wrong clip.
- **Edge triggering:** actions happen only on change. Bank/slot 0 and transport "no change" keep the previous value.
- **New clip (bank/slot change):**
  - transport = play → `PLAY ch-l "clip" [LOOP] [MIX n]`,
  - transport = play once → `PLAY ch-l "clip" [MIX n]` + `LOADBG ch-l EMPTY [MIX n] AUTO`,
  - transport = pause → `LOAD ch-l "clip" [LOOP]` (frozen first frame),
  - stop / clear / not set yet → `LOADBG ch-l "clip" [LOOP] [MIX n]` (ready, invisible).
- **Transport:**
  - → play: `RESUME` when this clip is paused; `PLAY ch-l` (background → foreground) when it is waiting in the background with the current loop/fade settings; otherwise `PLAY ch-l "clip"`,
  - → pause: `PAUSE` (only while playing),
  - → stop: `STOP`,
  - → clear: `CLEAR`,
  - → play once: as play, then the fade-out is armed (see below).
- **Play once** (fade in → play to the last frame → fade out), e.g. for key & fill on a DeckLink card:
  - the clip is played without `LOOP`, with `MIX n` from the fade time channel,
  - then `LOADBG ch-l EMPTY MIX n AUTO`: Caspar starts the fade to empty by itself n frames before the end, so the fade-out ends on the last frame (fade time 0 = cut to empty after the last frame),
  - a playing clip switched from play to play once stops looping (`CALL ch-l LOOP 0`) and gets the fade-out armed; from play once to play the fade-out is disarmed (`LOADBG ch-l EMPTY`) and the loop channel applies again,
  - pause / resume keep the armed fade-out; the fade-out length is the fade time at the moment it was armed,
  - to play the same clip again, go through stop (or select another slot) and back to play once.
  - Key & fill itself is set in Caspar's `casparcg.config` (DeckLink consumer `<keyer>external</keyer>`), not in the bridge.
- **Opacity gate** (layers with `controlMixer: true`): opacity works like a dimmer on a media server: at 0 the clip does not run.
  - play / play once with opacity 0: a playing clip gets `PAUSE` (it stands still on the current frame); a newly selected clip gets `LOAD` (waits on its first frame),
  - opacity above 0 → `RESUME`: the clip continues from where it stood,
  - the gate is debounced together with bank, slot and transport, so a cue that selects a new clip and raises the dimmer starts only the new clip,
  - an armed play once fade-out stays armed while the clip is held,
  - the Layers tab shows such a layer as "Held · opacity 0".
- **Loop:** applied when a clip is loaded; changing it on a loaded clip sends `CALL ch-l LOOP 0|1`.
- **Fade time:** used as a `MIX` transition when a clip is played. Converted to frames using the channel's frame rate, read with `INFO` on connect (`fallbackFps` if unknown).
- **MIXER:** opacity, volume, position + scale (`FILL`, around anchor 0.5 0.5), rotation, crop, saturation and blend mode are sent only when they change. Crop is sent as `MIXER ch-l CROP left top right bottom` (edges, 0 0 1 1 = no crop); crops that overlap collapse to an empty area. While a MIXER update waits in the queue, newer DMX values replace it (latest wins). After every (re)connect the full MIXER state is sent again.
- **sACN:** multicast and unicast. The highest-priority source wins; several sources with the same priority are merged HTP. Preview packets, out-of-order packets and start codes other than 0 are ignored. Source timeout is configurable (default 2.5 s); "stream terminated" removes a source at once.
- **Art-Net:** ArtDmx, broadcast and unicast, port 6454. Universe = 15-bit port-address (Net·256 + Sub-Net·16 + Universe). Sources (by IP) are merged HTP. Source timeout default 10 s, because Art-Net repeats unchanged data only every ~4 s.
- **DMX signal loss:** per layer `onSignalLoss`: `Hold` (keep the state) or `Clear` (`CLEAR` the layer).
- The bridge tracks the layer state it set itself and does not read it back from Caspar, so manual changes on the same layer can put it out of sync.
- Commands produced while Caspar is disconnected are dropped (not queued). The connection is retried every 2 s.

## Media index

- Loaded with `CLS` on connect.
- A trigger for a missing bank/slot → one `CLS` and a retry.
- Planned (step 5): `CLS` polling every 3–5 s, `FileSystemWatcher` when the media folder is reachable, a "Rescan" button. Index changes do not affect clips that are already playing.

## Installation

Download `CasparBridge-<version>-x64.msi` (and the `.gdtf` fixture for the desk) from [Releases](https://github.com/sledzik1984/casparcg-sacn-artnet/releases) and run it.

- Installs to `Program Files\CasparCG DMX Bridge` (per machine, needs administrator rights) with a Start menu shortcut.
- Self-contained: no .NET installation needed. Windows 10/11 x64.
- Adds a Windows Firewall exception for the application, so incoming sACN / Art-Net (UDP) is not blocked.
- A newer MSI replaces the installed version. The configuration in `%AppData%\CasparBridge` is kept on upgrade and uninstall.
- The MSI is not code-signed yet, so Windows SmartScreen may warn on first run.

## Building

Every push and pull request is built by GitHub Actions ([`.github/workflows/build.yml`](.github/workflows/build.yml)): tests, self-contained app, MSI (downloadable from the workflow run as an artifact). Pushing a tag `v1.2.3` also publishes a GitHub release with the MSI (`v1.2.3-beta.1` → pre-release).

Locally (needs the .NET 8 SDK; WiX is restored from NuGet):

```
dotnet test CasparBridge.sln
dotnet publish src/CasparBridge.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:Version=1.2.3 -o artifacts/publish
dotnet build installer/CasparBridge.Installer.wixproj -c Release -p:Version=1.2.3 -o artifacts/msi
```

## Application (WPF)

```
dotnet run --project src/CasparBridge.App                     # or run CasparBridge.exe from the build output
dotnet run --project src/CasparBridge.App -- --minimized      # start in the notification area
dotnet run --project src/CasparBridge.App -- --config my.json # another config file
```

- The bridge starts at once with the saved configuration (`%AppData%\CasparBridge\config.json`, created on first start).
- **Layers:** per layer the DMX signal (tooltip: sources and priorities), input, Caspar layer, bank/slot, clip, state (playing / paused / loop / fade-out armed), transport and the last command with Caspar's answer.
- **Media:** the bank/slot index from `CLS` with duration and fps, naming issues, and a Refresh button.
- **Settings:** Caspar host/port, sACN network interface, ports and timeouts, and the layer list (add / remove / edit). "Apply and restart" validates, saves the file and restarts the bridge; "Revert" drops the edits.
- The header shows Caspar, DMX input and media status; the tray icon has the same colour (green / amber / red).
- Closing the window keeps the bridge running in the notification area; Exit is in the tray icon menu. A second start opens the window of the running instance.
- Logs: `%AppData%\CasparBridge\logs\app-*.log`.

## Command line (headless, test sender)

```
dotnet run --project src/CasparBridge.Cli                     # bridge; config: %AppData%\CasparBridge\config.json (created on first start)
dotnet run --project src/CasparBridge.Cli -- run --config my.json [--verbose]
dotnet run --project src/CasparBridge.Cli -- send --universe 1 --values 1,2,20                   # test sender: bank 1, slot 2, play
dotnet run --project src/CasparBridge.Cli -- gdtf [--out file.gdtf]                              # GDTF fixture of one layer
dotnet run --project src/CasparBridge.Cli -- send --protocol artnet --universe 0 --values 1,1,20,255,255,0,10,w32768,w32768,w16384,w32768
```

In `--values`, plain numbers are bytes and `wN` is a 16-bit value (two channels). Logs go to the console and `%AppData%\CasparBridge\logs\bridge-*.log`; `--verbose` also shows MIXER commands. The CLI and the application read the same config file; run only one of them at a time, because both listen on the same UDP ports.

Example `config.json`:

```json
{
  "caspar": { "host": "127.0.0.1", "port": 5250, "fallbackFps": 25 },
  "sacn": { "interfaceAddress": null, "port": 5568, "sourceTimeoutMs": 2500 },
  "artNet": { "port": 6454, "sourceTimeoutMs": 10000 },
  "layers": [
    { "name": "Layer 1", "protocol": "Sacn", "universe": 1, "startAddress": 1,
      "casparChannel": 1, "casparLayer": 10, "debounceMs": 100, "onSignalLoss": "Hold", "controlMixer": true }
  ]
}
```

## Stack

- C# / .NET 8. WPF for the UI (dark theme, no third-party UI libraries; WinForms only for the tray icon).
- sACN and Art-Net: own implementation (parsers, shared priority/HTP merger, UDP receivers).
- AMCP: own TCP client (text protocol).
- Configuration: JSON in `%AppData%`.
- Logging: Serilog, file (and console in the CLI).

## Repository layout

```
├── src/
│   ├── CasparBridge.Amcp/        # AMCP client, CLS parser
│   ├── CasparBridge.Dmx/         # sACN + Art-Net receivers, DMX merger
│   ├── CasparBridge.Core/        # media index, layer controller, MIXER mapping, engine, config
│   ├── CasparBridge.App/         # WPF application: status, media index, settings, tray icon
│   └── CasparBridge.Cli/         # headless runner + test sender
├── installer/                    # WiX v5 MSI (Package.wxs)
├── .github/workflows/            # CI: build, test, MSI, release on tag
└── tests/
    └── CasparBridge.Tests/
```

## Roadmap

1. ✅ AMCP client + `CLS` parser + bank/slot index (tested against sample responses).
2. ✅ sACN input, one layer, bank + slot + transport.
3. ✅ MIXER parameters (opacity, volume, position, scale, rotation; 16-bit), loop, fade time, Art-Net, play once with fade-out.
4. ✅ Several layers / Caspar channels, WPF application (status, media index, configuration, tray icon).
5. Automatic index refresh (polling + watcher).
6. ✅ GDTF fixture (grandMA3): generated, attached to releases, export from the app.
7. ✅ Installer (MSI, WiX) / self-contained single-file publish, built by GitHub Actions.

Later:

- AMCP client: frame multi-line `201` responses (`INFO <channel>-<layer>` returns XML), currently not used by the bridge.
- Art-Net discovery (ArtPollReply), for desks that send only to discovered nodes.
- sACN per-address priority (start code 0xDD).
- Re-sync layer state after a Caspar restart.

## Verified

- [x] `CLS` format for sub-folders: `/` separator, no extensions, upper case, space-separated fields (`"001_TEST/001_CLIP"  MOVIE  <size> <yyyyMMddHHmmss> <frames> 1/30`).
- [x] CasparCG version: 2.5.1 (`ec38d94 Stable`). Responses: `200` = data lines + empty line, `201` = one line, `202` = no data, `400 ERROR` + a line echoing the command.
- [x] `INFO` returns one line per channel: `1 720p5000 PLAYING`.
- [x] Transport channel ranges (see the channel map).
- [x] MIXER defaults on 2.5.1: `FILL 0 0 1 1`, `ANCHOR 0 0`, `ROTATION 0`, `OPACITY 1`, `VOLUME 1`, `CROP 0 0 1 1` (edge coordinates).
- [x] Live test (step 3): `ANCHOR`/`FILL`/`ROTATION`/`OPACITY`/`VOLUME` from 16-bit and 8-bit channels, `PLAY … MIX n`, `CALL … LOOP 0|1` on a playing clip, `PAUSE`/`RESUME`, Art-Net input on a second layer.
- [x] `LOADBG <ch-l> EMPTY MIX <n> AUTO` starts the fade-out on its own before the end of the clip; the layer ends with a transparent `color` producer.
- [x] Play once through the bridge: `PLAY … MIX 50` + `LOADBG … EMPTY MIX 50 AUTO` fades in, plays and fades out ending on the last frame; play → play once on a looping clip (`CALL LOOP 0` + arm) and back (`LOADBG … EMPTY` + `CALL LOOP 1`): the clip loops again and does not fade out.
- [x] `CLS` needs the media scanner; without it Caspar answers `501 CLS FAILED` (after ~4 s).
- [x] `INFO <channel>-<layer>` returns `201 INFO OK` followed by multi-line XML of the whole channel.
- [x] A channel whose only consumers are `screen` (default `vsync false`) and `system-audio` has no clock and plays clips several times too fast (measured about 6×). With `<screen><vsync>true</vsync></screen>` playback runs in real time. A DeckLink consumer clocks the channel on its own.

## Open questions

- [ ] `PLAY` on a busy layer when the slot changes: cut vs fade (now: fade time channel, 0 = cut).
- [ ] Number of channels and layers to control.
- [ ] GDTF import checked on a real grandMA3.
