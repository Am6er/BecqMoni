# Shared reference for read-only inputs and per-result receipts. PowerShell 5.1/7.
function Resolve-ArchiveRunPath {
    param([Parameter(Mandatory)][string]$Path)
    if ($Path -notmatch '^(?:[A-Za-z]:[\\/]|\\\\[^\\]+\\[^\\]+)') {
        throw "Archive paths must be absolute: $Path"
    }
    [IO.Path]::GetFullPath($Path)
}

function Get-ArchiveRunHash {
    param([Parameter(Mandatory)][string]$Path)
    $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $hasher = [Security.Cryptography.SHA256]::Create()
        try { [BitConverter]::ToString($hasher.ComputeHash($stream)).Replace('-', '') }
        finally { $hasher.Dispose() }
    } finally { $stream.Dispose() }
}

function New-ArchiveRunIdentity {
    param([Parameter(Mandatory)][string]$Kind,
          [Parameter(Mandatory)][string]$WorkingDirectory,
          [AllowEmptyCollection()][AllowEmptyString()][string[]]$Arguments = @(),
          [Parameter(Mandatory)][Collections.IDictionary]$Inputs)
    $cwd = Resolve-ArchiveRunPath $WorkingDirectory
    if (![IO.Directory]::Exists($cwd)) { throw "Archive work directory is missing: $cwd" }
    [string[]]$labels = @($Inputs.Keys)
    [Array]::Sort($labels, [StringComparer]::Ordinal)
    $inputRows = @(foreach ($label in $labels) {
        $path = Resolve-ArchiveRunPath $Inputs[$label]
        [pscustomobject][ordered]@{
            label=$label; path=$path
            sha256=(Get-ArchiveRunHash $path)
        }
    })
    # Hash ordered UTF-8 fields independently of the host's JSON escaping.
    $fields = @('archive-run-v1', $Kind, $cwd, $Arguments.Count) + $Arguments + @($inputRows.Count)
    foreach ($inputRow in $inputRows) { $fields += @($inputRow.label, $inputRow.path, $inputRow.sha256) }
    $tokens = foreach ($field in $fields) {
        [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]$field))
    }
    $hasher = [Security.Cryptography.SHA256]::Create()
    try {
        $digest = [BitConverter]::ToString($hasher.ComputeHash(
            [Text.Encoding]::ASCII.GetBytes(($tokens -join [char]10)))).Replace('-', '')
    } finally {
        $hasher.Dispose()
    }
    [pscustomobject][ordered]@{
        digest=$digest; kind=$Kind; cwd=$cwd; arguments=@($Arguments); inputs=$inputRows
    }
}

function New-ArchiveRunStagePath {
    param([Parameter(Mandatory)][string]$Final, [string]$Purpose = 'stage')
    $path = Resolve-ArchiveRunPath $Final
    $directory = [IO.Path]::GetDirectoryName($path)
    $stem = [IO.Path]::GetFileNameWithoutExtension($path)
    $ext = [IO.Path]::GetExtension($path)
    [IO.Path]::Combine($directory, ".$stem.$([Guid]::NewGuid().ToString('N')).$Purpose$ext")
}

function Test-ArchiveRunReceipt {
    param([Parameter(Mandatory)][string]$Receipt,
          [Parameter(Mandatory)]$Identity,
          [Parameter(Mandatory)][string[]]$Outputs)
    $receiptPath = Resolve-ArchiveRunPath $Receipt
    if (![IO.File]::Exists($receiptPath)) { return $false }
    try {
        $saved = [IO.File]::ReadAllText($receiptPath) | ConvertFrom-Json -ErrorAction Stop
        if ($saved.schema -cne 'archive-run-v1' -or $saved.status -cne 'complete' -or
            $saved.identity.digest -cne $Identity.digest -or
            @($saved.outputs).Count -ne $Outputs.Count) {
            return $false
        }
        for ($i = 0; $i -lt $Outputs.Count; $i++) {
            $path = Resolve-ArchiveRunPath $Outputs[$i]
            $row = $saved.outputs[$i]
            if ($row.path -cne $path -or ![IO.File]::Exists($path) -or
                $row.sha256 -cne (Get-ArchiveRunHash $path)) {
                return $false
            }
        }
        return $true
    } catch {
        return $false
    }
}

