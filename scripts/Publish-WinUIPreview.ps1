param(
    [string]$OutputPath,
    [ValidateSet('x64', 'arm64')]
    [string]$Architecture = 'x64'
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WinUIPayload.ps1')
if (!$OutputPath) {
    $OutputPath = Join-Path $PSScriptRoot "..\publish\WebcamWindows.WinUI-win-$Architecture-preview.zip"
}
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
$stage = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "webcam-winui-$([guid]::NewGuid())")
try {
    $app = Join-Path $stage.FullName 'app'
    $null = Publish-WinUIPayload $app $Architecture
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $stage.FullName 'preview.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $zip)
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
    Move-Item -LiteralPath $zip -Destination $destination -Force
    Get-Item -LiteralPath $destination | Select-Object FullName, Length
}
finally {
    Remove-Item -LiteralPath $stage.FullName -Recurse -Force
}
