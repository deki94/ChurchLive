# ChurchLive

Camera switching with an ATEM Mini Pro and streaming the ATEM USB program feed to YouTube.
Architecture proposal: https://claude.ai/artifact/6gzKDZmDMEQ3RBnnmbnEcT

## What the MVP does

- **Camera switching** through the ATEM SDK: click a camera = preview, CUT (Space), AUTO (Enter) with a rate of
  0.5–2 s, "Direct cut" (clicking a camera puts it straight on program), keys 1–4. Tally (red program, green preview).
- **YouTube stream**: ATEM USB (webcam) + audio → H.264 + AAC → RTMPS. The encoder is chosen automatically for the PC:
  Intel QuickSync → NVIDIA NVENC → AMD AMF → Windows Media Foundation → OpenH264.
- **Reliability**
  - The engine (stream) is a separate process. Closing or crashing the window does not stop the stream; the window
    reconnects to it on the next start.
  - Engine crash: the UI restarts it within ~3 s and the stream resumes by itself.
  - Network / YouTube outage: reconnects after 2, 4, 8, 16, 30 s.
  - Stalled output (10 s without data): the pipeline restarts automatically.
  - Missing ATEM USB video: the stream keeps running with a slate (`engine.slateText`). The device is checked every
    15 s in the background, without interrupting the stream, and the real picture returns as soon as it works.
  - Missing audio device: the stream keeps running with silence; recovery works the same way.
  - ATEM disconnected (network): the UI shows a red status and reconnects every 2 s; the stream is not affected.
- **PTZ cameras (Panasonic AW-UE70 and the AW-HE/UE family)** over the HTTP `aw_ptz` interface: joystick (pan/tilt,
  further = faster), zoom slider with the camera's position, speed 1–10, 8 presets per camera (click = recall,
  right-click = save / rename). The PTZ panel controls the camera on **preview** (frame the next shot, then cut); the
  camera buttons in the PTZ header pick one by hand, which also works without an ATEM. Commands keep the minimum interval
  the camera needs (default 130 ms, Settings), a joystick never builds a backlog, and a stop that does not reach the camera
  is repeated until it does. Top bar: green = online, amber = standby, red = not reachable.
- **Live pictures**: every camera tile and the Preview monitor show the camera's network preview (MJPEG over the LAN,
  default Panasonic URL `http://<ip>/cgi-bin/mjpeg?resolution=640&framerate=15`, changeable in the config as
  `preview.mjpegUrlTemplate` or per camera as `cameras[n].previewUrl`). While streaming, the Program monitor shows the
  outgoing picture itself (a 640x360 copy the engine shares through memory on a leaky branch that can not slow the
  stream); when not streaming it shows the program camera's preview. Previews are for the operator only: if one fails,
  the tile says "No picture" and nothing else is affected.
- Look follows the approved design (`design/ui-reference-gemini.png`, result: `design/churchlive-ui-avalonia.png`).
  The ChurchSlide and Audio panels and person tracking are placeholders that come alive in phases 3–4.

## Platforms

