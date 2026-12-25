# Run after building native Release and benchmarks/Runner in Release.
[CmdletBinding()]
param(
    [UInt64] $Rounds = 10000000,
    [int[]] $Workers = @(1, 4, 10, 16, 20),
    [ValidateRange(1, 50)] [int] $Repeats = 3,
    [string] $ReferenceHash
)

$ErrorActionPreference = 'Stop'
$runner = Join-Path $PSScriptRoot 'bin/Release/net10.0/Runner.dll'
$reference = $ReferenceHash
for ($trial = 1; $trial -le $Repeats; ++$trial) {
    # Reverse alternating sweeps to distribute thermal drift across worker counts.
    $order = [int[]]$Workers.Clone()
    if ($trial % 2 -eq 0) { [array]::Reverse($order) }
    foreach ($count in $order) {
        $line = & dotnet $runner $Rounds $count
        if ($LASTEXITCODE -ne 0) { throw "Benchmark failed at $count workers." }
        $fields = @{}
        foreach ($field in ($line -split ' ')) {
            $key, $value = $field -split '=', 2
            $fields[$key] = $value
        }
        if ($fields.sha256 -notmatch '^[0-9a-f]{64}$' -or [UInt64]$fields.rounds -lt $Rounds) {
            throw "Invalid output: $line"
        }
        if (!$reference) { $reference = $fields.sha256 }
        if ($fields.sha256 -ne $reference) { throw "Result changed at $count workers in trial $trial." }
        [pscustomobject]@{
            Trial = $trial
            Workers = $count
            Target = $Rounds
            Rounds = [UInt64]$fields.rounds
            Seconds = [double]::Parse($fields.elapsed_s, [Globalization.CultureInfo]::InvariantCulture)
            RoundsPerSecond = [UInt64]$fields.rounds_per_s
            PeakWorkingSetBytes = [UInt64]$fields.peak_working_set_bytes
            Fingerprint = $fields.sha256
        }
    }
}
