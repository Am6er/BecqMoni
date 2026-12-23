[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateRange(1,2147483647)][int]$Seconds = 86400,
    [ValidateRange(1,60000)][int]$IntervalMs = 1000,
    [string]$RecoverFrom
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $Executable).Path
$dir = [IO.Path]::GetFullPath($OutputDirectory)
if ($RecoverFrom -and (Test-Path -LiteralPath $dir)) { throw 'Recovery needs a new directory.' }
[IO.Directory]::CreateDirectory($dir) | Out-Null
$marker = Join-Path $dir '.becq-recording-soak'
$recording = Join-Path $dir 'recording.aswf'
if (!(Test-Path -LiteralPath $marker)) {
    if ((Get-ChildItem -LiteralPath $dir -Force | Measure-Object).Count -ne 0) {
        throw 'Use an empty directory or a directory created by this script.'
    }
    [IO.File]::WriteAllText($marker, 'BecqMoni synthetic recording soak v1')
}
if ([IO.File]::ReadAllText($marker) -ne 'BecqMoni synthetic recording soak v1') {
    throw 'Unrecognized output directory.'
}
$lock = [IO.File]::Open((Join-Path $dir '.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    if ($RecoverFrom) {
        $source = (Resolve-Path -LiteralPath $RecoverFrom).Path
        if ([IO.File]::ReadAllText((Join-Path $source '.becq-recording-soak')) -ne 'BecqMoni synthetic recording soak v1') {
            throw 'Unrecognized source directory.'
        }
        # The input must be an inactive recording. Recover only the copy.
        $sourceLock = [IO.File]::Open((Join-Path $source '.lock'), 'Open', 'Read', 'None')
        try {
            [IO.File]::Copy((Join-Path $source 'recording.aswf'), $recording, $false)
            $inputHash = (Get-FileHash -LiteralPath $recording -Algorithm SHA256).Hash
            [IO.File]::WriteAllText((Join-Path $dir 'before-recovery.sha256'), $inputHash)
        } finally { $sourceLock.Dispose() }
    }
    $id = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ', [Globalization.CultureInfo]::InvariantCulture)
    $log = Join-Path $dir "$id.stdout.log"
    $err = Join-Path $dir "$id.stderr.log"
    $csv = Join-Path $dir "$id.process.csv"
    $argsText = "--recording-worker soak `"$recording`" $Seconds $IntervalMs"
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $proc = Start-Process -FilePath $exe -ArgumentList $argsText -WindowStyle Hidden -PassThru -RedirectStandardOutput $log -RedirectStandardError $err
    try {
        do {
            try {
                $proc.Refresh()
                if (!$proc.HasExited) {
                    $sample = [pscustomobject]@{
                        Utc = [DateTime]::UtcNow.ToString('o')
                        ElapsedSeconds = $clock.Elapsed.TotalSeconds.ToString('F3', [Globalization.CultureInfo]::InvariantCulture)
                        WorkingSetBytes = $proc.WorkingSet64
                        PrivateBytes = $proc.PrivateMemorySize64
                        Handles = $proc.HandleCount
                    }
                    $sample | Export-Csv -LiteralPath $csv -Append -Encoding utf8
                }
            } catch [System.InvalidOperationException] { }
            if (!$proc.HasExited) { Start-Sleep -Seconds 1 }
        } while (!$proc.HasExited)
        $proc.WaitForExit()
        $exitCode = $proc.ExitCode
        if ($exitCode -ne 0) { throw "Worker failed ($exitCode). See $err. Re-run to recover the recording." }
        $hash = (Get-FileHash -LiteralPath $recording -Algorithm SHA256).Hash
        [IO.File]::WriteAllText((Join-Path $dir "$id.sha256"), "$hash  recording.aswf`n")
        if ($Seconds -ge 120) {
            & python "$PSScriptRoot/check_soak.py" $dir --seconds $Seconds --interval-ms $IntervalMs
            if ($LASTEXITCODE) { throw 'Soak process checks failed. See the process log.' }
        }
        Write-Output "Verified recording: $recording; SHA256 $hash; process log $csv; worker log $log"
    } finally {
        if (!$proc.HasExited) { $proc.Kill(); $proc.WaitForExit() }
        $proc.Dispose()
    }
} finally { $lock.Dispose() }
