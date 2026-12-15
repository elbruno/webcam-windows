param(
    # The unpackaged build folder or the extracted package folder that holds WebcamWindows.WinUI.exe.
    [Parameter(Mandatory)][string]$AppDirectory,
    # Runs only the scenarios whose name matches this wildcard.
    [string]$Scenario = '*'
)

# Drives the real window with the mouse and keyboard and reads back what the viewer did. It moves the pointer,
# so run it on a machine nobody is using. Each scenario starts the viewer on synthetic videos, waits for the
# first result, performs the input while the viewer holds the window open, and checks the final state it writes.

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'New-TestVideo.ps1')

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct CURSORINFO { public int Size, Flags; public IntPtr Cursor; public POINT Position; }
    [DllImport("user32.dll")] public static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] public static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, int data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr window, ref POINT point);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
'@
[void][Native]::SetProcessDPIAware()

$VK = @{ Shift = 0x10; Control = 0x11; Escape = 0x1B; Left = 0x25; Up = 0x26; Right = 0x27; Down = 0x28; Apps = 0x5D
    F3 = 0x72; F10 = 0x79; F11 = 0x7A; Return = 0x0D; Zero = 0x30; One = 0x31; Two = 0x32; Three = 0x33; Four = 0x34
    B = 0x42; T = 0x54; D = 0x44; F = 0x46; S = 0x53; Plus = 0xBB; Minus = 0xBD; Pad3 = 0x63; Pad4 = 0x64 }
# Ctrl+3 and Ctrl+4 are global hotkeys of PowerToys ZoomIt, which swallows them, so the layout chords use the number pad.

function Pause-Input([int]$Milliseconds = 250) { Start-Sleep -Milliseconds $Milliseconds }

function Press([int[]]$Keys) {
    foreach ($key in $Keys) { [Native]::keybd_event([byte]$key, 0, 0, [UIntPtr]::Zero) }
    Pause-Input 60
    for ($i = $Keys.Count - 1; $i -ge 0; $i--) { [Native]::keybd_event([byte]$Keys[$i], 0, 2, [UIntPtr]::Zero) }
    Pause-Input
}

function MoveTo([int]$X, [int]$Y) {
    # An absolute mouse_event is real input, unlike SetCursorPos, so a held button keeps producing pointer moves.
    $width = [Native]::GetSystemMetrics(0)
    $height = [Native]::GetSystemMetrics(1)
    [Native]::mouse_event(0x8001, [uint32][math]::Ceiling($X * 65536.0 / $width), [uint32][math]::Ceiling($Y * 65536.0 / $height), 0, [UIntPtr]::Zero)
    Pause-Input 80
}
function Wheel([int]$Notches) { [Native]::mouse_event(0x800, 0, 0, 120 * $Notches, [UIntPtr]::Zero); Pause-Input }
function ButtonDown { [Native]::mouse_event(0x2, 0, 0, 0, [UIntPtr]::Zero); Pause-Input 80 }
function ButtonUp { [Native]::mouse_event(0x4, 0, 0, 0, [UIntPtr]::Zero); Pause-Input }
function RightClick { [Native]::mouse_event(0x8, 0, 0, 0, [UIntPtr]::Zero); Pause-Input 60; [Native]::mouse_event(0x10, 0, 0, 0, [UIntPtr]::Zero); Pause-Input 400 }

function Drag([int]$FromX, [int]$FromY, [int]$ToX, [int]$ToY, [int[]]$Hold = @()) {
    MoveTo $FromX $FromY
    foreach ($key in $Hold) { [Native]::keybd_event([byte]$key, 0, 0, [UIntPtr]::Zero) }
    ButtonDown
    $steps = 8
    for ($i = 1; $i -le $steps; $i++) {
        MoveTo ([int]($FromX + ($ToX - $FromX) * $i / $steps)) ([int]($FromY + ($ToY - $FromY) * $i / $steps)) | Out-Null
    }
    ButtonUp
    foreach ($key in $Hold) { [Native]::keybd_event([byte]$key, 0, 2, [UIntPtr]::Zero) }
    Pause-Input
}

function Get-ClientOrigin([IntPtr]$Window) {
    $point = New-Object Native+POINT
    [void][Native]::ClientToScreen($Window, [ref]$point)
    $rect = New-Object Native+RECT
    [void][Native]::GetClientRect($Window, [ref]$rect)
    [pscustomobject]@{ X = $point.X; Y = $point.Y; W = $rect.Right; H = $rect.Bottom }
}

function Read-Value([string]$Text, [string]$Pattern) {
    $m = [regex]::Match($Text, $Pattern)
    if (!$m.Success) { throw "Pattern not found: $Pattern`n$Text" }
    $m.Groups[1].Value
}

