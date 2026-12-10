param([switch]$Apply, [string]$ProjectRoot = (Join-Path $PSScriptRoot '..\..\..\..'))
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $ProjectRoot).ProviderPath
$rootPrefix = $root.TrimEnd('\') + '\'
if (-not (Test-Path -LiteralPath (Join-Path $root 'BecquerelMonitor\BecquerelMonitor.csproj'))) {
    throw 'Ожидался корень проекта BecqMoni'
}

$cut = (Get-Date).ToUniversalTime().AddHours(-24)
$claimPrefix = '.cleanup-'
$sets = @(
    @{ Dir = (Join-Path $root 'BecquerelMonitor\bin'); Keep = @('Debug','Release','Debug_Codex','Release_Codex'); Pattern = '*' },
    @{ Dir = (Join-Path $root 'BecquerelMonitor\obj'); Keep = @('Debug','Release','Debug_Codex','Release_Codex'); Pattern = '*' },
    @{ Dir = (Join-Path $root 'tools\effmaker\probes'); Keep = @('build','build_rel'); Pattern = 'build*' },
    @{ Dir = (Join-Path $root 'tools\CORPUS\scripts'); Keep = @('wd_app'); Pattern = 'wd_*' }
)

function Assert-ChildPath([string]$Path, [string]$ExpectedParent) {
    if (-not $Path.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetDirectoryName($Path) -ine $ExpectedParent) {
        throw 'Каталог вне разрешённой области уборки'
    }
}

function Test-LinkedParent([string]$Path) {
    $directory = Get-Item -LiteralPath $Path -Force
    while ($null -ne $directory) {
        if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) { return $true }
        if ($directory.FullName -ieq $root) { break }
        $directory = $directory.Parent
    }
    return $false
}

function Get-BuildSnapshot([string]$Path, [switch]$CompareContent) {
    $directory = Get-Item -LiteralPath $Path -Force
    if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        return @{ Linked = $true }
    }

    $entries = @(Get-ChildItem -LiteralPath $Path -Recurse -Force)
    if (@($entries | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) {
        return @{ Linked = $true }
    }

    $files = @($entries | Where-Object { -not $_.PSIsContainer })
    $newest = $directory.LastWriteTimeUtc
    $signature = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($entry in $entries) {
        if ($entry.LastWriteTimeUtc -gt $newest) { $newest = $entry.LastWriteTimeUtc }
        if ($CompareContent) {
            # Incremental builds can overwrite a file while preserving its length and timestamp.
            $digest = if (-not $entry.PSIsContainer) { (Get-FileHash -LiteralPath $entry.FullName).Hash }
            $relative = $entry.FullName.Substring($Path.Length)
            [void]$signature.Add(('{0}|{1}|{2}|{3}' -f $relative, $entry.Length, $entry.LastWriteTimeUtc.Ticks, $digest))
        }
    }

    return @{
        Linked = $false
        Count = $files.Count
        Bytes = [long](($files | Measure-Object Length -Sum).Sum)
        Newest = $newest
        Signature = $signature
    }
}

$nDel = 0
$nKeep = 0
$totalDel = 0L
$failed = 0
foreach ($set in $sets) {
    $parent = [IO.Path]::GetFullPath($set.Dir)
    if (-not (Test-Path -LiteralPath $parent -PathType Container)) { continue }
    if (Test-LinkedParent $parent) {
        $nKeep++
        Write-Output "KEEP LINKED ROOT $parent"
        continue
    }

    foreach ($directory in Get-ChildItem -LiteralPath $parent -Directory -Force) {
        $staged = $directory.Name.StartsWith($claimPrefix, [StringComparison]::OrdinalIgnoreCase)
        if (-not $staged -and $directory.Name -notlike $set.Pattern) { continue }
        $target = [IO.Path]::GetFullPath($directory.FullName)
        Assert-ChildPath $target $parent
        $claimed = $null
        try {
            if ($staged -or $set.Keep -contains $directory.Name) {
                $nKeep++
                Write-Output "KEEP $target"
                continue
            }

            $snapshot = Get-BuildSnapshot $target -CompareContent:$Apply
            if ($snapshot.Linked -or $snapshot.Newest -ge $cut) {
                $nKeep++
                Write-Output "KEEP $target"
                continue
            }

            if (-not $Apply) {
                $nDel++
                $totalDel += $snapshot.Bytes
                $lastWrite = $snapshot.Newest.ToString('yyyy-MM-dd HH:mm:ss', [Globalization.CultureInfo]::InvariantCulture)
                Write-Output ('WOULD {0} — файлов {1}, байт {2}, новейшее изменение {3} UTC' -f $target, $snapshot.Count, $snapshot.Bytes, $lastWrite)
                continue
            }

            # Take the directory out of the build path first. An active Windows handle
            # prevents the rename. A new build at the original path is outside the claim.
            if (Test-LinkedParent $parent) { throw 'Изменился путь каталога' }
            $claim = [IO.Path]::GetFullPath((Join-Path $parent ($claimPrefix + [guid]::NewGuid().ToString('N'))))
            Assert-ChildPath $claim $parent
            [IO.Directory]::Move($target, $claim)
            $claimed = $claim

            # Catch writes between the first scan and the atomic rename.
            $current = Get-BuildSnapshot $claimed -CompareContent
            if ($current.Linked -or $current.Newest -ge $cut -or -not $current.Signature.SetEquals($snapshot.Signature)) {
                [IO.Directory]::Move($claimed, $target)
                $claimed = $null
                $nKeep++
                Write-Output "KEEP CHANGED $target"
                continue
            }

            if (Test-LinkedParent $parent) { throw 'Изменился путь каталога' }
            Assert-ChildPath $claimed $parent
            Remove-Item -LiteralPath $claimed -Recurse -Force -ErrorAction Stop
            $claimed = $null
            $nDel++
            $totalDel += $current.Bytes
            if (Test-Path -LiteralPath $target) {
                Write-Output "DEL STALE SNAPSHOT $target — новый каталог сохранён"
            } else {
                Write-Output "DEL $target"
            }
        }
        catch {
            $failed++
            Write-Output ('FAIL {0} — {1}' -f $target, $_.Exception.Message)
            if ($claimed -and (Test-Path -LiteralPath $claimed)) {
                if (-not (Test-Path -LiteralPath $target) -and -not (Test-LinkedParent $parent)) {
                    try {
                        Assert-ChildPath $claimed $parent
                        Assert-ChildPath $target $parent
                        [IO.Directory]::Move($claimed, $target)
                        $claimed = $null
                    }
                    catch {
                        Write-Output ('FAIL RESTORE {0} — {1}' -f $target, $_.Exception.Message)
                    }
                }
                if ($claimed) { Write-Output "KEEP STAGING $claimed" }
            }
        }
    }
}

Write-Output ('итого: к удалению {0}, остаётся {1}, байт {2}, отказов {3}' -f $nDel, $nKeep, $totalDel, $failed)
if ($failed) { exit 1 }
