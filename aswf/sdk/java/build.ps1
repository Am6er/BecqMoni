#requires -Version 7.3
[CmdletBinding()]
param(
    [string] $BuildRoot = 'D:\BqMoni_Claude\ASWF7-SDK\java',
    [string] $AndroidSdk = "$env:LOCALAPPDATA\Android\Sdk",
    [string] $Platform = 'android-36',
    [string] $JsonJar
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$licenseRoot = $PSScriptRoot
$work = Join-Path ([IO.Path]::GetFullPath($BuildRoot)) ([guid]::NewGuid().ToString('N'))
$classes = Join-Path $work 'classes'
$android = Join-Path $work 'android-classes'
$json = Join-Path $work 'json'
$stage = Join-Path $work 'aar'
$meta = Join-Path $stage 'META-INF'
New-Item -ItemType Directory -Force -Path $classes,$android,$json,$stage,$meta | Out-Null
$generated = Join-Path $work 'generated'
python (Join-Path (Split-Path $PSScriptRoot -Parent) 'generate-v8.py') $generated
$sources = @((Get-ChildItem (Join-Path $PSScriptRoot 'src/main/java') -Filter '*.java' -Recurse).FullName) + @((Get-ChildItem (Join-Path $generated 'java') -Filter '*.java' -Recurse).FullName)
$dependency = Join-Path $work 'json.jar'
if ($JsonJar) { Copy-Item -LiteralPath $JsonJar -Destination $dependency }
else { curl.exe --fail --silent --show-error --output $dependency 'https://repo.maven.apache.org/maven2/org/json/json/20250517/json-20250517.jar' }
if ((Get-FileHash $dependency -Algorithm SHA256).Hash -ne '3EA61B2A06E31EDF1C91134FE9106B0EBB16628BE169F3DB75BC7A2B06B45796') { throw 'org.json dependency hash mismatch' }
javac --release 8 -Xlint:-options -encoding UTF-8 -cp $dependency -d $classes $sources
Push-Location $json
try { jar.exe xf $dependency org/json } finally { Pop-Location }
$jarTemp = Join-Path $work 'aswf-8.0.0.jar'
jar.exe cf $jarTemp -C $classes . -C $json org/json
jar.exe uf $jarTemp -C $licenseRoot LICENSE -C $PSScriptRoot THIRD-PARTY-NOTICES.md
$androidJar = Join-Path $AndroidSdk "platforms\$Platform\android.jar"
javac --release 8 -Xlint:-options -encoding UTF-8 -cp $androidJar -d $android $sources
$classesJar = Join-Path $work 'classes.jar'
jar.exe cf $classesJar -C $android .
$manifest = '<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="aswf.sdk"><uses-sdk android:minSdkVersion="26" /></manifest>'
[IO.File]::WriteAllText((Join-Path $stage 'AndroidManifest.xml'),$manifest,[Text.UTF8Encoding]::new($false))
Copy-Item $classesJar (Join-Path $stage 'classes.jar')
Copy-Item (Join-Path $licenseRoot 'LICENSE') (Join-Path $meta 'LICENSE.txt')
Copy-Item (Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.md') (Join-Path $meta 'THIRD-PARTY-NOTICES.md')
$aarTemp = Join-Path $work 'aswf-8.0.0.aar'
Compress-Archive -LiteralPath (Join-Path $stage 'AndroidManifest.xml'),(Join-Path $stage 'classes.jar'),$meta -DestinationPath $aarTemp -CompressionLevel Optimal
$javaJar = Join-Path $repo 'packages/java/aswf-8.0.0.jar'
$aar = Join-Path $repo 'packages/android/aswf-8.0.0.aar'
Copy-Item $jarTemp $javaJar -Force
Copy-Item $aarTemp $aar -Force
Write-Output "Java JAR: $javaJar"
Write-Output "Android AAR: $aar"
