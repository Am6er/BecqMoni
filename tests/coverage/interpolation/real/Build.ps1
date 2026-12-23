param([Parameter(Mandatory)][string]$Work, [ValidateSet('control','trial')][string]$Build, [switch]$CoupledFloor)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../../../..").Path
$work = [IO.Path]::GetFullPath($Work)
if (!$work.StartsWith('D:\BqMoni_Claude\', [StringComparison]::OrdinalIgnoreCase)) {throw $work}
$workPath = Join-Path $work $Build
if (Test-Path $workPath) {throw "New directory required: $workPath"}
$extra = @()
$probes = "$work/probes"
if ($Build -eq 'trial') {
    $flags = @()
    if ($CoupledFloor) { $flags += '--coupled-floor' }
    python -B "$PSScriptRoot/prepare.py" $workPath @flags
    if ($LASTEXITCODE) {throw 'Failed to prepare experiment'}
    if ($CoupledFloor -and !(Select-String -Quiet -SimpleMatch 'step < 52' -Path "$workPath/FsaEfficiency.cs")) {throw 'No coupled floor'}
    $extra = @("/p:CustomAfterMicrosoftCommonTargets=$workPath/Real.targets")
    $probes = "$work/trial-probes"
} else {New-Item $workPath -ItemType Directory | Out-Null}
$bin = "$workPath/bin"
$vswhere = "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe"
$msbuild = & $vswhere -latest -products * -find 'MSBuild/**/Bin/MSBuild.exe' | Select-Object -First 1
& $msbuild "$root/BecquerelMonitor/BecquerelMonitor.csproj" @extra /nologo /v:q /nr:false /p:UseSharedCompilation=false /restore "/p:RestoreSources=$root/packages" "/p:MSBuildProjectExtensionsPath=$workPath/nuget/" /t:Build /p:Configuration=Release /p:Platform=AnyCPU /p:SignManifests=false /p:GenerateManifests=false "/p:OutputPath=$bin/" "/p:IntermediateOutputPath=$workPath/obj/"
if ($LASTEXITCODE) { throw 'Application build failed' }
& "$root/tools/effmaker/probes/build_all.ps1" -Bin $bin -Out $probes
if ($LASTEXITCODE) {throw 'Failed to build project probes'}
