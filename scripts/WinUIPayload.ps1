function Get-WinUIExecutable([string]$Directory, [string]$Architecture) {
    $exe = Get-Item -LiteralPath (Join-Path $Directory 'WebcamWindows.WinUI.exe') -ErrorAction Stop
    if (!(Test-Path -LiteralPath (Join-Path $Directory 'WebcamWindows.WinUI.pri') -PathType Leaf) -or
        (Get-ChildItem -LiteralPath $Directory -Filter 'coreclr.dll' -Recurse -File)) {
        throw 'Expected compiled XAML resources and no CoreCLR payload.'
    }

    $machine = @{ x64 = 0x8664; arm64 = 0xAA64 }[$Architecture]
    $pe = [IO.BinaryReader]::new($exe.OpenRead())
    try {
        $pe.BaseStream.Position = 0x3c
        $header = $pe.ReadUInt32()
        $pe.BaseStream.Position = $header
        if ($pe.ReadUInt32() -ne 0x4550 -or $pe.ReadUInt16() -ne $machine) {
            throw "The executable is not a Windows $Architecture PE."
        }
        $pe.BaseStream.Position = $header + 24
        if ($pe.ReadUInt16() -ne 0x20b) { throw 'Expected a PE32+ executable.' }
        $pe.BaseStream.Position = $header + 24 + 112 + 14 * 8
        if (($pe.ReadUInt32() -bor $pe.ReadUInt32()) -ne 0) {
            throw 'The native executable has a CLR header.'
        }
    }
    finally { $pe.Dispose() }
    $exe
}

function Publish-WinUIPayload([string]$Directory, [string]$Architecture) {
    $project = Join-Path $PSScriptRoot '..\WebcamWindows.WinUI\WebcamWindows.WinUI.csproj'
    dotnet publish $project -c Release -r "win-$Architecture" -o $Directory | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Native AOT publish for $Architecture failed (exit $LASTEXITCODE)." }

    Get-ChildItem -LiteralPath $Directory -Filter '*.pdb' -Recurse -File | Remove-Item
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\LICENSE') -Destination $Directory
    Get-WinUIExecutable $Directory $Architecture
}
