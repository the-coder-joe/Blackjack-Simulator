[CmdletBinding()]
param([string]$Name = ("windows-x64-" + (Get-Date -Format "yyyyMMdd-HHmmss")))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
if ($env:OS -ne 'Windows_NT' -or -not [Environment]::Is64BitProcess -or
    [System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString() -ne 'X64') {
    throw 'Run from an x64 Windows PowerShell process.'
}
if ($Name -notmatch '^[a-zA-Z0-9][a-zA-Z0-9_-]*$') { throw 'Invalid package name.' }
$root = Split-Path $PSScriptRoot -Parent
$native = Join-Path $root 'build/native'
$output = Join-Path $root "build/packages/$Name"
if (Test-Path -LiteralPath $output) { throw "Output already exists: $output" }
$publish = Join-Path $output 'desktop'
$feed = Join-Path $output 'offline-feed'
New-Item -ItemType Directory -Path $publish, $feed | Out-Null

function Invoke-CheckedCommand {
    param([string]$Command, [string[]]$Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed with exit code $LASTEXITCODE." }
}

function Assert-X64Image {
    param([string]$Path)
    $stream = [IO.File]::OpenRead($Path)
    $reader = [IO.BinaryReader]::new($stream)
    try {
        if ($reader.ReadUInt16() -ne 0x5A4D) { throw "Invalid PE image: $Path" }
        $stream.Position = 0x3C
        $offset = $reader.ReadInt32()
        $stream.Position = $offset
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) {
            throw "Expected x64 PE image: $Path"
        }
    } finally { $reader.Dispose() }
}

Push-Location $root
try {
    $cmake = Join-Path $root 'build/tools/cmake/data/bin/cmake.exe'
    if (-not (Test-Path -LiteralPath $cmake)) { $cmake = 'cmake' }
    Invoke-CheckedCommand $cmake @('-S', $root, '-B', $native, '-G', 'Visual Studio 17 2022', '-A', 'x64')
    Invoke-CheckedCommand $cmake @('--build', $native, '--config', 'Release', '--target', 'blackjack_native', '--', '/m:1', '/nr:false')
    $dll = Join-Path $native 'Release/blackjack_native.dll'
    if (-not (Test-Path -LiteralPath $dll)) { $dll = Join-Path $native 'blackjack_native.dll' }
    Assert-X64Image $dll
    $project = Join-Path $root 'src/Blackjack.Desktop/Blackjack.Desktop.csproj'
    Invoke-CheckedCommand dotnet @('restore', $project, '--source', $feed, '-p:RuntimeIdentifier=win-x64', '-p:DisableTransitiveFrameworkReferenceDownloads=true', '-p:SelfContained=false', '-p:PlatformTarget=x64', '-m:1', '-p:NuGetAudit=false')
    Invoke-CheckedCommand dotnet @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--no-restore', '--self-contained', 'false', '-p:PlatformTarget=x64', '-p:UseAppHost=true', '-m:1', '-p:UseSharedCompilation=false', '-o', $publish)
    Copy-Item -LiteralPath $dll -Destination (Join-Path $publish 'blackjack_native.dll') -Force
    foreach ($document in @('README.md','Parity-Audit.md','Validation.md')) {
        Copy-Item -LiteralPath (Join-Path $root $document) -Destination $publish
    }
    Assert-X64Image (Join-Path $publish 'Blackjack.Desktop.exe')
    Assert-X64Image (Join-Path $publish 'blackjack_native.dll')
    foreach ($required in @('Blackjack.Desktop.dll', 'Blackjack.Desktop.runtimeconfig.json', 'Blackjack.Desktop.deps.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $publish $required))) { throw "Missing $required" }
    }
    $files = @(Get-ChildItem -LiteralPath $publish -File -Recurse | Sort-Object FullName)
    $hashes = @{}
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($publish.Length + 1).Replace('\', '/')
        $hashes[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    }
    $manifest = @($hashes.Keys | Sort-Object | ForEach-Object { "$($hashes[$_])  $_" })
    $manifest | Set-Content -LiteralPath (Join-Path $publish 'SHA256SUMS.txt') -Encoding ascii
    $zip = Join-Path $output "$Name.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($publish, $zip)
    $hashes['SHA256SUMS.txt'] = (Get-FileHash -LiteralPath (Join-Path $publish 'SHA256SUMS.txt') -Algorithm SHA256).Hash
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $entries = @($archive.Entries | Where-Object { -not $_.FullName.EndsWith('/') })
        if ($entries.Count -ne $hashes.Count) { throw 'ZIP file count mismatch.' }
        foreach ($entry in $entries) {
            $key = $entry.FullName.Replace('\', '/')
            if (-not $hashes.ContainsKey($key)) { throw "Unexpected ZIP entry $key" }
            $stream = $entry.Open()
            try { $actual = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
            finally { $stream.Dispose() }
            if ($actual -ne $hashes[$key]) { throw "ZIP checksum mismatch: $key" }
        }
    } finally { $sha.Dispose(); $archive.Dispose() }
    $zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    "$zipHash  $Name.zip" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
    Write-Host "Verified package: $zip"
} finally { Pop-Location }
