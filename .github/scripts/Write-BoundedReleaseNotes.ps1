function Write-BoundedReleaseNotes {
    param(
        [string[]]$Header,
        [string[]]$CommitLines,
        [string]$OutputPath,
        [string]$HistoryUrl
    )

    # Leave a margin below GitHub's 125000-character body limit.
    $bodyLimit = 120000
    $newline = [Environment]::NewLine
    $used = (($Header -join $newline).Length) + $newline.Length
    $allLength = $used
    foreach ($line in $commitLines) {
        $allLength += $line.Length + $newline.Length
    }

    if ($allLength -gt $bodyLimit) {
        $link = if ($HistoryUrl) { "Full history: $HistoryUrl" }
        $maxFooter = @('', "...and $($commitLines.Count) older commits not listed (release body limit).")
        if ($link) {
            $maxFooter += $link
        }
        $footerLength = (($maxFooter -join $newline).Length) + $newline.Length
        $kept = [System.Collections.Generic.List[string]]::new()
        foreach ($line in $commitLines) {
            $lineLength = $line.Length + $newline.Length
            if ($used + $lineLength + $footerLength -gt $bodyLimit) {
                break
            }
            $kept.Add($line)
            $used += $lineLength
        }
        $omitted = $commitLines.Count - $kept.Count
        $commitLines = @($kept.ToArray()) + @('', "...and $omitted older commits not listed (release body limit).")
        if ($link) {
            $commitLines += $link
        }
    }

    ($Header + $commitLines) | Set-Content -LiteralPath $OutputPath -Encoding utf8
}
