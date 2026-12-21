# CLAUDE.md – guide for Claude Code

Live production app for church services (working name **ChurchLive**): camera switching through a Blackmagic
ATEM Mini Pro, Panasonic AW-UE70 PTZ control with person auto-tracking, overlay from ChurchSlide, and streaming
to YouTube/Facebook. Runs next to ChurchSlide (github.com/deki94/ChurchSlide) on one Windows 11 laptop.
Operated by volunteers. **A failure during a service is unacceptable.**

## Read first

- Architecture proposal (Claude Doc): https://claude.ai/artifact/6gzKDZmDMEQ3RBnnmbnEcT
- `README.md` – install, build, configuration.
- UI reference approved by Deki: `design/ui-reference-gemini.png`.

## Communication

- Talk to the developer (Deki) in **Slovak**.
- Everything in the repository and the product is **English** (Deki, 2026-12-20): code, comments, commits, docs,
  README, operator UI, installer, log and error messages. Only viewer-facing text that the church configures
  (e.g. `engine.slateText`) is in the congregation's language.

## Platforms

- Target: **Windows 11 x64**. Later possibly macOS (and an iPad remote). Keep platform-specific code behind
  interfaces (`IAtemSwitcher`, encoder/source selection in the engine); UI is Avalonia for that reason.

## Stack

.NET 10 · C# · Avalonia 12 (UI) · CommunityToolkit.Mvvm · GStreamer 1.28 via a thin P/Invoke layer (no
gstreamer-sharp) · Blackmagic ATEM Switchers SDK (COM, Windows) · Serilog · Inno Setup (installer, GitHub Actions).

## Projects

```
src/ChurchLive.App     Avalonia UI (ChurchLive.exe); starts and supervises the engine
src/ChurchLive.Engine  separate process that owns the stream (GStreamer); survives UI crashes
src/ChurchLive.Core    AtemService (reconnect), ATEM simulator, EngineSupervisor (heartbeat, restart)
src/ChurchLive.Atem    ATEM SDK implementation (Windows only); AtemInterop regenerates the SDK wrapper for the
                       installed ATEM Software Control. CI builds the wrapper from lib/atem-sdk/BMDSwitcherAPI.idl
src/ChurchLive.Shared  config, IPC (named pipe, JSON lines), logging, DPAPI secrets
installer/             Inno Setup script; built by .github/workflows/windows-installer.yml
```

## Commands

```
dotnet build ChurchLive.slnx
dotnet run --project src/ChurchLive.App -f net10.0-windows
src/ChurchLive.Engine/bin/.../ChurchLive.Engine.exe --output file:C:/temp/test.flv --start   # local test stream
```

Every push to `main` builds a Windows installer and publishes it as a GitHub release (`v0.1.<run>`).

## Reliability rules

- Nothing on the UI thread may block on network, SDK or GStreamer calls.
- The engine must keep streaming when the UI, ATEM, ChurchSlide or a PTZ camera disappears.
- Engine commands are idempotent; state is re-sent after reconnects.
- Never log stream keys; they are stored only DPAPI-encrypted.
- Avoid GPL dependencies (no x264, no libobs linking, no Ultralytics YOLO). Flag every new license.

## Phases

MVP (ATEM switching + YouTube) → 2 multiview previews, PTZ, presets → 3 ChurchSlide overlay, YouTube + Facebook,
recording, audio → 4 person auto-tracking.

## Current status

- 2026-12-20: MVP v0.1 written. Tested in a cloud container without Windows (engine with test source, crash +
  resume, ATEM simulator, headless UI render). Not yet verified on Windows 11 with real ATEM hardware.
- 2026-12-20: Verified on Deki's Win11 PC (i7-1280P): build with real ATEM SDK, GStreamer 1.28.9, 20 s recording
  via QuickSync (slate + silence, no ATEM attached). Real ATEM switching still untested.
- Engine checks capture devices with separate probe pipelines (SourceProbe): missing devices go straight to
  slate / silence, and recovery is detected without interrupting the running stream.
- Phase 2 started: PTZ (Core/Ptz: PanasonicPtzCamera with paced command queue, simulator, PtzService; PTZ panel
  follows preview). Tested against a fake aw_ptz HTTP server only; real UE70 untested.
- Live pictures (Deki's preview-source decision pending, network option built): App/Video/CameraFeed (MjpegReader ->
  Bitmap.DecodeToWidth off the UI thread) for tiles + Preview monitor; engine `pv_` tee branch -> 640x360 BGRA ->
  PreviewFrameBuffer (shared memory, seqlock) -> App/Video/ProgramFeed for the Program monitor. Errors in `pv_`
  elements turn the preview off instead of failing the stream. UE70 MJPEG URL unverified.
