param(
    [string]$OutputPath = (Join-Path $PSScriptRoot '..\publish\WebcamWindows.WinUI-win-x64-preview.zip')
)

$ErrorActionPreference = 'Stop'
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
$project = Join-Path $PSScriptRoot '..\WebcamWindows.WinUI\WebcamWindows.WinUI.csproj'
$stage = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "webcam-winui-$([guid]::NewGuid())")
try {
    $app = Join-Path $stage.FullName 'app'
    dotnet publish $project -c Release -r win-x64 -o $app
    if ($LASTEXITCODE -ne 0) { throw "Native AOT publish failed (exit $LASTEXITCODE)." }

    Get-ChildItem -LiteralPath $app -Filter '*.pdb' -Recurse -File | Remove-Item
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\LICENSE') -Destination $app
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
