param(
    # A folder with WebcamWindows.WinUI.exe. Defaults to the Release build output.
    [string]$AppDirectory = (Join-Path $PSScriptRoot '..\WebcamWindows.WinUI\bin\Release\net11.0-windows10.0.26100.0\win-x64'),
    [int]$Seconds = 10,
    [string[]]$Pipelines = @('rgb32', 'gpu'),
    [string[]]$Layouts = @('single', 'side'),
    [string[]]$Sources = @('1280x720 Nv12', '1920x1080 Nv12', '1920x1080 Yuy2'),
    [string]$OutputPath
)

# Runs the viewer's benchmark over looping 25 fps synthetic sources and prints one row per combination.
# The sources are paced files, so this measures the viewer's own cost, not the camera.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'New-TestVideo.ps1')

$exe = Get-Item -LiteralPath (Join-Path (Resolve-Path $AppDirectory) 'WebcamWindows.WinUI.exe')
$stage = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "webcam bench $([guid]::NewGuid())")
try {
    $rows = foreach ($source in $Sources) {
        $size, $format = $source -split ' '
        $width, $height = $size -split 'x' | ForEach-Object { [int]$_ }
        $video = Join-Path $stage.FullName "$source.avi"
        New-TestVideo $video -Width $width -Height $height -Format $format -Frames 30

        foreach ($layout in $Layouts) {
            foreach ($pipeline in $Pipelines) {
                $result = Join-Path $stage.FullName "result $source $layout $pipeline.txt"
                $videos = if ($layout -eq 'single') { @($video) } else { @($video, $video) }
                $quoted = ($videos | ForEach-Object { "`"$_`"" }) -join ' '
                $process = Start-Process -FilePath $exe.FullName -WorkingDirectory $exe.DirectoryName -PassThru `
                    -ArgumentList "--benchmark `"$result`" $quoted --layout $layout --pipeline $pipeline --seconds $Seconds"
                if (!$process.WaitForExit(($Seconds + 60) * 1000)) {
                    Stop-Process -Id $process.Id
                    throw "The benchmark for $source $layout $pipeline did not finish."
                }
                $report = Get-Content -LiteralPath $result -Raw
                if ($process.ExitCode -ne 0) { throw "The benchmark for $source $layout $pipeline failed: $report" }

                $cpu = [regex]::Match($report, 'CPU: ([\d.]+) %').Groups[1].Value
                $memory = [regex]::Match($report, 'Working set: ([\d.]+) MB').Groups[1].Value
                $present = [regex]::Match($report, 'Present: ([\d.]+)').Groups[1].Value
                $captured = ([regex]::Matches($report, 'capture ([\d.]+) fps') | ForEach-Object { $_.Groups[1].Value }) -join ' / '
                $shown = ([regex]::Matches($report, 'shown ([\d.]+) fps') | ForEach-Object { $_.Groups[1].Value }) -join ' / '
                [pscustomobject]@{
                    Source = $source; Layout = $layout; Pipeline = $pipeline
                    CaptureFps = $captured; ShownFps = $shown; PresentFps = $present
                    CpuPercent = $cpu; WorkingSetMB = $memory
                }
            }
        }
    }
    $table = $rows | Format-Table -AutoSize | Out-String -Width 200
    $table
    if ($OutputPath) { Set-Content -LiteralPath $OutputPath -Value $table -Encoding utf8 }
}
finally {
    Remove-Item -LiteralPath $stage.FullName -Recurse -Force
}
