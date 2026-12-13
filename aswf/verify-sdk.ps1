#requires -Version 7.3
[CmdletBinding()]
param(
    [string] $BuildRoot = 'D:\BqMoni_Claude\ASWF7-SDK\verification',
    [string] $AndroidSerial,
    [switch] $Net9
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$build = Join-Path ([IO.Path]::GetFullPath($BuildRoot)) ([guid]::NewGuid().ToString('N'))
$classes = Join-Path $build 'classes'
$null = New-Item -ItemType Directory -Path $classes -Force
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
$packages = "$PSScriptRoot\packages"
try {
    $env:TEMP = $env:TMP = $build
    # Compile consumers, never the SDK sources, and install the wheel with networking disabled.
    python -I -B -m venv "$build\venv"
    $python = "$build\venv\Scripts\python.exe"
    & $python -I -m pip install --no-index --no-deps "$packages\python\aswf-7.0.0-py3-none-any.whl"
    & $python -I -B "$PSScriptRoot\tests\python_api.py"
    javac --release 8 -Xlint:-options -encoding UTF-8 -cp "$packages\java\aswf-7.0.0.jar" -d $classes "$PSScriptRoot\examples\java\Example.java"
    Copy-Item -LiteralPath "$packages\csharp\Aswf.dll" -Destination $build
    $csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    & $csc /nologo /optimize+ "/r:$build\Aswf.dll" "/out:$build\Example.exe" "$PSScriptRoot\examples\csharp\Example.cs"
    if ($Net9) {
        $consumer = Join-Path $build 'nuget'
        $null = New-Item -ItemType Directory -Path $consumer
        Copy-Item -LiteralPath "$PSScriptRoot\examples\csharp\Example.cs", "$PSScriptRoot\tests\Consumer.csproj" -Destination $consumer
        dotnet build "$consumer\Consumer.csproj" -c Release --source "$packages\csharp" "-p:RestorePackagesPath=$build\nuget-cache" "-p:OutputPath=$build\modern/" "-p:IntermediateOutputPath=$build\obj/" "-p:BaseIntermediateOutputPath=$build\base-obj/" -p:NuGetAudit=false
        if (!(Test-Path -LiteralPath "$build\modern\Consumer.dll")) { throw 'No .NET 9 consumer' }
    }
    $extra = @()
    if ($AndroidSerial) { $extra += $AndroidSerial }
    & $python -I -B "$PSScriptRoot\tests\interop.py" $build @extra
    Write-Host "Consumer builds and generated files: $build"
} finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
}
