# Webcam Viewer (WebcamWindows)

[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-blue.svg)](https://microsoft.com/windows)
[![Target Framework](https://img.shields.io/badge/.NET-11.0%20WinForms-purple.svg)](https://dotnet.microsoft.com/)
[![Version](https://img.shields.io/badge/Version-0.7-green.svg)](https://github.com/elbruno/webcam-windows/releases/tag/v0.7)
[![License](https://img.shields.io/badge/License-MIT-orange.svg)](LICENSE)

A tiny Windows tray application that shows one or two webcams in a clean, resizable window, including picture-in-picture.
Originally built to use the **Blackmagic ATEM Mini Pro** USB-C output (set to Multiview) as a simple, always-visible webcam window, without all the extra UI and clutter of typical webcam/streaming software.

![Screenshot](assets/screenshots.png)

The app is written in C# using Windows Forms, OpenCvSharp and DirectShow.

## Focus areas and efficient previews (development build)

- **Focus area > Select focus area...**: drag a rectangle around your subject. Selection is restricted to the camera image, not its letterbox bars. Press Escape to cancel.
- Use the **mouse wheel over the image to zoom**, anchored at the pointer. **Drag a cropped image to pan**. Zoom stops at source-pixel limits; digital zoom does not add detail or change optical focus.
- **Reset view** restores the whole image without changing the preview rate.
- **Bot preset (15 FPS + select area)** changes that camera's preview to 15 FPS and starts manual selection. Cancelling selection leaves the previous crop and the newly selected 15 FPS rate.
- **Fit window to view** explicitly fits the window to the focused image. Side-by-side and vertical layouts fit their combined image proportions; picture-in-picture uses the primary image. It respects monitor work-area limits and is unavailable while maximized or fullscreen.
- Each camera remembers its focus area and preview FPS by device identity, including when moved between primary and secondary slots.
- In picture-in-picture, use the **Move inset header or border** to move the inset and its bottom-right handle to resize it. Dragging its cropped image pans that camera instead.

**Preview Frame Rate** is independent of **Camera Frame Rate**:

- Preview choices (10, 15, 30, and 60 FPS) remain available even when the camera exposes only a fixed sensor/driver rate. Existing settings keep their previous effective preview rate until changed.
- Changing preview FPS or focus does not reopen the device or negotiate another camera format.
- The source rate is still a best-effort driver request. Preview rates are upper targets, limited by source cadence and machine load.
- Native reads continue at the existing source pacing to avoid introducing stale driver queues. Only selected preview frames are converted to display bitmaps, so USB traffic and native decode costs may remain unchanged.

The capture pipeline crops before bitmap conversion, reuses at most three display bitmaps per session, and only pre-downscales when the focused source is at least twice as large as the display in one constrained dimension. Smaller reductions are left to the renderer to avoid costly extra resize work. Buffers being painted are never overwritten by the capture worker.

Hiding or minimizing releases both cameras and stops preview timers. Restoring resumes only cameras that were enabled, without persisting a temporary hide as a user disable. A driver blocked in a native call can still delay release; the device stays reserved until that call returns.

Diagnostics distinguish source FPS, native-read cadence, preview target, conversion counts/timing, display-bitmap allocations, and app-side age of the last presented frame. A driver-reported FPS of zero is shown as unknown. App-side age does not measure sensor-to-screen latency.

For a small subject, start with the Bot preset and keep enough source resolution to retain detail in the crop. Resource savings depend on the driver and window size; lower preview FPS does not guarantee lower camera bandwidth or proportionally lower CPU usage.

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

Camera startup can take several seconds, depending on the driver. The viewer cannot interrupt a camera driver blocked inside a native operation. It keeps the device reserved and reports a prolonged stop rather than opening it concurrently. FPS diagnostics are estimates and do not guarantee sensor cadence or prevent driver/kernel failures.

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

Both layouts were tested in version 0.5 with a Sony ZV-E10 and a USB Camera. The development focus-preview capture pipeline has also been checked with a Sony ZV-E10 and Surface Camera Front, including simultaneous capture, cropped previews, and repeated crop/resize changes. This is not exhaustive driver or device qualification.

## Download and run

Download [WebcamWindows.exe from release 0.7](https://github.com/elbruno/webcam-windows/releases/download/v0.7/WebcamWindows.exe), copy it to a writable folder, and run it on Windows x64.

Version 0.7 requires an x86-64-v2 CPU, including SSE4.2 and POPCNT. The previous [.NET 10 release, version 0.6](https://github.com/elbruno/webcam-windows/releases/tag/v0.6), remains available.

The executable includes the .NET runtime and native application dependencies. Native files are extracted to the user's temporary directory when needed. Settings are saved next to the executable as `WebcamWindows.json`.

When updating an existing installation, back up and keep its `WebcamWindows.json`, and replace only `WebcamWindows.exe`. The PDB file is optional.

Right-click the video area or tray icon to select `Camera Mode`. For two cameras, choose `Primary Camera`, `Secondary Camera`, and `Camera Layout`. In picture-in-picture mode, drag the inset to move it or its bottom-right corner to resize it.

## WinUI 3 / Native AOT preview

The separate Windows x64 preview is a video-first viewer: the picture fills the window, and everything else lives in the right-click menu, keyboard shortcuts, and the tray icon. It runs side by side with the WinForms release and does not change it.

- **One or two cameras**: Single, side by side, vertical, and picture-in-picture layouts. Drag the inset to move it or its corner to resize it. Swap the cameras with `S`.
- **Focus and zoom**: scroll to zoom at the pointer, drag a zoomed picture to pan, and Shift-drag (or **Focus > Select focus area**) to crop to a subject. The view is remembered per camera.
- **Camera control**: independent camera and resolution choice per feed (the smallest resolution is the default), camera and preview frame rates, and **Restart cameras**. A failed camera is marked `[ERROR]` and does not stop the other one.
- **Window**: resize freely, **Fit window to view**, full screen, borderless (`B` or double-click), always on top, background color, and a remembered size and position. High-DPI and mixed-DPI monitors are supported.
- **Tray**: the tray icon has the same menu. Minimizing or closing to the tray releases the cameras, and restoring reopens them.
- **FPS and diagnostics**: `F3` shows each camera's size, format, camera rate, and shown rate, plus the window's present rate and the renderer. **Diagnostics** lists the cameras found and each camera's native and delivered format, with a copy button.
- **Keyboard and accessibility**: everything in the menu has a shortcut (press `F1`), the menu opens from the keyboard (Menu key or `Shift+F10`), and status text is exposed to screen readers. PowerToys ZoomIt reserves `Ctrl+1` to `Ctrl+4`, so the number pad keys work for the layouts as well.

Settings are saved next to the executable as `WebcamWindows.WinUI.json`, or under `%LOCALAPPDATA%\WebcamWindows` when that folder is not writable. On the first run the preview imports `WebcamWindows.json` if it finds one and never modifies it, so the WinForms release keeps working.

The preview has no toolbar, no audio, no recording, and no virtual camera. Camera access for desktop apps must be enabled in Windows, and Windows N editions may need the Media Feature Pack.

### Camera privacy

The WinUI preview processes and displays camera frames on your device. Normal use does not record, save, or transmit those frames, and the viewer does not send telemetry. Camera choices and view preferences are stored locally. An explicitly requested benchmark snapshot writes an image only to the local path you supply.

Extract the entire ZIP into a folder, then run `WebcamWindows.WinUI.exe`. Keep the DLLs and `.pri` files alongside it. The preview does not require a separate .NET or Windows App Runtime installer.

By default the preview asks Media Foundation for RGB32 frames and uploads them to a Direct3D 11 swap chain. `--pipeline gpu` starts the experimental path that captures NV12 or YUY2 and converts it in a shader. Neither path is zero-copy. Measurements, the decision about the GPU path, and the checklist of hardware still to qualify (physical cameras, a real GPU, a clean host) are in the [WinUI preview qualification report](docs/winui-preview-qualification.md). Until that checklist is done, treat this as a preview and keep the WinForms release for production use.

To publish the ZIP and test it from a relocated folder, use a Windows x64 machine with the .NET 11 SDK, Visual Studio C++ x64 build tools, and Windows SDK 10.0.26100.0. Run the tests in an interactive Windows session:

```powershell
.\scripts\Publish-WinUIPreview.ps1
.\scripts\Test-WinUIPreview.ps1
```

The output is `publish\WebcamWindows.WinUI-win-x64-preview.zip`. The smoke test uses synthetic video and simulated cameras, not a physical webcam. It runs 18 scenarios against the relocated package: the native x64 executable, compiled XAML, the four layouts, YUY2 and NV12 on both pipelines, zoomed views and settings import, missing and failing sources, device-loss recovery, the tray, window modes, and remembered window size.

Two more scripts help when changing the preview. `.\scripts\Test-WinUIInteraction.ps1 -AppDirectory <folder>` drives the real window with the mouse and keyboard (zoom, pan, select, picture-in-picture, shortcuts, cursor shapes, the keyboard-only menu), so run it on a machine nobody is using. `.\scripts\Measure-WinUIPerformance.ps1` runs the benchmark over looping synthetic sources and prints capture, shown, and present rates, CPU, and memory. For a memory soak, run `WebcamWindows.WinUI.exe --benchmark RESULT_FILE VIDEO VIDEO --layout side --seconds 600 --soak`: it keeps changing the layout, window size, zoom, and crop while the sources play, and samples memory every 15 seconds.

For maintainers preparing the x64 and ARM64 installers, see the [WinUI installer release checklist](docs/winui-installers.md). The WinForms download and portable WinUI ZIP keep their existing behavior.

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
- **WinUI preview**: C# + WinUI 3, Media Foundation capture, Direct3D 11 rendering, Native AOT (no OpenCV)  
- **Target OS**: Windows x64 (10/11 recommended); .NET 11 requires an x86-64-v2 CPU, including SSE4.2 and POPCNT support

## Development

Build and run the automated tests on Windows with the .NET 11 SDK:

```powershell
dotnet test WebcamWindows.sln
```

The WinUI preview's shared logic (settings, layouts, zoom, picture-in-picture geometry, format choice) lives in `WebcamWindows.Core` and is covered by `WebcamWindows.Core.Tests`.
The camera session tests use simulated captures and synthetic OpenCV images, not physical cameras. They cover crop geometry and pixels, bounded bitmap ownership, preview pacing, settings compatibility, and camera lifecycle behavior.

When checking performance on hardware, compare equivalent source formats, window sizes, and scenes after warm-up. Measure full-frame 30 FPS and focused 15/10 FPS previews, CPU, private memory, native reads, conversions, presented frames, and bitmap allocations. Verify that frame content stays current and that memory stays bounded through repeated crop, resize, and hide/restore cycles. Record the capture backend and distinguish application processing savings from driver/USB costs.

The app opts in to .NET 11 runtime async. The publish profile also uses non-composite ReadyToRun compilation to precompile application code while retaining the tiered JIT. This is not Native AOT: Windows Forms does not support the trimming required by Native AOT. Neither option guarantees higher camera FPS; camera and driver performance must be measured on the target hardware.

For the two-camera lifecycle review, prioritized reliability fixes, FPS/memory options, and hardware qualification plan, see the [performance, security, and stability audit](docs/audits/2026-11-29-performance-security-stability.md). The audit does not establish the application as the cause of a Windows blue screen.

See the [WinUI 3 and Native AOT migration plan](docs/plans/winui-native-aot-migration.md) for the original feasibility probe, preview status, and remaining qualification gates.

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
- **WinUI preview** – a side-by-side preview that is not a replacement yet. It has no audio, recording, or virtual camera, and it has not been qualified on physical cameras, a real GPU, or a clean host. See the [qualification report](docs/winui-preview-qualification.md).

