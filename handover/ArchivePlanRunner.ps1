# Run both sides of the archived P106/P111 plans with verified outputs.
function Invoke-ArchivePlan {
    param([Parameter(Mandatory)][string]$Period,
          [Parameter(Mandatory)][string]$Root,
          [Parameter(Mandatory)][ValidateSet('ours','g4')][string]$Side,
          [Parameter(Mandatory)][string]$Plan,
          [Parameter(Mandatory)][string]$Probe,
          [Parameter(Mandatory)][string]$OursDir,
          [switch]$CreateBothOutputDirectories)
    $receiptHelper = Join-Path $PSScriptRoot 'ArchiveRunReceipt.ps1'
    if (![IO.File]::Exists($receiptHelper)) {
        $receiptHelper = Join-Path (Split-Path -Parent $PSScriptRoot) 'ArchiveRunReceipt.ps1'
    }
    . $receiptHelper
    $ErrorActionPreference = 'Continue'
    $PSNativeCommandUseErrorActionPreference = $false
    [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
    $g4 = Join-Path $root 'g4\g4run.cmd'
    $codes = Join-Path $root "codes_$Side.txt"
    $culture = [Globalization.CultureInfo]::InvariantCulture
    $cwd = (Get-Location).ProviderPath

    # The 2026-09 launcher calls a literal executable. The later version takes a
    # sibling executable with the G4CF_EXE override. Other launcher forms still run,
    # but their outputs cannot be reused as proof of an identical calculation.
    function Get-GeantDispatchTail {
        param([string]$Path, [switch]$Wrapper)
        if (![IO.File]::Exists($Path)) { return '' }
        $commands = @([IO.File]::ReadAllLines($Path) | Where-Object {
            $_.Trim() -and $_ -notmatch '^[ \t]*(?:@?rem(?:[ \t]|$)|::)'
        })
        if ($commands.Count -eq 0) { return '' }
        $last = $commands.Count - 1
        if ($last -gt 0 -and $commands[$last] -match '^\s*@?exit /b %errorlevel%\s*$') { $last-- }
        if ($Wrapper) {
            for ($i = 0; $i -lt $last; $i++) {
                if ($commands[$i].Trim() -notmatch '^@?(?:echo\s+off|chcp\s+\d+\s*>\s*nul|setlocal)$') {
                    return ''
                }
            }
        }
        return $commands[$last].Trim()
    }

    function Get-GeantLauncher {
        param([string]$Wrapper)
        $tail = Get-GeantDispatchTail $Wrapper -Wrapper
        if ($tail -match '^@?call\s+"(?<path>[A-Z]:[\\/][^"\r\n]*[\\/]run_g4cf\.bat)"\s+%\*$') {
            return $Matches['path']
        }
        if ($tail -match '^@?call\s+"%~dp0(?<path>[^"\r\n]*run_g4cf\.bat)"\s+%\*$') {
            return [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $Wrapper) $Matches['path']))
        }
    }

    function Get-GeantExecutable {
        param([string]$Launcher)
        if (!$Launcher -or ![IO.File]::Exists($Launcher)) { return }
        $tail = Get-GeantDispatchTail $Launcher
        if ($tail -match '^@?"(?<path>[A-Z]:[\\/][^"\r\n]*[\\/]g4cf\.exe)"\s+%\*$') {
            return $Matches['path']
        }
        $commands = [IO.File]::ReadAllText($Launcher)
        if ($tail -match '^@?"%G4CF_EXE%"\s+%\*$' -and
            $commands -match '(?im)^[ \t]*if not defined G4CF_EXE set "G4CF_EXE=%~dp0build\\g4cf\.exe"[ \t]*\r?$') {
            if ($env:G4CF_EXE) {
                return $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($env:G4CF_EXE)
            }
            return Join-Path (Split-Path -Parent $Launcher) 'build\g4cf.exe'
        }
    }

    function Test-OurStage {
        param([string]$Csv,[string]$Log,[double]$Energy,[long]$Histories)
        $curve = [IO.File]::ReadAllLines($Csv)
        $output = [IO.File]::ReadAllText($Log)
        $settings = [regex]::Match($output, '(?m)^E=(?<e>[\d.]+)\s+[^,]+,\D+(?<n>\d+),\D+(?<step>[\d.]+)\s+[^,]+,\D+(?<bins>\d+)\s*$')
        if (!$settings.Success -or [double]::Parse($settings.Groups['e'].Value,$culture) -ne $Energy -or
            [long]$settings.Groups['n'].Value -ne $Histories -or [int]$settings.Groups['bins'].Value -ne $curve.Length - 1 -or
            [double]::Parse($settings.Groups['step'].Value,$culture) -ne 1.0 -or $curve.Length -lt 2 -or
            $curve[0] -cne 'keV,response' -or
            $output -notmatch ('(?m)^.{1,24}:\s+' + [regex]::Escape($Csv) + '\s*$')) { return $false }
        for ($i = 1; $i -lt $curve.Length; $i++) {
            $columns = $curve[$i].Split(',')
            if ($columns.Length -ne 2) { return $false }
            [double]$x = 0
            [double]$y = 0
            if (![double]::TryParse($columns[0], [Globalization.NumberStyles]::Float, $culture, [ref]$x) -or
                ![double]::TryParse($columns[1], [Globalization.NumberStyles]::Float, $culture, [ref]$y) -or
                $x -ne $i - 1 -or [double]::IsNaN($y) -or [double]::IsInfinity($y) -or $y -lt 0) { return $false }
        }
        return $true
    }

    function Test-GeantStage {
        param([string]$Log,[double]$Energy,[long]$Histories,[switch]$RequireEscapePopulation)
        $output = [IO.File]::ReadAllText($Log)
        $block = [regex]::Match($output, '(?ms)^RESULT decays=(?<n>\d+)\r?$\s+RESULT any=(?<total>\d+) eps_total=\S+\r?$\s+RESULT window=(?<e>[\d.]+) counts=\d+ eps=\S+\r?$\s+HISTBEGIN bins=(?<bins>\d+) bin_kev=(?<step>[\d.]+) decays=(?<hn>\d+)\r?$\s*(?<hist>(?:HIST \d+ \d+\r?\n)*)HISTEND\r?$')
        if (!$block.Success -or $output -notmatch '(?m)^SETUP .*vacuum=1(?: |\r?$)' -or
            [long]$block.Groups['n'].Value -ne $Histories -or [long]$block.Groups['hn'].Value -ne $Histories -or
            [Math]::Abs([double]::Parse($block.Groups['e'].Value,$culture) - $Energy) -gt 0.00051 -or
            [double]::Parse($block.Groups['step'].Value,$culture) -ne 1.0) { return $false }
        [long]$total = 0
        $previous = -1
        foreach ($record in [regex]::Matches($block.Groups['hist'].Value,'HIST (\d+) (\d+)')) {
            $index = [int]$record.Groups[1].Value
            if ($index -le $previous -or $index -ge [int]$block.Groups['bins'].Value) { return $false }
            $previous = $index
            $total += [long]$record.Groups[2].Value
        }
        if ($total -ne [long]$block.Groups['total'].Value) { return $false }
        if ($RequireEscapePopulation) {
            $afterHistogram = $output.Substring($block.Index + $block.Length)
            $escape = [regex]::Matches($afterHistogram, '(?m)^ESCPOP[ \t]+(?<fields>[^\r\n]+)\r?$')
            if ($escape.Count -ne 1 -or $output -notmatch '(?m)^SETUP .*escpop=1(?: |\r?$)') { return $false }
            $fields = @{}
            foreach ($pair in [regex]::Matches($escape[0].Groups['fields'].Value, '(\w+)=(\S+)')) {
                $fields[$pair.Groups[1].Value] = $pair.Groups[2].Value
            }
            if ($fields['decays'] -notmatch '^\d+$' -or [long]$fields['decays'] -ne $Histories) { return $false }
            foreach ($field in @('own_exit','carry_exit','own_return','same','other','noface','lineage_gamma_out',
                                 'lineage_lepton_out','killed_gamma','killed_lepton','facemiss','lineage_inside',
                                 'out_lepton','out_brem_gamma','killed_out_brem','out_annih_gamma','out_other_gamma',
                                 'out_lepton_compt','out_lepton_phot','out_lepton_conv','out_lepton_ioni','out_lepton_ge20kev')) {
                if ($fields[$field] -notmatch '^\d+$') { return $false }
            }
        }
        return $true
    }

    if ($CreateBothOutputDirectories) {
        $legacyOurs = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OursDir)
        [IO.Directory]::CreateDirectory($legacyOurs) | Out-Null
        [IO.Directory]::CreateDirectory((Join-Path $Root 'g4out')) | Out-Null
    }
    $runStatus = 0
    $rows = Get-Content -LiteralPath $Plan -ErrorAction Stop | Where-Object { $_ -and -not $_.StartsWith('#') }
    if ($Side -eq 'ours') {
        $Probe = (Resolve-Path -LiteralPath $Probe -ErrorAction Stop).ProviderPath
        $outputDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OursDir)
    } else {
        $outputDir = Join-Path $root 'g4out'
    }
    [IO.Directory]::CreateDirectory($outputDir) | Out-Null
    foreach ($row in $rows) {
        $c = $row.Split(';')
        if ($c[0] -ne $Side) { continue }
        $geo = $c[1]; $e = $c[2]; $n = $c[3]; $tag = $c[4]
        $keys = @()
        if ($c.Length -gt 5 -and $c[5].Trim() -ne '') { $keys = $c[5].Trim().Split(' ') }
        $name = "$($geo)_$($e)_$tag"
        $t0 = Get-Date
        $stages = @()
        $code = 1
        $mayResume = $true
        try {
            if ($Side -eq 'ours') {
                $out = Join-Path $outputDir "ours_$name.csv"
                $companion = Join-Path $outputDir "ours_$name.txt"
                $geometry = Join-Path $root "geo\$geo.in"
                $inputs = @{ probe=$Probe; geometry=$geometry }
                $probeDir = Split-Path -Parent $Probe
                foreach ($directInput in @('BecquerelMonitor.exe','matdb.sqlite','nucdb.sqlite')) {
                    $path = Join-Path $probeDir $directInput
                    if ([IO.File]::Exists($path)) { $inputs[$directInput] = $path }
                }
                $finals = @($out,$companion)
                $baseArgv = @("--geometry=$geometry","--energy=$e","--n=$n",'--no-light','--bin=1') + $keys
                $stableArgv = $baseArgv + "--out=$out"
            } else {
                $out = Join-Path $outputDir "g4_$name.log"
                $scene = Join-Path $root "scenes\$geo.scene"
                $launcher = Get-GeantLauncher $g4
                $g4exe = Get-GeantExecutable $launcher
                $inputs = @{ wrapper=$g4; scene=$scene }
                if ($launcher -and [IO.File]::Exists($launcher)) { $inputs.launcher = $launcher }
                if ($g4exe -and [IO.File]::Exists($g4exe)) {
                    $inputs.executable = $g4exe
                } else {
                    $mayResume = $false
                }
                $finals = @($out)
                $stableArgv = $keys + @('vacuum','scene',$scene,'hist',$e,$n,'1')
            }
            $receipt = "$out.receipt.json"
            $identity = New-ArchiveRunIdentity -Kind "$Period/$Side" -WorkingDirectory $cwd -Arguments $stableArgv -Inputs $inputs
            if ($mayResume -and (Test-ArchiveRunReceipt $receipt $identity $finals)) {
                "$Side $name SKIP (receipt) $(Get-Date -Format 'HH:mm:ss')" | Out-File -Append -LiteralPath $codes
                continue
            }
            $stages = @(foreach ($final in $finals) { New-ArchiveRunStagePath $final })
            $global:LASTEXITCODE = 1
            if ($Side -eq 'ours') {
                $nativeArgv = $baseArgv + "--out=$($stages[0])"
                & $Probe @nativeArgv 2>&1 | Out-File -Encoding utf8 -LiteralPath $stages[1] -ErrorAction Stop
                $code = $global:LASTEXITCODE
            } else {
                & $g4 @stableArgv 2>&1 | Out-File -Encoding utf8 -LiteralPath $stages[0] -ErrorAction Stop
                $code = $global:LASTEXITCODE
            }
            if ($code -eq 0) {
                $energy = [double]::Parse($e,$culture)
                $complete = if ($Side -eq 'ours') {
                    Test-OurStage $stages[0] $stages[1] $energy ([long]$n)
                } else {
                    $escapeKeys = @('escpop','killescown','killesccarry','killret','killretsame','killretother',
                                    'killescbrem','killescdelta','killoutbrem')
                    $requiresEscape = $Period -eq 'P111' -and @($keys | Where-Object { $escapeKeys -ccontains $_ }).Count -gt 0
                    Test-GeantStage $stages[0] $energy ([long]$n) -RequireEscapePopulation:$requiresEscape
                }
                if (!$complete) { throw 'Incomplete archive result.' }
                if ($Side -eq 'ours') {
                    $report = Get-Content -LiteralPath $stages[1] -Raw -Encoding UTF8 -ErrorAction Stop
                    Set-Content -LiteralPath $stages[1] -Value ($report.Replace($stages[0], $out)) -NoNewline -Encoding UTF8 -ErrorAction Stop
                }
                Publish-ArchiveRunReceipt $receipt $identity $finals $stages
            }
        } catch {
            $code = 1
            Write-Warning "$Side $name $($_.Exception.Message)" -WarningAction Continue
        } finally {
            foreach ($stage in $stages) {
                try { [IO.File]::Delete($stage) }
                catch { Write-Warning "Failed to remove $stage" -WarningAction Continue }
            }
        }
        "$Side $name code=$code n=$n keys=[$($keys -join ' ')] probe=$(Split-Path -Leaf (Split-Path $Probe)) $(Get-Date -Format 'HH:mm:ss') dt=$([int]((Get-Date)-$t0).TotalSeconds)s" | Out-File -Append -LiteralPath $codes
        if ($runStatus -eq 0 -and $code -ne 0) { $runStatus = $code }
    }
    if ($runStatus -eq 0) { "done $Side $Plan $(Get-Date -Format 'HH:mm:ss')" | Out-File -Append -LiteralPath $codes }
    return $runStatus
}
