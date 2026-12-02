# П50 — снимок живого склада (ТОЛЬКО ЧТЕНИЕ): имя, размер, mtime до мс всех файлов geometries\ и response\,
# и SHA-256 по тем же файлам. Снимается ДО работы и ПОСЛЕ — расхождений быть не должно.
param([string]$Tag = 'before')
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$ErrorActionPreference = 'Stop'
$root = 'C:\Users\moroz\source\repos\BQ Eng res .NET 4.8'
$art = 'D:\BqMoni_Claude\p50\art'
$g = "$root\tools\CORPUS\corpus\geometries"
$entries = @(Get-ChildItem -LiteralPath $g -File -Recurse | Sort-Object FullName | ForEach-Object {
    [pscustomobject]@{
        Name = $_.FullName.Substring($g.Length + 1)
        Length = $_.Length
        Time = $_.LastWriteTimeUtc.ToString('yyyy-MM-dd HH:mm:ss.fff')
        Hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
})
$entries | ForEach-Object { "{0}`t{1}`t{2}" -f $_.Name, $_.Length, $_.Time } |
    Out-File "$art\live_store_$Tag.txt" -Encoding utf8
$hashPath = "$art\live_store_${Tag}_sha256.txt"
$entries | ForEach-Object { "{0}`t{1}" -f $_.Name, $_.Hash } | Out-File $hashPath -Encoding utf8
if ($Tag -eq 'before') {
    $entries | Where-Object { $_.Name -notmatch '[\\/]' -and $_.Name -like '*.rmx' } | Sort-Object Name | ForEach-Object {
        "{0}  {1}  {2}" -f $_.Hash, $_.Length, $_.Name
    } | Out-File "$art\live_store_phys17_sha256.txt" -Encoding utf8
}
"live snapshot ${Tag}: $((Get-Content "$art\live_store_$Tag.txt").Count) files $(Get-Date -Format 'HH:mm:ss')" | Out-File -Append "$art\codes.txt"
$baseline = "$art\live_store_before_sha256.txt"
if ($Tag -eq 'after') {
    if (-not (Test-Path -LiteralPath $baseline -PathType Leaf)) {
        Write-Warning "Нет исходного списка SHA-256: $baseline"
    } elseif ((Get-Content -LiteralPath $baseline -Raw) -cne (Get-Content -LiteralPath $hashPath -Raw)) {
        Write-Error 'Списки SHA-256 до и после различаются' -ErrorAction Continue
        exit 1
    }
}
exit 0
