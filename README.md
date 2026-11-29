# Webcam Viewer (WebcamWindows)

[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-blue.svg)](https://microsoft.com/windows)
[![Target Framework](https://img.shields.io/badge/.NET-10.0%20WinForms-purple.svg)](https://dotnet.microsoft.com/)
[![Version](https://img.shields.io/badge/Version-0.5-green.svg)](https://github.com/elbruno/webcam-windows/releases/tag/v0.5)
[![License](https://img.shields.io/badge/License-MIT-orange.svg)](LICENSE)

A tiny Windows tray application that shows one or two webcams in a clean, resizable window, including picture-in-picture.
Originally built to use the **Blackmagic ATEM Mini Pro** USB-C output (set to Multiview) as a simple, always-visible webcam window, without all the extra UI and clutter of typical webcam/streaming software.

![Screenshot](assets/screenshots.png)

The app is written in C# using Windows Forms, OpenCvSharp and DirectShow.

## New in 0.5: two cameras, one window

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

Both layouts were tested with a Sony ZV-E10 and a USB Camera. The USB Camera was reported working at its maximum resolution in two-camera mode. Single-camera resolution recovery is covered by simulated tests and still needs a hardware retest.

## Download and run

Download the Windows x64 ZIP from [release 0.5](https://github.com/elbruno/webcam-windows/releases/tag/v0.5), extract **all files** into a folder, and run `WebcamWindows.exe`.

Install the [.NET 10 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/download/dotnet/10.0) first. The download is framework-dependent, not a self-contained runtime.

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
- **Target OS**: Windows (10/11 recommended)

## Development

Build and run the automated tests on Windows with the .NET 10 SDK:

```powershell
dotnet test WebcamWindows.sln
```

The camera session tests use simulated captures and do not access physical cameras.

Create a copy-ready Release folder:

```powershell
dotnet publish .\WebcamWindows\WebcamWindows.csproj -c Release -r win-x64 --self-contained false -o .\publish\WebcamViewer-0.5
```

Copy the entire output folder, including the native OpenCV DLLs. Build outputs and local camera settings are not committed to Git; the published ZIP is provided as a release asset.

## Limitations / Notes

- **Camera permissions**: In Windows Settings, open **Privacy & security > Camera** and enable both camera access and access for desktop apps. Close other apps using the camera, then use `Refresh Webcams` to retry.
- **Two-camera compatibility** – simultaneous capture depends on the camera drivers and available USB bandwidth. Some devices cannot be used together or while another application holds them.
- **Unresponsive drivers** – a camera driver that never returns from a capture call can delay releasing that device. The other camera and the application remain responsive.
- **No audio** – video-only viewer, no audio capture.  
- **Not a virtual camera** – does not create a virtual webcam device; it just shows the real device in a window.  
- **Device in use** – while this app has the webcam open, other apps may not be able to use the same device.

