param([Parameter(Mandatory)][string]$Work)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../../..").Path
$workPath = [IO.Path]::GetFullPath($Work)
if (!$workPath.StartsWith('D:\BqMoni_Claude\', [StringComparison]::OrdinalIgnoreCase) -or
    (Test-Path -LiteralPath $workPath)) { throw "Use a fresh subdirectory of D:\BqMoni_Claude" }
New-Item $workPath -ItemType Directory | Out-Null
$bin = "$workPath/bin"
$vswhere = "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe"
$msbuild = & $vswhere -latest -products * -find 'MSBuild/**/Bin/MSBuild.exe' | Select-Object -First 1
$csc = Join-Path (Split-Path $msbuild) 'Roslyn/csc.exe'
& $msbuild "$root/BecquerelMonitor/BecquerelMonitor.csproj" /nologo /v:q /nr:false /p:UseSharedCompilation=false /restore "/p:RestoreSources=$root/packages" "/p:MSBuildProjectExtensionsPath=$workPath/nuget/" /t:Build /p:Configuration=Release /p:Platform=AnyCPU /p:SignManifests=false /p:GenerateManifests=false "/p:OutputPath=$bin/" "/p:IntermediateOutputPath=$workPath/obj/"
if ($LASTEXITCODE) { throw 'Application build failed' }
& $csc /nologo /optimize+ "/out:$bin/Compare.exe" "/reference:$bin/BecquerelMonitor.exe" "/reference:$bin/MathNet.Numerics.dll" "$PSScriptRoot/Compare.cs"
if ($LASTEXITCODE) { throw 'Probe build failed' }
Copy-Item "$bin/BecquerelMonitor.exe.config" "$bin/Compare.exe.config"
python -B "$PSScriptRoot/study.py" "$workPath"
if ($LASTEXITCODE) { throw 'Study failed' }
