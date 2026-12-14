#requires -Version 7.3
param([Parameter(Mandatory)][string]$Build, [Parameter(Mandatory)][string]$Serial,
      [string]$Sdk = "$env:LOCALAPPDATA\Android\Sdk")
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path -Parent $PSScriptRoot
$adb = "$Sdk\platform-tools\adb.exe"
$android = "$Sdk\platforms\android-36\android.jar"
$d8 = "$Sdk\build-tools\36.0.0\lib\d8.jar"
$remote = '/data/local/tmp/aswf7sdk_' + [guid]::NewGuid().ToString('N')
$work = Join-Path $Build 'android'
$classes = Join-Path $work 'classes'
$null = New-Item -ItemType Directory -Force -Path $classes
[IO.Compression.ZipFile]::ExtractToDirectory("$root\packages\android\aswf-7.1.0.aar", "$work\aar")
$jar = "$work\aar\classes.jar"
[xml]$manifest = Get-Content -Raw -LiteralPath "$work\aar\AndroidManifest.xml"
if ($manifest.manifest.'uses-sdk'.minSdkVersion -ne '26') { throw 'Expected Android API 26 minimum' }
if (jar.exe tf $jar | Select-String '^org/json/') { throw 'AAR must use Android org.json' }
javac --release 8 -Xlint:-options -encoding UTF-8 -cp "$jar;$android" -d $classes "$root\examples\java\Example.java" "$root\examples\android\AndroidExample.java" "$root\sdk\java\src\test\java\aswf\ResilienceTest.java"
# Run the app example on ART without a Context, permissions or a UI.
@"
import example.AndroidExample;
import java.io.File;
public final class AppLive {
    public static void main(String[] args) throws Exception {
        long[] next = {255};
        AndroidExample.recordLive(new File(args[0]), row -> {
            if (row.index != next[0] || row.counts[7] != next[0] + 1) throw new AssertionError();
            next[0]++;
        });
        if (next[0] != 258) throw new AssertionError();
    }
}
"@ | Set-Content -LiteralPath "$work\AppLive.java" -Encoding ascii
javac --release 8 -Xlint:-options -encoding UTF-8 -cp "$classes;$jar;$android" -d $classes "$work\AppLive.java"
$files = (Get-ChildItem -LiteralPath $classes -Filter '*.class' -Recurse).FullName
java -cp $d8 com.android.tools.r8.D8 --min-api 26 --lib $android --output "$work\app.jar" $jar $files
function Test-AndroidSdkOperation([string]$Command, [string]$Expected) {
    $out = & $adb -s $Serial shell "cd $remote && dalvikvm -Xmx64m -cp app.jar Example $Command"
    if ($Expected -and @($out)[-1].Trim() -ne $Expected) { throw "$Command returned $out" }
    Write-Host "Android $Command OK"
}
$names = @('python','java','csharp')
if (Test-Path "$Build\files\nuget.aswf") { $names += 'nuget' }
& $adb -s $Serial shell "mkdir $remote"
try {
    & $adb -s $Serial push "$work\app.jar" "$root\samples\demo.aswf" "$root\samples\mixed.aswf" "$root\samples\sample.aswf" "$remote/"
    foreach ($name in $names) {
        & $adb -s $Serial push "$Build\files\$name.aswf" "$Build\files\$name.live" "$remote/"
    }
    & $adb -s $Serial shell "cd $remote && dalvikvm -Xmx64m -Djava.io.tmpdir=$remote -cp app.jar aswf.ResilienceTest"
    Test-AndroidSdkOperation 'write android.aswf' ''
    & $adb -s $Serial shell "cd $remote && dalvikvm -Xmx64m -cp app.jar AppLive app.live"
    Test-AndroidSdkOperation 'row app.live 512' 'rows=1 total=513'
    Test-AndroidSdkOperation 'demo android.demo' ''
    Test-AndroidSdkOperation 'slice android.demo 255 258' 'rows=3 total=3'
    Test-AndroidSdkOperation 'slice android.demo 510 513' 'rows=3 total=3'
    & $adb -s $Serial pull "$remote/android.demo" "$work\android.demo"
    if ((Get-FileHash "$work\android.demo").Hash -ne (Get-FileHash "$root\samples\live.aswf").Hash) {
        throw 'AAR produced different live demo bytes'
    }
    Test-AndroidSdkOperation 'live android.live' ''
    & $adb -s $Serial pull "$remote/android.live" "$Build\files\android.live"
    foreach ($stem in @('sample','mixed','demo')) {
        Test-AndroidSdkOperation "copy $stem.aswf $stem.copy" ''
        & $adb -s $Serial pull "$remote/$stem.copy" "$work\$stem.copy"
    }
    foreach ($name in ($names + 'android')) {
        Test-AndroidSdkOperation "peek $name.live" 'visible=513 closed=1'
        Test-AndroidSdkOperation "read $name.live" 'rows=513 total=513'
        Test-AndroidSdkOperation "resume $name.live" ''
        Test-AndroidSdkOperation "read $name.live" 'rows=514 total=514'
        Test-AndroidSdkOperation "read $name.aswf" 'rows=3 total=4294967347'
        Test-AndroidSdkOperation "slice $name.aswf 1 3" 'rows=2 total=4294967339'
        Test-AndroidSdkOperation "row $name.aswf 1" 'rows=1 total=4294967297'
    }
    Test-AndroidSdkOperation 'read demo.aswf' 'rows=16 total=390000317688'
    Test-AndroidSdkOperation 'slice demo.aswf 5 9' 'rows=4 total=9265'
    Test-AndroidSdkOperation 'read mixed.aswf' 'rows=10 total=55'
    Test-AndroidSdkOperation 'read sample.aswf' 'rows=1 total=8'
    & $adb -s $Serial pull "$remote/android.aswf" "$Build\files\android.aswf"
} finally {
    & $adb -s $Serial shell "cd $remote && rm -f app.live android.demo python.live java.live csharp.live nuget.live android.live sample.copy mixed.copy demo.copy app.jar demo.aswf sample.aswf mixed.aswf python.aswf java.aswf csharp.aswf nuget.aswf android.aswf && cd .. && rmdir $remote"
}
