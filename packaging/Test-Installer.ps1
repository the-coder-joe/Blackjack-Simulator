# Installs the app for the current user, then runs its walkthrough from the installed copy.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$Output)

$ErrorActionPreference = 'Stop'
$Setup = (Resolve-Path -LiteralPath $Setup).Path
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if (Test-Path -LiteralPath $Output) { throw "Output already exists: $Output" }

$install = Start-Process $Setup '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER' -Wait -PassThru
if ($install.ExitCode -ne 0) { throw "The installer failed with exit code $($install.ExitCode)." }

$app = Join-Path $env:LOCALAPPDATA 'Programs/Blackjack Simulator/Blackjack.Desktop.exe'
$run = Start-Process $app '--verify-setup', "`"$Output`"" -PassThru
$null = $run.Handle # Without this, Windows PowerShell loses the exit code.
if (-not $run.WaitForExit(600000)) { $run.Kill(); throw 'The walkthrough did not finish within 10 minutes.' }
$failure = Join-Path $Output 'failure.txt'
if (Test-Path -LiteralPath $failure) {
    $reason = Get-Content -Raw -LiteralPath $failure
    # GitHub shows this form of message on the run's summary page.
    if ($env:GITHUB_ACTIONS) { Write-Host "::error title=Walkthrough::$($reason.Replace('%', '%25').Replace("`r", '').Replace("`n", '%0A'))" }
    else { Write-Host $reason }
}
if ($run.ExitCode -ne 0) { throw "The walkthrough failed with exit code $($run.ExitCode)." }
if (-not (Test-Path -LiteralPath (Join-Path $Output 'setup-walkthrough.txt'))) { throw 'The walkthrough left no report.' }
Write-Host 'The installed app passed its walkthrough.'