function Read-View([string]$Text, [string]$Tile) {
    $m = [regex]::Match($Text, "View ${Tile}: x ([\d.]+), y ([\d.]+), width ([\d.]+), height ([\d.]+), preview [\d.]+ fps; bounds (-?\d+),(-?\d+),(\d+)x(\d+)")
    if (!$m.Success) { throw "No view line for tile $Tile`n$Text" }
    [pscustomobject]@{
        X = [double]$m.Groups[1].Value; Y = [double]$m.Groups[2].Value; W = [double]$m.Groups[3].Value; H = [double]$m.Groups[4].Value
        BoundsX = [int]$m.Groups[5].Value; BoundsY = [int]$m.Groups[6].Value; BoundsW = [int]$m.Groups[7].Value; BoundsH = [int]$m.Groups[8].Value
    }
}

function Read-Inset([string]$Text) {
    $m = [regex]::Match($Text, 'Inset: x ([\d.]+), y ([\d.]+), width ([\d.]+)')
    [pscustomobject]@{ X = [double]$m.Groups[1].Value; Y = [double]$m.Groups[2].Value; W = [double]$m.Groups[3].Value }
}

function Read-Tile([string]$Text, [string]$Tile) {
    $m = [regex]::Match($Text, "Tile ${Tile}: image (-?\d+),(-?\d+),(\d+)x(\d+) px")
    if (!$m.Success) { throw "No tile line for $Tile`n$Text" }
    [pscustomobject]@{ X = [int]$m.Groups[1].Value; Y = [int]$m.Groups[2].Value; W = [int]$m.Groups[3].Value; H = [int]$m.Groups[4].Value }
}

function Assert-That([bool]$Condition, [string]$Message, [string]$Report) {
    if (!$Condition) { throw "$Message`n$Report" }
}

function Near([double]$Actual, [double]$Expected, [double]$Tolerance) { [math]::Abs($Actual - $Expected) -le $Tolerance }

# The standard cursors by their IDC_ resource id.
$Cursor = @{ Arrow = 32512; Cross = 32515; Hand = 32649; SizeAll = 32646; SizeNwse = 32642 }

function Assert-Cursor([int]$Id, [string]$What, [string]$Report) {
    Pause-Input 350
    $info = New-Object Native+CURSORINFO
    $info.Size = [Runtime.InteropServices.Marshal]::SizeOf([type][Native+CURSORINFO])
    [void][Native]::GetCursorInfo([ref]$info)
    $expected = [Native]::LoadCursor([IntPtr]::Zero, [IntPtr]$Id)
    Assert-That ($info.Cursor -eq $expected) "${What}: expected the standard cursor $Id, got handle $($info.Cursor)." $Report
}

