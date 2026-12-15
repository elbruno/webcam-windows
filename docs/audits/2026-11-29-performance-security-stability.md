# Webcam Viewer: performance, security, and stability audit

Date: 2026-11-29. Reviewed baseline: `7a0a2a9`, version 0.5.

## Executive assessment

**The application cannot currently be identified as the cause of the reported Windows blue screen.** Its camera operations can exercise defective camera, USB, graphics, or Windows drivers, but a managed application hang or native process crash is not itself a kernel bugcheck. Fixing the application issues below reduces avoidable driver interaction and application failures. It does not guarantee protection from a defective kernel driver.

The most important work is stability before higher FPS:

1. Use the background camera-session model in single-camera mode too.
2. Track ownership by physical device across both slots, including sessions still stopping.
3. Correct DirectShow resource cleanup and validate native format metadata.
4. Add persistent diagnostics and explicit handling of blocked native operations.
5. Reduce frame allocations/copies before introducing negotiated 15/30/60 FPS profiles.

**No application code or dependency versions were changed during this audit.** Recommendations are not measured speed improvements.

## Implementation follow-up

The approved low-risk follow-up has since been implemented in the existing OpenCV/WinForms architecture. Single-camera and dual-camera capture now use background `CameraSession` workers, an identity-keyed lease prevents concurrent opens of the same camera, and the newest-frame handoff remains bounded to one bitmap per camera. OpenCV reuses its capture `Mat`; diagnostics now expose captured, taken, presented, and replaced frame counts, capture/conversion duration, measured FPS, frame age, and a bounded in-memory camera-operation log.

The UI reports when a prior native operation has remained blocked for more than five seconds and keeps that camera reserved. This is deliberately not described as interrupting or releasing the native call. DirectShow format blocks and dimensions are bounded and validated, COM/media-type cleanup is guarded, settings are size-limited and primary resolution/FPS values are validated before use, and settings are written through a temporary file. Menu item trees and per-form fonts are also disposed deterministically. Unused WPF build support and the legacy .NET Framework configuration files were removed.

The 30 FPS default is preserved; 15/30/60 FPS choices are available and are checked against cached advertised rates when available. OpenCV receives a best-effort FPS request, but the app does not force an exact DirectShow pixel-format/frame-interval tuple. Driver-reported and measured rates are diagnostic signals, not guarantees of sensor cadence; backend diagnostics record the requested backend, which may be `ANY`. Shutdown also cannot await an indefinitely blocked native call without keeping the process alive. Version 0.6 is distributed as a self-contained Windows x64 executable. No real camera hardware, blue-screen recurrence, production-resolution memory use, or Windows driver behavior has been validated, and this work does not establish that the application caused or can prevent a kernel bugcheck.

Version 0.7 moves to .NET 11 with runtime async and non-composite ReadyToRun. It is not Native AOT because Windows Forms does not support the required trimming. Release verification passed 49 automated tests, both for the regular build and with the managed and native dependencies extracted from the published executable. The bundle contains the .NET and Windows Desktop runtimes; its OpenCV 4.13.0 and FFmpeg native libraries were loaded without opening a camera. Physical-camera performance and driver safety remain unverified.

A separate WinUI 3 Native AOT preview now exists alongside the WinForms release. It does not change the findings below, which describe the WinForms application. Its measurements and open hardware items are in the [WinUI preview qualification report](../winui-preview-qualification.md).

## Scope and original audit verification

Reviewed all application logic in [CameraSession.cs](../../WebcamWindows/CameraSession.cs), [DualCameraViewer.cs](../../WebcamWindows/DualCameraViewer.cs), [Form1.cs](../../WebcamWindows/Form1.cs), [Program.cs](../../WebcamWindows/Program.cs), and [Form1.Designer.cs](../../WebcamWindows/Form1.Designer.cs), plus assembly metadata, project configuration, legacy configuration, publish profile, README, and all three test files. Generated resource/settings plumbing is not a frame-processing implementation.

