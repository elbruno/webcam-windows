param(
    [string]$ZipPath = (Join-Path $PSScriptRoot '..\publish\WebcamWindows.WinUI-win-x64-preview.zip')
)

$ErrorActionPreference = 'Stop'

function New-TestVideo([string]$Path) {
    $width = 96
    $height = 64
    $frames = 18
    $frameBytes = $width * $height * 3
    $writer = [IO.BinaryWriter]::new([IO.File]::Create($Path))
    try {
        function FourCC([string]$Id) { $writer.Write([Text.Encoding]::ASCII.GetBytes($Id)) }
        function Words([int[]]$Values) { foreach ($value in $Values) { $writer.Write($value) } }
        function Chunk([string]$Id, [scriptblock]$Body) {
            FourCC $Id
            $sizeField = $writer.BaseStream.Position
            $writer.Write(0)
            & $Body
            $end = $writer.BaseStream.Position
            $writer.BaseStream.Position = $sizeField
            $writer.Write([int]($end - $sizeField - 4))
            $writer.BaseStream.Position = $end
            if (($end - $sizeField) % 2 -ne 0) { $writer.Write([byte]0) }
        }

        # A bottom-up RGB DIB: blue on the bottom and red on the top.
        $pixels = [byte[]]::new($frameBytes)
        for ($offset = 0; $offset -lt $frameBytes / 2; $offset += 3) { $pixels[$offset] = 255 }
        for ($offset = $frameBytes / 2 + 2; $offset -lt $frameBytes; $offset += 3) { $pixels[$offset] = 255 }
        Chunk 'RIFF' {
            FourCC 'AVI '
            Chunk 'LIST' {
                FourCC 'hdrl'
                Chunk 'avih' { Words @(40000, ($frameBytes * 25), 0, 16, $frames, 0, 1, $frameBytes, $width, $height, 0, 0, 0, 0) }
                Chunk 'LIST' {
                    FourCC 'strl'
                    Chunk 'strh' {
                        FourCC 'vids'
                        FourCC 'DIB '
                        Words @(0, 0, 0, 1, 25, 0, $frames, $frameBytes, -1, 0)
                        foreach ($edge in 0, 0, $width, $height) { $writer.Write([int16]$edge) }
                    }
                    Chunk 'strf' {
                        Words @(40, $width, $height)
                        $writer.Write([int16]1)
                        $writer.Write([int16]24)
                        Words @(0, $frameBytes, 0, 0, 0, 0)
                    }
                }
            }
            Chunk 'LIST' {
                FourCC 'movi'
                for ($i = 0; $i -lt $frames; $i++) { Chunk '00db' { $writer.Write($pixels) } }
            }
            Chunk 'idx1' {
                for ($i = 0; $i -lt $frames; $i++) {
                    FourCC '00db'
                    Words @(16, (4 + $i * ($frameBytes + 8)), $frameBytes)
                }
            }
        }
    }
    finally { $writer.Dispose() }
}

function Invoke-Smoke([IO.FileInfo]$Exe, [string]$Video, [string]$Result, [int]$ExitCode) {
    $process = Start-Process -FilePath $Exe.FullName -WorkingDirectory $Exe.DirectoryName `
        -ArgumentList "--smoke-test `"$Result`" `"$Video`"" -PassThru
    try {
        if (!$process.WaitForExit(30000)) {
            Stop-Process -Id $process.Id
            $process.WaitForExit()
            throw 'The packaged viewer did not finish its smoke test within 30 seconds.'
        }
        $actual = Get-Content -LiteralPath $Result -Raw
        if ($process.ExitCode -ne $ExitCode) {
            throw "Expected exit code $ExitCode, got $($process.ExitCode): $actual"
        }
        return $actual
    }
    finally { $process.Dispose() }
}

$stage = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "webcam smoke $([guid]::NewGuid())")
try {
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

    $video = Join-Path $stage.FullName 'synthetic camera pattern.avi'
    New-TestVideo $video
    $success = Invoke-Smoke $exe $video (Join-Path $stage.FullName 'preview result.txt') 0
    $frameCount = [regex]::Match($success, 'Presented video frames: (\d+)')
    if (!$frameCount.Success -or [int]$frameCount.Groups[1].Value -lt 2 -or
        $success -notmatch 'Frame: 96 x 64; top BGR=0000FF; bottom BGR=FF0000') {
        throw "The preview did not present multiple correctly oriented RGB32 frames: $success"
    }

    $failure = Invoke-Smoke $exe (Join-Path $stage.FullName 'missing video.avi') `
        (Join-Path $stage.FullName 'expected error.txt') 1
    if ($failure -notmatch 'Preview stopped.*opening the video source' -or
        $failure -notmatch 'Presented video frames: 0') {
        throw "The preview did not explicitly report the missing source: $failure"
    }

    $success
    'PASS: native x64 ZIP, relocated XAML launch, asynchronous RGB32 frames, D3D11 presentation, and missing-source handling.'
}
finally {
    Remove-Item -LiteralPath $stage.FullName -Recurse -Force
}
