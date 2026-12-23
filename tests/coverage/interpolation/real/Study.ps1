param([Parameter(Mandatory)][string]$Work)
$ErrorActionPreference = 'Stop'
$work = [IO.Path]::GetFullPath($Work)
if (!$work.StartsWith('D:\BqMoni_Claude\', [StringComparison]::OrdinalIgnoreCase) -or (Test-Path $work)) {
    throw 'Choose a new directory under D:\BqMoni_Claude'
}
& "$PSScriptRoot/Build.ps1" -Work $work -Build control
& "$PSScriptRoot/Build.ps1" -Work $work -Build trial
& "$PSScriptRoot/Build.ps1" -Work "$work/cross" -Build trial -CoupledFloor
& "$PSScriptRoot/Bands.ps1" -Work $work
foreach ($mode in 'curve','matrix') {
    & "$PSScriptRoot/Invoke-RealSpectrumArm.ps1" -Work $work -Build control -Method N -Mode $mode
    & "$PSScriptRoot/Invoke-RealSpectrumArm.ps1" -Work $work -Build trial -Method N -Mode $mode
    foreach ($method in 'A','B','C','D') {
        & "$PSScriptRoot/Invoke-RealSpectrumArm.ps1" -Work $work -Build trial -Method $method -Mode $mode
        & "$PSScriptRoot/Invoke-RealSpectrumArm.ps1" -Work "$work/cross" -Build trial -Method $method -Mode $mode
    }
}
python -B "$PSScriptRoot/finish.py" $work
if ($LASTEXITCODE) {throw 'Study validation failed'}
