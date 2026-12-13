#requires -Version 7.3
[CmdletBinding()]
param([string] $BuildRoot = 'D:\BqMoni_Claude\ASWF7-SDK\csharp')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$build = Join-Path ([IO.Path]::GetFullPath($BuildRoot)) ([guid]::NewGuid().ToString('N'))
$dest = Join-Path $PSScriptRoot '..\..\packages\csharp'
$null = New-Item -ItemType Directory -Force -Path $build,$dest
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
try {
    $env:TEMP = $env:TMP = $build
    $csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    $dll = Join-Path $build 'Aswf.dll'
    & $csc /nologo /target:library /optimize+ "/out:$dll" "$PSScriptRoot\Aswf.cs" "$PSScriptRoot\Live.cs" "$PSScriptRoot\AssemblyInfo.cs"
    $argsBuild = @("-p:OutputPath=$build\bin/", "-p:IntermediateOutputPath=$build\obj/",
        "-p:BaseIntermediateOutputPath=$build\base-obj/", "-p:PackageOutputPath=$build",
        "-p:AswfBuild=$build", "-p:RestoreSources=$build", "-p:RestorePackagesPath=$build\cache")
    dotnet pack "$PSScriptRoot\Aswf.csproj" -c Release @argsBuild
    Copy-Item -LiteralPath $dll,"$build\Aswf.7.1.0.nupkg" -Destination $dest -Force
} finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
}