function Publish-ArchiveRunReceipt {
    param([Parameter(Mandatory)][string]$Receipt,
          [Parameter(Mandatory)]$Identity,
          [Parameter(Mandatory)][string[]]$Outputs,
          [Parameter(Mandatory)][string[]]$Stages)
    if ($Outputs.Count -eq 0 -or $Outputs.Count -ne $Stages.Count) {
        throw 'Every archive output must have one sibling stage.'
    }
    $receiptPath = Resolve-ArchiveRunPath $Receipt
    $receiptStage = New-ArchiveRunStagePath $receiptPath
    $paths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $null = $paths.Add($receiptPath)
    $null = $paths.Add($receiptStage)
    $commits = [Collections.Generic.List[object]]::new()
    $outputRows = @(for ($i = 0; $i -lt $Outputs.Count; $i++) {
        $final = Resolve-ArchiveRunPath $Outputs[$i]
        $stage = Resolve-ArchiveRunPath $Stages[$i]
        if (!$paths.Add($final) -or !$paths.Add($stage) -or
            [IO.Path]::GetDirectoryName($stage) -ne [IO.Path]::GetDirectoryName($final) -or
            ![IO.File]::Exists($stage)) {
            throw "Invalid archive output or sibling stage: $final / $stage"
        }
        $commits.Add([pscustomobject]@{final=$final;stage=$stage;backup=$null;oldSha=$null;installed=$false;attempted=$false})
        [pscustomobject][ordered]@{
            path=$final
            sha256=(Get-ArchiveRunHash $stage)
        }
    })
    $payload = [ordered]@{
        schema='archive-run-v1'; status='complete'; identity=$Identity; outputs=$outputRows
    }
    $commits.Add([pscustomobject]@{final=$receiptPath;stage=$receiptStage;backup=$null;oldSha=$null;installed=$false;attempted=$false})
    $retain = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    try {
        [IO.File]::WriteAllText($receiptStage, ($payload | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
        foreach ($item in $commits) {
            if ([IO.File]::Exists($item.final)) {
                $item.backup = New-ArchiveRunStagePath $item.final 'rollback'
                [IO.File]::Copy($item.final, $item.backup, $false)
                $item.oldSha = (Get-ArchiveRunHash $item.backup)
            }
        }
        foreach ($item in $commits) {
            $item.attempted = $true
            if ($item.backup) {
                [IO.File]::Replace($item.stage, $item.final, [NullString]::Value)
            } else {
                [IO.File]::Move($item.stage, $item.final)
            }
            $item.installed = $true
        }
    } catch {
        $failure = $_
        $failedRollback = @(for ($i = $commits.Count - 1; $i -ge 0; $i--) {
            $item = $commits[$i]
            if (!$item.attempted) { continue }
            try {
                if ($item.backup) {
                    if ([IO.File]::Exists($item.final)) {
                        $currentSha = (Get-ArchiveRunHash $item.final)
                        if ($currentSha -cne $item.oldSha) {
                            [IO.File]::Replace($item.backup, $item.final, [NullString]::Value)
                        }
                    } else {
                        [IO.File]::Move($item.backup, $item.final)
                    }
                } elseif ($item.installed) {
                    [IO.File]::Delete($item.final)
                }
            } catch {
                if ($item.backup) { $null = $retain.Add($item.backup) }
                "$($item.final): $($_.Exception.Message) (backup: $($item.backup))"
            }
        })
        if ($failedRollback.Count) {
            $nl = [Environment]::NewLine
            throw ("{0}{1}Archive rollback failed:{1}{2}" -f $failure.Exception.Message, $nl, ($failedRollback -join $nl))
        }
        throw $failure
    } finally {
        foreach ($item in $commits) {
            foreach ($path in @($item.stage, $item.backup)) {
                if (!$path -or $retain.Contains($path)) { continue }
                try { [IO.File]::Delete($path) }
                catch { Write-Warning "Archive temporary file not removed: $path" -WarningAction Continue }
            }
        }
    }
}