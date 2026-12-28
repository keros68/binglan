#Requires -Version 7.2
# Read-only sampling of one existing process. Does not start, stop or reconfigure it.
# Examples: -DurationSeconds 1800 (30 minutes) or 28800 (8 hours).
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateRange(1, [int]::MaxValue)][int]$AttachProcessId,
    [Parameter(Mandatory)][string]$ExpectedExecutable,
    [ValidateRange(1, 28800)][int]$DurationSeconds = 1800,
    [ValidateRange(1, 60)][int]$IntervalSeconds = 5,
    [string]$OutputDirectory = (Join-Path $env:TEMP ('BingLan-Verify\process-' + [Guid]::NewGuid().ToString('N'))),
    [ValidateSet('A', 'B')][string]$Variant
)
$ErrorActionPreference = 'Stop'
if (![OperatingSystem]::IsWindows()) { throw 'This collector requires Windows and PowerShell 7.' }
$expected = [IO.Path]::GetFullPath($ExpectedExecutable)
$output = [IO.Path]::GetFullPath($OutputDirectory)
foreach ($name in 'samples.csv', 'measurement.json') {
    if (Test-Path -LiteralPath (Join-Path $output $name)) { throw "Output already contains $name. Choose another directory." }
}

if (!('BingLanMeasurement.ProcessReader' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
namespace BingLanMeasurement {
    public sealed class Sample {
        public double CpuSeconds;
        public ulong WorkingSetBytes, PrivateCommitBytes, ReadBytes, WriteBytes;
        public ulong? PrivateWorkingSetBytes;
        public uint Handles;
    }
    public sealed class ProcessReader : IDisposable {
        readonly SafeProcessHandle handle;
        public readonly string Executable;
        public readonly DateTime StartedUtc;
        public ProcessReader(int pid, string expected) {
            // PROCESS_QUERY_LIMITED_INFORMATION grants queries without mutation rights.
            handle = OpenProcess(0x1000, false, pid);
            if (handle.IsInvalid) { var error = Error(); handle.Dispose(); throw error; }
            try {
                var path = new StringBuilder(32768);
                uint length = (uint)path.Capacity;
                if (!QueryFullProcessImageName(handle, 0, path, ref length)) throw Error();
                Executable = path.ToString();
                if (!String.Equals(Executable, expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The PID does not belong to the expected executable.");
                if (!GetProcessTimes(handle, out long created, out _, out _, out _)) throw Error();
                StartedUtc = DateTime.FromFileTimeUtc(created);
            } catch { handle.Dispose(); throw; }
        }
        public static uint LogicalProcessors => GetActiveProcessorCount(ushort.MaxValue);
        public Sample Read() {
            if (!GetExitCodeProcess(handle, out uint code)) throw Error();
            if (code != 259) throw new InvalidOperationException("The attached process has exited. Measurement stopped.");
            if (!GetProcessTimes(handle, out long created, out _, out long kernel, out long user)) throw Error();
            if (DateTime.FromFileTimeUtc(created) != StartedUtc)
                throw new InvalidOperationException("Process identity changed. Measurement stopped.");
            var memory = new MemoryCounters();
            memory.Size = (uint)Marshal.SizeOf<MemoryCounters>();
            bool extended = GetProcessMemoryInfo(handle, ref memory, memory.Size);
            if (!extended) {
                // EX2 is available on updated Windows 10/11. EX still supplies total WS and commit.
                memory.Size = (uint)Marshal.OffsetOf<MemoryCounters>(nameof(MemoryCounters.PrivateWorkingSet)).ToInt32();
                if (!GetProcessMemoryInfo(handle, ref memory, memory.Size)) throw Error();
            }
            if (!GetProcessHandleCount(handle, out uint handles)) throw Error();
            if (!GetProcessIoCounters(handle, out IoCounters io)) throw Error();
            return new Sample {
                CpuSeconds = (kernel + user) / 10000000.0,
                WorkingSetBytes = memory.WorkingSet.ToUInt64(),
                PrivateCommitBytes = memory.PrivateUsage.ToUInt64(),
                PrivateWorkingSetBytes = extended ? memory.PrivateWorkingSet.ToUInt64() : (ulong?)null,
                Handles = handles, ReadBytes = io.ReadBytes, WriteBytes = io.WriteBytes
            };
        }
        static Exception Error() => new Win32Exception(Marshal.GetLastWin32Error());
        public void Dispose() => handle.Dispose();
        [StructLayout(LayoutKind.Sequential)] struct MemoryCounters {
            public uint Size, PageFaults;
            public UIntPtr PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool,
                Pagefile, PeakPagefile, PrivateUsage, PrivateWorkingSet;
            public ulong SharedCommit;
        }
        [StructLayout(LayoutKind.Sequential)] struct IoCounters {
            public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        }
        [DllImport("kernel32.dll", SetLastError=true)] static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint size);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetProcessHandleCount(SafeProcessHandle process, out uint count);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool GetProcessIoCounters(SafeProcessHandle process, out IoCounters counters);
        [DllImport("kernel32.dll")] static extern uint GetActiveProcessorCount(ushort group);
        [DllImport("psapi.dll", SetLastError=true)] static extern bool GetProcessMemoryInfo(SafeProcessHandle process, ref MemoryCounters counters, uint size);
    }
}
'@
}

$reader = [BingLanMeasurement.ProcessReader]::new($AttachProcessId, $expected)
$rows = [Collections.Generic.List[object]]::new()
$writer = $null
$completed = $false
$failure = $null
$clock = [Diagnostics.Stopwatch]::new()
$startedUtc = [DateTime]::UtcNow
$processors = [BingLanMeasurement.ProcessReader]::LogicalProcessors
if ($processors -eq 0) { $reader.Dispose(); throw 'Cannot determine the logical processor count.' }
try {
    [IO.Directory]::CreateDirectory($output) | Out-Null
    $stream = [IO.File]::Open((Join-Path $output 'samples.csv'), [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read)
    $writer = [IO.StreamWriter]::new($stream, [Text.UTF8Encoding]::new($false))
    $previous = $reader.Read()
    $previousSeconds = 0.0
    $clock.Start()
    while ($clock.Elapsed.TotalSeconds -lt $DurationSeconds) {
        $remaining = $DurationSeconds - $clock.Elapsed.TotalSeconds
        Start-Sleep -Milliseconds ([int][Math]::Max(1, [Math]::Min($IntervalSeconds * 1000, $remaining * 1000)))
        $sample = $reader.Read()
        $seconds = $clock.Elapsed.TotalSeconds
        $delta = $seconds - $previousSeconds
        $row = [pscustomobject][ordered]@{
            Utc = [DateTime]::UtcNow.ToString('O')
            ElapsedSeconds = [Math]::Round($seconds, 6)
            IntervalSeconds = [Math]::Round($delta, 6)
            CpuPercent = [Math]::Round(100 * ($sample.CpuSeconds - $previous.CpuSeconds) / $delta / $processors, 6)
            WorkingSetBytes = $sample.WorkingSetBytes
            PrivateWorkingSetBytes = $sample.PrivateWorkingSetBytes
            PrivateCommitBytes = $sample.PrivateCommitBytes
            Handles = $sample.Handles
            ReadBytesPerSecond = [Math]::Round(($sample.ReadBytes - $previous.ReadBytes) / $delta, 3)
            WriteBytesPerSecond = [Math]::Round(($sample.WriteBytes - $previous.WriteBytes) / $delta, 3)
        }
        # Keep numeric fields readable when collection and comparison use different locales.
        $fields = [ordered]@{}
        foreach ($property in $row.PSObject.Properties) {
            $fields[$property.Name] = [Convert]::ToString($property.Value, [Globalization.CultureInfo]::InvariantCulture)
        }
        $csv = @([pscustomobject]$fields | ConvertTo-Csv)
        if ($rows.Count -eq 0) { $writer.WriteLine($csv[0]) }
        $writer.WriteLine($csv[1])
        $writer.Flush()
        $rows.Add($row)
        $previous = $sample
        $previousSeconds = $seconds
    }
    $completed = $true
} catch {
    $failure = $_.Exception.Message
    throw
} finally {
    $clock.Stop()
    if ($writer) { $writer.Dispose() }
    $reader.Dispose()
    function Get-MeasurementQuantiles([string]$Column) {
        $values = @($rows | ForEach-Object { $_.$Column } | Where-Object { $null -ne $_ } | Sort-Object)
        if ($values.Count -eq 0) { return $null }
        $middle = [int][Math]::Floor($values.Count / 2)
        $median = if ($values.Count % 2) { $values[$middle] } else { ($values[$middle - 1] + $values[$middle]) / 2 }
        [ordered]@{ Count = $values.Count; Median = $median; P95 = $values[[int][Math]::Ceiling(0.95 * $values.Count) - 1]; Maximum = $values[-1] }
    }
    if ($writer) {
        [ordered]@{
            Completed = $completed; Failure = $failure; ProcessId = $AttachProcessId
            Variant = $Variant
            ProcessStartedUtc = $reader.StartedUtc.ToString('O'); CollectorStartedUtc = $startedUtc.ToString('O')
            EndedUtc = [DateTime]::UtcNow.ToString('O'); DurationSeconds = $DurationSeconds
            ActualSeconds = $clock.Elapsed.TotalSeconds; IntervalSeconds = $IntervalSeconds; LogicalProcessors = $processors
            CpuDefinition = 'Delta process kernel plus user time divided by measured interval and logical processor count, multiplied by 100.'
            MemoryDefinition = 'Bytes. Total working set includes shared pages. Private commit is not private working set. Private working set is null when EX2 is unavailable.'
            ProcessIdentity = 'One query-only native handle retained for the original process. Executable matched before sampling. Start time checked on every sample.'
            First = if ($rows.Count) { $rows[0] } else { $null }
            Last = if ($rows.Count) { $rows[-1] } else { $null }
            CpuPercent = Get-MeasurementQuantiles CpuPercent
            WorkingSetBytes = Get-MeasurementQuantiles WorkingSetBytes
            PrivateWorkingSetBytes = Get-MeasurementQuantiles PrivateWorkingSetBytes
            PrivateCommitBytes = Get-MeasurementQuantiles PrivateCommitBytes
            Handles = Get-MeasurementQuantiles Handles
        } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $output 'measurement.json') -Encoding utf8
    }
}
Write-Output "Collected $($rows.Count) samples over $([Math]::Round($clock.Elapsed.TotalSeconds, 3)) seconds in $output"