# Starts the viewer, hands the window to $Act after the first picture arrives, and returns the final state.
function Invoke-Scenario([string]$Name, [string[]]$Videos, [string[]]$Extra, [scriptblock]$Act, [scriptblock]$Check) {
    if ($Name -notlike $Scenario) { return }
    $result = Join-Path $script:Dir "$Name.txt"
    Remove-Item "$result*" -ErrorAction SilentlyContinue
    # Each scenario starts from empty settings, so what one scenario stores cannot leak into the next.
    $settingsFile = Join-Path $script:Dir "$Name.json"
    Set-Content -LiteralPath $settingsFile -Value '{}' -Encoding utf8
    $quoted = @('--settings', $settingsFile) + $Extra | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }
    $arguments = @("--smoke-test `"$result`"") + ($Videos | ForEach-Object { "`"$_`"" }) + $quoted + @('--hold', '40')
    $process = Start-Process -FilePath $script:Exe.FullName -WorkingDirectory $script:Exe.DirectoryName -ArgumentList ($arguments -join ' ') -PassThru
    try {
        $deadline = (Get-Date).AddSeconds(40)
        while (!(Test-Path -LiteralPath $result) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
        Assert-That (Test-Path -LiteralPath $result) "${Name}: the viewer did not report." ''
        $first = Get-Content -LiteralPath $result -Raw
        Assert-That ($first -notmatch 'Failed|did not deliver') "${Name}: the viewer failed to start." $first

        $process.Refresh()
        $window = $process.MainWindowHandle
        $deadline = (Get-Date).AddSeconds(10)
        while ($window -eq [IntPtr]::Zero -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200; $process.Refresh(); $window = $process.MainWindowHandle }
        Assert-That ($window -ne [IntPtr]::Zero) "${Name}: no window." $first
        # Bring the window to the front: the pointer events go to whatever is on top at that spot.
        [void][Native]::SetWindowPos($window, [IntPtr]::Zero, 20, 20, 0, 0, 0x0001)
        [void][Native]::SetForegroundWindow($window)
        Pause-Input 600
        $origin = Get-ClientOrigin $window
        $probe = New-Object Native+POINT
        $probe.X = $origin.X + [int]($origin.W / 2)
        $probe.Y = $origin.Y + [int]($origin.H / 2)
        $owner = [uint32]0
        [void][Native]::GetWindowThreadProcessId([Native]::GetAncestor([Native]::WindowFromPoint($probe), 2), [ref]$owner)
        Assert-That ($owner -eq $process.Id) "${Name}: another window covers the viewer, so the input would miss it." $first
        # A click on the title bar gives the window the keyboard without starting a gesture on the picture.
        MoveTo ($origin.X + 200) ($origin.Y - 15)
        ButtonDown; ButtonUp
        Pause-Input 700

        & $Act $origin $first

        $final = "$result.final"
        if (!$process.WaitForExit(60000)) { $process.Kill(); throw "${Name}: the viewer did not finish." }
        Assert-That (Test-Path -LiteralPath $final) "${Name}: no final state was written (exit $($process.ExitCode))." $first
        $state = Get-Content -LiteralPath $final -Raw
        & $Check $state $first
        Write-Host "  ok  $Name"
        $state
    }
    finally {
        if (!$process.HasExited) { $process.Kill() }
        $process.Dispose()
    }
}

$script:Exe = Get-Item -LiteralPath (Join-Path (Resolve-Path $AppDirectory) 'WebcamWindows.WinUI.exe')
$stage = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "webcam input $([guid]::NewGuid())")
$script:Dir = $stage.FullName
try {
    $wide = Join-Path $script:Dir 'wide.avi'
    $square = Join-Path $script:Dir 'square.avi'
    New-TestVideo $wide -Width 96 -Height 64
    New-TestVideo $square -Width 64 -Height 64

    Invoke-Scenario 'wheel zoom and drag pan' @($wide) @() {
        param($origin, $first)
        $tile = Read-Tile $first 'A'
        $cx = $origin.X + $tile.X + $tile.W / 2
        $cy = $origin.Y + $tile.Y + $tile.H / 2
        MoveTo $cx $cy
        Wheel 3
        MoveTo $cx $cy
        Drag $cx $cy ($cx + 60) $cy
    } {
        param($state, $first)
        $view = Read-View $state 'A'
        $expected = [math]::Pow(1 / 1.15, 3)
        Assert-That ((Near $view.W $expected 0.02) -and (Near $view.H $expected 0.02)) "Three wheel notches should zoom to $($expected.ToString('0.###')) of the frame." $state
        # Dragging the picture to the right moves the visible window to the left of the centered start.
        $centered = (1 - $expected) / 2
        Assert-That (($view.X -lt $centered - 0.01) -and (Near $view.Y $centered 0.02)) 'Dragging right should pan the view to the left only.' $state
    } | Out-Null

    Invoke-Scenario 'select a focus area and reset' @($wide) @() {
        param($origin, $first)
        $tile = Read-Tile $first 'A'
        $left = $origin.X + $tile.X
        $top = $origin.Y + $tile.Y
        Drag ($left + [int]($tile.W * 0.25)) ($top + [int]($tile.H * 0.25)) ($left + [int]($tile.W * 0.75)) ($top + [int]($tile.H * 0.75)) @($VK.Shift)
    } {
        param($state, $first)
        $view = Read-View $state 'A'
        Assert-That ((Near $view.X 0.25 0.03) -and (Near $view.Y 0.25 0.03) -and (Near $view.W 0.5 0.03) -and (Near $view.H 0.5 0.03)) 'Shift-drag should select the middle quarter of the picture.' $state
    } | Out-Null

    Invoke-Scenario 'zoom keys and reset' @($wide) @() {
        param($origin, $first)
        $tile = Read-Tile $first 'A'
        MoveTo ($origin.X + $tile.X + 100) ($origin.Y + $tile.Y + 100)
        Press @($VK.Plus)
        Press @($VK.Plus)
        Press @($VK.Left)
        Press @($VK.Zero)
        Press @($VK.Plus)
    } {
        param($state, $first)
        $view = Read-View $state 'A'
        Assert-That (Near $view.W (1 / 1.15) 0.02) 'Zero resets the view, then one plus zooms in one step.' $state
    } | Out-Null

    Invoke-Scenario 'keyboard layouts and modes' @($wide, $square) @('--layout', 'side') {
        param($origin, $first)
        Press @($VK.Control, $VK.Pad3)
        Press @($VK.F3)
        Press @($VK.Control, $VK.T)
    } {
        param($state, $first)
        Assert-That ($state -match 'Layout: Vertical') 'Ctrl+3 should switch to the vertical layout.' $state
        Assert-That ($state -match 'top most True') 'Ctrl+T should keep the window on top.' $state
        Assert-That ($state -match 'show FPS True') 'F3 should show the FPS readout.' $state
        $a = Read-Tile $state 'A'
        $b = Read-Tile $state 'B'
        Assert-That ($a.Y + $a.H -le $b.Y + 1) 'The vertical layout should stack the tiles.' $state
    } | Out-Null

    Invoke-Scenario 'keyboard only context menu' @($wide) @() {
        param($origin, $first)
        # The Menu key and Shift+F10 are how a keyboard user reaches every command the right-click menu offers.
        Press @($VK.Apps)
        Pause-Input 700
        Press @($VK.Escape)
        Press @($VK.Shift, $VK.F10)
        Pause-Input 700
        Press @($VK.Down)
        Press @($VK.Escape)
        Pause-Input 500
        Press @($VK.Apps)
        Pause-Input 700
        Press @($VK.Escape)
        Pause-Input 500
    } {
        param($state, $first)
        Assert-That ($state -match 'Context menu: opened 3 times, open now False') 'The Menu key and Shift+F10 should each open the context menu, and Escape should close it.' $state
    } | Out-Null

    Invoke-Scenario 'layout shortcuts and single toggle' @($wide, $square) @('--layout', 'side') {
        param($origin, $first)
        Press @($VK.Control, $VK.Pad4)
        Press @($VK.D)
        Press @($VK.D)
    } {
        param($state, $first)
        Assert-That ($state -match 'Layout: PictureInPicture \(setting PictureInPicture, last dual PictureInPicture\)') 'D should return to the last dual layout.' $state
    } | Out-Null

    Invoke-Scenario 'picture in picture move and resize' @($wide, $square) @('--layout', 'pip') {
        param($origin, $first)
        $inset = Read-Tile $first 'B'
        $left = $origin.X + $inset.X
        $top = $origin.Y + $inset.Y
        # The inset starts against the bottom edge, so the header drag goes left and up.
        Drag ($left + [int]($inset.W / 2)) ($top + 10) ($left + [int]($inset.W / 2) - 120) ($top + 10 - 60)
        # The bottom right handle makes it bigger. The inset moved, so aim relative to its new position.
        Drag ($left - 120 + $inset.W - 8) ($top - 60 + $inset.H - 8) ($left - 120 + $inset.W + 40) ($top - 60 + $inset.H + 40)
    } {
        param($state, $first)
        $before = Read-Tile $first 'B'
        $after = Read-Tile $state 'B'
        Assert-That ($after.X -lt $before.X - 60 -and $after.Y -lt $before.Y - 30) 'Dragging the header should move the inset left and up.' $state
        Assert-That ($after.W -gt $before.W + 10) 'Dragging the handle should make the inset larger.' $state
    } | Out-Null

    Invoke-Scenario 'cursor shapes' @($wide, $square) @('--layout', 'pip') {
        param($origin, $first)
        $main = Read-Tile $first 'A'
        $inset = Read-Tile $first 'B'
        $mainX = $origin.X + $main.X + 40
        $mainY = $origin.Y + $main.Y + 40
        MoveTo $mainX $mainY
        Assert-Cursor $Cursor.Arrow 'Over an unzoomed picture' $first
        Assert-That ($inset.X -gt 100) "The inset should start away from the left edge." $first
        $left = $origin.X + $inset.X
        $top = $origin.Y + $inset.Y
        MoveTo ($left + [int]($inset.W / 2)) ($top + 10)
        Assert-Cursor $Cursor.SizeAll 'Over the inset header' $first
        MoveTo ($left + $inset.W - 8) ($top + $inset.H - 8)
        Assert-Cursor $Cursor.SizeNwse 'Over the inset resize handle' $first
        MoveTo ($left + [int]($inset.W / 2)) ($top + [int]($inset.H / 2))
        Assert-Cursor $Cursor.SizeAll 'Over the unzoomed inset picture, where a drag moves the inset' $first
        MoveTo $mainX $mainY
        [Native]::keybd_event([byte]$VK.Shift, 0, 0, [UIntPtr]::Zero)
        Pause-Input 200
        Assert-Cursor $Cursor.Cross 'Over a picture with Shift held' $first
        [Native]::keybd_event([byte]$VK.Shift, 0, 2, [UIntPtr]::Zero)
        Assert-Cursor $Cursor.Arrow 'After releasing Shift' $first
        Wheel 3
        MoveTo ($mainX + 5) ($mainY + 5)
        Assert-Cursor $Cursor.Hand 'Over a zoomed picture' $first
    } {
        param($state, $first)
        $view = Read-View $state 'A'
        Assert-That ($view.W -lt 0.9) 'The wheel should have zoomed the picture.' $state
    } | Out-Null

    'PASS: wheel zoom, drag to pan, select a focus area, zoom keys, layout shortcuts, FPS and always-on-top keys, keyboard-only context menu, inset move and resize, cursor shapes.'
}
finally {
    Remove-Item -LiteralPath $stage.FullName -Recurse -Force -ErrorAction SilentlyContinue
}

