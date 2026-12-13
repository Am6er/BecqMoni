#requires -Version 7.3
[CmdletBinding()]
param(
    [string] $BuildRoot = 'D:\BqMoni_Claude\ASWF7-SDK\verification',
    [string] $AndroidSerial,
    [switch] $Net9,
    [switch] $Year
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
    # Interop uses packaged consumers. The optional C# fault-injection test also builds the source.
    python -I -B -m venv "$build\venv"
    $python = "$build\venv\Scripts\python.exe"
    & $python -I -m pip install --no-index --no-deps "$packages\python\aswf-7.0.0-py3-none-any.whl"
    & $python -I -B "$PSScriptRoot\tests\python_api.py"
    & $python -I -B "$PSScriptRoot\tests\test_writer_resilience.py"
    javac --release 8 -Xlint:-options -encoding UTF-8 -cp "$packages\java\aswf-7.0.0.jar" -d $classes "$PSScriptRoot\examples\java\Example.java"
    javac --release 8 -Xlint:-options -encoding UTF-8 -cp "$packages\java\aswf-7.0.0.jar" -d $classes "$PSScriptRoot\sdk\java\src\test\java\aswf\ResilienceTest.java"
    java "-Djava.io.tmpdir=$build" -cp "$classes;$packages\java\aswf-7.0.0.jar" aswf.ResilienceTest
    Copy-Item -LiteralPath "$packages\csharp\Aswf.dll" -Destination $build
    $csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    & $csc /nologo /optimize+ "/r:$build\Aswf.dll" "/out:$build\Example.exe" "$PSScriptRoot\examples\csharp\Example.cs"
    if ($Year) {
        & $csc /nologo /optimize+ "/r:$build\Aswf.dll" "/out:$build\MinuteYear.exe" "$PSScriptRoot\tests\MinuteYear.cs"
        & "$build\MinuteYear.exe" "$build\minute-year"
    }
    if ($Net9) {
        $test = Join-Path $build 'resilience'
        dotnet build "$PSScriptRoot\sdk\csharp\tests\ResilienceTests\ResilienceTests.csproj" -c Release --source "$packages\csharp" "-p:RestorePackagesPath=$test\cache" "-p:OutputPath=$test\bin/" "-p:IntermediateOutputPath=$test\obj/" "-p:BaseIntermediateOutputPath=$test\base-obj/" -p:NuGetAudit=false
        dotnet "$test\bin\ResilienceTests.dll"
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
