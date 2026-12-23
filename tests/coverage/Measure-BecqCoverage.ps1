param([switch]$RequireFull, [string]$RiskBuild)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$work = 'D:/BqMoni_Claude/coverage-app'
$targets = "$PSScriptRoot/Friend.targets"
if ($RiskBuild) {
    $work = (Resolve-Path -LiteralPath $RiskBuild).Path
    if (Test-Path "$work/Mutation.targets") { $targets = "$work/Mutation.targets" }
}
$bin = "$work/bin"
$vswhere = "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe"
$msbuild = & $vswhere -latest -products * -find 'MSBuild/**/Bin/MSBuild.exe' | Select-Object -First 1
$csc = Join-Path (Split-Path $msbuild) 'Roslyn/csc.exe'
& $msbuild "$root/BecquerelMonitor/BecquerelMonitor.csproj" /nologo /v:q /nr:false /p:UseSharedCompilation=false /restore "/p:RestoreSources=$root/packages" "/p:MSBuildProjectExtensionsPath=$work/nuget/" /t:Build /p:Configuration=Debug /p:Platform=AnyCPU /p:SignManifests=false /p:GenerateManifests=false /p:DebugType=portable "/p:CustomAfterMicrosoftCommonTargets=$targets" "/p:OutputPath=$bin/" "/p:IntermediateOutputPath=$work/obj/"
if ($LASTEXITCODE) { throw 'Application build failed' }
$tests = (Get-ChildItem "$root/tools/AmplitudaSerialTests/*.cs","$root/tools/AmplitudaUsbTests/*.cs" -Exclude LiveSmoke.cs).FullName
$riskTests = (Get-ChildItem "$PSScriptRoot/*RiskTests.cs").FullName
$exe = "$bin/CoverageTests.exe"
& $csc /nologo /main:Runner "/reference:$bin/WeifenLuo.WinFormsUI.Docking.dll" /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:System.Xml.Linq.dll "/out:$exe" @riskTests "$PSScriptRoot/InputTests.cs" "/reference:$bin/BecquerelMonitor.exe" "$PSScriptRoot/Runner.cs" "$PSScriptRoot/WindowChecks.cs" @tests
if ($LASTEXITCODE) { throw 'Test build failed' }
Copy-Item "$bin/BecquerelMonitor.exe.config" "$exe.config" -Force
if ($RiskBuild) { return }
$coverlet = "$work/tools/coverlet.exe"
if (!(Test-Path $coverlet)) {
    dotnet tool install coverlet.console --tool-path "$work/tools" --version 6.0.4
    if ($LASTEXITCODE) { throw 'Coverlet installation failed' }
}

foreach ($name in "System.Windows.Forms","System.Drawing","System.Design","System.Deployment","System.Management","System.Configuration") {
    Copy-Item "$env:windir/Microsoft.NET/Framework64/v4.0.30319/$name.dll" $bin
}
$previousRollForward = $env:DOTNET_ROLL_FORWARD
try {
    $env:DOTNET_ROLL_FORWARD = 'Major'
    $report = "$work/coverage.json"
    if (Test-Path $report) { Remove-Item -LiteralPath $report }
    & $coverlet $exe --target $exe --include '[BecquerelMonitor]*' --format json --output $report
    if ($LASTEXITCODE) { throw 'Coverage run failed' }
} finally {
    $env:DOTNET_ROLL_FORWARD = $previousRollForward
}
$flags = if ($RequireFull) { '--require-full' }
python "$PSScriptRoot/summary.py" "$work/coverage.json" @flags
if ($LASTEXITCODE) { throw 'Coverage verification failed' }
