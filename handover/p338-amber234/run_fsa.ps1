# П338 AMBER234: наш FSA на их спектрах. Рабочий каталог — копия проб; в config\device РОВНО наш прибор
# (T33: лишний прибор с тем же GUID — модальное окно) и матрицы по guid кривых, вписанных CorpusEffProbe.
param([switch]$NoCopy)
$ErrorActionPreference = 'Continue'
$PSNativeCommandUseErrorActionPreference = $false
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$R = 'C:\Users\moroz\source\repos\BQ Eng res .NET 4.8'
$L = 'D:\BqMoni_Claude\p338'
$wd = "$L\wd"; $out = "$L\fsa"
function Assert-PlainPath([string]$Path) {
    $directory = [IO.Path]::GetFullPath($Path)
    while ($directory) {
        if (Test-Path -LiteralPath $directory) {
            $item = Get-Item -LiteralPath $directory -Force -ErrorAction Stop
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Refusing linked path component: $directory"
            }
        }
        $directory = [IO.Path]::GetDirectoryName($directory)
    }
}

$code = 0
try {
    $runs = @(
        @{ key = 'berry'; spec = "$L\show\spectra\GS2020_berry_482g.xml"; set = 'Cs-137 + K-40'; sample = '137CS,40K'; chain = '' },
        @{ key = 'th232'; spec = "$L\show\spectra\GS2020_Th232_oisn10.xml"; set = 'Th-232'; sample = ''; chain = 'Th-232' }
    )
    $shotProbe = Join-Path $wd 'FsaStackShot.exe'
    $dumpProbe = Join-Path $wd 'FsaComponentDumpProbe.exe'
    $probeSource = if ($NoCopy) { $wd } else { Join-Path $L 'probes' }
    $nuclides = "$L\show\config\NuclideDefinition.xml"
    $inputs = @((Join-Path $probeSource 'FsaStackShot.exe'), (Join-Path $probeSource 'FsaComponentDumpProbe.exe'), $nuclides)
    $inputs += @($runs | ForEach-Object { $_.spec })
    foreach ($inputPath in $inputs) {
        if (!(Test-Path -LiteralPath $inputPath -PathType Leaf)) { throw "Missing input file: $inputPath" }
    }
    $devices = @(Get-ChildItem -Path "$L\show\config\device\*.xml" -File -ErrorAction Stop)
    $responses = @(Get-ChildItem -Path "$L\show\store\response\*.rmx" -File -ErrorAction Stop)
    if (!$devices.Count -or !$responses.Count) { throw 'No source device XML or response matrices' }

    Assert-PlainPath $out
    Assert-PlainPath $wd
    New-Item -ItemType Directory -Force $out -ErrorAction Stop | Out-Null
    if (-not $NoCopy) {
        if (Test-Path -LiteralPath $wd -PathType Container) {
            Remove-Item -LiteralPath $wd -Recurse -Force -ErrorAction Stop
        }
        $global:LASTEXITCODE = 16
        & robocopy "$L\probes" $wd /E /XD "$L\probes\config\device" /NFL /NDL /NJH /NJS /NP | Out-Null
        $code = $global:LASTEXITCODE
        Write-Host "robocopy exit code $code"
        if ($code -lt 0 -or $code -ge 8) { exit $code }
        $code = 0
    }
    if (-not (Test-Path -LiteralPath $wd -PathType Container)) { throw "Missing working directory: $wd" }
    Assert-PlainPath "$wd\config\device\response"
    Assert-PlainPath "$wd\config\NuclideDefinition.xml"
    New-Item -ItemType Directory -Force "$wd\config\device\response" -ErrorAction Stop | Out-Null
    Copy-Item -LiteralPath $nuclides -Destination "$wd\config\NuclideDefinition.xml" -Force -ErrorAction Stop
    Get-ChildItem -LiteralPath "$wd\config\device" -Filter *.xml -File -ErrorAction Stop | Remove-Item -Force -ErrorAction Stop
    Copy-Item -LiteralPath $devices.FullName -Destination "$wd\config\device\" -ErrorAction Stop
    Get-ChildItem -LiteralPath "$wd\config\device\response" -Filter *.rmx -File -ErrorAction Stop | Remove-Item -Force -ErrorAction Stop
    Copy-Item -LiteralPath $responses.FullName -Destination "$wd\config\device\response\" -ErrorAction Stop
    Write-Host ('Devices: {0}; matrices: {1}' -f @(Get-ChildItem "$wd\config\device\*.xml").Count, @(Get-ChildItem "$wd\config\device\response\*.rmx").Count)
    Get-ChildItem "$wd\config\device\response\*.rmx" | ForEach-Object { Write-Host ('   ' + $_.Name + '  ' + (Get-FileHash $_.FullName).Hash.Substring(0, 16)) }

    foreach ($probePath in @($shotProbe, $dumpProbe)) {
        Assert-PlainPath $probePath
        if (!(Test-Path -LiteralPath $probePath -PathType Leaf)) { throw "Missing probe: $probePath" }
    }
    Push-Location -LiteralPath $wd -ErrorAction Stop
    try {
        foreach ($r in $runs) {
            $k = $r.key
            # 1) как увидит человек: снимок стека настоящим кодом отрисовки
            $global:LASTEXITCODE = 1
            & $shotProbe "--spectrum=$($r.spec)" --infer "--set=$($r.set)" --screen --scale=pow --width=1600 `
                "--dump=$out\$k.shot.curves.csv" "--rates=$out\$k.shot.rates.csv" "--out=$out\$k.shot.png" *> "$out\$k.shot.log"
            $code = $global:LASTEXITCODE
            Write-Host ("{0}: FsaStackShot exit code {1}" -f $k, $code)
            if ($code -ne 0) { exit $code }
            # 2) состав из базы, пол фита поставочный и 150 кэВ (окно подгонки как у них)
            foreach ($floor in 'ship', '150') {
                $a = @("--spectrum=$($r.spec)", "--out=$out\$k.dump.$floor")
                if ($r.sample) { $a += "--sample=$($r.sample)" }
                if ($r.chain) { $a += "--chain=$($r.chain)" }
                if ($floor -ne 'ship') { $a += "--fit-floor=$floor" }
                $global:LASTEXITCODE = 1
                & $dumpProbe @a *> "$out\$k.dump.$floor.log"
                $code = $global:LASTEXITCODE
                Write-Host ("{0}: FsaComponentDumpProbe floor {1}, exit code {2}" -f $k, $floor, $code)
                if ($code -ne 0) { exit $code }
            }
        }
    } finally { Pop-Location }
} catch {
    Write-Error -ErrorRecord $_
    if ($code -ne 0) { exit $code }
    exit 1
}
exit 0
