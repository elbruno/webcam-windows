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
    foreach ($match in [regex]::Matches($Report, 'Tile ([AB]): image (-?\d+),(-?\d+),(\d+)x(\d+) px; top BGR=(\w+); bottom BGR=(\w+)')) {
        $g = $match.Groups
        [pscustomobject]@{
            Name = $g[1].Value; X = [int]$g[2].Value; Y = [int]$g[3].Value
            W = [int]$g[4].Value; H = [int]$g[5].Value; Top = $g[6].Value; Bottom = $g[7].Value
        }
    }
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

    $single
    'PASS: native x64 package, relocated launch, single/side/vertical/picture-in-picture layouts, zoomed view, legacy import, missing-source handling.'
}
finally {
    Remove-Item -LiteralPath $stage.FullName -Recurse -Force
}
