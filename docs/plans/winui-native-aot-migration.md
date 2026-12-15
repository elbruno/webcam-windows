# WinUI 3 and Native AOT migration plan

**Status: Native AOT preview with the WinForms feature set.** The WinForms application is unchanged and remains the default. The separate [WinUI preview](../../WebcamWindows.WinUI) shows one or two Media Foundation cameras in four layouts with zoom, focus crop, picture-in-picture, a tray icon, window modes, and a Direct3D 11 compositor. The published preview has passed synthetic-video, simulated-camera, and input-driven tests, plus one redirected physical camera. Physical-camera, clean-host, real-GPU, and performance qualification are open; see the [qualification report](../winui-preview-qualification.md).

## Goal and decisions

Make WebcamWindows a faster, smaller, lower-resource Windows camera viewer without losing its single-camera, dual-camera, focus, tray, or window behavior.

- Build a C# WinUI 3 replacement alongside the existing WinForms application.
- Use true Native AOT, distinct from the existing ReadyToRun release.
- Use AOT-compatible generated Windows interop for Media Foundation and Direct3D 11. Introducing a C++ bridge requires a separate decision.
- Prioritize a portable x64 ZIP containing the executable and required DLLs, without an installer or preinstalled application runtimes.
- Preserve Windows 10 and Windows 11 compatibility where the selected toolchain permits; verify the exact supported builds before publishing requirements.
- Preserve Balanced/30 FPS defaults and existing saved choices. Eco and Smooth are opt-in.
- Keep WinForms as the default and compatibility release until the replacement passes functional, memory, startup, and performance gates.

WinUI 3 is a UI choice, not proof of better performance. Native AOT can reduce managed startup and runtime overhead, but does not remove Windows App SDK native dependencies or guarantee lower total process/GPU memory. Measure capture, rendering, UI framework, and publishing changes separately.

## Existing behavior to preserve

The current pipeline already uses background capture, a latest-frame handoff, reusable native buffers, a bounded three-bitmap pool per session, cropping before bitmap conversion, selective pre-downscaling, and independent preview FPS settings.

Camera format information is already cached under device ownership. Hide/minimize requests camera release and stops preview/title timers; restoring resumes enabled cameras. A blocked native operation can delay release, and the device remains reserved until its owner exits.

Remaining opportunities include the shared source FPS setting, source reads that continue before preview conversion is skipped, the CPU bitmap/display path, synchronous settings writes during zoom, and deployment size. Do not reimplement protections that already exist or remove identity checks to shorten startup.

## Target structure

| Component | Responsibility |
| --- | --- |
| Existing `WebcamWindows` | WinForms/OpenCV compatibility application and comparison baseline. Retain existing bitmap ownership and driver safeguards. |
| New `WebcamWindows.Core` | Typed settings and migration, crop/layout geometry, per-camera profiles, capture-mode contracts, device ownership/lifecycle policy, and diagnostic data. No WinForms, XAML, Bitmap, or OpenCV dependencies. |
| New `WebcamWindows.Media` | C# generated interop, Media Foundation discovery/capture, bounded frame ownership, Direct3D resources, and camera composition. |
| New `WebcamWindows.WinUI` | Thin WinUI shell, compiled bindings, preview host, tray/window integration, settings commands, and Native AOT publishing. References Core and Media, never the legacy executable. |
| Tests | Reuse current regression scenarios, isolate pure logic from UI fixtures, and add focused native-interop and published-AOT coverage. |

Keep composition explicit. Do not add runtime plugins, reflection-based service discovery, a browser shell, a large UI toolkit, or a capture sidecar.

## Work items and dependencies

