# П55: снятие полосы ПОСЛЕ приёмки (правило Amber 13.09.2026: свой каталог полоса снимает после приёмки).
# Снимает worktree D:\BqMoni_Claude\p55\wt (сборки Release_p55_*, obj, пробы build_p55_* лежат внутри него),
# копию арбитра, прогоны. Артефакты уже скопированы в handover/p55-a72/ (pack_logs.py).
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repo = 'C:\Users\moroz\source\repos\BQ Eng res .NET 4.8'
$root = 'D:\BqMoni_Claude'
$lane = Join-Path $root 'p55'
$worktree = Join-Path $lane 'wt'

foreach ($expected in @($root, $lane, $worktree)) {
    $dir = Get-Item -LiteralPath $expected -Force
    if (-not $dir.PSIsContainer -or $dir.FullName -ne $expected -or
        ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected directory for P55 cleanup: $expected"
    }
}
foreach ($subdir in (Get-ChildItem -LiteralPath $lane -Directory -Force -Recurse)) {
    if ($subdir.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "P55 cleanup found a linked directory: $($subdir.FullName)"
    }
}

$global:LASTEXITCODE = 1
git -C $repo worktree remove --force $worktree
$code = $global:LASTEXITCODE
if ($code -ne 0) { exit $code }

Remove-Item -LiteralPath $lane -Recurse -Force
"снято: $(-not (Test-Path -LiteralPath $lane))"
$global:LASTEXITCODE = 1
git -C $repo worktree list
exit $global:LASTEXITCODE
