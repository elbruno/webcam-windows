# WinUI preview installer release checklist

The installers package only the WinUI preview. They are per-user, add a Start menu shortcut and an Apps & Features entry, and do not start the app during setup. Installed settings are kept in `%LOCALAPPDATA%\WebcamWindows\Installed` across upgrades and uninstall. The portable ZIP still saves settings beside the executable when possible and can import legacy settings from there.

## First release metadata

| Field | Value |
| --- | --- |
| WinGet package ID | `ElBruno.WebcamViewer` |
| Publisher / display name | `ElBruno` / `Webcam Viewer (WinUI Preview)` |
| Package version / planned Git tag | `0.8.0` / `v0.8.0` |
| Installer minimum (both architectures) | Windows 11 24H2, build `10.0.26100.0` |

The installer minimum is intentionally stricter than the project's Windows API compatibility floor. Test it on both architectures before tagging the release.

## Build

Use Windows, the .NET 11 SDK, Visual Studio C++ build tools with the target architecture component(s), Windows SDK 10.0.26100.0, and Inno Setup 6.5 or newer. Follow the compiler distribution's licensing terms. For ARM64 Native AOT, install the Visual Studio component `Microsoft.VisualStudio.Component.VC.Tools.ARM64`, even if building on x64. Do not run two publishes against the same checkout concurrently.

```powershell
.\scripts\Publish-WinUIInstallers.ps1 -InnoSetupCompiler 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
```

The script writes the installers to `publish\installers`. Pass `-Architecture x64` or `-Architecture arm64` for an individual target, and use `-OutputDirectory` for a new staging location when rebuilding a candidate. The version comes from the published executable.

## Qualify each architecture

1. On the matching x64 or ARM64 Windows 11 host, build or transfer that architecture's ZIP and run the relocated smoke test. The test checks the PE machine and Native AOT payload, then launches the viewer with synthetic video. The installer currently requires Windows 11 build 26100 or later; qualify the minimum before publishing.

   ```powershell
   .\scripts\Publish-WinUIPreview.ps1 -Architecture arm64
   .\scripts\Test-WinUIPreview.ps1 -Architecture arm64
   ```

2. In a clean Windows VM or test account with no developer toolchain or Windows App Runtime, run the interactive setup, then test silent setup separately with `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`. Confirm a standard user can install without elevation, no viewer starts during setup, the Start menu entry opens the viewer, direct EXE launch uses the same settings, and Apps & Features shows the correct name and version. Test the opposite-architecture installer is rejected.
3. With the preview running in the tray, install a newer test build. Confirm setup closes it safely or clearly requires the user to exit; it must not claim success while leaving the old binary installed. Confirm the same uninstall entry is updated and settings are retained. Test silent uninstall, confirm the shortcut and binaries are removed, and confirm the settings remain. Ensure the WinForms EXE and portable WinUI settings are unaffected.
4. On real hardware, check a physical camera, two cameras when available, and tray hide/restore. Verify the camera is released when hidden and can be reopened. Document the tested OS and architecture, and report any requirement for Windows N editions or missing prerequisites. Keep the broader [preview qualification checklist](winui-preview-qualification.md) separate.

## Publish

Sign and timestamp when an approved signer is available. If unsigned, check current WinGet policy and disclose the signing status. Publish the final installer bytes as public, version-specific assets on the app's GitHub release, and publish their SHA-256 hashes. Download each asset anonymously and compare its hash. Never replace an asset after WinGet submission; use a new version instead.

Check for an existing package or submission before creating a three-file manifest for the candidate ID `ElBruno.WebcamViewer`. Use the hosted installer URLs, exact hashes, per-user scope, x64 and ARM64 entries, and the same minimum OS and display metadata as the installers. Validate with `winget validate --manifest <folder>` and test installation and uninstall from the local manifest on each architecture. Then submit the manifest-only PR to the [WinGet Community Repository](https://github.com/microsoft/winget-pkgs). Once accepted and indexed, verify installation and uninstall from the public source on each architecture before adding the WinGet install command to the README.
