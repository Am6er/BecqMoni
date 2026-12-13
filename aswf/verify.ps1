#requires -Version 7.3
[CmdletBinding()]
param(
    [string] $BuildRoot = 'D:\BqMoni_Claude\ASWF7-examples',
    [string] $JsonJar,
    [switch] $BuildOnly
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$build = Join-Path ([IO.Path]::GetFullPath($BuildRoot)) ([guid]::NewGuid().ToString('N'))
$classes = Join-Path $build 'classes'
$null = New-Item -ItemType Directory -Path $classes -Force
$jar = Join-Path $build 'json.jar'
if ($JsonJar) {
    Copy-Item -LiteralPath $JsonJar -Destination $jar
} else {
    $url = 'https://repo.maven.apache.org/maven2/org/json/json/20250517/json-20250517.jar'
    curl.exe --fail --silent --show-error --output $jar $url
}
if ((Get-FileHash -LiteralPath $jar -Algorithm SHA256).Hash -ne '3EA61B2A06E31EDF1C91134FE9106B0EBB16628BE169F3DB75BC7A2B06B45796') {
    throw 'Wrong SHA-256 for org.json 20250517'
}
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
try {
    $env:TEMP = $env:TMP = $build
    $cs = (Get-ChildItem -LiteralPath "$PSScriptRoot\csharp" -Filter '*.cs').FullName
    & $csc /nologo /optimize+ /r:System.Web.Extensions.dll "/out:$build\AswfDemo.exe" $cs | Out-Host
    javac --release 8 -Xlint:-options -encoding UTF-8 -cp $jar -d $classes "$PSScriptRoot\java\AswfDemo.java" | Out-Host
    if (!$BuildOnly) {
        python -B "$PSScriptRoot\verify.py" $build | Out-Host
    }
} finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
}
# Return the build path to the calling PowerShell session.
$build
