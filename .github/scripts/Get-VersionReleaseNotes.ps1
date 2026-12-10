[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$TagName,

    [Parameter(Mandatory = $true)]
    [string]$AfterSha,

    [Parameter(Mandatory = $true)]
    [string]$OutputPath,

    [string]$BeforeSha,
    [string]$RunUrl
)

$zeroSha = '0000000000000000000000000000000000000000'
. (Join-Path $PSScriptRoot 'Write-BoundedReleaseNotes.ps1')

$releaseBody = @()
$range = $null

function Get-CommitLines {
    param(
        [string]$RevisionRange
    )

    if ([string]::IsNullOrWhiteSpace($RevisionRange)) {
        return @()
    }

    $lines = git log --pretty=format:"- %h %s" $RevisionRange --
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to collect commit messages for range '$RevisionRange'."
    }

    return @($lines | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
}

function Get-PreviousVersionTag {
    param(
        [string]$CurrentTag,
        [string]$Commit
    )

    $versionTags = @(git tag --list | Where-Object { $_ -match '^\d{4}\.\d{1,2}\.\d{1,2}\.\d+$' })
    if ($LASTEXITCODE -ne 0) {
        throw 'Failed to enumerate git tags.'
    }

    $currentVersion = [version]$CurrentTag

    $previousTags = $versionTags |
        Where-Object { $_ -ne $CurrentTag -and ([version]$_ -lt $currentVersion) } |
        Sort-Object { [version]$_ } -Descending
    foreach ($tag in $previousTags) {
        git merge-base --is-ancestor "refs/tags/${tag}^{commit}" $Commit | Out-Null
        $status = $LASTEXITCODE
        if ($status -eq 0) {
            return $tag
        }
        if ($status -ne 1) {
            throw "Could not check ancestry of release tag '$tag' at '$Commit' (git exit $status)."
        }
    }
}

$releaseBody += "Release build for tag $TagName."
$releaseBody += ''
$releaseBody += "Commit: $AfterSha"
if ($RunUrl) {
    $releaseBody += "Workflow run: $RunUrl"
}
$releaseBody += ''

if ($BeforeSha -and $BeforeSha -ne $zeroSha) {
    $releaseBody += "Changes since previous update of tag ${TagName}:"
    $releaseBody += ''
    $commitLines = Get-CommitLines -RevisionRange "${BeforeSha}..${AfterSha}"
    $range = "${BeforeSha}...${AfterSha}"
}
else {
    $previousTag = Get-PreviousVersionTag -CurrentTag $TagName -Commit $AfterSha
    if ($previousTag) {
        $releaseBody += "Changes since previous release tag ${previousTag}:"
        $releaseBody += ''
        $commitLines = Get-CommitLines -RevisionRange "${previousTag}..${AfterSha}"
        $range = "${previousTag}...${AfterSha}"
    }
    else {
        $releaseBody += 'Commit history (no previous release tag):'
        $releaseBody += ''
        $commitLines = Get-CommitLines -RevisionRange $AfterSha
    }
}

if (-not $commitLines -or $commitLines.Count -eq 0) {
    $commitLines = @('- No commit messages found.')
}

$historyPath = if ($range) { "compare/$range" } else { "commits/$AfterSha" }
$historyUrl = if ($env:GITHUB_SERVER_URL -and $env:GITHUB_REPOSITORY) {
    "$($env:GITHUB_SERVER_URL)/$($env:GITHUB_REPOSITORY)/$historyPath"
}
Write-BoundedReleaseNotes -Header $releaseBody -CommitLines $commitLines -OutputPath $OutputPath -HistoryUrl $historyUrl
