[Українська](README.md) · **English**

# gv-rv and gv-live — Modern Client for GeoVision DVR & Archives

Open-source client applications (MIT) for connecting to **GeoVision (up to v8.9.1)** video recorders and servers from modern operating systems, as well as browsing local and SMB video archives.

Built for practical day-to-day work with legacy surveillance setups and large `.avi` archives: live multi-camera view, archive playback with a zoomable daily timeline, motion search across recordings, and automatic index recovery (`idx1`) for damaged `.avi` files.

> **Platform status at a glance:**
> - **Windows 10 / 11 (`win-x86`, .NET 10, WPF):** `gv-live` and `gv-rv` are ready to install via **Releases**.
> - **macOS 15+ (Intel & Apple Silicon) and Linux x64 (.NET 10, Avalonia 12, FFmpeg):** `gv-live.Avalonia` (pilot) and `gv-rv.Avalonia` (in active development) can be built from source or packaged with the included scripts.

---

## Quick Start

### For Users
1. **Download or build:** grab the Windows installer from [**Releases**](https://github.com/andysu/gv-rv/releases) (`gv-rv-setup-v*-win-x86.exe`), or build `gv-live.Avalonia` / `gv-rv.Avalonia` on macOS or Linux.
2. **Connect or open an archive:**
   - **Live view (`gv-live`):** connect to a GeoVision server (ports `4550 / 5550`).
   - **Archive (`gv-rv`):** connect to a server (port `5552`) or open a local / SMB archive folder.
3. **Inspect recordings:** scrub the daily timeline, export clips with **Save Clip...**, or run **Motion Search** to highlight segments with movement.

### For Contributors
1. **Explore the protocol & archive notes:** start in [`docs/`](docs/) to see how GeoVision connections and archive formats work.
2. **Check roadmap items:** see [`TODO.md`](TODO.md) for Avalonia feature parity tasks and remaining improvements.
3. **Build & experiment freely:** the project uses the **MIT license**. Notes in `docs/` also make it practical to port or rewrite cross-platform components in other languages such as Go or Rust.



# gv-rv and gv-live — GeoVision DVR client for Windows, macOS and Linux

First of all, this is a client for connecting to **GeoVision (up to version 8.9.1)** video recorders and servers from current operating systems: live cameras and archive recordings over the network. Opening a local or SMB archive folder is supported as well.

| System | Live view | Archive | How to get it |
|---|---|---|---|
| Windows 10 and 11 | `gv-live` (WPF) | `gv-rv` (WPF) | installer in [**Releases**](https://github.com/andysu/gv-rv/releases) |
| macOS 15 and later (Intel and Apple Silicon) | `gv-live.Avalonia` | `gv-rv.Avalonia` | build from source, `.dmg` with `packaging/macos/package.sh` |
| Linux x64 | `gv-live.Avalonia` | `gv-rv.Avalonia` | build from source, AppImage with `packaging/linux/package-appimage.sh` |

The systems follow the official list for .NET 10, which the applications are built on; Windows 7 and 8.1 are not on that list, so they are not supported. The Windows applications are 32-bit (`win-x86`) and run on 64-bit Windows.

Applications:
- **`gv-live`** (Windows) — live view of the server cameras (ports `4550 / 5550`), automatic connection.
- **`gv-rv`** (Windows) — archive: remote server (port `5552`), local and SMB folders, daily timeline, motion search.
- **`gv-live.Avalonia`** (macOS, Linux) — live view (ports `4550 / 5550`), decoding through FFmpeg; pilot.
- **`gv-rv.Avalonia`** (macOS, Linux) — archive, in development: server (port `5552`) and local folder, cameras and recordings by date, playback, daily timeline, motion search in a local archive, help.

> **About the choice of stack.** From the start the project was planned for Windows only, so the stack was chosen for Windows: .NET, WPF and the 32-bit GeoVision codecs. The macOS and Linux versions were added later on Avalonia and FFmpeg, and for a cross-platform client this stack is not the best fit. If you need such a client, take this project as a base and rewrite it in Go, Rust or another language: the MIT licence allows it, and the protocol and archive format notes are in [`docs/`](docs/).

The project is designed for typical operating conditions:
- **Number of cameras:** adaptive grid (`Auto`) and `1 / 4 / 6 / 8` cameras at once.
- **Archive depth (`gv-rv`):** 1–2 months (tens and hundreds of thousands of short segments).
- **Video format:** `.avi` and the live stream in proprietary codecs (`GeoVision MPEG4` / `GeoVision H.264`).
- **Priorities:** low system load, fast indexing, low live-video latency and running on standard PCs.

> **Download the Windows installer:** a single installer with a choice of components **`gv-rv` / `gv-live`** (`gv-rv-setup-v*-win-x86.exe` and the light update `gv-rv-update-v*-win-x86.exe`) is available in [**Releases**](https://github.com/andysu/gv-rv/releases).

---

## 1. Architecture and stack

- **Windows:** C#, `.NET 10`, WPF (`win-x86`).
- **macOS and Linux:** C#, `.NET 10`, Avalonia 12, frame decoding through FFmpeg (`osx-x64`, `osx-arm64`, `linux-x64`).
- **`x86` architecture on Windows:** the codecs of the GeoVision 8.9.1 era are 32-bit, so the WPF applications are built for **`x86`**.
- **Native decoding on Windows without transcoding:** the standard **GeoCodec 8.9.1** codec package (bundled in the Windows installer) is installed in the system, so `.avi` files play directly through DirectShow / WPF `MediaElement`, read-only with respect to the source archive.

---

## 2. Main features

### Features by platform

Linux and macOS use the same code (Avalonia), so the table compares Windows with Linux/macOS. On macOS there is also the top system menu and a macOS-style sidebar.

| Feature | Windows (`gv-rv`, `gv-live`) | Linux and macOS (`gv-rv.Avalonia`, `gv-live.Avalonia`) |
|---|---|---|
| Archive: server (port `5552`) and local folder | yes | yes |
| Archive: timeline, `1 / 4 / 8` grid, `1/2x`–`8x` speed, keys | yes | yes |
| Archive: motion search in the day's recordings in a local folder | yes | yes |
| Archive: motion marks in watched server recordings | no | yes |
| Archive: saving a fragment (**Save Clip...**) | yes | yes |
| Archive: saving the shown frame as `.png` | no | yes |
| Archive: opening the next fragment from the server in advance | yes (grid 1) | yes (grid 1) |
| Live view: `Auto / 1 / 4 / 6 / 8` grid, tile on the full window | yes | yes |
| Live view: stream quality | `Stream 1 / 2` for all cameras | `HI / LOW` for each tile |
| Live view: motion mark from the server | yes | yes |
| Brightness, contrast, smoothing | yes | yes |
| Filters: deinterlace, 3D DNR, CLAHE, sharpness, shadows, **Night** | live view; in the archive, recordings played from the server while they download | yes |
| Boxes around moving objects | live view; in the archive, recordings played from the server while they download | yes |
| Themes | System, Day, Night, ViewLog (archive) | System, Day, Night |
| Update check | yes (in `gv-rv` and `gv-live`; the installer updates both applications) | yes (each application updates itself; needs `.dmg` / AppImage packages in the release) |
| Password storage | DPAPI | Secret Service / Keychain, fallback: a file readable only by the user |

The missing features were moved in items 85–90 of [`TODO.md`](TODO.md), except the ViewLog theme, which is not planned for Linux/macOS. On Windows the full filter and the boxes for local and already downloaded recordings are not planned: `MediaElement` plays them, and only brightness, contrast and smoothing apply to them.

### Archive, recording tree and recovery of damaged AVI files
- **Fast parallel indexing (`ArchiveIndexer`):** scans folders and file-name metadata on several threads without opening each video at startup.
- **Background check and real duration (`AviRepairService.InspectAvi`):** when a camera/date is opened, AVI headers are read in the background:
  - until the check finishes (or for broken files) the list shows `(?)`, the row is greyed out and cannot be selected, and durations are filled in batches as the background check progresses;
  - incomplete or damaged files are marked with **`!`** in the list;
  - if the `idx1` index is missing or truncated, the player rebuilds the index in a temporary cache before playback.

### Interactive daily timeline
- **Green segment bar** shows the intervals of available recordings for the day using the checked durations.
- **Dynamic scale labels (`DailyTimelineHelper`):** the step and precision of the labels (`HH:mm` or `HH:mm:ss`) adapt to the window width and the current zoom.
- **Zoom and navigation:**
  - **Mouse wheel** — zooms the timeline around the cursor (down to a 1-minute window for picking short clips precisely);
  - **Right mouse button + drag** — pans the zoomed scale left/right;
  - **Double click** or the **`24h`** button — returns to the full day.
- **Cursor legend:** on hover and click a badge with the exact time is shown next to the cursor; over the green bar the legend turns green, shows the exact time, interval and duration of the recording and opens that segment.
- **Motion search (`AviMotionAnalyzer` / `MotionDetector`):** the **Motion Search** button checks that a camera and date are selected, asks for confirmation and analyses the segments of the day (decoding key frames through VFW `msvfw32.dll` + `GeoCodecReg` with a cache in `%LOCALAPPDATA%\gv-rv\motion-cache`, ignoring the OSD and flashes). During the search the day's segments are dimmed and released one by one after processing: without motion they return to the normal colour, with motion they turn orange with a **`●`** badge, an orange strip on the timeline and a **`⏭ Motion`** jump button.

### Player, OSD and GPU video processing
- **Camera grid:** **1 / 4 / 8** camera modes with preloading of the next segment (`PreloadPlayer`) for seamless transitions between clips, and automatic hiding of the GeoVision codec pop-up window (`Defog / Stabilization`) during playback (`CodecDialogSuppressor`).
- **Playback from a remote server (port `5552`):** a segment that is not in the local cache is shown while it downloads (`RemotePlaybackSession`, VFW decoding into a `WriteableBitmap`) without waiting for the whole file; a cached segment plays through `MediaElement`. A jump inside a segment starts from the nearest key frame, and the frames up to the target run through right after download; at `4x`–`8x` only key frames are shown. In the grid each tile has one connection to the server; in single-camera mode a second connection opens the next segment in advance. After 20 failed segments in a row the tile stops.
- **On-screen information (OSD):** camera name in the top-left corner and the current recording date and time in the top-right corner of each tile.
- **Playback speed:** **`1/2x`**, **`1x`**, **`2x`**, **`4x`**, **`8x`**.
- **Picture correction on the GPU (`VideoAdjust.ps` / `VideoAdjustmentEffect`):** a built-in HLSL pixel shader (`ps_2_0`) + `BitmapScalingMode="Fant"` adjusts **Brightness**, **Contrast** and **Smoothing** without extra CPU load (with default settings the shader is switched off).
- **Picture filter and boxes around moving objects:** the **Video** button opens a bar under the grid with the same settings and **Night** / **Reset** presets as the filter panel of the other applications, and the moving object boxes checkbox; the settings are saved. The full filter and the boxes work for recordings played from the server while they download: the application shows these frames itself. Local and already downloaded recordings are played by `MediaElement`, and only brightness, contrast and smoothing (the shader above) apply to them. The boxes are off at `4x` and `8x` and start again after a jump to another moment.
- **Saving the active clip:** the **Save Clip...** button exports the current active segment to a local `.avi` file (rebuilding the index if needed).
- **Themes, languages and updates:** choice of the **System** (follows the light or dark mode of Windows and changes with it without a restart), **Day** (`Light`), **Night** (`Dark`) or **ViewLog** (`ClassicViewLog` — silver body, blue LCD display) theme in the **Theme** list of the top bar; in **ViewLog** mode you return to another theme with the round theme button (moon icon) on the right vertical bar, which opens the theme menu. Live switching between **EN / UK**, saving of user settings, checking for and downloading updates from **GitHub Releases**.

### Updates (Windows)
Both applications, `gv-rv` and `gv-live`, check for updates the same way; the installer updates both. Linux and macOS are described in the next section.
- **Check on startup:** if **Check for updates on startup** is enabled in the update dialog (it is by default; each application has its own setting), the application looks up the latest GitHub release in the background. When a newer version exists, the **Updates** button in the top bar is highlighted and shows **Update vX.Y.Z**; no window opens, and background check errors are not shown.
- **Manual check:** the **Updates** button shows a message that the latest version is installed, a message that the release of a newer version has no installer yet, an error text, or a dialog with the new and current versions and the **Open Releases Page**, **Download & Install** and **Later** buttons.
- **What is downloaded:** the lite package `gv-rv-update-v<Version>-win-x86.exe`, or the full `gv-rv-setup-v<Version>-win-x86.exe` if the release has no lite package. The full one is also taken when the PC lacks the x86 `.NET 10 Desktop Runtime` or the GeoVision codecs (`vidc.GEOX`, `vidc.GMP4`, `vidc.G264`): the lite package does not contain them, and the update dialog says what is missing. The file is saved to `%TEMP%\gv-rv-updates\` (progress is shown, the download can be cancelled). The release version comes from its tag (`vX.Y.Z`); drafts and pre-releases are not considered.
- **Installation:** `gv-rv` starts the downloaded installer and closes. The installer asks for administrator rights, closes running `gv-rv` and `gv-live`, and does not start them after installation. The lite package started manually on a PC without `.NET 10 Desktop Runtime (x86)` offers to download the full installer of the same version from GitHub Releases (its checksum is compared with the one recorded at build time) and runs it; in silent mode it only reports that the full one is needed.
- **Limitations:** the installer checksum and digital signature are not verified before it is started; release data is read from GitHub web pages rather than the GitHub API, so a change to those pages may stop the check.

### Updates (Linux and macOS)
Each application, `gv-rv.Avalonia` and `gv-live.Avalonia`, checks for and installs its own updates. An update is offered only when the latest GitHub release has a package for this application and system: `<gv-rv|gv-live>-v<Version>-osx-x64.dmg`, `...-osx-arm64.dmg` or `...-linux-x64.AppImage`. Until the release has that package, the application reports no update.
- **Check on startup:** if **Check for updates on startup** is enabled (it is by default) and a newer version with a package exists, a window opens with the new and installed versions and the **Update** and **Later** buttons. If another dialog is open at that moment, the window waits until it is closed. Background check errors are not shown.
- **Manual check:** **⋯ → Check for updates**, on macOS also **Check for Updates…** in the application menu. Shows the update window or a message: the latest version is installed, the release has no package for this system yet, or an error text. Every one of these windows has the **Check for updates on startup** checkbox.
- **Installation on macOS:** the `.dmg` is downloaded, the application closes, the new `.app` from the image replaces the old one where it is, and the application starts again. If something fails, the old version stays. Without write access to the application's folder, the disk image opens after the download, and the application has to be dragged to Applications by hand.
- **Installation on Linux:** when the application runs from an AppImage, the new AppImage is downloaded, replaces the old file after the application closes, and starts. When it does not run from an AppImage, or the AppImage folder is not writable, the button opens the releases page.
- **Where the files are:** on macOS `$TMPDIR/gv-rv-updates`, on Linux `~/.cache/gv-rv/updates` (owner-only access). The replacement log `update.log` is there too.
- **Limitations:** the package checksum and signature are not verified.

### Live view (`gv-live`, separate application)
- **Separate `win-x86` WPF application** in the solution (`gv-live`), only for watching cameras in real time without loading the archive interface.
- **Protocol and decoding:** connection to the GeoVision server over TCP ports `4550` (control/authorisation/camera list as a bit mask) and `5550` (live video stream, `RemoteLiveClient`), decoding of `GMP4` frames through VFW (`VfwFrameDecoder`) and rendering through `WriteableBitmap` (`Bgr24`) without building up latency.
- **Controls and interface:**
  - choice of **`Stream 1`** (full resolution) or **`Stream 2`** (`320x240`) with an immediate restart of the active cameras;
  - adaptive **`Auto`** grid and fixed **`1 / 4 / 6 / 8`** camera layouts; the camera panel collapses after connection to give the video the whole window; double click on a tile for full screen;
  - OSD over each camera (name, actual resolution, FPS, frame time, status), **System / Day / Night** themes (the **Theme** button opens the menu; System follows the light or dark mode of Windows), **EN / UK** localisation and DPAPI-protected credentials in `gv-live.settings.json`.
  - the **Video Adjust** button opens the same filter panel as in the Avalonia applications: picture filters, the **Night** and **Reset** presets, boxes around moving objects; the settings apply to all tiles and are saved; while anything is on, the button text has the accent colour;
  - when the server reports motion on a camera, the tile gets a green frame along its edge, held for 2 s after the motion ends.

### Live view on Linux and macOS (`gv-live.Avalonia`, pilot)
- **Platform:** `.NET 10`, Avalonia 12 (Fluent theme), frame decoding through FFmpeg (`gv-rv.Media.FFmpeg`). Tested on Linux (Fedora) with a live server; not yet tested on macOS.
- **Main screen with a minimum of buttons:** camera list icon, connection state with a menu (connect / disconnect), grid menu (`Auto / 1 / 4 / 6 / 8`) and the **More** menu (stop all, theme, language). Each icon has a tooltip and a name for the screen reader.
- **Picture quality:** each camera starts at `LOW` (320×240). The `HI / LOW` switch in the tile header is always visible next to the actual resolution; `HI` is the largest picture of the camera (704×576 on the tested cameras). Switching restarts only that tile; the choice is not saved between runs. `HI` is about 1–3.5 MB/s per camera, `LOW` several times less.
- **Motion:** when the server reports motion on a camera, the tile gets a green border; the border stays for 2 s after the motion ends. The motion flag comes from the GeoVision server itself; the application does not analyse frames for it.
- **Tile:** camera number (full name in the tooltip), resolution, frame date and time in a short format (only the time on a narrow tile); the status is shown only on an error or reconnection. The close button appears under the cursor. Double click or `F11` maximises the tile, `Esc` returns to the grid.
- **Themes and language:** System (follows the OS setting, default), Day, Night; EN / UK from the same `Strings.resx` as the WPF `gv-live`.
- **Settings and password:** `gv-live.settings.json` in the settings folder (`~/.config/gv-rv` on Linux, `~/Library/Application Support/gv-rv` on macOS); the password is kept in the system keyring (Secret Service / Keychain), and without one in a `secrets.json` file readable only by the user.
- **Fonts:** Material Symbols Rounded (icons, only the glyphs in use) and Noto Sans from Google Fonts, embedded in the application.

### GNOME (both Avalonia applications)
- **Theme and accent:** the System theme changes at once with the GNOME light or dark style. Action buttons and the frame marker on the timeline use the system accent colour; if white text on it reads worse than 4.5:1 (the marker — worse than 3:1 against the background), the same hue is taken darker or lighter. The same applies on macOS and Windows.
- **Toolbar:** flat buttons as in GNOME header bars (highlight under the cursor, no borders); the window title bar is the system one.
- **Application menu and taskbar:** `packaging/linux/*.desktop` files and icons in `packaging/linux/icons/hicolor/` (PNG 16–256 px). The window class equals the application ID (`io.github.andysu.GvRv`, `io.github.andysu.GvLive`), so GNOME shows the name and icon for an open window. Installing these files is part of packaging (item 65 in [`TODO.md`](TODO.md)).
- **Wayland:** Avalonia 12 runs on Linux through X11, in a Wayland session through XWayland.

### Archive on Linux and macOS (`gv-rv.Avalonia`, in development)
- **Done:** main screen in the same style as `gv-live.Avalonia` (icons and menus); opening a local archive folder or a GeoVision server (port `5552`, dialog with a connection check); camera list and the recording tree of the selected camera by date with segment durations and marks for damaged files; `1 / 4 / 8` grid; System / Day / Night themes, EN / UK.
- **Playback:** double click on a recording starts all visible cameras from that moment; after the end of a recording the camera's next recording of the day opens. In grid 1 a server recording read to the end opens the next one at once on the tile's second connection (paused), so the switch goes without the picture stopping: on 9 transitions the picture stood still 0.33–1.1 s without it and 0.05–0.07 s with it. Bar under the grid: −10 s, play / pause, stop, +10 s, speed `1/2x`–`8x`, position in the segment and the time of the shown frame. Keys as in WPF: `Space`, `← / →` (with `Shift` — 60 s), `↑ / ↓` — speed, `1 / 4 / 8` — grid.
- **One pipeline for folder and server:** recordings from a local folder and from the server play through `RemotePlaybackSession` and the FFmpeg decoder. For original files the time of each frame is taken from the recording itself, so the date and time on the tile match the recording time even with an uneven frame rate. Local recordings show all frames at `4x` and only key frames at `8x`; recordings from the server show only key frames from `4x`.
- **Saving a recording:** archive source menu → **Save...** (`Ctrl+S`; on macOS `Cmd+S` and the File menu) writes the recording shown for the main camera to `.avi`, like the **Save...** button on Windows: a server recording is downloaded first (or taken from the cache), a damaged local file is repaired first. The saving state is shown next to the archive name; an error opens a separate window. The **Save recording** button on the playback bar after the speed does the same — the whole recording, no selection.
- **Saving a frame:** the **Save frame** button next to it (on macOS also in the File menu) saves the frame shown for the main camera as `.png` at the frame's own size, as on screen: with the picture filter and the boxes of moving objects. The name is the camera and the frame time: `Cam01_2026-12-14_08-47-50.png`.
- **Timeline:** above the playback bar — the recordings of the main camera for the selected day and the marker of the shown frame. A click opens that moment on all visible cameras; the mouse wheel zooms around the cursor; right button with drag or horizontal scrolling (touchpad, `Shift`+wheel) pans the zoomed timeline; double click or the **24h** button returns the whole day. Under the cursor — the time and the bounds of the recording.
- **Settings:** the same `gv-rv.settings.json` as the WPF `gv-rv`, in the platform settings folder; the last archive folder opens at startup. The server password is kept in the system keyring.
- **Motion search:** the **Motion Search** button checks all recordings of the selected camera for the day (local folder only; for a server the button is disabled). Server recordings are checked for motion while they play, from the shown key frames (the same samples and detector, no extra traffic), and marked the same way; the result is kept between runs (`motion-cache/remote`) when motion was found or the recording was watched from the start to the end. The button shows progress, a second press stops it. Recordings with motion are marked ● in the tree, motion is shown as a top strip on the timeline; **Next motion** opens the next moment with motion. Results are cached and not computed again.
- **Real-time video enhancement (both Avalonia applications):** the button with three sliders in the toolbar opens the filter panel, which can be switched on and off in real time:
  - **remove line-by-line stripes (`Deinterlace`)** — one field of the frame is kept, the other is rebuilt only where combing from motion is visible; real horizontal lines are not shifted;
  - **denoise / deflicker (`3D DNR`)** — blending with the previous frame; the threshold comes from the difference between frames, so motion and sudden changes of light are not smeared;
  - **local contrast (`CLAHE 8×8`)** smoothed over time, so the brightness does not jump between frames;
  - **contour sharpness** with a threshold from the frame noise level, shadow lift, brightness, contrast and smoothing;
  - the **Night** preset: on 8 recordings at 704×576 the picture is 32–56 brightness levels (out of 255) brighter, and the flicker between frames is 0.25–0.59 of the original.

  Processing runs on a background thread (`VideoFilterWorker`), separately for each tile: the interface does not wait for the filter, and if the filter falls behind, the newest frame is shown. **Night** takes about 5 ms per 704×576 frame on one x86-64 core.
- **Boxes around moving objects (both Avalonia applications):** a checkbox at the bottom of the same panel. Moving objects (a person, a car) get an amber box with a dark edge. The search is separate from the picture filters and runs on the same background thread, about 1.5 ms per 704×576 frame (`MotionObjectDetector`): the background of each pixel is learned over a few seconds, a change of light over the whole frame gives no boxes, and the text areas at the top and bottom of the frame are not analysed. Branches in the wind, snow and night noise are mostly filtered out: a box appears when the object was found in 4 frames in a row and is dense enough. An object that stops becomes background in about 20 s and its box disappears. In the archive the search starts again after a jump to another moment and is off at 4x and 8x.
- **macOS (both Avalonia applications):** top system menu (`File`, `View`, `Playback`, `Window`, `Help` with `Cmd+...` shortcuts) and a split-view layout with a translucent sidebar (`AcrylicBlur`).
- **Damaged recordings:** a recording cut off during recording plays from the frames it contains; the duration in the tree and on the timeline follows those frames.
- **Help:** menu **⋯** → **Help** or `F1`.

---

## 3. Project structure

```text
gv-rv/
├── gv-rv.sln                           # .NET 10 solution (Debug|x86, Release|x86)
├── gv-rv.xplat.slnf                    # Solution filter without WPF for Linux/macOS (Core, Media.FFmpeg, Imaging, UI.Avalonia, both Avalonia applications, Tests)
├── global.json                         # SDK version (.NET 10)
├── Directory.Build.props               # Current build version (<Version>)
├── build.ps1                           # Tests, publish (win-x86, EN/UK) and the Inno Setup installer
├── docs/
│   ├── archive-format.md               # Local GeoVision 8.9.1 archive format
│   ├── remote-http-ws-protocol.md      # HTTP + WebSocket protocol specification (port 80)
│   ├── remote-live-protocol.md         # Live View protocol specification (ports 4550 / 5550)
│   └── remote-viewlog-protocol.md      # Remote ViewLog protocol notes (port 5552)
├── installer/
│   └── gv-rv.iss                       # Inno Setup 6 configuration
├── prereqs/                            # Dependency cache for the offline installer (gitignored)
│   ├── codecs/                         # GeoCodec 8.9.1 (GeoCodecReg)
│   ├── dotnet/                         # .NET 10 Desktop Runtime (x86)
│   └── vcredist/                       # VC++ 2008 Redistributable (x86)
├── gv-rv.Core/                         # Core (net10.0): models and services
│   ├── Models/                         # ArchiveSegment, AppSettings, AppThemeMode, GridLayoutMode etc.
│   └── Services/
│       ├── AppPaths.cs                 # Settings folder: Windows — application folder, Linux — ~/.config/gv-rv, macOS — ~/Library/Application Support/gv-rv
│       ├── AppSettingsStore.cs         # Saving settings
│       ├── ArchiveIndexer.cs           # Fast multi-threaded archive scan
│       ├── ArchiveSessionController.cs # Grid, dates, speed (0.5x–8x)
│       ├── AviHeaderValidator.cs       # Quick RIFF/AVI header check
│       ├── AviMotionAnalyzer.cs        # Motion analysis of AVI key frames (VFW; on Linux/macOS — any IVideoFrameDecoder) with a disk cache
│       ├── PlaybackMotionRecorder.cs   # Motion of a server recording from the shown frames, and a cache of these results
│       ├── AviMuxer.cs                 # Builds a valid RIFF/AVI from /rpb video frames
│       ├── AviVideoReader.cs           # Header and frames of an AVI video stream (Probe decode, tests)
│       ├── AviFrameIndex.cs            # AVI frame positions from segment headers and the time of each frame from the recording
│       ├── LocalAviFrameSource.cs      # Local AVI as a frame source for RemotePlaybackSession
│       ├── AviRepairService.cs         # Duration inspection and idx1 repair of broken AVI files
│       ├── CodecDialogMatcher.cs       # Recognises the Defog/Stabilization codec dialog
│       ├── CodecDialogSuppressor.cs    # Closes the codec dialog (ID 2106) in gv-rv, gv-live and Probe avikeys
│       ├── DailyTimelineHelper.cs      # Dynamic scale, zoom/pan, hit-test of green segments
│       ├── GeoBlowfishCipher.cs        # Blowfish LE encryption of check_user authorisation packets
│       ├── GeoVisionFrameNormalizer.cs # GeoVision frame → standard stream: GMP4 (archive, 5552) and GAVC (H.264: live stream and archive)
│       ├── GeoVisionFileNameParser.cs  # Parses cameras and timestamps from GeoVision paths
│       ├── GitHubUpdateService.cs      # Checks GitHub releases, picks the application's package for the platform, downloads it
│       ├── WindowsUpdatePrerequisites.cs # Whether x86 .NET 10 and GeoVision codecs are present (otherwise the full installer)
│       ├── IocpFrameCodec.cs           # IOCPLink framing, GVNetHeader and SYSTEMTIME
│       ├── IVideoFrameDecoder.cs       # Interface of a frame decoder to BGR24 (VfwFrameDecoder, test stubs)
│       ├── KeyFrameMap.cs              # Known and predicted key frames of a segment, read start for a jump
│       ├── LocalDirectoryArchiveSource.cs # Reads local/SMB archives
│       ├── MotionDetector.cs           # Brightness grid, OSD exclusion and motion intervals
│       ├── PlaybackClock.cs            # Playback clock: speed, pause, jump
│       ├── ProgressiveAviWriter.cs     # Frame-by-frame AVI writing to .part, idx1 and headers on completion
│       ├── RemoteHttpArchiveClient.cs  # HTTP client of the GeoHttpServer index (/webcam_login, PlayBack)
│       ├── RemoteViewLogArchiveSource.cs # IArchiveSource implementation for a remote server
│       ├── RemoteWsPlaybackClient.cs   # WebSocket /rpb client downloading frames into a local AVI
│       ├── RemoteViewLogClient.cs      # Native Remote ViewLog TCP client (port 5552, RSA, AVI, sliding window of frame requests)
│       ├── RemoteFrameSource.cs        # Frame source of a remote segment for the playback session (port 5552)
│       ├── RemotePlaybackSession.cs    # Segment playback (server while downloading or a local file): buffer, decoding, speeds
│       ├── SharedTaskRunner.cs         # One shared task per key (shared segment download)
│       ├── RemoteLiveClient.cs         # Live View live video client (ports 4550 / 5550)
│       ├── RemoteLatencyProbe.cs       # Ping measurement (ICMP/TCP RTT) and adaptive timeouts
│       ├── SecretProtector.cs          # Server password encryption with Windows DPAPI
│       ├── SecretStores.cs             # ISecretStore: Windows — DPAPI, Linux — Secret Service (secret-tool), macOS — Keychain, fallback — 0600 file
│       ├── TimelineService.cs          # Fast O(log N) segment lookup by time
│       ├── UpdateInstaller.cs          # Installs an update: Windows installer, .app replaced from the .dmg (macOS), AppImage replaced (Linux)
│       ├── VfwFrameDecoder.cs          # Streaming VFW frame decoder (msvfw32.dll -> BGR24)
│       └── VideoKeyFrameDetector.cs    # Key frame detection in MPEG-4 / H.264 streams
├── gv-rv.Media.FFmpeg/                 # Frame decoder through FFmpeg (net10.0, Linux/macOS): FfmpegFrameDecoder -> BGR24
├── gv-rv.Imaging/                      # Picture processing without UI (net10.0): shared by the Avalonia and WPF applications
│   ├── FramePixels.cs                  # Filter options and BGR24 -> BGRA frame conversion with brightness, contrast, shadows
│   ├── RealtimeVideoFilter.cs          # Picture filters: line-by-line stripes, 3D DNR, CLAHE, sharpness, tone
│   ├── MotionObjectDetector.cs         # Moving object search: background model, motion areas, boxes between frames
│   └── VideoFilterWorker.cs            # Filters and object search on a background thread for one tile
├── gv-rv/                              # WPF client (net10.0-windows, win-x86, EN/UK)
│   ├── Effects/VideoAdjustmentEffect.cs# WPF ShaderEffect (brightness, contrast, smoothing)
│   ├── Shaders/VideoAdjust.hlsl(.ps)   # Compiled HLSL pixel shader (ps_2_0)
│   ├── Localization/Loc.cs             # Localisation switch (EN / UK)
│   ├── Resources/
│   │   ├── gv-rv.ico                   # Application and installer icon (256/48/32/16)
│   │   └── Strings(.uk).resx           # EN / UK string resources
│   ├── Themes/                         # DarkTheme / LightTheme / ClassicViewLogTheme / MetroStyles / ThemeManager
│   ├── ViewModels/ArchiveTreeNodes.cs  # Date and segment tree nodes ((?), !, duration)
│   └── Views/
│       ├── CameraTileControl.xaml(.cs) # Camera tile, OSD, preload, GPU shader, filter and boxes for server frames
│       ├── HelpDialog.xaml(.cs)        # Help window for buttons, timeline and hotkeys
│       ├── MainWindow.xaml(.cs)        # Main window, timeline, video control bar
│       └── RemoteConnectDialog.xaml(.cs) # GeoVision server connection dialog (Remote ViewLog, port 5552)
├── gv-live/                            # Separate WPF Live View client (win-x86, EN/UK)
│   ├── Localization/Loc.cs             # Localisation switch (EN / UK)
│   ├── Resources/Strings(.uk).resx     # EN / UK string resources
│   ├── Themes/                         # DarkTheme / LightTheme / ThemeManager / WindowsAppTheme (Windows mode, shared with gv-rv)
│   └── Views/
│       ├── LiveConnectDialog.xaml(.cs) # Connection dialog (4550 / 5550, DPAPI)
│       ├── LiveTileControl.xaml(.cs)   # Live stream tile (WriteableBitmap, OSD, FPS, filter, motion frame)
│       ├── MotionBoxOverlay.cs         # Boxes of moving objects over the tile picture
│       ├── UpdateDialog.cs             # GitHub update dialog and check messages (shared with gv-rv)
│       ├── VideoAdjustPanel.xaml(.cs)  # Picture filter panel and the moving object boxes checkbox
│       └── MainWindow.xaml(.cs)        # Main window, Stream 1/2 choice, Auto/1/4/6/8 grid
├── gv-rv.UI.Avalonia/                  # Shared by the Avalonia applications: fonts, icons, theme colours, styles, filter panel, boxes
│   ├── AccentPalette.cs                # System accent colour with adjusted brightness for readable text
│   ├── AppIds.cs                       # Application IDs: .desktop file name and window class
│   ├── Assets/Fonts/                   # Material Symbols Rounded (subset) and Noto Sans with licences
│   ├── Icons.cs                        # Icon codes (only those in the embedded subset)
│   ├── Osd.cs                          # Tile OSD texts: camera number, resolution, frame date and time
│   ├── MotionBoxOverlay.cs             # Boxes of moving objects over the tile picture
│   ├── VideoAdjustFlyout.cs            # Picture filter panel and the moving object boxes checkbox
│   ├── MacTheme.axaml, MacStyles.axaml # macOS style: translucent sidebar, buttons and panels
│   ├── MacWindow.cs                    # macOS window layout (full-height sidebar), macOS only
│   ├── MacMenu.cs                      # Shared EN/UK labels and helpers for the macOS top menu
│   ├── UpdateFlow.cs, UpdateTexts.cs   # Update check and the Update / Later window (EN/UK)
│   └── Theme.axaml, Styles.axaml       # Light and dark theme colours, flat toolbar buttons, menu notes
├── gv-live.Avalonia/                   # Live View pilot for Linux/macOS (net10.0, Avalonia 12, EN/UK)
│   ├── App.axaml(.cs)                  # System/Day/Night themes, settings
│   └── Views/
│       ├── ConnectDialog.axaml(.cs)    # Connection dialog (4550 / 5550, password through SecretStores)
│       ├── LiveTile.axaml(.cs)         # Live stream tile (FfmpegFrameDecoder, WriteableBitmap, OSD)
│       ├── MainWindow.MacMenu.cs       # macOS top menu
│       └── MainWindow.axaml(.cs)       # Icons and menus, Auto/1/4/6/8 grid, F11/Esc
├── gv-rv.Avalonia/                     # Archive for Linux/macOS (net10.0, Avalonia 12, EN/UK), in development
│   ├── SegmentInspection.cs            # Whether a local recording is complete and its duration (for a damaged one — by frames)
│   ├── TimelineView.cs                 # Visible timeline range, zoom and pan, click time, legend text
│   ├── ViewModels/ArchiveTreeNodes.cs  # Date and segment tree nodes (duration, damage, motion)
│   └── Views/
│       ├── HelpDialog.axaml(.cs)       # Help (menu, F1)
│       ├── MessageDialog.axaml(.cs)    # Messages and confirmations (motion search)
│       ├── ArchiveTile.axaml(.cs)      # Camera tile: playback through RemotePlaybackSession, OSD with frame time
│       ├── MainWindow.axaml(.cs)       # Source (folder / server), cameras, recordings, 1/4/8 grid, timeline, motion search, playback bar, keys
│       ├── MainWindow.MacMenu.cs       # macOS top menu
│       ├── TimelineRuler.cs            # Daily timeline: recordings, motion, scale, frame marker, mouse
│       └── RemoteConnectDialog.axaml(.cs) # Server connection (port 5552)
├── packaging/
│   ├── linux/                          # .desktop files, icons, package-appimage.sh (AppDir / AppImage), build-ffmpeg.sh
│   ├── macos/                          # package.sh (.app and .dmg), test-update.sh, build-ffmpeg.sh, Info.plist, gv-rv.icns
│   ├── publish-release.sh              # --publish for package.sh and package-appimage.sh: checks and upload of the packages to the release
│   ├── release-retention.ps1           # Which old releases build.ps1 may delete (the newest release of every OS stays)
│   ├── test-release-retention.ps1      # Checks that rule; build.ps1 runs it with the tests
│   └── release-contract.json           # Test and publish commands per platform from which a release is built
├── gv-rv.Tests/                        # Unit tests (net10.0, xUnit)
├── gv-rv.Probe/                        # Separate CLI for checking server connections (80 / 4550 / 5550 / 5552)
├── TODO.md                             # Plan and change log (in Ukrainian)
├── README.md                           # Project documentation (Ukrainian)
└── README.en.md                        # Project documentation (English)
```

---

## 4. Build, tests and hotkeys

### Building the installers (Windows, .NET 10 SDK + Inno Setup 6)
The current version is set in [`Directory.Build.props`](Directory.Build.props) (`Major.Minor.Patch`).
```powershell
# Build the current version (both installers in dist\):
# - dist\gv-rv-setup-v<Version>-win-x86.exe (full: with .NET 10, VC++ 2008 and GeoCodecReg)
# - dist\gv-rv-update-v<Version>-win-x86.exe (light: application update only)
.\build.ps1

# Build with an automatic version bump (Patch / Minor / Major) or an explicit version:
.\build.ps1 -Bump Patch
.\build.ps1 -Version 1.1.0

# Build and publish to GitHub Releases (an old release is deleted only when every OS it has a package for already has
# a newer release, so the newest Windows, macOS and Linux release always stays; packaging/release-retention.ps1):
.\build.ps1 -Bump Patch -PublishRelease

# Or with an explicit path to a local GeoCodecReg folder:
.\build.ps1 -CodecSource "D:\Installers\GeoCodecReg"
```
The two packages:
- **Full (`gv-rv-setup-v<Version>-win-x86.exe`)** — for the first installation on a new PC: lets you install **`gv-rv`**, **`gv-live`** or both into the shared folder `Program Files (x86)\gv-rv`, and installs `.NET 10 Desktop Runtime (x86)`, `VC++ 2008 Redistributable (x86)` and the GeoVision codecs (silent registration through `.inf`) when they are missing.
- **Light (`gv-rv-update-v<Version>-win-x86.exe`)** — contains updated `gv-rv` and `gv-live` files with the same choice of components (no runtimes or codecs). The built-in update from GitHub Releases (`GitHubUpdateService`) looks for the light `gv-rv-update-*` package first and, if there is none, for the full `gv-rv-setup-*`.
- On a PC without `.NET 10 Desktop Runtime (x86)` the light package downloads the full installer of the same version from the release and runs it (`build.ps1` passes the full installer's SHA-256 to the light one). A release that changes the required .NET version is published with the full installer only: `.\build.ps1 -Bump Minor -PublishRelease -FullOnlyRelease` (the built-in update then takes the full package).
- If `gv-rv` is already installed, both installers offer **Update / reinstall** or **Uninstall** (`/UNINSTALL` is supported in silent mode).

Before building the installers, `build.ps1` runs the whole test project `gv-rv.Tests`. It also holds the tests of the Avalonia applications, so the Avalonia and FFmpeg projects are built on Windows too; they do not go into the installer — only `gv-rv` and `gv-live` (WPF) are published.

To run the tests or build the solution by hand:
```powershell
dotnet test gv-rv.Tests/gv-rv.Tests.csproj
dotnet build gv-rv.sln -c Release
```

Linux/macOS (without WPF):
```bash
dotnet test gv-rv.xplat.slnf
dotnet run --project gv-live.Avalonia/gv-live.Avalonia.csproj -c Release
dotnet run --project gv-rv.Avalonia/gv-rv.Avalonia.csproj -c Release
```
Local build of the FFmpeg 9.1 shared libraries for macOS (useful on an Intel Mac where Homebrew has no ready bottles; builds without the external `liblzma` and `libX11` dependencies):
```bash
sudo mkdir -p /usr/local/ffmpeg-9.1 && sudo chown "$(whoami):admin" /usr/local/ffmpeg-9.1
./packaging/macos/build-ffmpeg.sh
```
Building `.app` and `.dmg` for macOS (`gv-rv` and `gv-live`, `osx-x64` by default, with the FFmpeg `.dylib` files embedded in `Contents/MacOS/ffmpeg/` and paths rewritten to `@loader_path`):
```bash
./packaging/macos/package.sh
```
Minimal FFmpeg 9.1 for the AppImage (`linux-x64`): `h264` and `mpeg4` decoders, `libavcodec` / `libavutil` / `libswscale`, LGPL, no external libraries. It is built in a `podman` container with Ubuntu 22.04 (runs on systems with glibc 2.35 or newer); the source from ffmpeg.org is checked against SHA-256. The result, with the licence texts and source details, is `dist/ffmpeg/linux-x64/`:
```bash
./packaging/linux/build-ffmpeg.sh
```
Building `AppDir` / `AppImage` for Linux (`gv-rv` and `gv-live`, `linux-x64` by default):
```bash
./packaging/linux/package-appimage.sh
```
If `build-ffmpeg.sh` has built FFmpeg, it goes into the AppImage (`usr/bin/ffmpeg/`, with the LGPL licence and the source details), and the application uses it before the system one, so FFmpeg is not needed on the system. Without it the build warns and makes an AppImage that uses FFmpeg 9 from the system. `--publish` refuses without the bundled FFmpeg; with it, it also adds the FFmpeg source (`ffmpeg-<version>.tar.xz`, required by the LGPL) to the release.
Running from source needs the FFmpeg 9 libraries on the system (see the `decode` command below). The AppImage with the bundled FFmpeg needs only glibc 2.35 or newer (Ubuntu 22.04+, Debian 12+, Fedora) and OpenSSL (`libssl`, present on any desktop system); both applications were started on Ubuntu 24.04 and Debian 12 without FFmpeg. Avalonia build telemetry is turned off with the `AVALONIA_TELEMETRY_OPTOUT=1` variable.

**Release packages for auto-update.** The Linux/macOS applications offer an update only when the release has a package for their system. Release order: `build.ps1` on Windows creates the `v<Version>` release with the Windows installers; then, on a Mac and on Linux, from that release's commit:
```bash
./packaging/macos/package.sh --publish
./packaging/linux/package-appimage.sh --publish
```
`--publish` adds the built `.dmg` / AppImage files to the existing release (`gh release upload --clobber`). Before building, the script checks that the GitHub CLI `gh` is installed and signed in, there are no uncommitted changes, HEAD is the commit of the `v<Version>` tag on GitHub, the release exists, and the packages are built again in `Release` (`SKIP_PUBLISH=1` or another `CONFIGURATION` are not allowed with `--publish`). Linux needs `appimagetool`. The upload runs after all applications are built; if a build fails, nothing is uploaded. `packaging/macos/test-update.sh` checks on a Mac the replacement of the `.app` from a `.dmg` without publishing: it builds a test program as an "old" and a "new" `.app` and runs a normal update, a damaged `.dmg` and a folder without write access (the applications are not built or changed). The `.dmg` is built for the architecture of the FFmpeg libraries on that Mac: `osx-arm64` cannot be built on an Intel Mac, and on Apple Silicon `RID=osx-x64` needs x64 FFmpeg libraries.

### Log and diagnostics
- **`gv-rv` log:** `%LOCALAPPDATA%\gv-rv\logs\gv-rv-YYYYMMDD.log`, files older than 7 days are deleted at startup. It records startup and version, connections, the index by camera, lookup and opening of segment files, playback states and errors with their text. The login and password are not written to the log. The reason a segment failed is also shown on the tile.
- **`gv-rv.Probe` and `.env`:** copy [`.env.example`](.env.example) to `.env` in the project root and fill in `GVRV_HOST`, `GVRV_PORT`, `GVRV_USER`, `GVRV_PASSWORD`. The `.env` file is not added to Git. Then the `vl5552`, `bench5552`, `par5552`, `play5552`, `find5552`, `get5552`, `live5550` commands are written without the address and credentials (or with `-` in their place):
```powershell
dotnet run --project gv-rv.Probe\gv-rv.Probe.csproj -c Release -- play5552 9 2026-12-07
dotnet run --project gv-rv.Probe\gv-rv.Probe.csproj -c Release -- find5552 9 2026-12-07
```
  `find5552` sends variants of the file lookup request (`0x05/0x08`) and prints the raw server replies.
  `get5552` (port 5552) and `live5550` (live stream) save frames to AVI without decoding and show the FourCC and frame format; they also work on Linux/macOS (`-p:PlatformTarget=AnyCPU`).
  `filtercompare <file.avi> [frames] [folder] [frame]` runs the first frames of a recording (60 by default) through each filter separately and through **Night**, prints measurements (flicker between frames, noise on flat areas, edges, stripes, combing, colour noise, time per frame) to the console and a CSV, and saves one frame of each variant as BMP (the 40th by default, folder `gv-rv-filtercompare` in the system temporary folder). Camera pictures are not added to the repository.
  `motionboxes <file.avi> [frames] [folder] [N]` runs a recording through the moving object search and prints in how many frames there are boxes, the mean and largest number of boxes, how many times a new box appeared and the time per frame; every N-th frame (the 25th by default) is saved as BMP with its boxes.
  `h264diag <file.avi> [libopenh264 | h264] [out.csv | -] [N]` decodes an H.264 recording frame by frame and prints for each frame the size before and after preparation for the decoder, the H.264 units (type, frame number, POC) and the FFmpeg decoder reply; `N` is how many first frames to show with the detailed FFmpeg log. This shows the first frame after which the decoder stops returning pictures.
  `decode <file.avi> [folder] [N]` decodes a file through FFmpeg (`gv-rv.Media.FFmpeg`), shows how many frames were decoded and saves every N-th frame as BMP (the 100th by default). The FFmpeg libraries are looked up in the folder from the `GVRV_FFMPEG_PATH` variable, in the `ffmpeg` folder next to the program, then in the system folders of Linux/macOS. On Linux the system FFmpeg 9 is enough (for H.264 — with `libopenh264`).

### Hotkeys and mouse
- `Space` or **left click on the video** — pause / play
- `←` / `→` — seek by 10 seconds (`Shift + ←/→` — by 60 seconds)
- `↑` / `↓` — increase / decrease speed (`1/2x`, `1x`, `2x`, `4x`, `8x`)
- `1` / `4` / `8` — switch the camera grid (`1`, `4`, `8`)
- `F1` or the `?` button — open help on buttons and controls
- **Mouse wheel on the timeline** — zoom the time scale in / out around the cursor (right button — pan, double click — reset to `24h`)

---

## 5. Licence, third-party components and legal notice

- **Project licence:** the `gv-rv` source code, the HLSL shader (`VideoAdjust.hlsl`), the XAML themes (including the `ClassicViewLogTheme.xaml` styling theme) and the icon [`gv-rv.ico`](gv-rv/Resources/gv-rv.ico) were written from scratch for this project and are distributed under the **MIT** licence (see [`LICENSE`](LICENSE)).
- **GeoVision codecs (`GeoCodec`):** the manufacturer's codecs (`GMP4`, `G264` etc.) are freely available to users of GeoVision equipment. The project only uses them unchanged to decode the user's existing archives. The codecs are not part of the open `gv-rv` code and are not covered by the MIT licence; all rights to them belong to **GeoVision Inc.**
- **FFmpeg and FFmpeg.AutoGen:** `gv-rv.Media.FFmpeg` uses the [FFmpeg](https://ffmpeg.org) libraries (LGPL 2.1 or later) through the [FFmpeg.AutoGen](https://github.com/Ruslan-B/FFmpeg.AutoGen) package (LGPL 3.0). The FFmpeg libraries are loaded dynamically and are not part of the repository.
- **Avalonia:** `gv-live.Avalonia` and `gv-rv.Avalonia` use [Avalonia](https://avaloniaui.net) (MIT).
- **Google Fonts:** [Material Symbols Rounded](https://fonts.google.com/icons) (Apache 2.0, [`LICENSE-MaterialSymbols.txt`](gv-rv.UI.Avalonia/Assets/Fonts/LICENSE-MaterialSymbols.txt)) and [Noto Sans](https://fonts.google.com/noto/specimen/Noto+Sans) (SIL OFL 1.1, [`OFL-NotoSans.txt`](gv-rv.UI.Avalonia/Assets/Fonts/OFL-NotoSans.txt)).
- **Protocol compatibility:** the network protocol notes in `docs/` were made solely for compatibility and interoperability with the user's existing and discontinued equipment.
- **Trademarks:** `gv-rv` is an independent project, not affiliated with, endorsed or supported by **GeoVision Inc.** All product names and trademarks mentioned (*GeoVision*, *ViewLog* etc.) belong to their respective owners and are used only to describe compatibility.
