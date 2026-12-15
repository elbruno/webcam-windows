param(
    [string]$ZipPath = (Join-Path $PSScriptRoot '..\publish\WebcamWindows.WinUI-win-x64-preview.zip'),
    # Runs an unpackaged build folder directly and skips the package checks. Useful while developing.
    [string]$AppDirectory
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'New-TestVideo.ps1')

$Red = '0000FF'
$Blue = 'FF0000'

function Invoke-Viewer([IO.FileInfo]$Exe, [string[]]$Arguments, [string]$Result, [int]$ExitCode) {
    $quoted = ($Arguments | ForEach-Object { "`"$_`"" }) -join ' '
    $process = Start-Process -FilePath $Exe.FullName -WorkingDirectory $Exe.DirectoryName `
        -ArgumentList "--smoke-test `"$Result`" $quoted" -PassThru
    try {
        if (!$process.WaitForExit(60000)) {
            Stop-Process -Id $process.Id
            $process.WaitForExit()
            throw 'The viewer did not finish its smoke test within 60 seconds.'
        }
        $actual = if (Test-Path -LiteralPath $Result) { Get-Content -LiteralPath $Result -Raw } else { '(no result file)' }
        if ($process.ExitCode -ne $ExitCode) {
            throw "Expected exit code $ExitCode, got $($process.ExitCode): $actual"
        }
        return $actual
    }
    finally { $process.Dispose() }
}

function Get-Tiles([string]$Report) {
    foreach ($match in [regex]::Matches($Report, 'Tile ([AB]): image (-?\d+),(-?\d+),(\d+)x(\d+) px; (?:format ([\w]+); )?top BGR=(\w+); bottom BGR=(\w+)')) {
        $g = $match.Groups
        [pscustomobject]@{
            Name = $g[1].Value; X = [int]$g[2].Value; Y = [int]$g[3].Value
            W = [int]$g[4].Value; H = [int]$g[5].Value; Format = $g[6].Value; Top = $g[7].Value; Bottom = $g[8].Value
        }
    }
}

# Colors from a YUV conversion can differ from the exact value by a level or two.
function Test-Color([string]$Actual, [string]$Expected) {
    for ($i = 0; $i -lt 6; $i += 2) {
        $difference = [int]::Parse($Actual.Substring($i, 2), 'AllowHexSpecifier') - [int]::Parse($Expected.Substring($i, 2), 'AllowHexSpecifier')
        if ([math]::Abs($difference) -gt 3) { return $false }
    }
    $true
}

function Assert-That([bool]$Condition, [string]$Message, [string]$Report) {
    if (!$Condition) { throw "$Message`n$Report" }
}

function Test-Scenario([string]$Name, [IO.FileInfo]$Exe, [string[]]$Arguments, [scriptblock]$Check, [string]$Directory) {
    $result = Join-Path $Directory "$Name result.txt"
    $report = Invoke-Viewer $Exe $Arguments $result 0
    $frames = [regex]::Match($report, 'Presented frames: (\d+)')
    Assert-That ($frames.Success -and [int]$frames.Groups[1].Value -ge 2) "${Name}: fewer than two frames were presented." $report
    $window = [regex]::Match($report, 'Window: (\d+) x (\d+) px')
    $tiles = @(Get-Tiles $report)
    & $Check $tiles ([int]$window.Groups[1].Value) ([int]$window.Groups[2].Value) $report
    Write-Host "  ok  $Name"
    $report
}

$stage = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "webcam smoke $([guid]::NewGuid())")
try {
    if ($AppDirectory) {
        $exe = Get-Item -LiteralPath (Join-Path (Resolve-Path $AppDirectory) 'WebcamWindows.WinUI.exe')
    }
    else {
        $app = Join-Path $stage.FullName 'relocated app'
        Expand-Archive -LiteralPath $ZipPath -DestinationPath $app
        $exe = Get-Item -LiteralPath (Join-Path $app 'WebcamWindows.WinUI.exe')
        if (!(Test-Path -LiteralPath (Join-Path $app 'WebcamWindows.WinUI.pri')) -or
            (Get-ChildItem -LiteralPath $app -Filter 'coreclr.dll' -Recurse -File)) {
            throw 'Expected compiled XAML resources and no CoreCLR payload.'
        }

        $pe = [IO.BinaryReader]::new($exe.OpenRead())
        try {
            $pe.BaseStream.Position = 0x3c
            $header = $pe.ReadUInt32()
            $pe.BaseStream.Position = $header
            if ($pe.ReadUInt32() -ne 0x4550 -or $pe.ReadUInt16() -ne 0x8664) {
                throw 'The executable is not a Windows x64 PE.'
            }
            $pe.BaseStream.Position = $header + 24 + 112 + 14 * 8
            if (($pe.ReadUInt32() -bor $pe.ReadUInt32()) -ne 0) {
                throw 'The native executable has a CLR header.'
            }
        }
        finally { $pe.Dispose() }
    }

    $wide = Join-Path $stage.FullName 'synthetic wide camera.avi'
    $square = Join-Path $stage.FullName 'synthetic square camera.avi'
    New-TestVideo $wide -Width 96 -Height 64
    New-TestVideo $square -Width 64 -Height 64
    $dir = $stage.FullName

    $single = Test-Scenario 'single camera' $exe @($wide) {
        param($tiles, $w, $h, $report)
        Assert-That ($tiles.Count -eq 1) 'Expected one tile.' $report
        $a = $tiles[0]
        Assert-That ($a.Top -eq $Red -and $a.Bottom -eq $Blue) 'The picture is not upright or has the wrong colors.' $report
        Assert-That ([math]::Abs($a.W / $a.H - 1.5) -lt 0.05) 'The picture is stretched.' $report
        Assert-That ($a.X -ge 0 -and $a.Y -ge 0 -and $a.X + $a.W -le $w + 1 -and $a.Y + $a.H -le $h + 1) 'The picture is outside the window.' $report
    } $dir

    Test-Scenario 'side by side' $exe @($wide, $square, '--layout', 'side') {
        param($tiles, $w, $h, $report)
        Assert-That ($tiles.Count -eq 2) 'Expected two tiles.' $report
        $a, $b = $tiles
        Assert-That ($a.Top -eq $Red -and $a.Bottom -eq $Blue -and $b.Top -eq $Red -and $b.Bottom -eq $Blue) 'Wrong tile colors.' $report
        Assert-That ($a.X + $a.W -le $b.X + 1) 'The tiles overlap horizontally.' $report
        Assert-That ([math]::Abs($a.W / $a.H - 1.5) -lt 0.05 -and [math]::Abs($b.W / $b.H - 1.0) -lt 0.05) 'A tile is stretched.' $report
    } $dir | Out-Null

    Test-Scenario 'vertical' $exe @($wide, $square, '--layout', 'top') {
        param($tiles, $w, $h, $report)
        $a, $b = $tiles
        Assert-That ($tiles.Count -eq 2 -and $a.Y + $a.H -le $b.Y + 1) 'The tiles are not stacked.' $report
        Assert-That ($a.Top -eq $Red -and $b.Bottom -eq $Blue) 'Wrong tile colors.' $report
    } $dir | Out-Null

    Test-Scenario 'picture in picture' $exe @($wide, $square, '--layout', 'pip') {
        param($tiles, $w, $h, $report)
        $a, $b = $tiles
        Assert-That ($tiles.Count -eq 2 -and $b.W -lt $a.W -and $b.W -lt $w / 2) 'The inset is not smaller than the main picture.' $report
        Assert-That ($b.X -ge 0 -and $b.Y -ge 0 -and $b.X + $b.W -le $w + 1 -and $b.Y + $b.H -le $h + 1) 'The inset is outside the window.' $report
        Assert-That ($b.Top -eq $Red -and $b.Bottom -eq $Blue) 'The inset was not drawn on top.' $report
    } $dir | Out-Null

    $cropped = '{"CameraLayout":"Single","CameraViews":{"test-video-0":{"X":0,"Y":0,"Width":1,"Height":0.5,"PreviewFrameRate":30}}}'
    $cropCheck = {
        param($tiles, $w, $h, $report)
        $a = $tiles[0]
        Assert-That ([math]::Abs($a.W / $a.H - 3.0) -lt 0.1) 'The zoomed view should be about 3:1.' $report
        Assert-That ($a.Top -eq $Red -and $a.Bottom -eq $Red) 'The zoomed view should show only the red half.' $report
    }
    $settingsFile = Join-Path $dir 'cropped settings.json'
    Set-Content -LiteralPath $settingsFile -Value $cropped -Encoding utf8
    Test-Scenario 'zoomed view from settings' $exe @($wide, '--settings', $settingsFile) $cropCheck $dir | Out-Null

    $legacyDir = New-Item -ItemType Directory -Path (Join-Path $dir 'legacy')
    Set-Content -LiteralPath (Join-Path $legacyDir.FullName 'WebcamWindows.json') -Value $cropped -Encoding utf8
    Test-Scenario 'legacy settings import' $exe @($wide, '--settings', (Join-Path $legacyDir.FullName 'WebcamWindows.WinUI.json')) $cropCheck $dir | Out-Null

    $failure = Invoke-Viewer $exe @((Join-Path $dir 'missing video.avi')) (Join-Path $dir 'expected error.txt') 1
    Assert-That ($failure -match 'The sources did not deliver video' -and $failure -match 'Failed') 'The viewer did not report the missing source.' $failure
    Write-Host '  ok  missing source is reported'

    foreach ($format in 'Yuy2', 'Nv12') {
        $yuv = Join-Path $stage.FullName "synthetic $format camera.avi"
        New-TestVideo $yuv -Width 96 -Height 64 -Format $format
        foreach ($pipeline in 'gpu', 'rgb32') {
            Test-Scenario "$format camera, $pipeline pipeline" $exe @($yuv, '--pipeline', $pipeline) {
                param($tiles, $w, $h, $report)
                $a = $tiles[0]
                $expected = if ($pipeline -eq 'gpu') { $format.ToUpperInvariant() } else { 'RGB32' }
                Assert-That ($a.Format -eq $expected) "Expected the $expected pixel format." $report
                Assert-That ((Test-Color $a.Top $Red) -and (Test-Color $a.Bottom $Blue)) 'The converted picture has the wrong colors or is upside down.' $report
                Assert-That ([math]::Abs($a.W / $a.H - 1.5) -lt 0.05) 'The picture is stretched.' $report
            } $dir | Out-Null
        }
    }

    $nv12 = Join-Path $stage.FullName 'synthetic Nv12 camera.avi'
    foreach ($case in @(
        @{ Name = 'rgb32'; Arguments = @($wide, '--pipeline', 'rgb32') },
        @{ Name = 'NV12 gpu'; Arguments = @($nv12, '--pipeline', 'gpu') },
        @{ Name = 'two cameras'; Arguments = @($wide, $square, '--layout', 'side', '--pipeline', 'gpu') })) {
        Test-Scenario "device loss recovery, $($case.Name)" $exe ($case.Arguments + '--recovery') {
            param($tiles, $w, $h, $report)
            Assert-That ($report -match 'Recovery: ok \(device losses 1,') 'The renderer did not recover from a lost graphics device.' $report
        } $dir | Out-Null
    }

    $phantom = Invoke-Viewer $exe @('--phantom-cameras') (Join-Path $dir 'phantom cameras.txt') 0
    Assert-That (!$phantom.Contains('FAILED')) 'A two camera menu check failed.' $phantom
    foreach ($name in 'both cameras fail to open', 'two cameras assigned', 'error marked', 'failure text', 'camera menu', 'second camera menu',
        'swap enabled', 'swap', 'camera menu after swap', 'single camera', 'second camera remembered') {
        Assert-That ($phantom.Contains("Phantom ${name}: ok")) "Two camera check missing: $name" $phantom
    }
    Write-Host '  ok  two camera menus, swap and error marking (phantom cameras)'

    $lifecycle = Test-Scenario 'tray and lifecycle' $exe @($wide, '--pipeline', 'gpu', '--lifecycle') {
        param($tiles, $w, $h, $report)
        foreach ($expected in 'Tray: icon added', 'Tray menu: shown 1 time', 'Minimize: window hidden True, cameras released True',
            'Tray click: window visible True, picture back True, activations 1', 'Close button: window hidden True',
            'Tray click again: window visible True, picture back True, activations 2') {
            Assert-That ($report.Contains($expected)) "Lifecycle check failed: $expected" $report
        }
        $restored = [regex]::Match($report, 'Restored tile A: image -?\d+,-?\d+,\d+x\d+ px; format (\w+); top BGR=(\w+); bottom BGR=(\w+)')
        Assert-That $restored.Success 'The restored picture was not reported.' $report
        Assert-That ($restored.Groups[1].Value -eq 'RGB32' -and $restored.Groups[2].Value -eq $Red -and $restored.Groups[3].Value -eq $Blue) `
            'The picture after restoring from the tray is wrong.' $report
    } $dir | Out-Null

    $modesSettings = Join-Path $dir 'window modes settings.json'
    $modes = Test-Scenario 'window modes' $exe @($wide, '--settings', $modesSettings, '--modes') {
        param($tiles, $w, $h, $report)
        Assert-That (!$report.Contains('FAILED')) 'A window mode check failed.' $report
        foreach ($name in 'start', 'borderless', 'always on top', 'full screen', 'leave full screen', 'restore frame',
            'fit to picture', 'remember size', 'borderless round trip', 'menu', 'dialog shortcuts', 'dialog diagnostics',
            'dialog background', 'clipboard package') {
            Assert-That ($report.Contains("Modes ${name}: ok")) "Window mode check missing: $name" $report
        }
        Assert-That ($report -match 'Modes saved client: \d+x\d+') 'The saved window size was not reported.' $report
    } $dir
    $saved = [regex]::Match($modes, 'Modes saved client: (\d+)x(\d+)')
    Test-Scenario 'window size is remembered' $exe @($wide, '--settings', $modesSettings) {
        param($tiles, $w, $h, $report)
        Assert-That ($w -eq [int]$saved.Groups[1].Value -and $h -eq [int]$saved.Groups[2].Value) `
            "The window opened at $w x $h instead of the saved $($saved.Groups[1].Value) x $($saved.Groups[2].Value)." $report
    } $dir | Out-Null

    $single
    'PASS: native x64 package, relocated launch, single/side/vertical/picture-in-picture layouts, zoomed view, legacy import, missing-source handling, YUY2 and NV12 on the GPU and RGB32 pipelines, tray icon, minimize and close to tray with camera release and restore, device loss recovery, two camera menus with swap and error marking, borderless, always on top, full screen, fit to picture and remembered window size.'
}
finally {
    Remove-Item -LiteralPath $stage.FullName -Recurse -Force
}
