[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$FrameworkExe,
    [Parameter(Mandatory)][string]$StandaloneExe,
    [ValidateRange(15, 7200)][int]$Seconds = 45,
    [ValidateRange(0, 7200)][int]$SoakSeconds = 0,
    [string]$Destination = (Join-Path $PSScriptRoot 'measurements'),
    [string]$DotNetRoot
)

$ErrorActionPreference = 'Stop'
if ($DotNetRoot) { $env:DOTNET_ROOT_X64 = (Resolve-Path -LiteralPath $DotNetRoot).Path }
$Destination = [IO.Path]::GetFullPath($Destination)
New-Item -ItemType Directory -Force $Destination | Out-Null
$env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $Destination '.runtime'
$framework = (Resolve-Path -LiteralPath $FrameworkExe).Path
$standalone = (Resolve-Path -LiteralPath $StandaloneExe).Path
if (!('RouterMeasurementWindows' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class RouterMeasurementWindows {
    private delegate bool Visit(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visit visit, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int limit);
    public static bool Visible(uint pid) {
        bool found = false;
        EnumWindows((hwnd, data) => {
            uint owner;
            GetWindowThreadProcessId(hwnd, out owner);
            if (owner != pid || !IsWindowVisible(hwnd)) return true;
            var title = new StringBuilder(32);
            GetWindowText(hwnd, title, title.Capacity);
            found = title.ToString() == "Audio Router";
            return !found;
        }, IntPtr.Zero);
        return found;
    }
}
'@
}

function Measure-Edition([string]$Executable, [string]$Name, [bool]$Show, [int]$Duration = $Seconds) {
    $id = [Guid]::NewGuid().ToString('N')
    $eventName = 'Local\AudioRouter.Measure.' + $id
    $data = Join-Path $Destination ('profile-' + $id)
    $signal = [Threading.EventWaitHandle]::new($false, 'ManualReset', $eventName)
    $mode = if ($Show) { '--preview' } else { '--background' }
    $process = $null
    try {
        Write-Host "Measuring $Name $mode for $Duration seconds"
        $launch = [Diagnostics.ProcessStartInfo]::new($Executable)
        $launch.UseShellExecute = $false
        $launch.CreateNoWindow = $true
        foreach ($argument in @($mode, '--data', $data, '--exit-signal', $eventName)) {
            $launch.ArgumentList.Add($argument)
        }
        $process = [Diagnostics.Process]::Start($launch)
        Start-Sleep -Seconds 8
        $process.Refresh()
        if ($process.HasExited) { throw "AudioRouter exited with $($process.ExitCode)." }
        if ([RouterMeasurementWindows]::Visible([uint32]$process.Id) -ne $Show) {
            throw 'The expected popup visibility could not be verified.'
        }
        $duplicateRejected = $null
        if (!$Show) {
            $duplicate = [Diagnostics.Process]::Start($launch)
            try {
                if (!$duplicate.WaitForExit(6000)) { throw 'A second AudioRouter process stayed open.' }
                $duplicateRejected = $duplicate.ExitCode -eq 2
                if (!$duplicateRejected) { throw "The duplicate exited with code $($duplicate.ExitCode)." }
            }
            finally {
                if (!$duplicate.HasExited) { $duplicate.Kill(); $duplicate.WaitForExit() }
                $duplicate.Dispose()
            }
        }

        $baseline = $process.TotalProcessorTime.TotalSeconds
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $samples = [Collections.Generic.List[object]]::new()
        $gpu = [Collections.Generic.List[double]]::new()
        $gpuAvailable = $true
        while ($clock.Elapsed.TotalSeconds -lt $Duration) {
            $process.Refresh()
            if ($process.HasExited) { throw 'AudioRouter ended during measurement.' }
            $samples.Add([pscustomobject]@{
                WorkingMiB = $process.WorkingSet64 / 1MB
                PrivateMiB = $process.PrivateMemorySize64 / 1MB
                Handles = $process.HandleCount
            })
            if ($gpuAvailable -and ($samples.Count % 5 -eq 1)) {
                try {
                    $engines = (Get-Counter -Counter '\GPU Engine(*)\Utilization Percentage' -MaxSamples 1 -ErrorAction Stop).CounterSamples
                    if (!$engines) { $gpuAvailable = $false }
                    else {
                        $values = @($engines | Where-Object InstanceName -like ("pid_" + $process.Id + "_*") |
                            Measure-Object -Property CookedValue -Sum)
                        $gpu.Add([double]$values[0].Sum)
                    }
                }
                catch { $gpuAvailable = $false }
            }
            Start-Sleep -Milliseconds 1000
        }

        $process.Refresh()
        if ([RouterMeasurementWindows]::Visible([uint32]$process.Id) -ne $Show) {
            throw 'The popup changed visibility during measurement.'
        }
        $seconds = $clock.Elapsed.TotalSeconds
        $cpu = $process.TotalProcessorTime.TotalSeconds - $baseline
        $working = $samples | Measure-Object WorkingMiB -Average -Maximum
        $private = $samples | Measure-Object PrivateMiB -Average -Maximum
        $handles = $samples | Measure-Object Handles -Minimum -Maximum
        [pscustomobject]@{
            Edition = $Name
            Window = if ($Show) { 'Open' } else { 'Hidden' }
            DuplicateRejected = $duplicateRejected
            Seconds = [Math]::Round($seconds, 1)
            Samples = $samples.Count
            WorkingMiBMean = [Math]::Round($working.Average, 2)
            WorkingMiBMax = [Math]::Round($working.Maximum, 2)
            WorkingMiBFirst = [Math]::Round($samples[0].WorkingMiB, 2)
            WorkingMiBLast = [Math]::Round($samples[$samples.Count - 1].WorkingMiB, 2)
            PrivateMiBMean = [Math]::Round($private.Average, 2)
            PrivateMiBMax = [Math]::Round($private.Maximum, 2)
            PrivateMiBFirst = [Math]::Round($samples[0].PrivateMiB, 2)
            PrivateMiBLast = [Math]::Round($samples[$samples.Count - 1].PrivateMiB, 2)
            CpuTimeMs = [Math]::Round($cpu * 1000, 1)
            CpuPercentOneCore = [Math]::Round(100 * $cpu / $seconds, 4)
            CpuPercentMachine = [Math]::Round(100 * $cpu / $seconds / [Environment]::ProcessorCount, 4)
            GpuSamples = $gpu.Count
            GpuMaxPercent = if ($gpu.Count) { ($gpu | Measure-Object -Maximum).Maximum } else { $null }
            HandlesMin = $handles.Minimum
            HandlesMax = $handles.Maximum
        }
    }
    finally {
        if ($process -and !$process.HasExited) {
            $signal.Set() | Out-Null
            if (!$process.WaitForExit(5000)) { $process.Kill(); $process.WaitForExit() }
        }
        if ($process) { $process.Dispose() }
        $signal.Dispose()
    }
}

$result = @(
    Measure-Edition $framework 'Framework-dependent' $false
    Measure-Edition $framework 'Framework-dependent' $true
    Measure-Edition $standalone 'Self-contained' $false
    Measure-Edition $standalone 'Self-contained' $true
)
$report = [pscustomobject]@{
    Windows = [Environment]::OSVersion.Version.ToString()
    LogicalProcessors = [Environment]::ProcessorCount
    Results = $result
}
$report | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 (Join-Path $Destination 'performance.json')
$result | Format-Table Edition, Window, Seconds, WorkingMiBMean, WorkingMiBMax, PrivateMiBMean, CpuTimeMs, CpuPercentMachine, GpuSamples, GpuMaxPercent

if ($SoakSeconds -gt 0) {
    $soak = Measure-Edition $standalone 'Self-contained' $false $SoakSeconds
    $soak | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 (Join-Path $Destination 'performance-soak.json')
    $soak | Format-List
}