- Release build and all **23 tests passed**, using the existing xUnit v2/VSTest runner.
- Build used SDK 11.0.100; the tests ran on .NET 10.0.15 for `net10.0-windows`.
- Test binaries were directed outside the repository's normal application output folders.
- No physical camera was opened by this audit. No intentional crash reproduction, driver changes, registry changes, or system configuration changes were performed.
- `dotnet list ... package --vulnerable --include-transitive --no-restore` reported **no vulnerable packages given the current sources**, using the configured package feed.
- This advisory result does not prove that bundled native OpenCV/FFmpeg components, third-party camera filters, or installed kernel drivers have no vulnerabilities.
- Tests use simulated captures. The UI integration fake advertises resolutions such as 320x240 but produces 1x1 bitmaps. Passing tests therefore do **not** validate production-resolution memory consumption, capture throughput, or USB/driver safety.

Validation commands:

```powershell
dotnet test WebcamWindows.Tests\WebcamWindows.Tests.csproj -c Release --no-restore -p:BaseOutputPath=<session-output-directory>\ --logger "console;verbosity=normal"
dotnet list WebcamWindows\WebcamWindows.csproj package --vulnerable --include-transitive --no-restore
dotnet list WebcamWindows\WebcamWindows.csproj package --include-transitive --no-restore
```

### Windows crash evidence

A read-only check of the preceding seven days found an unexpected-restart event (Kernel-Power 41) and an unexpected-shutdown event (6008). The latest event 41 has `BugcheckCode = 0` and zero bugcheck parameters. No event 1001 was returned by that System-log query, and no recent matching minidump was found in the standard minidump directory. The latest available minidump metadata predates this incident. No `volmgr` events were returned in the same period. The installed OS identifies as Windows 11 Enterprise Insider Preview.

**Interpretation:** the restart is recorded, but neither a specific stop code nor a responsible driver is established. Absence of a dump does not rule out a bugcheck. Event 41 alone also permits power loss or a hard hang. No dump contents were read, and personal machine identifiers and raw event records are intentionally omitted here.

For a recurrence, preserve the stop code and a matching dump locally. Have the dump analyzed with WinDbg (`!analyze -v`, stack and loaded-driver inspection), rather than treating the process named in a dump as proof of causation. Configure crash dumps/pagefile with explicit user approval if required. Do not enable Driver Verifier indiscriminately on the daily-use machine.

## How the application worked at the audited baseline