| ID | Deliverable | Prerequisites |
| --- | --- | --- |
| qualify-toolchain | Reproducible Windows/.NET/WinUI/AOT toolchain and supported OS matrix. | None |
| capture-baseline | Current Release functional and performance baseline. | qualify-toolchain |
| prove-aot-stack | Published portable WinUI Native AOT camera/rendering prototype. | qualify-toolchain |
| extract-shared-core | Shared contracts, geometry, settings, and ownership policy without WinForms regressions. | capture-baseline, prove-aot-stack |
| implement-efficiency | Independent source profiles, coalesced settings saves, lean UI updates, and accurate diagnostics. | extract-shared-core |
| implement-media-capture | Full Media Foundation mode negotiation and independent sessions. | implement-efficiency |
| implement-gpu-preview | Bounded Direct3D crop/scale/composition and explicit fallback paths. | implement-media-capture |
| implement-winui-parity | Compact WinUI shell with existing viewer interactions. | implement-gpu-preview |
| harden-native-aot | AOT-safe production bindings, serialization, interop, and dependencies. | implement-winui-parity |
| package-portable | Verified portable Native AOT ZIP and separate compatibility download. | harden-native-aot |
| qualify-replacement | Functional, resource, latency, driver, OS, and artifact qualification. | package-portable, capture-baseline |
| document-and-promote | Document results; change the default release only when gates pass. | qualify-replacement |

## Toolchain, baseline, and feasibility

The standalone [Native AOT probe](../../prototypes/WinUI.AotProbe) uses .NET 11, Windows App SDK WinUI 2.7.2, and CsWin32 0.3.371 with the Windows x64 C++ linker. It is not part of the WinForms solution or its release. Publish it on Windows with:

```powershell
dotnet publish .\prototypes\WinUI.AotProbe\WinUI.AotProbe.csproj -c Release -r win-x64 `
  -o '.\publish\WinUI AOT probe'
