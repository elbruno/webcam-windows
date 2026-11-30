# Webcam Viewer (WebcamWindows)

[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-blue.svg)](https://microsoft.com/windows)
[![Target Framework](https://img.shields.io/badge/.NET-11.0%20WinForms-purple.svg)](https://dotnet.microsoft.com/)
[![Version](https://img.shields.io/badge/Version-0.7-green.svg)](https://github.com/elbruno/webcam-windows/releases/tag/v0.7)
[![License](https://img.shields.io/badge/License-MIT-orange.svg)](LICENSE)

A tiny Windows tray application that shows one or two webcams in a clean, resizable window, including picture-in-picture.
Originally built to use the **Blackmagic ATEM Mini Pro** USB-C output (set to Multiview) as a simple, always-visible webcam window, without all the extra UI and clutter of typical webcam/streaming software.

![Screenshot](assets/screenshots.png)

The app is written in C# using Windows Forms, OpenCvSharp and DirectShow.

## New in 0.7: optimized .NET 11 build

- Uses .NET 11 runtime async and non-composite ReadyToRun compilation.
- Includes the .NET runtime and native dependencies in one Windows x64 executable.
- Preserves the camera safeguards, FPS controls, and settings introduced in version 0.6.

ReadyToRun precompiles managed code but still uses the JIT. Native AOT is not supported by Windows Forms, and the achievable camera FPS remains dependent on hardware and drivers.

## New in 0.6: safer camera capture

- Single- and dual-camera capture run on background workers with per-device ownership guards.
- Choose a 15, 30, or 60 FPS target. The default remains 30 FPS, and the camera driver may not honor the request.
- Diagnostics show measured and reported FPS, frame counts, capture timing, and recent in-memory camera events.
- Camera format validation, settings persistence, and cleanup of camera and UI resources have been hardened.
- The Windows x64 download is a self-contained executable that can be copied without separate application DLLs.

The viewer cannot interrupt a camera driver blocked inside a native operation. It keeps the device reserved and reports a prolonged stop rather than opening it concurrently. FPS diagnostics are estimates and do not guarantee sensor cadence or prevent driver/kernel failures.

## Two cameras, one window

Keep your main camera large and your second angle in a movable, resizable inset, or use side-by-side and vertical layouts.

- Explicit **One camera / Two cameras** choices in `Camera Mode`.
- Independent camera and resolution selection for each feed.
- Saved layouts, camera selections, resolutions, and picture-in-picture placement.
- Independent capture sessions so a failed camera does not stop the other feed.
- Resolution-change recovery in single-camera mode, with failed cameras available for retry.

### Side by side

![Two cameras displayed side by side](assets/two-cameras-side-by-side.png)

### Picture-in-picture

![Main camera with a movable second-camera inset](assets/two-cameras-picture-in-picture.png)

Both layouts were tested in version 0.5 with a Sony ZV-E10 and a USB Camera. Versions 0.6 and 0.7 have simulated test coverage but still need a physical-camera retest.

## Download and run

Download [WebcamWindows.exe from release 0.7](https://github.com/elbruno/webcam-windows/releases/download/v0.7/WebcamWindows.exe), copy it to a writable folder, and run it on Windows x64.

Version 0.7 requires an x86-64-v2 CPU, including SSE4.2 and POPCNT. The previous [.NET 10 release, version 0.6](https://github.com/elbruno/webcam-windows/releases/tag/v0.6), remains available.

The executable includes the .NET runtime and native application dependencies. Native files are extracted to the user's temporary directory when needed. Settings are saved next to the executable as `WebcamWindows.json`.

When updating an existing installation, back up and keep its `WebcamWindows.json`, and replace only `WebcamWindows.exe`. The PDB file is optional.

Right-click the video area or tray icon to select `Camera Mode`. For two cameras, choose `Primary Camera`, `Secondary Camera`, and `Camera Layout`. In picture-in-picture mode, drag the inset to move it or its bottom-right corner to resize it.

## Why?

When using an **ATEM Mini Pro** as a USB-C webcam device in **Multiview** mode, Windows just sees it as “a webcam”. Most webcam programs:

- Add a lot of UI and controls around the video  
- Don’t handle aspect ratio nicely in a resizable window  
- Don’t offer an easy tray-based workflow with quick device / resolution switching  

So this project is a minimal viewer that:

- Picks the ATEM (or any webcam) as a standard camera device  
- Shows the feed in a clean, resizable window  
- Can run hidden in the tray and come back with one click  


## Features

- **Simple video window**
  - Single-camera mode or two independent camera feeds in the same window
  - Configurable background, with no controls over the image

- **Multi-camera support**
  - Enumerates all DirectShow video devices (e.g. ATEM, USB webcams, capture cards)
  - Switch cameras from the tray context menu (`Select Webcam`)
  - Use `Camera Mode` to choose one or two cameras. In two-camera mode, choose `Camera Layout` for side by side, vertical stack, or picture-in-picture
  - The last two-camera layout is remembered when switching modes
  - In two-camera mode, select each camera and its resolution independently from the context menu
  - Drag the picture-in-picture view to move it, or drag its bottom-right corner to resize it
  - If a camera fails or disconnects, the other camera continues; refresh or reselect the failed camera to retry
  - In single-camera mode, failed devices are marked as `[ERROR]` and can be reselected or refreshed

- **Resolution management**
  - Uses DirectShow to discover all supported video formats/resolutions
  - Restores the saved resolution when available, otherwise selects the **smallest** available resolution (to keep CPU/bandwidth low)
  - Manual selection of resolution from the `Resolution` submenu
  - Separate “Refresh Resolutions” action if devices change at runtime
  - If a resolution change fails, the app attempts to reopen the previous resolution and reports if recovery also fails

- **Resizable window and Windows Snap**
  - Resize the bordered window or use Windows Snap to place it alongside other windows.
  - The camera image fits the available space without cropping or distorting its aspect ratio. The window stays at the size and position you choose.
  - Choose black, white, or a custom color for the empty space around the image using `Background Color` in the context menu. The choice is saved.

- **Tray icon & context menu**
  - Always-visible tray icon with context menu:
    - `Select Webcam`
    - `Resolution`
    - `Camera Mode`, plus `Camera Layout` and primary and secondary camera and resolution menus in two-camera mode
    - `Camera Frame Rate`
    - `Refresh Webcams`
    - `Enable / Disable Webcam`
    - `Background Color`
    - `Full Screen`
    - `Always on Top`
    - `Minimize to Tray`
    - `Webcam Diagnostics`
    - `Exit`

- **Window modes**
  - **Borderless mode**: double-click the video area to toggle bordered ↔ borderless
  - Use bordered mode for window-edge resizing and Windows Snap layouts.
  - **Full screen mode**: use `Full Screen` in tray menu (on current monitor)
  - **Always on top**: optional, via tray menu

- **Minimize / close behavior**
  - On minimize, window hides and webcam can be disabled to free the device
  - Optional **“Minimize to Tray”**:
    - Clicking the window “X” hides to tray instead of exiting
    - Double-click tray icon to restore and re-enable webcam

- **Settings persistence**
  - Automatically saves configuration options to `WebcamWindows.json` on settings change or exit.
  - Automatically restores camera selections and resolutions, layout and picture-in-picture placement, background color, window modes (borderless/fullscreen), "always on top", and "minimize to tray" states on startup.

- **Diagnostics & troubleshooting**
  - Context menu item `Webcam Diagnostics` opens a dedicated diagnostics window showing OpenCV, DirectShow, and OS details, alongside active webcam status and troubleshooting advice.
  - Enables viewing a complete table of supported pixel formats and frame rates for the selected device.

- **Small touches**
  - Current time `[HH:mm:ss]` is shown in the window title bar alongside active webcam name and version.
  - Title updates to indicate when the camera is "[DISABLED]".


## Tech stack

- **Language / UI**: C# + Windows Forms  
- **Video capture**: OpenCvSharp  
- **Device & format enumeration**: DirectShowLib  
- **Target OS**: Windows x64 (10/11 recommended); .NET 11 requires an x86-64-v2 CPU, including SSE4.2 and POPCNT support

## Development

Build and run the automated tests on Windows with the .NET 11 SDK:

```powershell
dotnet test WebcamWindows.sln
```

The camera session tests use simulated captures and do not access physical cameras.

The app opts in to .NET 11 runtime async. The publish profile also uses non-composite ReadyToRun compilation to precompile application code while retaining the tiered JIT. This is not Native AOT: Windows Forms does not support the trimming required by Native AOT. Neither option guarantees higher camera FPS; camera and driver performance must be measured on the target hardware.

For the two-camera lifecycle review, prioritized reliability fixes, FPS/memory options, and hardware qualification plan, see the [performance, security, and stability audit](docs/audits/2026-11-29-performance-security-stability.md). The audit does not establish the application as the cause of a Windows blue screen.

Create the self-contained Windows x64 executable:

```powershell
dotnet publish .\WebcamWindows\WebcamWindows.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:PublishReadyToRun=true -p:PublishReadyToRunComposite=false `
  -o .\publish\WebcamViewer-0.7
```

Copy `publish\WebcamViewer-0.7\WebcamWindows.exe` to a writable folder. Build outputs and local camera settings are not committed to Git; the executable is provided as a release asset.

## Limitations / Notes

- **Camera permissions**: In Windows Settings, open **Privacy & security > Camera** and enable both camera access and access for desktop apps. Close other apps using the camera, then use `Refresh Webcams` to retry.
- **Two-camera compatibility** – simultaneous capture depends on the camera drivers and available USB bandwidth. Some devices cannot be used together or while another application holds them.
- **Unresponsive drivers** – a camera driver that never returns from a capture call can delay releasing that device. The other camera and the application remain responsive.
- **No audio** – video-only viewer, no audio capture.  
- **Not a virtual camera** – does not create a virtual webcam device; it just shows the real device in a window.  
- **Device in use** – while this app has the webcam open, other apps may not be able to use the same device.

