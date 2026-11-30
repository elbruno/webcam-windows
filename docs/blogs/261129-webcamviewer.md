# 📷 Two cameras, one window: Webcam Viewer 0.5 for New Year, New Bot

> Update: [version 0.7](https://github.com/elbruno/webcam-windows/releases/tag/v0.7) uses .NET 11 and ReadyToRun. [Version 0.6](https://github.com/elbruno/webcam-windows/releases/tag/v0.6) added safer background capture, FPS options, and expanded diagnostics. The original 0.5 story follows.

Hi!

Sometimes, the missing piece in a robot demo is not another AI model. It is a simple way to show what is happening on the desk. 🤖

While working on [New Year, New Bot](http://aka.ms/newyearnewbot), I wanted two camera angles in one window: a main view and a smaller view showing the robot. No complicated streaming setup, just the cameras and the demo.

That is why I extended **Webcam Viewer** with two-camera support!

## First, thanks to the original author 🙌

A big thank you to **[siusun](https://github.com/siusunhub)** for creating the original [webcam-windows](https://github.com/siusunhub/webcam-windows). Its lightweight Windows tray viewer was a great starting point. Version 0.5 builds on that work in [my fork](https://github.com/elbruno/webcam-windows).

## What is new?

- One or two cameras in the same window.
- Side-by-side, vertical stack, and **picture-in-picture** layouts.
- Independent camera and resolution selection.
- A draggable, resizable picture-in-picture inset.
- Saved camera selections, layouts, and inset placement.
- Independent capture sessions so one camera failure does not stop the other feed.

My favorite is picture-in-picture. Keep the main angle large, put the robot in the inset, and move it wherever it works best for the demo.

![Webcam Viewer picture-in-picture](261129-webcamviewer-picture-in-picture.png)

Side-by-side is another handy option when both camera angles deserve equal space.

![Webcam Viewer side-by-side](261129-webcamviewer-side-by-side.png)

## A little C# behind the scenes

Versions 0.5 and 0.6 use **.NET 10, Windows Forms, OpenCvSharp, and DirectShow**. Version 0.7 targets .NET 11. The layout menu is deliberately simple:

```csharp
AddLayoutItem(layout, "Side by side", CameraLayoutMode.SideBySide);
AddLayoutItem(layout, "Vertical stack", CameraLayoutMode.Vertical);
AddLayoutItem(layout, "Picture-in-picture", CameraLayoutMode.PictureInPicture);
```

Each camera has its own capture session. The UI takes the latest available frame instead of building up a queue of old frames.

I also added recovery for failed resolution changes in single-camera mode. The app attempts to reopen the previous resolution instead of leaving the camera unusable. That recovery has automated test coverage, but still needs a hardware retest.

## Give it a try

Download the self-contained [WebcamWindows.exe from version 0.7](https://github.com/elbruno/webcam-windows/releases/download/v0.7/WebcamWindows.exe), copy it to a writable folder, and run it on Windows x64. No separate .NET runtime installation is needed.

Version 0.7 requires an x86-64-v2 CPU, including SSE4.2 and POPCNT. When updating, back up and keep the existing `WebcamWindows.json` alongside the new executable.

Right-click the video area, select **Camera Mode → Two cameras**, choose your primary and secondary cameras, then select **Camera Layout → Picture-in-picture**.

To build the current .NET 11 source with the .NET 11 SDK:

```powershell
dotnet publish .\WebcamWindows\WebcamWindows.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:PublishReadyToRun=true -p:PublishReadyToRunComposite=false `
  -o .\publish\WebcamViewer-0.7
```

I tested the version 0.5 side-by-side and picture-in-picture layouts with a Sony ZV-E10 and a USB camera. Versions 0.6 and 0.7 are covered by simulated tests but still need a physical-camera retest.

A small tool, but a useful addition to the [New Year, New Bot](http://aka.ms/newyearnewbot) demos!

Happy coding!
