# Сборка pie.exe и прогон полноспектральной декомпозиции по ВСЕМУ корпусу:
# Группы полного прогона берёт из tools/CORPUS/corpus/manifest.csv.
# Использует готовые рабочие каталоги
# tools/CORPUS/scripts/wd_* (конфиг устройства + спектры корпуса).
#
# Мерить на подмножестве нельзя (см. AGENTS.md): корпус специально растянут
# от 0.22 % (HPGe) до 15 % (Obsidian) полуширины, и критерий, настроенный по
# середине диапазона, виден только на краях.
#
#   pwsh tools/pie/run_corpus.ps1 [-Mode snip|spline|both] [-SkipBuild]
#                                 [-Groups G1S16,G1S24] [-OutDir …] [-Extra '--flag']
#
# -Groups   явный список известных групп — только для отладки,
#           не для чисел, которые идут в журнал.
# -OutDir   куда писать CSV (по умолчанию tools/pie/out) — так соседствуют
#           две ветки одного сравнения. CSV предыдущего запуска, которые
#           читает оценка, переносятся в подкаталог previous. Оценивайте тот
#           же режим, а для -Groups передавайте список спектров в score.py --only.
# -Extra    дополнительные ключи харнесса. --out и --mode задаются сценарием.

param(
    [ValidateSet('snip', 'spline', 'both')]
    [string]$Mode = 'both',
    [switch]$SkipBuild,
    [switch]$DumpModels,
    [string[]]$Groups,
    [string]$OutDir,
    [string[]]$Extra
)

$ErrorActionPreference = 'Stop'
# Коды нативных программ обрабатываются явно, даже если из профиля задано $true.
$PSNativeCommandUseErrorActionPreference = $false
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$pieDir = Join-Path $repo 'tools\pie'
$outputPath = if ($OutDir) { $OutDir } else { Join-Path $pieDir 'out' }
$outDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($outputPath)
$wdRoot = Join-Path $repo 'tools\CORPUS\scripts'
$effTable = Join-Path $repo 'tools\CORPUS\data\eff_by_spectrum_lsrm.csv'
$setMap  = Join-Path $pieDir 'component_map.csv'
$csc = 'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe'

# --components заменяет весь список, поэтому для GS4000 берём умолчание
# из Program.cs целиком и добавляем Lu-176.
$defaultComponents = 'Th-232,Ra-226,U-238,U-235,K-40,Cs-137,Am-241,Co-60,I-131,Eu-152,Ba-133,Xray-W,Xray-Pb,SE-2614,DE-2614,Ann-511'

if ($Groups) {
    # Сохраняем список для явных запусков, в том числе старые группы для отладки.
    $knownGroupNames = @(
        'AS1PRO', 'AS80x80', 'ASN16', 'ASN3',
        'ASN8_1024', 'ASN8_2048', 'ASN8_3000', 'ASN8_4096', 'ASN8_8192',
        'CZT', 'CZT_TECD', 'G1S16', 'G1S24', 'GS4000',
        'HPGE', 'HPGE_GEM', 'HPGE_GMX', 'LABR_BRIL', 'LaBr3',
        'OBS', 'RC101', 'RC103', 'RC103g', 'SrI2'
    )
    $requestedGroups = $Groups -split ',' | ForEach-Object { $_.Trim() }
    $unknownGroups = @($requestedGroups | Where-Object { $_ -notin $knownGroupNames })
    if ($unknownGroups.Count -gt 0) {
        throw "Неизвестные группы: $($unknownGroups -join ', '). Для G1S указывайте G1S16 и G1S24."
    }
    $groupNames = $knownGroupNames | Where-Object { $requestedGroups -contains $_ }
} else {
    $manifest = Join-Path $repo 'tools\CORPUS\corpus\manifest.csv'
    $manifestGroups = @(Import-Csv -LiteralPath $manifest -Encoding utf8 |
        ForEach-Object { ([string]$_.det).Trim() })
    if ($manifestGroups.Count -eq 0 -or $manifestGroups -contains '') {
        throw "В манифесте $manifest нет спектров или не заполнен столбец det."
    }
    $groupNames = $manifestGroups | Sort-Object -Unique
}

# mkconfig.py создаёт рабочий каталог wd_<группа> для каждого детектора.
# Кривые эффективности берутся из общей таблицы. Если спектра в ней нет,
# харнесс предупреждает и считает его без кривой.
$groupList = @(
    foreach ($name in $groupNames) {
        $group = @{ Name = $name; Wd = "wd_$name" }
        if ($name -eq 'GS4000') {
            $group['Add'] = 'Lu-176'
        }
        $group
    }
)

if ($Extra -cmatch '^--(out|mode)(=|$)') {
    throw 'Для --out и --mode используйте -OutDir и -Mode.'
}
if (Test-Path -LiteralPath (Join-Path $outDir '.run.json')) {
    throw "В каталоге $outDir есть клеймо .run.json. Укажите отдельный -OutDir."
}

