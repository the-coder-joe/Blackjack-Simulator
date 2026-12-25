[CmdletBinding()]
param([string]$Version)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT' -or -not [Environment]::Is64BitProcess) { throw 'Run from an x64 Windows PowerShell process.' }
$root = Split-Path $PSScriptRoot -Parent
$native = Join-Path $root 'build/native'
$project = Join-Path $root 'src/Blackjack.Desktop/Blackjack.Desktop.csproj'
if (-not $Version) { $Version = ([xml](Get-Content -Raw -LiteralPath $project)).SelectSingleNode('//Version').InnerText }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "'$Version' is not a version like 1.1.0." }
$output = Join-Path $root "build/packages/$version"
$publish = Join-Path $output 'app'
$setup = Join-Path $output 'BlackjackSimulator-Setup.exe'

function Invoke-CheckedCommand {
    param([string]$Command, [string[]]$Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed with exit code $LASTEXITCODE." }
}

function Get-InstallerCompiler {
    $folder = Join-Path $root 'build/tools/inno-6.7.3'
    $compiler = Join-Path $folder 'tools/ISCC.exe'
    if (Test-Path -LiteralPath $compiler) { return $compiler }
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $zip = Join-Path $folder 'inno.zip'
    Invoke-WebRequest -UseBasicParsing 'https://api.nuget.org/v3-flatcontainer/tools.innosetup/6.7.3/tools.innosetup.6.7.3.nupkg' -OutFile $zip
    if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne 'F780898E402FF80612CC8D9FCB8C6E02932BD1CB4C900FFDAA31F9341CFB49F4') {
        throw 'The Inno Setup download does not match its expected checksum.'
    }
    Expand-Archive -LiteralPath $zip -DestinationPath $folder -Force
    return $compiler
}

# Start clean, so files from an earlier build are never shipped.
if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Recurse -Force }

$cmake = Join-Path $root 'build/tools/cmake/data/bin/cmake.exe'
if (-not (Test-Path -LiteralPath $cmake)) { $cmake = 'cmake' }
# The shipped engine is tuned from a short recorded run. The build stops if tuning changes any result.
Invoke-CheckedCommand $cmake @('-S', $root, '-B', $native, '-G', 'Visual Studio 17 2022', '-A', 'x64', '-DBLACKJACK_TRAINED=ON')
Invoke-CheckedCommand $cmake @('--build', $native, '--config', 'Release', '--target', 'blackjack_native', '--', '/m:1', '/nr:false')

Invoke-CheckedCommand dotnet @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', "-p:Version=$Version",
    '-p:DebugType=none', '-p:SatelliteResourceLanguages=en', '-m:1', '-p:UseSharedCompilation=false', '-o', $publish)
foreach ($required in 'Blackjack.Desktop.exe', 'blackjack_native.dll', 'coreclr.dll') {
    if (-not (Test-Path -LiteralPath (Join-Path $publish $required))) { throw "Missing $required" }
}

Invoke-CheckedCommand (Get-InstallerCompiler) @('/Q', "/DAppVersion=$version", "/DSourceDir=$publish", "/DOutputDir=$output",
    (Join-Path $PSScriptRoot 'installer.iss'))
"$((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash)  BlackjackSimulator-Setup.exe" |
    Set-Content -LiteralPath "$setup.sha256" -Encoding ascii
Write-Host "Installer: $setup"