The following describes the baseline reviewed for this audit, not the implementation follow-up above. Finding line numbers refer to the [audited baseline](https://github.com/elbruno/webcam-windows/tree/7a0a2a9) and may not match the current files.

### Startup and discovery

The UI loads JSON settings, creates its tray menu and view panels, and enumerates DirectShow devices on a thread-pool task. Device IDs are retained alongside capture indices. If enumeration throws, discovery opens and reads up to six OpenCV camera indices as a fallback.

### Single-camera mode

`StartWebcam` opens an OpenCV capture with automatic backend selection on the UI thread. It sets an initial resolution/FPS, reads validation frames, discovers formats, restores a saved resolution or selects the smallest available one, then starts a 33 ms WinForms timer.

Each timer tick reads a native `Mat`, converts it to a bitmap, copies that bitmap into a second bitmap, installs the copy as the panel background, and disposes the old image. Open, read, resolution changes, and release can therefore block the UI.

### Two-camera mode

Each slot discovers formats and creates a separate `CameraSession`. Its dedicated long-running worker opens the capture, reads frames, converts to a bitmap, and replaces one pending bitmap under a lock. Replaced pending frames are disposed.

The UI's 33 ms timer takes the newest bitmap from each session and transfers ownership to the corresponding panel. The previous panel image is disposed on the UI thread. Layout changes between side-by-side, vertical, and picture-in-picture rearrange controls without reopening both cameras.

Stopping requests cancellation; disposal waits for the worker. This is safe cooperative ownership, but cancellation is only observed **between** native calls. A native `Open`, `Read`, format operation, or `Dispose` that never returns cannot be interrupted by this token.

## Scan execution checklist

Counts below are case-sensitive **matching source-line counts**, not runtime allocations or verified bugs. Scope: the five application files above plus [AssemblyInfo.cs](../../WebcamWindows/Properties/AssemblyInfo.cs), 3,421 lines. Tests and generated resource/settings code are excluded from recipe counts.

| Recipe executed | Hits |
| --- | ---: |
| `.IndexOf("literal")` without comparison | 0 |
| `.Substring(...)` | 0 |
| `.StartsWith/.EndsWith("literal")` without comparison | 0 |
| `.Contains("literal")` without comparison | 0 |
| Parameterless `.ToLower/.ToUpper()` | 0 |
| `.Replace(...)`; triple `.Replace` chains | 0; 0 |
| `params` signatures; `.All/.Any(char...)` | 0; 0 |
| `.Select/.Where/.Cast/.Take/.Aggregate(...)` | 3 |
| `.OrderBy/.OrderByDescending/.GroupBy(...)` | 7 |
| `.All/.Any(...)` | 1 |
| `new List<...>` excluding static/readonly lines | 10 |
| `new Dictionary<...>` excluding static/readonly lines | 0 |
| Static readonly Dictionary; FrozenDictionary | 0; 0 |
| `StringComparer.CurrentCulture` | 0 |
| Compiled regex; GeneratedRegex; `new Regex(...)` | 0; 0; 0 |
| `new HttpClient(...)`; Stream/FileStream candidates | 0; 0 |
| Uncached `new JsonSerializerOptions`; `JsonSerializer.Serialize` | 1; 1 |
| `string.Format`; `stackalloc`; `new byte[...]` | 0; 0; 0 |
| `.ContainsKey(...)` double-lookup candidates | 0 |
| `async void`; asynchronous event lambdas | 3; 5 |
| `.Result/.Wait/.GetAwaiter/.GetResult` blocking candidates | 0 |
| `Task.Run(...)` | 4 |
| Sealed class declarations; unsealed class declarations | 6; 3 |
| `IEquatable` implementations; explicit static constructors | 0; 0 |
| `new Mat(...)`; explicit `new Bitmap(...)`; `ToBitmap(...)` | 5; 2; 2 |
| `new Font(...)` | 6 |
| Native capture `.Read(...)` sites; `Thread.Sleep(...)` | 5; 5 |
| `Debug.WriteLine`; empty catch blocks | 36; 2 |
| `Marshal.ReleaseComObject`; `Marshal.PtrToStructure` | 5; 2 |
| `Process.Start`, application P/Invoke, or `unsafe` candidates | 0 |
| `File.ReadAllText/WriteAllText` | 2 |
| Diagnostic text `diagnostics/info +=` statements | 36 |

Manual checks:

- The three unsealed declarations are **one partial MainForm**, not three separate classes. Six of seven distinct non-static classes are sealed. Sealing MainForm is not a meaningful frame-path priority.
- Ten List construction sites include three field initializers and seven method-body sites. These are discovery/settings/menu work, not a List allocation per frame.
- The three `async void` methods and five async lambdas are event paths. No reused ValueTask or sync-over-async blocking was identified.
- The frame-path compound allocations are `Mat -> bitmap` in dual mode and `Mat -> bitmap -> copied bitmap` in single mode. They matter more than diagnostic string concatenation.
- Diagnostic concatenation includes loops, but is user-triggered, not per-frame. Replacing it with StringBuilder is optional, not a priority.
- No regex, socket-exhaustion, stackalloc-loop, or dictionary-double-lookup issue was found.
- Cross-file consistency: dual mode already has worker capture, direct bitmap ownership transfer, and guarded new-settings parsing. Single mode retains UI-thread capture, an extra bitmap copy, and unguarded legacy-settings conversions.

## Prioritized findings

Critical means an application crash/hang risk or a broken ownership invariant. It does **not** mean a confirmed kernel crash or exploitable vulnerability.

### Critical

#### C1. Native camera operations block the UI in single-camera mode
**Impact:** a stalled driver can freeze capture, menus, tray interaction, mode changes, and exit.
**Files:** [Form1.cs:525](../../WebcamWindows/Form1.cs#L525), [Form1.cs:652](../../WebcamWindows/Form1.cs#L652), [Form1.cs:719](../../WebcamWindows/Form1.cs#L719), [Form1.cs:1450](../../WebcamWindows/Form1.cs#L1450).
**Fix:** reuse CameraSession for one and two cameras; keep all native capture operations on its owner worker and the UI responsible only for presentation.
**Caveat:** moving a native call to a worker preserves UI responsiveness, not driver-call cancellation.

#### C2. Device exclusion tracks selected slots, not captures still stopping
**Impact:** moving a device from one slot to the other can attempt a second open before its old capture releases.
**Files:** [DualCameraViewer.cs:407](../../WebcamWindows/DualCameraViewer.cs#L407), [DualCameraViewer.cs:545](../../WebcamWindows/DualCameraViewer.cs#L545), [DualCameraViewer.cs:647](../../WebcamWindows/DualCameraViewer.cs#L647), [DualCameraViewer.cs:498](../../WebcamWindows/DualCameraViewer.cs#L498).
**Fix:** maintain per-device leases through opening, running, and stopping; every new opener must wait for that device's previous owner, regardless of slot or layout.
**Caveat:** reproduce with a fake whose read blocks: primary A switches to C, then secondary selects A. The menu checks C, and secondary only waits for its own stopping task. A dual-to-single transition also waits only for primary, not a selected device still draining from secondary. Current tests do not cover these cases.

#### C3. DirectShow cleanup and native metadata validation are incomplete
**Impact:** exceptional capability enumeration can leak native resources; aliased RCWs and unchecked format blocks create process-failure risks.
**Files:** [Form1.cs:310](../../WebcamWindows/Form1.cs#L310), [Form1.cs:323](../../WebcamWindows/Form1.cs#L323), [Form1.cs:356](../../WebcamWindows/Form1.cs#L356), [Form1.cs:365](../../WebcamWindows/Form1.cs#L365), [Form1.cs:400](../../WebcamWindows/Form1.cs#L400), [Form1.cs:420](../../WebcamWindows/Form1.cs#L420).
**Fix:** release AMMediaType in `finally`, cover output-pin cleanup on every exit, explicitly distinguish borrowed interface aliases from owned RCW references, and validate capability count/size, format pointer/length, and reasonable dimensions before marshaling/allocation.
**Caveat:** `streamConfig = outputPin as IAMStreamConfig` is a managed alias, not an independently acquired RCW reference, yet both variables are released. The explicit QueryInterface/GetObjectForIUnknown path has different ownership. Do not replace releases with indiscriminate FinalReleaseComObject. No actual access violation or kernel failure was reproduced.

### Moderate

#### M1. Blocked dual-session operations have no bounded recovery
**Impact:** refresh/reselect can wait forever for that device; form disposal requests stops but does not await both releases.
**Files:** [CameraSession.cs:204](../../WebcamWindows/CameraSession.cs#L204), [CameraSession.cs:224](../../WebcamWindows/CameraSession.cs#L224), [DualCameraViewer.cs:556](../../WebcamWindows/DualCameraViewer.cs#L556), [DualCameraViewer.cs:843](../../WebcamWindows/DualCameraViewer.cs#L843), [Form1.cs:1926](../../WebcamWindows/Form1.cs#L1926).
**Fix:** add explicit opening/stopping deadlines and quarantined-device UI state; implement bounded asynchronous shutdown before disposing controls, preserving ownership until release actually completes.
**Caveat:** `WaitAsync(timeout)` only stops waiting. It does not stop native Read/Open. Never dispose VideoCapture from a competing thread while the owner is inside a native call. If reliable recovery from a native hang is required, evaluate a separate capture-worker process. Process isolation still cannot prevent a defective kernel driver from bugchecking Windows.

#### M2. Discovery and format probing repeatedly exercise drivers
**Impact:** fallback discovery opens up to six devices, fallback resolution detection tries five sizes, and stale format tasks can continue after newer requests supersede them.
**Files:** [Form1.cs:229](../../WebcamWindows/Form1.cs#L229), [CameraSession.cs:71](../../WebcamWindows/CameraSession.cs#L71), [DualCameraViewer.cs:577](../../WebcamWindows/DualCameraViewer.cs#L577), [DualCameraViewer.cs:790](../../WebcamWindows/DualCameraViewer.cs#L790), [DualCameraViewer.cs:814](../../WebcamWindows/DualCameraViewer.cs#L814).
**Fix:** cache advertised modes by device identity, invalidate deliberately, coalesce/single-flight discovery per device, and make active probing an explicit fallback with surfaced errors.
**Caveat:** generation checks prevent stale publication, not already-running native work. Detailed diagnostics currently create another source graph synchronously even while capture is active. Use cached information by default and coordinate fresh probes with the device lease.

#### M3. Fixed FPS limits and incomplete mode negotiation
**Impact:** the application cannot deliver a genuine 60 FPS preview merely because a camera supports it; width/height-only selection loses pixel-format/FPS constraints.
**Files:** [CameraSession.cs:45](../../WebcamWindows/CameraSession.cs#L45), [CameraSession.cs:295](../../WebcamWindows/CameraSession.cs#L295), [Form1.cs:101](../../WebcamWindows/Form1.cs#L101), [Form1.cs:550](../../WebcamWindows/Form1.cs#L550), [DualCameraViewer.cs:605](../../WebcamWindows/DualCameraViewer.cs#L605).
**Fix:** retain supported resolution/pixel-format/frame-interval combinations, negotiate requested FPS per device, verify actual frames, and separate capture cadence from presentation cadence.
**Caveat:** two native FPS requests are 30; the worker period and UI timer are both 33 ms, nominally about 30.3 ticks/s. Timer scheduling, driver buffering, conversion, and paint time can reduce actual FPS. Check Set return values and measured behavior; a property getter is not proof of effective sensor FPS.

#### M4. Per-frame allocation and redundant copying
**Impact:** high-resolution feeds generate significant native allocation and memory-copy traffic even though pending-frame count is bounded.
**Files:** [CameraSession.cs:115](../../WebcamWindows/CameraSession.cs#L115), [CameraSession.cs:289](../../WebcamWindows/CameraSession.cs#L289), [Form1.cs:737](../../WebcamWindows/Form1.cs#L737), [Form1.cs:792](../../WebcamWindows/Form1.cs#L792), [DualCameraViewer.cs:712](../../WebcamWindows/DualCameraViewer.cs#L712).
**Fix:** first remove the single-mode bitmap clone and reuse the capture worker's Mat; then benchmark a bounded bitmap pool with explicit producer/UI ownership or a texture renderer.
**Caveat:** never write into or recycle the bitmap currently being painted. Mat reuse alone does not remove bitmap allocation or guarantee native buffer reuse. Preserving latest-frame-only handoff is more valuable than adding an unbounded queue.

#### M5. Rebuilt menus and diagnostic windows lack clear resource ownership
**Impact:** repeated state changes allocate fonts and menu trees unnecessarily; dialog resources are not deterministically released.
**Files:** [Form1.cs:1025](../../WebcamWindows/Form1.cs#L1025), [Form1.cs:1029](../../WebcamWindows/Form1.cs#L1029), [Form1.cs:1215](../../WebcamWindows/Form1.cs#L1215), [Form1.cs:1745](../../WebcamWindows/Form1.cs#L1745).
**Fix:** create form-owned shared fonts, dispose removed menu items/trees, construct only menus used by the current layout, and scope the diagnostics form and its owned font with deterministic disposal.
**Caveat:** Items.Clear removes items but does not establish disposal ownership. Four menu-font construction sites have no explicit disposal; one status-font site is already scoped. The sixth font site is in the unscoped diagnostics dialog. Long-run GDI growth was not measured.

#### M6. Backend and identity assumptions differ between modes
**Impact:** index-based automatic capture can select a different backend/device ordering from the DirectShow list, especially after hotplug.
**Files:** [Form1.cs:80](../../WebcamWindows/Form1.cs#L80), [Form1.cs:539](../../WebcamWindows/Form1.cs#L539), [DualCameraViewer.cs:626](../../WebcamWindows/DualCameraViewer.cs#L626).
**Fix:** unify backend policy and identity verification in the shared capture path; use backend-native stable device identity where possible and log the actual backend.
**Caveat:** dual mode explicitly uses DSHOW for DirectShow-enumerated devices; single mode uses ANY. Pre-open index checks reduce, but cannot eliminate, the race between verification and opening by index. An MSMF option needs its own matching enumeration/identity mapping and hardware qualification.

#### M7. Settings writes are synchronous, non-atomic, and errors are debug-only
**Impact:** a failed/truncated write can lose configuration; a malformed legacy property can abort the remaining load and leave partially applied settings.
**Files:** [Form1.cs:1962](../../WebcamWindows/Form1.cs#L1962), [Form1.cs:1992](../../WebcamWindows/Form1.cs#L1992), [Form1.cs:2001](../../WebcamWindows/Form1.cs#L2001), [DualCameraViewer.cs:87](../../WebcamWindows/DualCameraViewer.cs#L87).
**Fix:** validate a bounded settings document into a temporary typed model, apply only after validation, save atomically with serialized/debounced writes, and surface failures.
**Caveat:** preserve portable-settings behavior unless an explicit migration to LocalAppData is approved. Cache serializer options, but small settings serialization is not the primary performance bottleneck. Use checked dimension arithmetic and documented resolution bounds rather than trusting arbitrary positive integers.

#### M8. Release diagnostics cannot explain frame drops or driver failures
**Impact:** nominal FPS and transient UI messages do not establish delivered FPS, latency, memory pressure, or which operation was active before a failure.
**Files:** [CameraSession.cs:306](../../WebcamWindows/CameraSession.cs#L306), [DualCameraViewer.cs:814](../../WebcamWindows/DualCameraViewer.cs#L814), [Form1.cs:1611](../../WebcamWindows/Form1.cs#L1611), [Form1.cs:1995](../../WebcamWindows/Form1.cs#L1995).
**Fix:** add bounded local logs and low-overhead counters for opens/stops, actual backend/mode, read/convert timings, captured/presented/replaced frames, last-frame age, and exceptions.
**Caveat:** there are 36 Debug.WriteLine sites and two empty catch blocks. Debug output is not a durable release log. Do not log images or raw device paths by default; redact identifiers in exported diagnostics.

### Info

#### I1. Latent asynchronous Mat lifetime trap
**Impact:** a naive background refactor could enqueue a Mat that its caller disposes before the UI delegate uses it.
**Files:** [Form1.cs:737](../../WebcamWindows/Form1.cs#L737), [Form1.cs:783](../../WebcamWindows/Form1.cs#L783).
**Fix:** delete the old cross-thread DisplayFrame fallback when unifying sessions, or transfer an independently owned image before posting.
**Caveat:** the current timer caller is on the UI thread, so this branch is not evidence of an active use-after-dispose today.

#### I2. Unused UI dependencies and legacy configuration obscure the deployment contract
**Impact:** WPF-related references and net48-era configuration add avoidable maintenance/deployment surface, not a demonstrated BSOD cause.
**Files:** [WebcamWindows.csproj:9](../../WebcamWindows/WebcamWindows.csproj#L9), [WebcamWindows.csproj:24](../../WebcamWindows/WebcamWindows.csproj#L24), `App.config` and `packages.config` (removed in 0.6).
**Fix:** remove unused WPF support/WpfExtensions after publish validation, evaluate the overlapping Windows meta-package references, and retire obsolete net48 configuration intentionally.
**Caveat:** use PackageReference and the resolved asset graph as the dependency inventory, not packages.config. Package overlap does not prove duplicate native binaries. Keep required native DLLs and test the complete published folder on a clean supported Windows system.

## Positive properties to preserve

- Separate dual-camera workers allow a healthy feed to continue while another read blocks.
- One pending frame per session, with replaced frames disposed, bounds the application queue.
- UI image ownership transfers without a second dual-mode bitmap copy.
- Stop requests do not race native capture disposal from another thread.
- Generation checks prevent stale asynchronous results from replacing newer slot/layout decisions.
- Missing saved IDs do not silently fall back to a duplicate device name.
- Camera failures and stalled sessions have visible UI states.
- Picture-in-picture geometry validates non-finite inputs and stays within the container.
- Minimize/close-to-tray disables capture rather than continuing hidden capture.
- No application network upload, shell launch, recording, or application unsafe/PInvoke implementation was found in the reviewed source.

## Memory, bandwidth, and FPS options

For tightly packed 24-bit decoded video, `bytes/frame = width * height * 3`. These are analytical payload sizes, **not measured process memory or USB traffic**:

| Resolution per camera | MiB per decoded frame | Two cameras at 30 FPS, one payload copy (MiB/s) | At 60 FPS (MiB/s) |
| --- | ---: | ---: | ---: |
| 640x480 | 0.88 | 52.7 | 105.5 |
| 1280x720 | 2.64 | 158.2 | 316.4 |
| 1920x1080 | 5.93 | 356.0 | 711.9 |
| 3840x2160 | 23.73 | 1423.8 | 2847.7 |

Actual traffic includes native buffers, row stride, format conversion, read and write sides of copies, GDI painting, and double-buffered control surfaces. Four-byte pixel formats increase frame storage by one third. Even a bounded queue can have high allocation churn. The captured Mat, an in-flight conversion, a pending frame, and the UI image can coexist.

Uncompressed 1920x1080 YUY2 at 30 FPS is about **995 Mb/s per camera before USB overhead** (`width * height * 2 * FPS * 8`). This exceeds a USB 2.0 link's nominal 480 Mb/s. MJPEG can reduce USB bandwidth considerably but adds decoding work and variable bitrate. A shared hub/controller can remain a bottleneck even with separate connectors.

| Option | Benefit | Trade-off / adoption rule |
| --- | --- | --- |
| Low-power profile: advertised low resolution, 15 FPS | Less conversion/render work and potentially less device bandwidth | Negotiate the sensor mode too; merely dropping displayed frames may not reduce USB traffic |
| Balanced profile: 30 FPS, independently selected feed sizes | Suitable default for a small viewer | Keep existing behavior unless the user explicitly selects another profile |
| Smooth profile: advertised 60 FPS mode | Smoother motion and lower frame interval | Requires capture and render changes together; doubles payload rate versus 30 FPS |
| Lower-resolution secondary feed for PiP | Avoids decoding full-resolution pixels for a small inset | Preserve user-selected quality; do not silently downgrade |
| Latest-frame presentation with timestamps | Avoids queue-induced latency and exposes dropped frames | Displayed FPS cannot exceed delivered frames or monitor refresh |
| Reuse Mat and remove extra single-mode bitmap clone | Low-complexity first optimization | Validate size/type changes and bitmap lifetime |
| Bounded bitmap pool/custom paint control | Reduces allocation churn and avoids background-image machinery | Requires tested pool/paint ownership, no producer writes into a visible buffer |
| Backend A/B test: DSHOW versus MSMF | Finds the more compatible path for each device/driver | Neither is universally faster or safer; do not silently open a second backend while the first is draining |
| Media Foundation + D3D texture pipeline | Potentially avoids CPU bitmap copies and supports native pixel formats | Larger architectural change; GPU/driver qualification required, not the first fix |
| Isolated capture process | Contains many native crashes/hangs and allows bounded UI recovery | IPC/texture-sharing cost; cannot contain kernel-driver failures |

Do not use busy spinning, process-wide timer-resolution changes, elevated process priority, forced GC, unchecked unsafe copies, or a shared serial capture loop as first-line optimizations. Do not assume OpenCV hardware-acceleration flags accelerate DirectShow capture. Its documented open/read timeout properties apply to FFmpeg/GStreamer, not a universal DSHOW/MSMF cancellation mechanism.

The existing independent cameras are not hardware-synchronized. Timestamp each frame if temporal alignment matters. Do not trade the healthy-camera isolation guarantee for a single thread that blocks on both cameras.

## Security and privacy assessment

The principal trust boundaries are user-writable JSON settings, native OpenCV/DirectShow code, installed device filters/drivers, and the published binaries. This is a source-level review and advisory check, not a penetration test or verification of native binary provenance.

- Run as a normal user. Camera access does not require elevating the viewer.
- Respect Windows camera permissions. Never attempt to bypass access failures.
- Preserve the current explicit enable/disable and tray behavior; consider an optional start-disabled privacy profile, not an unannounced default change.
- Bound configuration length, dimensions, and enumeration work; reject malformed native metadata before pointer reads where possible.
- Keep logs local and bounded. Export no frames, secrets, or raw machine/device identifiers by default.
- Acquire packages/native DLLs from approved sources. Inventory bundled native versions, audit dependencies regularly, and publish hashes; consider executable signing for distribution.
- Do not interpret "no NuGet advisories" as a guarantee about the OS, camera drivers, codecs, or all bundled native components.

## Recommended implementation and qualification sequence

### Stage 1: stability and ownership

Implement C1-C3, M1, and the operation logging part of M8 before changing FPS. Retain the latest-frame mailbox and current UI layouts.

Add focused simulated cases for:

- Transfer of a blocked/stopping device between slots, proving no second open.
- Dual-to-single transition while the chosen device is still draining from the other slot.
- Repeated requests during slow format discovery, proving bounded in-flight work and no stale open.
- Dispose during opening, reading, and conversion, including delayed or throwing disposal.
- Malformed capability/format metadata and configuration validation, using a testable interop boundary.

### Stage 2: low-risk efficiency

Remove the extra bitmap clone, reuse capture Mat, fix menu/font/dialog ownership, cache modes, and debounce atomic settings writes. Then add full-size synthetic image workloads before attempting bitmap pooling.

### Stage 3: measured FPS and profiles

Add negotiated per-device mode/FPS selection and capture/presentation counters. Qualify 15/30/60 only where advertised and actually delivered. Keep graceful failure of one camera without stopping the other.

### Stage 4: optional architecture

Only if Stage 2-3 measurements justify it, prototype Media Foundation/D3D presentation or isolated capture workers. Compare with the same devices, modes, and display size.

### Measurement plan and acceptance gates

Use a controlled Windows test machine, preferably compare a supported stable Windows build with the Insider build. Do not run disruptive hotplug/stress reproduction on the daily-use machine without approval.

Record CPU core-equivalents, private bytes, working set, managed allocation rate/GC pauses, native/GDI/USER handles, captured/presented/replaced FPS, read/convert/paint timings, capture-to-presentation age, start/stop times, and operation errors. Define CPU percentage normalization explicitly.

Proposed gates, to be measured rather than assumed:

| Area | Proposed acceptance criterion |
| --- | --- |
| UI responsiveness | At most 100 ms p95 response delay while a fake native operation blocks |
| Frame ownership | At most one pending frame per session; no producer access to the UI-owned bitmap |
| Device exclusivity | Zero overlapping leases for the same device during 100 rapid transfers/toggles |
| Memory stability | After a five-minute warmup, no sustained growth; final ten-minute median private bytes within 10% of initial ten-minute median over a one-hour fixed-mode run |
| Resource cleanup | Across 100 finite start/stop/dialog cycles, handles return near baseline with no monotonic GDI/USER increase |
| 30/60 FPS profiles | At least 90% of target presented FPS when hardware delivers target FPS and monitor refresh permits it |
| Latency | At most 150 ms p95 capture-completion-to-presentation age at 30 FPS; separately measure true sensor-to-display latency |
| Native hangs | Watchdog enters an explicit unavailable/quarantined state within a documented deadline; does not falsely claim the driver released |
| Shutdown | Finite fake captures release; a blocked fake cannot hang the UI beyond the documented shutdown budget |
| Optimization success | Compare identical modes before/after; accept only reductions larger than run-to-run noise with no lifecycle regression |

Matrix: one/two cameras; side-by-side/vertical/PiP; low/720p/1080p and supported higher resolutions; advertised 15/30/60 FPS; shared/separate USB controllers; busy camera/permissions denied; finite failures and native hangs; rapid layout/resolution switching; minimize/restore/exit. Physical unplug/replug, sleep/resume, and any blue-screen reproduction require a controlled machine and explicit approval.

The audit did not measure these gates. Passing the 23 current tests is not a substitute for this qualification.

## Sources

- [Microsoft: interpreting Kernel-Power event 41](https://learn.microsoft.com/en-us/troubleshoot/windows-client/performance/event-id-41-restart).
- [Microsoft: Marshal.ReleaseComObject lifetime and corruption warnings](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.interopservices.marshal.releasecomobject?view=net-10.0).
- [Microsoft: IAMStreamConfig.GetStreamCaps ownership and DirectShow legacy status](https://learn.microsoft.com/en-us/windows/win32/api/strmif/nf-strmif-iamstreamconfig-getstreamcaps).
- [OpenCV: VideoCapture properties and backend/driver dependency](https://docs.opencv.org/4.13.0/d8/dfe/classcv_1_1VideoCapture.html).
- [OpenCV: backend-specific capture timeouts and acceleration flags](https://docs.opencv.org/4.13.0/d4/d15/group__videoio__flags__base.html).

## Findings summary

| Severity | Count | Top issue |
| --- | ---: | --- |
| Critical | 3 | UI-thread native capture, cross-slot device ownership, DirectShow lifetime/metadata handling |
| Moderate | 8 | Blocked-operation recovery, probing, FPS, copies, resources, backend identity, settings, observability |
| Info | 2 | Latent asynchronous frame-lifetime trap and deployment cleanup |

> These results are generated by an AI assistant and are non-deterministic. Findings may include false positives or miss real issues. Verify recommendations with targeted tests, hardware benchmarks, and human review before production changes. No causal blue-screen diagnosis or measured performance improvement is claimed.
