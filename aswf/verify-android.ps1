#requires -Version 7.3
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Serial,
    [string] $Sdk = "$env:LOCALAPPDATA\Android\Sdk",
    [string] $BuildRoot = 'D:\BqMoni_Claude\ASWF7-examples',
    [string] $Platform = 'android-36',
    [string] $BuildTools = '36.0.0'
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$id = [guid]::NewGuid().ToString('N')
$build = Join-Path ([IO.Path]::GetFullPath($BuildRoot)) $id
$classes = Join-Path $build 'classes'
$null = New-Item -ItemType Directory -Path $classes -Force
$adb = Join-Path $Sdk 'platform-tools\adb.exe'
$android = Join-Path $Sdk "platforms\$Platform\android.jar"
$d8 = Join-Path $Sdk "build-tools\$BuildTools\lib\d8.jar"
$remote = "/data/local/tmp/aswf7_$id"
& $adb -s $Serial get-state
javac --release 8 -Xlint:-options -encoding UTF-8 -cp $android -d $classes "$PSScriptRoot\java\AswfDemo.java"
$files = (Get-ChildItem -LiteralPath $classes -Filter '*.class').FullName
java -cp $d8 com.android.tools.r8.D8 --min-api 26 --lib $android --output "$build\app.jar" $files

function Test-AswfOnAndroid([string] $Action, [string] $Expected) {
    $out = & $adb -s $Serial shell "cd $remote && dalvikvm -Xmx64m -cp app.jar AswfDemo $Action"
    $out | Out-Host
    if ($Expected -and @($out)[-1].Trim() -ne $Expected) { throw "Unexpected result for $Action" }
}

& $adb -s $Serial shell "mkdir $remote"
try {
    & $adb -s $Serial push "$build\app.jar" "$PSScriptRoot\samples\demo.aswf" "$PSScriptRoot\samples\mixed.aswf" "$PSScriptRoot\samples\sample.aswf" "$remote/"
    Test-AswfOnAndroid 'read demo.aswf' 'rows=16 total=390000317688'
    Test-AswfOnAndroid 'slice demo.aswf 5 9' 'rows=4 total=9265'
    Test-AswfOnAndroid 'row demo.aswf 3' 'rows=1 total=195000002080'
    Test-AswfOnAndroid 'read mixed.aswf' 'rows=10 total=55'
    Test-AswfOnAndroid 'read sample.aswf' 'rows=1 total=8'
    Test-AswfOnAndroid 'write android.aswf' ''
    & $adb -s $Serial pull "$remote/android.aswf" "$build\android.aswf"
    if ((Get-FileHash "$build\android.aswf").Hash -ne (Get-FileHash "$PSScriptRoot\samples\demo.aswf").Hash) {
        throw 'Android output differs from demo.aswf'
    }
    Write-Host "PASS: Android $Serial, output $build\android.aswf"
} finally {
    # Only the five files in this run's unique directory.
    & $adb -s $Serial shell "cd $remote && rm -f app.jar demo.aswf mixed.aswf sample.aswf android.aswf && cd .. && rmdir $remote"
}
