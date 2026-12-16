param(
    [Parameter(Mandatory)]
    [string]$InnoSetupCompiler,
    [ValidateSet('x64', 'arm64')]
    [string[]]$Architecture = @('x64', 'arm64'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\publish\installers')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WinUIPayload.ps1')
$compiler = (Get-Item -LiteralPath $InnoSetupCompiler).FullName
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$recipe = Join-Path $PSScriptRoot 'WebcamWindows.WinUI.iss'
$stage = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "webcam-installers-$([guid]::NewGuid())")
try {
    $installers = foreach ($target in ($Architecture | Select-Object -Unique)) {
        $target = $target.ToLowerInvariant()
        $payload = Join-Path $stage.FullName $target
        $exe = Publish-WinUIPayload $payload $target
        $version = $exe.VersionInfo.ProductVersion.Split('+')[0]
        if ($version -notmatch '^\d+\.\d+\.\d+$') {
            throw "Expected a three-part application version; got '$version'."
        }
        New-Item -ItemType File -Path (Join-Path $payload 'WebcamWindows.WinUI.installed') | Out-Null

        & $compiler /Q "/DAppVersion=$version" "/DTargetArchitecture=$target" "/DPayloadDir=$payload" `
            "/O$($stage.FullName)" $recipe | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed for $target (exit $LASTEXITCODE)." }

        Get-Item -LiteralPath (Join-Path $stage.FullName "WebcamWindows.WinUI-$version-win-$target-setup.exe")
    }

    foreach ($installer in $installers) {
        if (Test-Path -LiteralPath (Join-Path $destination $installer.Name)) {
            throw "Installer '$($installer.Name)' already exists in '$destination'. Use a new output directory."
        }
    }
    [void][IO.Directory]::CreateDirectory($destination)
    foreach ($installer in $installers) {
        Move-Item -LiteralPath $installer.FullName -Destination $destination -ErrorAction Stop
        Get-Item -LiteralPath (Join-Path $destination $installer.Name)
    }
}
finally {
    Remove-Item -LiteralPath $stage.FullName -Recurse -Force
}
