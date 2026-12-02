# AMBER237: база (HEAD 17d42ea0, bin\Debug_Codex) против правки (app_new); прогоны вывода состава.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$lane = 'D:\BqMoni_Claude\amber237'
$repo = 'C:\Users\moroz\source\repos\BQ Eng res .NET 4.8'
$spectra = "$repo\tools\CORPUS\corpus\spectra"
$userConfig = Join-Path $env:APPDATA 'BecqMoni\config'
foreach ($side in 'base', 'new') {
    $backup = "$lane\probes_$side\config_supply"
    if (Test-Path -LiteralPath $backup) { throw "Сохранилась копия после предыдущего прогона: $backup" }
}
if (-not (Test-Path -LiteralPath $userConfig -PathType Container)) { throw "Нет конфигурации $userConfig" }
foreach ($pair in @(@('base', "$repo\BecquerelMonitor\bin\Debug_Codex"), @('new', "$lane\app_new"))) {
    $global:LASTEXITCODE = 1
    pwsh -NoProfile -File "$repo\tools\effmaker\probes\build_all.ps1" -Bin $pair[1] -Out "$lane\probes_$($pair[0])" *> "$lane\build_$($pair[0]).log"
    $code = $global:LASTEXITCODE
    "build_all $($pair[0]) exit $code"
    if ($code -ne 0) { exit $code }
}
# спектры Amber — копии
Copy-Item -LiteralPath 'D:\YandexDisk\Спектры\!ASN16\UGlass nos 12.xml' "$lane\UGlass_nos12.xml"
Copy-Item -LiteralPath 'D:\YandexDisk\Спектры\!ASN16\Чароит в домике.xml' "$lane\Charoite.xml"
New-Item -ItemType Directory -Force "$lane\amber" | Out-Null
foreach ($side in 'base', 'new') {
    $probeDir = Get-Item -LiteralPath "$lane\probes_$side"
    $p = $probeDir.FullName
    $config = Get-Item -LiteralPath (Join-Path $p 'config')
    if (-not $probeDir.PSIsContainer -or -not $config.PSIsContainer -or
        (($probeDir.Attributes -bor $config.Attributes) -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Ожидался обычный каталог конфигурации в $p"
    }
    $supply = Join-Path $p 'config_supply'
    $temporary = Join-Path $p ('config_amber_' + [Guid]::NewGuid().ToString('N'))
    $saved = $installed = $false
    try {
        Copy-Item -LiteralPath $userConfig -Destination $temporary -Recurse
        [IO.Directory]::Move($config.FullName, $supply)
        $saved = $true
        [IO.Directory]::Move($temporary, $config.FullName)
        $installed = $true
        Push-Location -LiteralPath $p
        try {
            foreach ($s in 'UGlass_nos12', 'Charoite') {
                foreach ($set in 'all', 'UGlass') {
                    $global:LASTEXITCODE = 1
                    & .\FsaInferProbeF51.exe "--spectrum=$lane\$s.xml" "--set=$set" *> "$lane\amber\$s.$set.$side.infer.txt"
                    if ($global:LASTEXITCODE -ne 0) { exit $global:LASTEXITCODE }
                }
                $global:LASTEXITCODE = 1
                & .\FsaBqProbe.exe "--spectrum=$lane\$s.xml" '--set=all' '--components' '--equilibrium' '--nucbase' *> "$lane\amber\$s.all.$side.bq.txt"
                if ($global:LASTEXITCODE -ne 0) { exit $global:LASTEXITCODE }
            }
        } finally {
            Pop-Location
        }
    } finally {
        try {
            if ($installed -and (Test-Path -LiteralPath $config.FullName)) {
                [IO.Directory]::Move($config.FullName, $temporary)
            }
        } finally {
            if ($saved) {
                if (Test-Path -LiteralPath $config.FullName) {
                    throw "Не удалось освободить $($config.FullName). Поставочная конфигурация сохранена в $supply"
                }
                [IO.Directory]::Move($supply, $config.FullName)
            }
        }
        if (Test-Path -LiteralPath $temporary) {
            $owned = Get-Item -LiteralPath $temporary
            if ($owned.FullName -ne $temporary -or $owned.Parent.FullName -ne $p -or
                -not $owned.PSIsContainer -or ($owned.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Не удалось подтвердить путь временной копии $temporary"
            }
            Remove-Item -LiteralPath $owned.FullName -Recurse -Force -Confirm:$false
        }
    }
}
"amber done"
foreach ($side in 'base', 'new') {
    & "$lane\sweep.ps1" -Probes "$lane\probes_$side" -Out "$lane\sweep_$side"
}
"all done"
