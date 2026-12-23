param([Parameter(Mandatory)][string]$Work)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../../../..").Path
$work = (Resolve-Path $Work).Path
if (!$work.StartsWith('D:\BqMoni_Claude\')) {throw $work}
$corpus = "$root/tools/CORPUS/corpus"
$keys = @(Get-Content "$corpus/mini.csv" | Where-Object {$_ -and ! $_.StartsWith('#')} |
    ConvertFrom-Csv | Where-Object {$_.part -eq 'known' -and $_.spectrum -notmatch '^ASN16_Cs137'} |
    ForEach-Object {$_.spectrum})
$vswhere = "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe"
$msbuild = & $vswhere -latest -products * -find 'MSBuild/**/Bin/MSBuild.exe' | Select-Object -First 1
$csc = Join-Path (Split-Path $msbuild) 'Roslyn/csc.exe'
foreach ($arm in 'N','A','B','C','D') {
    $source = if ($arm -eq 'N') {'control'} else {'cross/trial'}
    $bin = "$work/$source/bin"
    $dest = "$work/$source/weight-bands"
    if ($arm -in 'N','A') {
        if (Test-Path $dest) {throw $dest}
        New-Item "$dest/config/device/response" -ItemType Directory | Out-Null
        Copy-Item "$bin/*.dll","$bin/BecquerelMonitor.exe","$bin/*.sqlite" $dest
        Copy-Item "$bin/runtimes" $dest -Recurse
        Copy-Item "$bin/BecquerelMonitor.exe.config" "$dest/Bands.exe.config"
        if ($arm -eq 'N') {
            foreach ($key in $keys) {
                $guid = ([xml](Get-Content "$corpus/spectra/$key.xml" -Raw)).SelectSingleNode('//ResultData/Efficiency/Guid').InnerText
                Copy-Item "$corpus/geometries/response/$guid.rmx" "$dest/config/device/response"
            }
        }
        & $csc /nologo /optimize+ "/out:$dest/Bands.exe" "/reference:$dest/BecquerelMonitor.exe" "/reference:$dest/WeifenLuo.WinFormsUI.Docking.dll" "$PSScriptRoot/Bands.cs"
        if ($LASTEXITCODE) {throw 'Bands build'}
    }
    $env:BQ_REAL_ARM=$arm
    try {
        & "$dest/Bands.exe" "$work/cross/weights-$arm.tsv" $corpus ($keys -join ',') $arm
        if ($LASTEXITCODE) {throw "Bands run $arm"}
    } finally {Remove-Item Env:BQ_REAL_ARM -ErrorAction Ignore}
}