The target is **Windows 11**. The UI uses [Avalonia](https://avaloniaui.net/) (MIT), so the same code can later run on
macOS; the video engine (GStreamer) is cross-platform too. A Mac version will need the macOS ATEM SDK, Keychain for the
stream key and macOS video/audio sources. iPad/iOS will be a separate network remote control.

## Install for testing (no build)

Every push to `main` builds an installer:
https://github.com/deki94/ChurchLive/releases/latest → download `ChurchLive-Setup-….exe` and run it.

1. GStreamer does not need a separate install: the installer ships its own copy (without GPL plugins) and the engine
   always uses it, regardless of any other GStreamer on the PC.
2. Install **ATEM Software Control** (the ATEM driver).
3. Start ChurchLive and set the ATEM's IP address (`atem.address`). The installer contains real ATEM support: the build
   compiles the SDK's interface definition (`lib/atem-sdk`), and on first use ChurchLive regenerates the SDK wrapper for
   the ATEM Software Control version installed on the PC (stored in `C:\ProgramData\ChurchLive\atem`), so updating
   ATEM Software Control does not break it.

Configuration, logs and state live in `C:\ProgramData\ChurchLive`.

## Development prerequisites (Windows 11, 64-bit)

| What | Why | Where |
| --- | --- | --- |
| .NET 10 SDK (or Visual Studio 2026 / JetBrains Rider) | build and run | https://dotnet.microsoft.com/download |
| GStreamer 1.28, **MSVC 64-bit runtime**, **Complete** install (development only; the installer bundles it) | video engine | https://gstreamer.freedesktop.org/download/ |
| ATEM Software Control (latest) | ATEM driver and SDK COM library | https://www.blackmagicdesign.com/support |

The engine looks for GStreamer first in the `gstreamer` folder next to itself (that is how the installer ships it),
then via `GSTREAMER_1_0_ROOT_MSVC_X86_64` and in the default folders (`C:\Program Files\gstreamer\1.0\msvc_x86_64`,
`%LOCALAPPDATA%\Programs\gstreamer\1.0\msvc_x86_64`), so no sign-out or restart is needed after installing it.
Visual Studio is not required: the ATEM SDK script only needs Windows PowerShell.

## Build

```powershell
# 1) once: .NET wrapper for the ATEM SDK (without it the app runs with the ATEM simulator)
powershell -ExecutionPolicy Bypass -File tools\gen-atem-interop.ps1

# 2) build (use --no-incremental for the first build after generating the wrapper, so the real ATEM replaces the simulator)
dotnet build ChurchLive.slnx -c Release --no-incremental

# 3) run
src\ChurchLive.App\bin\Release\net10.0-windows\ChurchLive.exe
```

Or run straight from source: `dotnet run --project src\ChurchLive.App -f net10.0-windows`.

If `gen-atem-interop.ps1` cannot find `BMDSwitcherAPI64.dll`, pass the path:
`tools\gen-atem-interop.ps1 -ApiDll "C:\...\BMDSwitcherAPI64.dll"`.

## First-time setup

The configuration is `C:\ProgramData\ChurchLive\churchlive.json` (created on first start; template in
`config\churchlive.sample.json`). The file can be copied to another PC; the stream key has to be entered again
because it is encrypted for that PC.

Open **Settings** (gear icon in the top bar):

1. **ATEM switcher** – the ATEM's IP address (ATEM Software Control → Settings → Network), or the simulator for testing.
2. **Cameras** – names on the buttons, which ATEM input each one is, and the PTZ camera IP (PTZ control and the live
   picture). "Show live camera pictures" turns the network previews off.
3. **Program input** – the ATEM USB video and audio devices (the list comes from the engine; "Search again" re-probes).
4. **Stream** – video bitrate, encoder (automatic by default) and the slate text viewers see while the ATEM picture is
   missing (set it in your congregation's language).
5. **YouTube** – server and stream key. The key is stored encrypted (Windows DPAPI) and is never shown or written to a log.

`ChurchLive.Engine.exe --list-devices` prints the same device names and ids for troubleshooting.

Engine configuration changes apply on the next stream start.

## Test without internet

```powershell
cd src\ChurchLive.App\bin\Release\net10.0-windows
ChurchLive.Engine.exe --output file:C:/temp/test.flv --start
```

Records exactly what would go to YouTube into a file (Ctrl+C stops). The log shows which encoder was chosen.

## Keyboard

| Key | Action |
| --- | --- |
| 1–4 | camera to preview (with "Direct cut" straight to program) |
| Space | CUT |
| Enter | AUTO (mix) |

Buttons never take keyboard focus, so Space never "presses" the last clicked button (e.g. Stop stream).

## Logs

`C:\ProgramData\ChurchLive\logs\app-YYYYMMDD.log` and `engine-YYYYMMDD.log` (kept 14 days). After a problem during a
service, send these files.

## Structure

| Project | Role |
| --- | --- |
| `ChurchLive.App` | Avalonia UI (`ChurchLive.exe`), starts and supervises the engine |
| `ChurchLive.Engine` | separate stream process (GStreamer through a thin P/Invoke layer) |
| `ChurchLive.Core` | ATEM service with reconnect, ATEM simulator, engine supervisor |
| `ChurchLive.Atem` | ATEM implementation with the Blackmagic SDK for Windows (COM on its own STA thread) |
| `ChurchLive.Shared` | configuration, IPC (named pipe, JSON lines), logging, key encryption |

## Verification status

Verified on Windows 11 (i7-1280P): build with the real ATEM SDK, GStreamer 1.28.9, a 20 s recording through Intel
QuickSync with slate and silence. Not yet verified with real hardware:

- ATEM switching through the SDK (method names in the interop library for SDK 11.0.2);
- ATEM USB video and audio capture;
- the UE70's MJPEG preview URL and its picture in the tiles (tested with a simulated MJPEG camera);
- NVIDIA / AMD encoder property names – if one fails, the engine skips it and tries the next; the log says why.

## Licenses

GStreamer (LGPL-2.1, dynamically linked and bundled unmodified; the build removes GPL plugins such as x264, licenses are
in `gstreamer\share\licenses`), OpenH264 (BSD), ATEM Switchers SDK (Blackmagic license, requires ATEM Software Control; `lib/atem-sdk/BMDSwitcherAPI.idl` keeps its
license notice),
Avalonia, CommunityToolkit.Mvvm and Serilog (MIT / Apache 2.0). Details in the architecture proposal, Licenses section.
