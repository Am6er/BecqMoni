# store30 (AMBER274, физика 30): раздел электрона пробы к КАЖДОЙ фотонной матрице склада на GPU.
# Вход — photon\<сцена>.in + photon\<сцена>.rmx; выход — store\<сцена>.rmx (формат 12, раздел esec=4 со строками ветвей).
# Рецепт (журналы Э1, phys29c, f8cyl): BetaSectionProbeA274 --gpu=<rmgpu_f.dll> --n=200000, сетка по умолчанию 80 узлов
# 60…3600 кэВ, позитрон ВКЛ, строки линий lib:1 и ветвей lib:1 — умолчания пробы, зерно 0, капсула — из сцены.
# Проба пишет во временный каталог; в store\ файл переносится только при коде 0 (обрыв не оставит полфайла).
# Уже лежащий store\<сцена>.rmx — пропуск (пара A77 посчитана заранее тем же рецептом).
$ErrorActionPreference = 'Continue'
$S   = 'D:\BqMoni_Claude\store30'
$PR  = "$S\wt\tools\effmaker\probes\build_s30"
$DLL = "$S\wt\tools\effmaker\gpu\bin\rmgpu_f.dll"
$tmp = "$S\sect_tmp"
$logs = "$S\logs\sections"
New-Item -ItemType Directory -Force $tmp, $logs | Out-Null
$csv = "$S\logs\sections_times.csv"
if (-not (Test-Path $csv)) { 'scene,exit,seconds,start,end' | Out-File $csv -Encoding utf8 }
$keys = [string[]](Get-ChildItem "$S\photon\*.in" | ForEach-Object { $_.BaseName })
[Array]::Sort($keys, [StringComparer]::Ordinal)
$bad = 0; $done = 0; $skip = 0
foreach ($k in $keys) {
    $out = "$S\store\$k.rmx"
    if (Test-Path -LiteralPath $out -PathType Leaf) { "$k : уже в store — пропуск"; $skip++; continue }
    if (-not (Test-Path "$S\photon\$k.rmx")) { "$k : ⛔ НЕТ фотонной матрицы photon\$k.rmx"; $bad++; continue }
    $part = "$tmp\$k.rmx"
    $t0 = Get-Date
    $code = 0
    $publishError = $null
    try {
        if (Test-Path -LiteralPath $part) {
            if (-not (Test-Path -LiteralPath $part -PathType Leaf)) { throw "Ожидался файл $part" }
            Remove-Item -LiteralPath $part -ErrorAction Stop
        }
    } catch {
        $code = 1
        $publishError = "не удалось очистить временный результат: $($_.Exception.Message)"
    }
    if ($code -eq 0) {
        $global:LASTEXITCODE = 1
        & "$PR\BetaSectionProbeA274.exe" "--scene=$S\photon\$k.in" "--matrix=$S\photon\$k.rmx" "--out=$part" "--gpu=$DLL" '--n=200000' > "$logs\$k.log" 2> "$logs\$k.err"
        $code = $global:LASTEXITCODE
    }
    $t1 = Get-Date
    $sec = [int]($t1 - $t0).TotalSeconds
    if ($code -eq 0) {
        if (-not (Test-Path -LiteralPath $part -PathType Leaf)) {
            $publishError = "нет временной матрицы $part"
        } else {
            try {
                [IO.File]::Move($part, $out)
            } catch {
                $publishError = $_.Exception.Message
            }
        }
        if ($publishError) { $code = 1 }
    }
    "{0},{1},{2},{3:HH:mm:ss},{4:HH:mm:ss}" -f $k, $code, $sec, $t0, $t1 | Out-File $csv -Append -Encoding utf8
    if ($code -eq 0) { $done++; "$k : код 0, $sec с" }
    else {
        $bad++
        "$k : ⛔ код $code, $sec с — в store не положена"
        if ($publishError) { "$k : $publishError" }
    }
}
"разделов: посчитано $done, пропущено $skip, отказов $bad"
exit ($(if ($bad -eq 0) { 0 } else { 1 }))
