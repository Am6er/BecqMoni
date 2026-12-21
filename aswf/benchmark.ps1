#requires -Version 7.3
[CmdletBinding()]
param(
    [string] $BuildRoot = 'D:\BqMoni_Claude\ASWF7-benchmark',
    [string] $MSBuild = 'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe',
    [string] $AtomSpectraRoot = (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'atomspectra'),
    [ValidateSet('v6','txt','ios','android','v7','v7-31','v8','v8-31')]
    [string[]] $Formats = @('v6','txt','ios','android','v7','v7-31','v8','v8-31'),
    [string] $Baseline,
    [switch] $KeepData,
    [switch] $Smoke
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = Split-Path $PSScriptRoot -Parent
$work = Join-Path ([IO.Path]::GetFullPath($BuildRoot)) ([guid]::NewGuid().ToString('N'))
$bin = Join-Path $work 'bin'
$null = New-Item -ItemType Directory -Path $bin
Write-Host "Benchmark $work"
$csv = "$work\metrics.csv"
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
try {
    $env:TEMP = $env:TMP = $work
    # Compile a private console entry point without modifying the project or starting the UI.
    $files = 'tests\Benchmark.cs'
    $includes = foreach ($file in $files) {
        '<Compile Include="' + [Security.SecurityElement]::Escape((Join-Path $PSScriptRoot $file)) + '" />'
    }
    "<Project><ItemGroup>$($includes -join '')</ItemGroup></Project>" |
        Set-Content -LiteralPath "$work\benchmark.targets" -Encoding utf8
    & $MSBuild "$repo\BecquerelMonitor\BecquerelMonitor.csproj" /restore /t:Build /nologo /verbosity:quiet /p:Configuration=Release /p:Platform=AnyCPU /p:PlatformTarget=x64 /p:Prefer32Bit=false /p:OutputType=Exe /p:StartupObject=BecquerelMonitor.FormatBenchmark /p:SignManifests=false /p:GenerateManifests=false /p:NuGetAudit=false "/p:CustomAfterMicrosoftCommonTargets=$work\benchmark.targets" "/p:OutputPath=$bin/" "/p:IntermediateOutputPath=$work\obj/" "/p:BaseIntermediateOutputPath=$work\intermediate/" "/p:MSBuildProjectExtensionsPath=$work\intermediate/"
    if ('txt' -in $Formats) {
        # Take only the reviewed method bodies, with synthetic dependencies instead of Android services.
        $source = Join-Path $AtomSpectraRoot 'app\src\main\java\org\fe57\atomspectra'
        $writer = Get-Content -Raw -LiteralPath "$source\SpectrumFileAS.java"
        $coeff = Get-Content -Raw -LiteralPath "$source\Calibration.java"
        function Get-AtomMethod([string] $Code, [string] $Signature) {
            $at = $Code.IndexOf($Signature, [StringComparison]::Ordinal)
            if ($at -lt 0) { throw "Missing AtomSpectra method $Signature" }
            $stop = $Code.IndexOf("`n    }", $at, [StringComparison]::Ordinal)
            if ($stop -lt 0) { throw "Missing end of $Signature" }
            return $Code.Substring($at, $stop + 6 - $at)
        }
        $java = Get-Content -Raw -LiteralPath "$PSScriptRoot\tests\BenchmarkAtom.java.in"
        $java = $java.Replace('// INSERT_COEFFICIENT', (Get-AtomMethod $coeff 'public static String serializeCoefficient('))
        $java = $java.Replace('// INSERT_HEADER', (Get-AtomMethod $writer 'public void saveSpectrumAndCloseStream('))
        $java = $java.Replace('// INSERT_DELTA', (Get-AtomMethod $writer 'public void saveDeltaSpectrumAndCloseStream('))
        $java = $java.Replace('// INSERT_VALIDATION', (Get-AtomMethod $writer 'private void validateSaveState('))
        $java | Set-Content -LiteralPath "$work\BenchmarkAtom.java" -Encoding utf8
        javac -encoding UTF-8 -d $bin "$work\BenchmarkAtom.java"
        Get-FileHash "$source\SpectrumFileAS.java","$source\Calibration.java" | Select-Object Hash,Path | Export-Csv "$work\atom-sources.csv" -NoTypeInformation
    }
    'format,rows,operation,first,repetitions,ms,p95_ms,cpu_ms,cpu_percent,reads,writes,iops,read_bytes,write_bytes,peak_ws,file_bytes,temp_bytes' |
        Set-Content -LiteralPath $csv -Encoding ascii
    function Invoke-FormatTrial([string] $Operation, [int] $First) {
        if ($format -eq 'txt' -and $Operation -ne 'read') {
            $lines = java --enable-native-access=ALL-UNNAMED -XX:+UseSerialGC -XX:ActiveProcessorCount=1 -Xmx96m "-Djava.io.tmpdir=$dir" -cp $bin BenchmarkAtom $dir $rows $Operation
            if ($Operation -eq 'append') {
                & "$bin\BecquerelMonitor.exe" txt $rows check-txt -1 $dir
            }
        } else {
            $lines = & "$bin\BecquerelMonitor.exe" $format $rows $Operation $First $dir
        }
        foreach ($line in $lines) {
            if ($line.Split(',').Length -ne 17) { throw "Invalid benchmark output $line" }
            $line | Add-Content -LiteralPath $csv -Encoding ascii
            Write-Host $line
        }
    }
    $sizes = if ($Smoke) { @(60) } else { @(60, 525600) }
    foreach ($rows in $sizes) {
        foreach ($format in $Formats) {
            $dir = Join-Path $work "$format-$rows"
            $null = New-Item -ItemType Directory -Path $dir
            $env:TEMP = $env:TMP = $dir
            Invoke-FormatTrial write -1
            foreach ($pos in 0, (($rows-10)/2), ($rows-10)) {
                Invoke-FormatTrial read $pos
            }
            if ($format -eq 'v6' -and $rows -eq 60) { Invoke-FormatTrial record -1 }
            if ($format -in 'v6','txt','v7','v7-31','v8','v8-31') { Invoke-FormatTrial append $rows }
            if (!$KeepData) {
                # Delete only the benchmark fixtures in the freshly created private test directory.
                $env:TEMP = $env:TMP = $work
                foreach ($item in Get-ChildItem -LiteralPath $dir -File) {
                    if ($item.DirectoryName -eq $dir -and $item.Name -match '^(data|warm|init|record[1-3]?|[0-9]{4}|trial[0-9]+|warm-append|jit(-append)?)\.(txt|rcspg|aswf)$') {
                        Remove-Item -LiteralPath $item.FullName
                    }
                }
            }
        }
    }
    $options = @()
    if ($Baseline) { $options += @('--baseline', $Baseline) }
    if ($Smoke) { $options += '--smoke' }
    python -I -B "$PSScriptRoot\tests\benchmark_report.py" $csv @options --formats $Formats
    Write-Host "PASS $csv"
} finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
}
