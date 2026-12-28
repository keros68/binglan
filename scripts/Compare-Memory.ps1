#Requires -Version 7.2
# Read completed Measure-Process.ps1 runs in planned pair order. No live process access.
# Calibration: AA AA AA AA. Comparison: AB BA BA AB, optionally repeated once.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateCount(8, 8)][string[]]$Calibration,
    [Parameter(Mandatory)][string[]]$Comparison,
    [ValidateRange(0, 28800)][int]$SkipSeconds = 600
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($Comparison.Count -notin 8, 16) { throw 'Expected four or eight comparison pairs.' }

function Get-RunMedian([double[]]$Values) {
    $sorted = @($Values | Sort-Object)
    $mid = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { return $sorted[$mid] }
    return ($sorted[$mid - 1] + $sorted[$mid]) / 2
}

$metrics = 'WorkingSetBytes', 'PrivateWorkingSetBytes', 'PrivateCommitBytes', 'CpuPercent', 'Handles'
$seen = @{}
$settings = $null
$pairs = [Collections.Generic.List[object]]::new()
$order = 'AAAAAAAA' + 'ABBABAAB' * ($Comparison.Count / 8)
$index = 0
$runs = @(foreach ($directory in ($Calibration + $Comparison)) {
    $meta = Get-Content -LiteralPath (Join-Path $directory 'measurement.json') -Raw | ConvertFrom-Json
    if (!$meta.PSObject.Properties['Variant'] -or $meta.Variant -ne [string]$order[$index]) {
        throw "Expected -Variant $($order[$index]) for run $($index + 1) in $directory"
    }
    $key = "$($meta.ProcessId)/$(([datetime]$meta.ProcessStartedUtc).Ticks)"
    if ($seen.ContainsKey($key)) { throw "Repeated process in $directory" }
    $seen[$key] = $true
    $start = [datetime]$meta.CollectorStartedUtc
    if ($index % 2 -eq 0) {
        $pairStart = $start
    } elseif ($start -lt $lastEnd) {
        throw "Out-of-order or overlapping runs in $directory"
    }
    $lastEnd = [datetime]$meta.EndedUtc
    if ($index % 2) { $pairs.Add([pscustomobject]@{ Start = $pairStart; End = $lastEnd }) }
    $spec = "$($meta.DurationSeconds)/$($meta.IntervalSeconds)/$($meta.LogicalProcessors)"
    if ($null -eq $settings) { $settings = $spec }
    if ($settings -ne $spec) { throw "Duration, interval or processor count differs in $directory" }
    if ($meta.Completed -ne $true -or $lastEnd -le $start -or $meta.DurationSeconds -le $SkipSeconds -or
        $meta.ActualSeconds -lt $meta.DurationSeconds) {
        throw "Incomplete run or no measurement window in $directory"
    }

    $rows = @(Import-Csv -LiteralPath (Join-Path $directory 'samples.csv'))
    # The collector can finish writing its last sample just after the requested duration.
    if ($rows.Count -ne $meta.WorkingSetBytes.Count -or !$rows.Count -or
        [double]$rows[-1].ElapsedSeconds -ne $meta.Last.ElapsedSeconds) {
        throw "Truncated sample series in $directory"
    }
    $previous = $null
    $drops = @(foreach ($row in $rows) {
        if ($previous) {
            if ([double]$row.ElapsedSeconds -le [double]$previous.ElapsedSeconds) {
                throw "Unordered samples in $directory"
            }
            # Flag large residency drops even during warm-up. This alone cannot identify the cause.
            if ([double]$row.WorkingSetBytes -lt 0.75 * [double]$previous.WorkingSetBytes -and
                [double]$row.PrivateCommitBytes -ge 0.90 * [double]$previous.PrivateCommitBytes) {
                [double]$row.ElapsedSeconds
            }
        }
        $previous = $row
    })
    $selected = @($rows | Where-Object { [double]$_.ElapsedSeconds -gt $SkipSeconds })
    if (!$selected.Count) { throw "Empty measurement window in $directory" }
    $result = [ordered]@{
        Run = $index + 1
        Version = [string]$order[$index]
        Samples = $selected.Count
        WorkingSetDropSeconds = $drops
    }
    foreach ($metric in $metrics) {
        $values = @($selected | ForEach-Object { $_.$metric } | Where-Object { $_ -ne '' })
        if ($values.Count -ne $selected.Count) {
            if ($metric -ne 'PrivateWorkingSetBytes') { throw "Missing $metric in $directory" }
            $result[$metric] = $null
        } else {
            $result[$metric] = Get-RunMedian $values
        }
    }
    [pscustomobject]$result
    $index++
})

# A replacement pair occupies the original slot even when it was collected later.
$previousEnd = $null
foreach ($pair in $pairs | Sort-Object Start) {
    if ($null -ne $previousEnd -and $pair.Start -lt $previousEnd) { throw 'Overlapping measurement pairs.' }
    $previousEnd = $pair.End
}

$summary = foreach ($metric in $metrics) {
    if ($runs | Where-Object { $null -eq $_.$metric }) {
        [pscustomobject]@{ Metric = $metric; Available = $false }
        continue
    }
    $noise = 0.0
    for ($i = 0; $i -lt 8; $i += 2) {
        $noise = [Math]::Max($noise, [Math]::Abs($runs[$i].$metric - $runs[$i + 1].$metric))
    }
    $ab = @()
    $ba = @()
    $differences = @(for ($i = 8; $i -lt $runs.Count; $i += 2) {
        $delta = $runs[$i].$metric - $runs[$i + 1].$metric
        if ($runs[$i].Version -eq 'A') { $ab += $delta; $delta }
        else { $ba += -$delta; -$delta }
    })
    $median = Get-RunMedian $differences
    $forward = Get-RunMedian $ab
    $reverse = Get-RunMedian $ba
    $improved = @($differences | Where-Object { $_ -gt 0 }).Count
    $limit = if ($metric.EndsWith('Bytes')) { [Math]::Max([double]3MB, $noise) }
    $checkDrops = $metric.EndsWith('WorkingSetBytes') -and
        @($runs | Where-Object { $_.WorkingSetDropSeconds.Count }).Count -gt 0
    [pscustomobject]@{
        Metric = $metric
        Available = $true
        MaxAbsoluteAA = $noise
        MedianSaving = $median
        MedianAB = $forward
        MedianBA = $reverse
        ImprovedPairs = $improved
        SavingsByPair = $differences
        ThresholdBytes = $limit
        NeedsResidencyReview = $checkDrops
        MeetsMemoryRule = if ($null -ne $limit -and !$checkDrops) {
            $required = if ($differences.Count -eq 4) { 4 } else { 7 }
            $improved -ge $required -and $median -gt $limit -and $forward -gt $limit -and $reverse -gt $limit
        }
    }
}
[pscustomobject]@{ SkipSeconds = $SkipSeconds; Runs = $runs; Summary = $summary }