[IO.Directory]::CreateDirectory($outDir) | Out-Null
# Второй запуск в тот же каталог не должен архивировать CSV работающего прогона.
$runLock = [IO.File]::Open((Join-Path $outDir '.pie-run.lock'), 'OpenOrCreate', 'Write', 'None')
$runExitCode = 0
try {
    # Оценка читает файлы из корня по режиму, включая группы вне -Groups
    # и дополнительные CSV паспортной части.
    $previousCsv = Get-ChildItem -LiteralPath $outDir -File -Force | Where-Object {
        $_.Name -match '(_(snip|spline)_(components|runs)|^lines_(snip|spline)|^xray_rule)\.csv$'
    }
    if ($previousCsv) {
        $archiveName = '{0:yyyyMMdd-HHmmss}-{1}' -f (Get-Date), [Guid]::NewGuid().ToString('N')
        $archive = Join-Path (Join-Path $outDir 'previous') $archiveName
        [IO.Directory]::CreateDirectory($archive) | Out-Null
        $movedCsv = [Collections.Generic.List[IO.FileInfo]]::new()
        try {
            foreach ($file in $previousCsv) {
                [IO.File]::Move($file.FullName, (Join-Path $archive $file.Name))
                $movedCsv.Add($file)
            }
        }
        catch {
            # При отказе архивации новый прогон ещё не начат.
            foreach ($file in $movedCsv) {
                [IO.File]::Move((Join-Path $archive $file.Name), $file.FullName)
            }
            throw
        }
        Write-Host "Предыдущие CSV сохранены в $archive"
    }

    if (-not $SkipBuild) {
        $refWd = Join-Path $wdRoot $groupList[0].Wd
        $exe = Join-Path $refWd 'pie.exe'
        $bqRef = Join-Path $refWd 'BecquerelMonitor.exe'
        $src = Join-Path $pieDir 'Program.cs'
        & $csc /nologo /target:exe /platform:anycpu /langversion:7.3 `
            "/out:$exe" "/r:$bqRef" `
            /r:System.dll /r:System.Core.dll /r:System.Xml.dll `
            /r:System.Drawing.dll /r:System.Windows.Forms.dll `
            "$src"
        if ($LASTEXITCODE -ne 0) { throw "csc failed" }
        foreach ($g in $groupList | Select-Object -Skip 1) {
            Copy-Item $exe (Join-Path (Join-Path $wdRoot $g.Wd) 'pie.exe') -Force
        }
        Write-Host "built: $exe"
    }

    $modes = if ($Mode -eq 'both') { @('snip', 'spline') } else { @($Mode) }
    $sw = [Diagnostics.Stopwatch]::StartNew()

    foreach ($m in $modes) {
        foreach ($g in $groupList) {
            $wd = Join-Path $wdRoot $g.Wd
            $prefix = Join-Path $outDir "$($g.Name)_$m"
            $cliArgs = @(
                "--input=spectra",
                "--mode=$m",
                "--out=$prefix",
                "--eff-curve=$effTable",
                "--component-map=$setMap"
            )
            $additionalComponent = $g['Add']
            if ($additionalComponent) {
                $cliArgs += "--components=$defaultComponents,$additionalComponent"
            }
            if ($Extra) { $cliArgs += $Extra }
            if ($DumpModels) { $cliArgs += "--dump-model=$(Join-Path $outDir "models_$($g.Name)_$m")" }
            Write-Host "=== $($g.Name) mode=$m ===" -ForegroundColor Cyan
            Push-Location $wd
            try {
                & (Join-Path $wd 'pie.exe') @cliArgs
                $groupExitCode = $LASTEXITCODE
                if ($SkipBuild -and $groupExitCode -eq 0) {
                    # Старый pie.exe мог завершиться успешно и записать только заголовок.
                    $runsCsv = "${prefix}_runs.csv"
                    if (!(Test-Path -LiteralPath $runsCsv -PathType Leaf) -or
                        @(Get-Content -LiteralPath $runsCsv -TotalCount 2).Count -lt 2) {
                        Write-Warning "$($g.Name)/${m}: нет строк спектров в $runsCsv." -WarningAction Continue
                        $groupExitCode = 1
                    }
                }
                if ($groupExitCode -ne 0) {
                    Write-Warning "$($g.Name)/$m exit code $groupExitCode" -WarningAction Continue
                    if ($runExitCode -eq 0) { $runExitCode = $groupExitCode }
                }
            }
            finally { Pop-Location }
        }
    }

    if ($runExitCode -ne 0) {
        Write-Warning "Прогон завершился с ошибками (код $runExitCode). CSV текущего запуска: $outDir" -WarningAction Continue
    } else {
        Write-Host ("done in {0:n0} s -> {1}" -f $sw.Elapsed.TotalSeconds, $outDir)
    }
}
finally { $runLock.Dispose() }
exit $runExitCode
