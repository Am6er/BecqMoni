#requires -Version 7.3
[CmdletBinding()]
param(
    [string] $BuildRoot = 'D:\BqMoni_Claude\ASWF7-SDK\verification',
    [string] $AndroidSerial,
    [switch] $Net9,
    [switch] $Year,
    [switch] $CrashYear,
    [ValidateSet(60,10,1)] [int] $StepSeconds = 60,
    [switch] $Dense,
    [switch] $C99,
    [string] $DeviceFixture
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
    & $python -I -m pip install --no-index --no-deps "$packages\python\aswf-8.0.0-py3-none-any.whl"
    & $python -I -B "$PSScriptRoot\tests\python_api.py"
    & $python -I -B "$PSScriptRoot\tests\test_v8_python.py"
    & $python -I -B "$PSScriptRoot\tests\test_g64.py"
    & $python -I -B "$PSScriptRoot\tests\test_writer_resilience.py"
    & $python -I -B "$PSScriptRoot\tests\test_live.py"
    javac --release 8 -Xlint:-options -encoding UTF-8 -cp "$packages\java\aswf-8.0.0.jar" -d $classes "$PSScriptRoot\examples\java\Example.java"
    javac --release 8 -Xlint:-options -encoding UTF-8 -cp "$packages\java\aswf-8.0.0.jar" -d $classes "$PSScriptRoot\sdk\java\src\test\java\aswf\ResilienceTest.java"
    java "-Djava.io.tmpdir=$build" -cp "$classes;$packages\java\aswf-8.0.0.jar" aswf.ResilienceTest
    Copy-Item -LiteralPath "$packages\csharp\Aswf.dll" -Destination $build
    $csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    & $csc /nologo /optimize+ "/r:$build\Aswf.dll" "/out:$build\Example.exe" "$PSScriptRoot\examples\csharp\Example.cs"
    & $csc /nologo /optimize+ "/r:$build\Aswf.dll" "/out:$build\V8Interop.exe" "$PSScriptRoot\tests\V8Interop.cs"
    javac --release 8 -Xlint:-options -encoding UTF-8 -cp "$packages\java\aswf-8.0.0.jar" -d $classes "$PSScriptRoot\tests\V8Interop.java"
    & "$build\Example.exe" demo8 "$build\cs-demo8.aswf"
    java -cp "$classes;$packages\java\aswf-8.0.0.jar" Example demo8 "$build\java-demo8.aswf"
    & $python -I -B "$PSScriptRoot\examples\python\example_v8.py" "$build\py-demo8.aswf"
    & $python -I -B "$PSScriptRoot\tests\v8_interop.py" $build
    if ($Dense) {
        & $csc /nologo /optimize+ "/r:$build\Aswf.dll" "/out:$build\LiveDense.exe" "$PSScriptRoot\tests\LiveDense.cs"
        & "$build\LiveDense.exe" "$build\dense.aswf"
    }
    if ($Year) {
        & $csc /nologo /optimize+ "/r:$build\Aswf.dll" "/out:$build\MinuteYear.exe" "$PSScriptRoot\tests\MinuteYear.cs"
        & "$build\MinuteYear.exe" "$build\minute-year"
    }
    if ($Year -or $CrashYear) {
        & $csc /nologo /optimize+ "/out:$build\LiveYear.exe" "$PSScriptRoot\sdk\csharp\Aswf.cs" "$PSScriptRoot\sdk\csharp\Live.cs" "$PSScriptRoot\tests\LiveYear.cs"
        if ($Year) { & "$build\LiveYear.exe" "$build\live-year" $StepSeconds }
    }
    if ($CrashYear) {
        $trialYear = "$build\crash-year"
        $jar = "$packages\java\aswf-8.0.0.jar"
        javac --release 8 -Xlint:-options -encoding UTF-8 -cp $jar -d $classes "$PSScriptRoot\tests\RecoverYear.java"
        $null = New-Item -ItemType Directory -Path "$trialYear-lag"
        & "$build\LiveYear.exe" $trialYear $StepSeconds crash-fixture "$trialYear-lag\live.aswf"
        $null = New-Item -ItemType Directory -Path "$trialYear-loss"
        Copy-Item -LiteralPath "$trialYear\live.aswf" -Destination "$trialYear-loss"
        # Damage only the last CKP7 CRC on an independent test copy.
        $file = [IO.File]::Open("$trialYear-loss\live.aswf", 'Open', 'ReadWrite')
        try {
            $reader = [IO.BinaryReader]::new($file)
            $file.Position = 8
            $a = 32 + $reader.ReadUInt32()
            $g = [Math]::Floor(31536000 / $StepSeconds / 256)
            $file.Position = $a + 48 * ($g % 2) + 44
            $value = $file.ReadByte()
            $file.Position--
            $file.WriteByte($value -bxor 1)
        } finally { $file.Dispose() }
        & "$build\LiveYear.exe" "$trialYear-loss" $StepSeconds crash-loss
        & "$build\LiveYear.exe" "$trialYear-control" $StepSeconds crash-control
        & "$build\LiveYear.exe" "$trialYear-loss-control" $StepSeconds crash-loss-control
        & "$build\LiveYear.exe" "$trialYear-lag-control" $StepSeconds crash-lag-control
        foreach ($suffix in '', '-lag') {
            $trial = "$trialYear$suffix"
            foreach ($peer in 'java', 'python') {
                $null = New-Item -ItemType Directory -Path "$trial-$peer"
                Copy-Item -LiteralPath "$trial\live.aswf" -Destination "$trial-$peer"
            }
            & "$build\LiveYear.exe" $trial $StepSeconds "crash$suffix"
            java -Xmx64m -cp "$classes;$jar" RecoverYear "$trial-java\live.aswf" $StepSeconds
            & $python -I -B "$PSScriptRoot\tests\recover_year.py" "$trial-python\live.aswf" $StepSeconds
            $expected = (Get-FileHash -LiteralPath "$trial\live.aswf").Hash
            foreach ($peer in 'java', 'python') {
                if ((Get-FileHash -LiteralPath "$trial-$peer\live.aswf").Hash -ne $expected) {
                    throw "Recovered $peer year differs from C#"
                }
            }
            Write-Host "PASS recovered year$suffix SHA256 $expected"
        }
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
    if ($C99) {
        & $python -I -B "$PSScriptRoot\sdk\generate-v8.py" "$build\generated"
        & $python -I -B "$PSScriptRoot\tests\test_c_v8.py" $build
        & $python -I -B "$PSScriptRoot\tests\test_c_writer.py"
        & $python -I -B "$PSScriptRoot\tests\test_c_resume.py"
        & $python -I -B "$PSScriptRoot\tests\test_ckpa.py"
        $extra += "--c99"
    }
    if ($DeviceFixture) { $extra += @("--device-fixture", (Resolve-Path -LiteralPath $DeviceFixture).Path) }
    & $python -I -B "$PSScriptRoot\tests\interop.py" $build @extra
    Write-Host "Consumer builds and generated files: $build"
} finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
}
