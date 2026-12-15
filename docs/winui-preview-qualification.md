# WinUI 3 / Native AOT preview qualification report

This report records what was verified for the WinUI preview, what was measured, which design choices were made because of those measurements, and what still has to be checked on real hardware. The WinForms application is unchanged and remains the production build. See the [migration plan](plans/winui-native-aot-migration.md) for the goals and the [README](../README.md#winui-3--native-aot-preview) for usage.

## Verdict

The preview has the WinForms feature set that matters for a multiview viewer (two cameras, four layouts, zoom, focus crop, picture-in-picture, resize and window modes, tray, FPS readout) in a video-first window with no toolbar. It starts, renders, recovers from graphics device loss, and stays within bounded memory in a 10 minute soak under Native AOT.

It is **not yet qualified** as a replacement. Every measurement below comes from a Hyper-V virtual machine with no physical GPU, reached over Remote Desktop, with at most one redirected camera. Physical-camera behavior, real-GPU performance, and clean-host startup are open items for the owner (see the checklist at the end).

## Test environment

| Item | Value |
| --- | --- |
| Host | Hyper-V virtual machine, 16 logical CPUs, no physical GPU |
| Renderer | Direct3D 11 software rasterizer (Microsoft Basic Render Driver) |
| Session | Remote Desktop, 1522x778 at 125% DPI |
| Cameras | None normally; one redirected camera ("Insta360 Link 2", NV12 and H264, up to 3840x2160) was present for part of the work |
| .NET SDK | 11.0.101, Windows SDK 10.0.26100.0, Windows App SDK 2.7.2 |
| Package | `WebcamWindows.WinUI-win-x64-preview.zip`, 27,014,700 bytes, self-contained Native AOT |

The software rasterizer and the Remote Desktop display path limit the shown and present rates (see the variance note below), so those rates say little about what a GPU can do. Do not use them to choose between pipelines on real hardware.

## What was verified

| Area | Method | Result |
| --- | --- | --- |
| Shared logic (settings, layouts, zoom and crop, picture-in-picture, format choice, device leases) | `dotnet test .\WebcamWindows.Core.Tests\WebcamWindows.Core.Tests.csproj -c Release` | 61 of 61 passed |
| WinForms application | `dotnet test .\WebcamWindows.Tests\WebcamWindows.Tests.csproj -c Release` | 63 of 63 passed |
| Package smoke test (Native AOT ZIP, relocated folder) | `.\scripts\Test-WinUIPreview.ps1` | 18 of 18 scenarios passed: single, side by side, vertical and picture-in-picture layouts, zoomed view, legacy settings import, missing source, YUY2 and NV12 on both pipelines, device-loss recovery, two-camera menus, swap and `[ERROR]` marking, tray and lifecycle, window modes, remembered size |
| Real mouse and keyboard input (development build) | `.\scripts\Test-WinUIInteraction.ps1` | 8 of 8 scenarios passed once: wheel zoom, drag pan, select area, picture-in-picture move and resize, shortcuts, cursor shapes, keyboard-only context menu |
| Real mouse and keyboard input (Native AOT build) | same script, run on the ZIP built from a clean clone | 8 of 8 scenarios passed (the same list), so cursor shapes, wheel zoom, drag, and the keyboard menu behave the same under Native AOT. Run through Remote Desktop with injected input, not a physical mouse |
| Clean checkout | Clone the branch to an empty folder, run `.\scripts\Publish-WinUIPreview.ps1` and `.\scripts\Test-WinUIPreview.ps1` | Passed after fixing a missing icon (the `*.ico` ignore rule had hidden `WebcamWindows.WinUI\webcam_78357.ico`) |
| Redirected physical camera | Manual run with the camera present | Correct picture on both pipelines; about 10 to 11 frames per second, which is probably the Remote Desktop camera redirection limit rather than the app |
| Memory soak, 10 minutes, Native AOT | `--benchmark ... --soak` (below) | Bounded; no leak signal |

## Performance measurements

Synthetic AVI sources paced at 25 fps, 8 second runs of the development build (`.\scripts\Measure-WinUIPerformance.ps1 -Seconds 8`). "Capture" is frames delivered by Media Foundation, "shown" is frames the compositor consumed, "present" is swap-chain presents per second. CPU is percent of one core.

| Source | Layout | Pipeline | Capture fps | Shown fps | Present fps | CPU % | Working set MB |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 720p NV12 | single | rgb32 | 24.4 | 5.1 | 5.1 | 23.4 | 178.0 |
| 720p NV12 | single | gpu | 24.6 | 5.6 | 5.6 | 11.7 | 168.9 |
| 720p NV12 | side | rgb32 | 24.1 / 24.3 | 13.5 / 13.6 | 17.2 | 49.7 | 231.8 |
| 720p NV12 | side | gpu | 24.3 / 24.2 | 7.7 / 7.6 | 8.7 | 9.8 | 202.9 |
| 1080p NV12 | single | rgb32 | 23.0 | 23.0 | 23.0 | 81.4 | 186.9 |
| 1080p NV12 | single | gpu | 23.3 | 4.9 | 4.9 | 30.2 | 152.2 |
| 1080p NV12 | side | rgb32 | 22.7 / 22.7 | 8.4 / 8.4 | 9.9 | 85.3 | 247.1 |
| 1080p NV12 | side | gpu | 22.7 / 22.7 | 11.8 / 11.6 | 14.3 | 21.0 | 209.5 |
| 1080p YUY2 | single | rgb32 | 22.3 | 22.3 | 22.3 | 62.2 | 212.6 |
| 1080p YUY2 | single | gpu | 22.6 | 3.5 | 3.5 | 30.7 | 193.6 |
| 1080p YUY2 | side | rgb32 | 22.1 / 21.8 | 12.6 / 12.5 | 15.8 | 100.8 | 325.5 |
| 1080p YUY2 | side | gpu | 22.6 / 22.5 | 10.6 / 10.6 | 13.0 | 20.3 | 257.9 |

Only the capture rate, CPU, and working set are repeatable on this host. The shown and present rates swing widely between identical runs: the same 720p single rgb32 case showed 23.0 fps in an earlier session, 5.1 fps in the run above, and 4.6 fps when repeated immediately afterwards, with no change in capture rate. The 30 second soak runs settled at 10.4 to 10.7 fps in every layout and pipeline. That pattern (a rate that does not follow CPU load, resolution, or pipeline) suggests the virtual display and Remote Desktop are throttling presents rather than the application, but this was not isolated. Treat the shown and present columns as unreliable until the benchmark runs on a machine with a GPU and a local display.

Reading the numbers:

- Capture holds the source rate (22 to 24.6 fps against a 25 fps source) in every run, so Media Foundation reads, the mailbox, and the session threads keep up even when presents do not.
- The GPU pipeline uses half or less of the CPU of the RGB32 pipeline in every case, and about a fifth to a quarter in the side-by-side cases (for example 21.0% against 85.3% at 1080p NV12), because the YUV conversion moves into the shader. On this host the shader still runs on the CPU rasterizer, so it cannot show the real benefit.
- Steady-state managed allocation is about 3 to 4 KB/s while a plain view runs with no layout changes (side rgb32 4 KB/s, side gpu 3 KB/s, single rgb32 3 KB/s in 30 second runs). Frames travel through a fixed three-buffer mailbox, so there is no per-frame managed allocation.

## Soak (Native AOT, 10 minutes)

Two Native AOT viewers ran in parallel against two 720p NV12 files, side layout, with `--seconds 600 --soak`. The soak changes the layout, resizes the window, zooms, crops, and resets every 0.4 seconds (each layout change reopens the Media Foundation sessions), and samples memory every 15 seconds.

| Pipeline | Private memory growth, second to last quarter | Working set growth | Handle growth | Handles over the run | Managed allocation | Present | CPU |
| --- | --- | --- | --- | --- | --- | --- | --- |
| rgb32 | -16.0 MB | -14.9 MB | +2 | 944 to 1015 | 550 KB/s | 10.7 fps | 57.6% |
| gpu | -4.6 MB | -4.7 MB | -7 | 931 to 1002 | 213 KB/s | 10.7 fps | 30.6% |

Both runs exited with code 0. Memory and handle counts rise and fall with the garbage collector and the reopened sessions, then return to the same range; neither trends upward. A shorter 60 second development run had shown private memory and handles climbing, which was warm-up, not a leak. Thread count stayed between 35 and 41.

The allocations here are the cost of the churn itself (reopening sessions and resizing swap chains every 0.4 seconds), which is far more than a person causes.

To repeat it:

```powershell
. .\scripts\New-TestVideo.ps1
New-TestVideo "$env:TEMP\v720.avi" -Width 1280 -Height 720 -Frames 30 -Format Nv12
.\WebcamWindows.WinUI.exe --benchmark "$env:TEMP\soak.txt" "$env:TEMP\v720.avi" "$env:TEMP\v720.avi" `
  --layout side --pipeline rgb32 --seconds 600 --soak
Get-Content "$env:TEMP\soak.txt"
```

`--soak` is accepted only together with `--benchmark`. Benchmark runs never write the settings file.

## Decisions

1. **Keep RGB32 as the default pipeline.** Media Foundation converts to RGB32 and the compositor uploads it. It works with any source format Media Foundation can convert, so it does not depend on the driver exposing NV12 or YUY2 correctly. `--pipeline gpu` stays available as an experimental option because it removes the CPU conversion and used a fraction of the CPU in every measurement; the measurements cannot say which is better on a real GPU, and that comparison decides whether it becomes the default.
2. **Zero-copy capture (Media Foundation with a Direct3D manager) is not adopted.** The plan required a measured win on a real GPU before taking on the extra device-sharing and loss-recovery risk. This host has no GPU, so the gate cannot be passed. Revisit with the benchmark below on a GPU machine.
3. **A dynamic texture pool is not adopted.** Frames are uploaded with `UpdateSubresource` into one texture per tile. With no GPU to measure upload cost on, replacing it would be speculation.
4. **Already implemented from the performance plan:** a dedicated render thread, GPU crop and scale in the compositor, native NV12 and YUY2 capture with shader conversion (`--pipeline gpu`), a three-buffer frame mailbox, and per-camera asynchronous reads with one outstanding read. MJPG cameras are decoded by Media Foundation to NV12 first.
5. **Default resolution is the smallest available format** for each camera, which keeps USB bandwidth low for two cameras on one machine. The user can raise it per camera from the menu.

## Owner checklist

These cannot be done on the VM. Run them on a normal desktop with real cameras and a real GPU, and record the results in this file.

1. **Single physical camera.** Sony ZV-E10 (USB) and an ordinary USB webcam: picture, orientation, the resolution and frame-rate menus, MJPG versus YUY2 versus NV12 formats, and **Restart cameras**.
2. **ATEM Mini Pro.** It is the original multiview use case: confirm 1080p picture, the frame rate shown in the F3 overlay, and that it can be viewed alongside a second camera.
3. **Two physical cameras at once.** Check the Swap command with real devices, per-camera zoom and focus crop memory, per-slot error isolation (unplug one camera and confirm the other keeps running and the failed one shows `[ERROR]`), and USB bandwidth at the default and a higher resolution.
4. **Real GPU benchmark.** Run `.\scripts\Measure-WinUIPerformance.ps1 -Seconds 30` and the 10 minute soak above on the target GPU, for both pipelines. Use the result to decide the default pipeline and whether to build the zero-copy and texture-pool work.
5. **Clean host.** A fresh Windows 11 install with no .NET SDK, no Visual C++ runtime, and no Windows App Runtime: extract the ZIP, run the executable, and confirm it starts. Check Windows N editions for the Media Feature Pack message.
6. **Physical mouse and touch.** The interaction suite injects input and passes under Native AOT on the VM. Confirm the same cursor shapes, wheel zoom, and drag with a real mouse and a trackpad or touch screen.
7. **Mixed DPI and multiple monitors.** Drag the window between monitors with different scale factors, and check borderless, full screen, and the remembered position after a monitor is removed.
8. **Accessibility.** Narrator on the menu and status text, Windows high contrast themes, and keyboard-only use.
9. **Shortcut conflicts.** PowerToys ZoomIt reserves `Ctrl+1` to `Ctrl+4`; the preview also maps the number pad keys. Check other utilities that grab global keys.
10. **Camera redirection over Remote Desktop.** The Insta360 Link 2 delivered about 10 to 11 fps through redirection. Check the same camera locally to separate the redirection limit from the app.
11. **Display throttling.** The shown and present rates varied from 3.5 to 23 fps between identical runs on the VM (see the variance note above). Confirm on a local display that shown and present rates follow the camera rate.
12. **Odd crop sizes with NV12.** Chroma is subsampled, so crops with odd sizes or offsets should be checked visually for edge shifts on the GPU pipeline.

## Out of scope for the preview

Audio, recording, a virtual camera, OpenCV, MSIX packaging, and removing the WinForms application. The WinUI release is a side-by-side preview.
