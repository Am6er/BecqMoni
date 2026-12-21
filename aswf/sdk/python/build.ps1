#requires -Version 7.3
param([string] $BuildRoot = 'D:\BqMoni_Claude\ASWF7-SDK\python')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$build = Join-Path ([IO.Path]::GetFullPath($BuildRoot)) ([guid]::NewGuid().ToString('N'))
$dest = Join-Path $PSScriptRoot '..\..\packages\python'
$null = New-Item -ItemType Directory -Force -Path $build,$dest
python -I -B "$PSScriptRoot\build_wheel.py" $build
Copy-Item -LiteralPath "$build\aswf-8.0.0-py3-none-any.whl" -Destination $dest -Force