```

Run `WinUI.AotProbe.exe` from that folder, keeping all files together. For a smoke test, pass `--smoke-test` followed by a writable result-file path and wait for the process to exit. `EnableMsixTooling` is required to include the application's compiled XAML resource index in the unpackaged folder; it does not change the app to packaged deployment.

The published executable loaded compiled XAML from a path with spaces, enumerated video devices through Media Foundation, and submitted a synthetic frame through a WinUI `SwapChainPanel` using Direct3D 11. Media Foundation found zero camera devices on the test host. The probe does not open devices or exercise frame callbacks. Clean-host deployment, live capture, and comparable resource measurements are still required.

The standalone WinUI preview builds on that probe. `WebcamWindows.Core` holds the testable logic (settings and legacy import, layouts, zoom and crop, picture-in-picture geometry, format selection, device leases). The preview uses a generated COM callback, one outstanding asynchronous Media Foundation read per camera, a three-buffer latest-frame mailbox, and a Direct3D 11 compositor on its own render thread with device-loss recovery. It negotiates a user-selected resolution and frame rate per camera, shows one or two cameras in four layouts, and covers focus crop, zoom, picture-in-picture, tray, window modes, and settings import. The default pipeline uses Media Foundation RGB32 conversion and a CPU upload; `--pipeline gpu` converts NV12 or YUY2 in a shader. Zero-copy capture was not adopted. The [package smoke test](../../scripts/Test-WinUIPreview.ps1) and the [interaction test](../../scripts/Test-WinUIInteraction.ps1) use local video files and simulated cameras. See the [README](../../README.md#winui-3--native-aot-preview) for build and run commands and the [qualification report](../winui-preview-qualification.md) for measurements and open items.

- Verify the .NET SDK, Windows SDK, Native AOT native linker prerequisites, WinUI build tools, and approved package access. Pin supported stable Windows App SDK and compatible C#/WinRT and C#/Win32 versions.
- Check .NET, Windows App SDK, native dependencies, and Windows servicing requirements together. A compile target is not the minimum runtime OS; Windows App SDK's minimum alone does not establish application compatibility.
- If preserving Windows coverage requires changing the .NET target or support boundary, make that an explicit decision.
- Run the existing tests and preserve a reproducible current-commit Release baseline. Do not compare a feature-rich replacement only against an older release.
- Measure launch-to-interactive, launch-to-first-frame, CPU, private bytes, working set, GPU memory/utilization, app-side frame age, pacing, and total deployed/download bytes.
- Separate first-launch effects from repeat launches without changing machine-wide power or timer settings.
- Prove compiled XAML, tray/window interop, Media Foundation enumeration, an asynchronous capture callback, native sample ownership, Direct3D presentation, and settings serialization in a published Native AOT prototype.
- Verify raw COM callbacks as well as WinRT projections, including HRESULT handling, reference counting, apartment/thread requirements, and exception boundaries.
- Run the prototype from a relocated folder on clean qualifying Windows installations without .NET or Windows App Runtime preinstalled.
- Keep JIT and Native AOT comparison profiles separate. Do not combine the existing ReadyToRun settings with Native AOT.
- Stop at a failed feasibility gate rather than silently introducing C++, disabling AOT, or suppressing the underlying diagnostic. A blank XAML window or successful build is not proof that camera interop works.

## Shared logic and settings migration

- Extract reusable logic from `CameraViewSettings.cs`, `DualCameraViewer.cs`, and `CameraDeviceLeaseManager.cs`. Keep GDI bitmap pooling and display adapters in the legacy project.
- Define source modes with resolution, native pixel subtype, rational frame rate, and required native metadata rather than only display strings.
- Introduce typed, versioned settings and a source-generated `JsonSerializerContext`. Preserve size/dimension validation, explicit load/save errors, and atomic replacement.
- Import `WebcamWindows.json` without modifying it. Initially save WinUI settings beside its executable under a distinct filename to preserve rollback.
- Carry forward selected devices, enable state, source/preview rates, crops, resolutions, layouts, PiP placement, background, borderless/fullscreen/topmost, and tray preferences.
- Map the old shared source FPS to each saved camera. Preserve missing-device settings until explicitly changed.
- Verify DirectShow-to-Media-Foundation identity mapping against actual symbolic links. Do not use enumeration order or guess among duplicate friendly names; request reselection when ambiguous.

## Efficiency controls

- Make source mode/FPS per-camera and independent of preview FPS. Changing one camera must not restart the other.
- Preserve Balanced/30 FPS intent and saved quality choices. Eco offers 10/15 FPS previews and an appropriate lower-cost advertised source mode when explicitly applied. Smooth requests 60 FPS only where supported.
- Select source resolution with both visible size and retained crop detail in mind. Do not sacrifice a focused subject's source pixels merely because the window is small.
- Compare compressed and uncompressed modes on actual devices. MJPEG is not always cheaper to decode, and lower preview FPS does not necessarily reduce USB traffic.
- Crop, pan, preview-rate changes, and ordinary resizing must not reopen or renegotiate the camera. Source-mode changes remain explicit profile/mode operations.
- Keep requested and negotiated modes/rates separately; surface adjusted or rejected requests. Accepted setters do not prove sensor FPS.
- Coalesce gesture/settings updates, snapshot settings before background work, serialize writes through one ordered writer, and flush on exit. Prevent stale writes from overwriting newer state and report failures.
- Avoid menu rebuilding for intermediate gesture events. Make the title clock optional and avoid unchanged title updates.
- Replace high-frequency empty presentation polling with bounded, coalesced notifications where measured beneficial. Keep lifecycle/error reporting and a low-cost stall watchdog independent of frame arrival.
- Preserve at most one pending UI notification and latest-frame delivery, with no unbounded callback/frame queue or reuse of surfaces still being displayed.

## Media Foundation capture

- Enumerate stable device identities and cache native modes under device ownership; invalidate on explicit refresh or relevant device changes.
- Negotiate a complete supported media type and verify the actual type. Keep each camera's capabilities and settings independent.
- Use independent asynchronous sessions so one failed or blocked camera does not stall the healthy camera.
- Preserve cancellation generations, stale-open rejection, one owner per device, and ownership until native release actually completes.
- Record timestamps, delivery cadence, formats, fallback state, and bounded recent events. Distinguish app timestamps, device timestamps, and physical sensor-to-display latency.
- Handle permissions, device-in-use, disconnect, sleep/resume, media-type changes, read failures, and delayed shutdown explicitly. Offer retry/reselection instead of tight retry loops.
- Cancellation and timeouts do not terminate blocked native calls. Never force-dispose from a competing thread or open another backend while its prior owner is stopping.
- Use documented Windows codec paths. Do not bundle OpenCV/FFmpeg with the new AOT application; retain the separate compatibility app for unsupported devices.

## Direct3D preview

- Use supported Media Foundation/Direct3D 11 device-manager and surface interop for GPU color conversion, crop, scale, and PiP/side-by-side/vertical composition.
- Host a swap chain through WinUI's native preview interface. Respect UI-thread attachment, rendering synchronization, composition scale, aspect ratios, and high-DPI coordinates.
- Bound application-owned surfaces and pending work explicitly while retaining the latest frame. Do not claim to bound all driver/decoder allocations.
- Avoid GPU-to-CPU readback on the normal path. For system-memory samples or unsupported hardware decoding, use bounded reusable buffers and an explicit upload path; not every camera provides zero-copy GPU frames.
- Diagnose software decode/render fallback and expose its resource implications. Do not label fallback as hardware acceleration.
- Handle resize, minimization, display changes, graphics-device loss, and resource recreation with deterministic lifetime coverage.
- Measure rendering/submission separately from assigning UI properties. Submission and app-side age are not physical scanout or sensor latency.
- Respect preview FPS rather than continuously drawing unchanged frames at monitor refresh rate.

## Thin WinUI experience

- Use a compact, video-first window; group advanced format and diagnostic options away from the primary surface.
- Preserve single/dual camera choice, independent selection and modes, all dual layouts, PiP movement/resizing, crop selection, wheel zoom, pan, reset, and fit-to-view.
- Preserve borderless toggle, fullscreen, always-on-top, native resizing/Snap, background selection, tray menu/restore, optional close-to-tray, and enable/disable.
- Implement tray behavior with generated Win32 interop, not WinForms `NotifyIcon`; handle icon/handle disposal and taskbar recreation.
- Add discoverable keyboard equivalents while preserving Escape-to-cancel, accessibility names, high contrast, DPI changes, and keyboard navigation.
- Preserve visible/enabled capture, hide/minimize release and preview suspension, and restore of enabled cameras only. Losing focus alone must not stop capture.
- Use compiled bindings and simple view models. Recording, audio, virtual-camera output, AI filters, browser runtimes, perpetual animations, blur effects, and cloud services are out of scope.

## Native AOT and portable publishing

- Enable Native AOT for the new executable and AOT/trim analysis for shared libraries. Configure compatible C#/WinRT generation and generated COM/PInvoke paths; default interop wrappers are not automatically AOT-safe.
- Use source-generated serialization and bindings; cover managed types crossing WinRT ABI boundaries.
- Keep legacy runtime COM wrappers, WinForms resources, OpenCV, and reflection-dependent discovery outside the AOT graph.
- Review every reachable dependency. Do not root entire assemblies, globally suppress warnings, or dynamically load code to bypass analysis.
- Treat unresolved actionable AOT/trim diagnostics as release blockers. Any external diagnostic requiring an exception needs narrow justification and published-artifact coverage.
- Exercise XAML, bindings, menus, tray callbacks, settings, COM callbacks, restart, and disposal in published Release artifacts. Keep native diagnostic symbols separately.
- Verify operation without .NET installed and without a CLR/JIT deployment payload. Native Windows App SDK dependencies still ship with the app.
- Publish a self-contained, unpackaged x64 folder with all runtime files and resources, then distribute it as a ZIP. Do not promise a zero-extraction single binary or assume `PublishSingleFile` combines with the selected AOT configuration.
- Keep the WinForms compatibility download separate rather than adding it and OpenCV to every new ZIP. A framework-dependent edition requiring preinstalled runtimes is not the primary portable deliverable.
- Verify relocated folders, paths with spaces, standard-user permissions, offline use, camera privacy settings, and explicit errors for unwritable settings.
- Measure both compressed download and total extracted runtime footprint; account for required native dependencies and report symbols separately.
- Document supported Windows builds and any Windows N/media-component requirements. Do not automatically install missing OS features.
- Extend normal Windows build/test automation for legacy regression, shared tests, and actual AOT publishing. Hosted build CI alone does not qualify physical cameras or GPUs.

## Verification and promotion gates

Existing tests must remain green during extraction. Add focused coverage for independent source/preview settings, rational mode selection, unsupported-mode reporting, migration, ordered/debounced writes, shutdown failures, and source-generated JSON.

Use full-size synthetic frame workloads for crop pixels, formats, orientation, row stride, source changes, resizing, bounded ownership, and cancellation during callbacks/rendering. Port key integration scenarios: one camera failing while the other continues, mode transitions, focus persistence, PiP gestures, and visibility suspension. A JIT test runner passing does not establish AOT runtime compatibility.

For architectural comparisons, keep camera modes, scene, window size, DPI, refresh rate, and power conditions identical. Compare current WinForms Release, WinUI JIT, and WinUI Native AOT. Evaluate Eco/profile changes separately because they change the workload.

Cover one/two cameras, full-frame/cropped views, small PiP, supported 15/30/60 FPS modes, compressed/uncompressed modes, repeated resize/hide/restore and reconnect, prolonged preview, and graphics fallback/recovery. Include representative UVC devices and the original ATEM capture-card use case where available; label missing hardware coverage explicitly.

Record repeated-run distributions for CPU, private/working-set/GPU memory, GPU utilization, cold/warm startup and first frame, p95 app-side age/frame intervals, replaced/dropped frames, allocations, handles, and deployed bytes. Do not label reads as sensor FPS or submissions as physically displayed frames.

Promotion requires:

- A fixed measurement protocol and baseline variability established before evaluating results.
- Repeatable CPU improvement without hiding costs in GPU load/power, and lower private-memory/startup costs beyond baseline variability in the agreed representative scenarios.
- No material regression in frame freshness, pacing, camera compatibility, or total memory accounting, including GPU allocations. Unmeasured scenarios are not silently passed.
- A smaller complete portable distribution against an equivalent self-contained baseline, not merely a smaller executable.
- No concurrent opens, use-after-return, steady-state growth in app-owned frame resources, or unbounded UI queues.
- Hide/minimize stopping conversion/presentation and releasing devices when native operations return; restore respecting saved enable state.

If any gate fails, retain WinForms as the default, document the specific metric/device blocker, and improve the replacement. Do not relax the resource-first decision merely to complete the UI migration.

Update the README and architecture/performance documentation with measured results, presets, requested/actual modes, platform requirements, ZIP deployment, compatibility download, and settings migration/rollback. Keep machine-specific details and unsanitized traces out of public documentation; do not record or upload camera frames for benchmarking.

## References

- [WinUI Native AOT support](https://learn.microsoft.com/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-1-6)
- [C#/WinRT source generation and trimming](https://github.com/microsoft/CsWinRT/blob/master/docs/aot-trimming.md)
- [Generated Win32 interop](https://learn.microsoft.com/windows/apps/develop/interop/call-win32-apis)
- [Native AOT requirements and limitations](https://learn.microsoft.com/dotnet/core/deploying/native-aot/)
- [Unpackaged WinUI deployment](https://learn.microsoft.com/windows/apps/package-and-deploy/unpackage-winui-app)
- [App-local Windows App SDK deployment](https://learn.microsoft.com/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)
- [Media Foundation / Direct3D Source Reader](https://learn.microsoft.com/windows/win32/medfound/processing-media-data-with-the-source-reader#hardware-acceleration)

Some deployment documentation makes differing general statements about single-file bundling. The portable ZIP decision avoids that promise; the exact pinned AOT/WinUI combination must still pass the clean-machine publish/run gate.
