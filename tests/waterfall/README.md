# Проверка водопада ASWF и RadiaCode

Для Release-сборки в отдельном каталоге на диске D создайте пустой каталог данных рядом с ней. Из корня репозитория в PowerShell 7 можно выполнить следующий пример, заменив пути своими.

```powershell
$bin = 'D:/BqMoni_Claude/WF26-main/BecqMoni'
$cases = 'D:/BqMoni_Claude/WF26-main/fresh-cases'
$generator = (Resolve-Path tests/waterfall/fixtures.py).Path
$probe = (Resolve-Path tests/waterfall/WaterfallProbe.cs).Path
New-Item $cases -ItemType Directory -ErrorAction Stop
Push-Location $cases
try { python $generator 1 1000 100000 } finally { Pop-Location }
Push-Location $bin
try {
    & 'C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe' /nologo /target:exe /platform:x64 /r:BecquerelMonitor.exe /r:WeifenLuo.WinFormsUI.Docking.dll /out:WaterfallProbe.exe $probe
    if ($LASTEXITCODE -eq 0) { & ./WaterfallProbe.exe $cases 1000 100000 }
} finally { Pop-Location }
```

Для проверки миллиона строк добавьте 1000000 в обе команды. Дополнительный файл займёт около 15,3 ГиБ. Генератор не перезаписывает существующие примеры. Для холодного прохода нужен новый путь к файлу.

Проба проверяет сохранение и чтение настроек спектрограммы, включая шкалы графиков от нуля, через XML в памяти, восстановление графиков датчиков и сброс только параметров отображения. Для блока «Выделенный интервал» проверяет шесть полей, подсказки, отсутствие времени, число импульсов больше Int32 и очистку значений при смене выделения. Перед чтением файлов проба создаёт документ без показа окна и проверяет наличие подсказок в обеих локализациях на вкладках, полях, кнопках, карте, строке состояния, полосах прокрутки, панели инструментов и в контекстном меню. Проверяет связь ползунков усиления и гаммы с точным вводом, все шесть положений сглаживания, сброс восьми настроек отображения с сохранением диапазонов, четыре комбинации видимости полос, возврат места графику, прокрутку по обеим осям и позиции за пределами Int32 на модельном диапазоне без создания большого файла.

Примеры ASWF v1, v2, двух вариантов v3 и v5 проверяют время строк, замену нулевой длительности номинальным интервалом, пропуски меток, датчики и кэш. В RadiaCode проверяются текст Android, JSON iOS, укороченные строки, значения больше 65535, исключение начального спектра и отказ при ошибках формата. Экспорт проверяется после дозаписи до очередного обновления вкладки, после усечения и для TXT с калибровкой нулевой степени. При масштабировании у правого края карты проверяется скрытие последнего канала.

Для ASWF v6 проба проверяет CRC, повторы, конфликты, нулевую длительность, неполный хвост, коллизии временного индекса, отмену, температурные пропуски и попадание одиночного всплеска в обзор. Результаты замеров относятся к подготовке данных. Они не включают отрисовку окна. Повторный запрос использует другой способ агрегации карты.

## Открытие и конвертация ASWF

В каталоге примеров из первого шага нужен также файл `1.aswf`. Для проверки обеих ветвей вопроса окно открывается за пределами рабочего стола. Ответ подставляется через AppUi.Probe, путь назначения через тот же обработчик, что и у диалога сохранения. Снимки остаются в каталоге пробы. Для запуска из корня проекта используйте PowerShell 7.

```powershell
$tests = (Resolve-Path tests/waterfall).Path
$samples = (Resolve-Path aswf/samples).Path
$work = Join-Path (Split-Path $bin) ('migration-' + [guid]::NewGuid().ToString('N'))
Push-Location $bin
try {
    foreach ($name in 'ConversionProbe', 'V7WindowProbe') {
        & 'C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe' /nologo /target:exe /platform:x64 /r:BecquerelMonitor.exe /r:WeifenLuo.WinFormsUI.Docking.dll "/out:$name.exe" "$tests/$name.cs"
        if ($LASTEXITCODE) { throw "$name compilation failed" }
    }
    & ./ConversionProbe.exe $cases "$work/conversion"
    if ($LASTEXITCODE) { throw 'Conversion failed' }
    & ./V7WindowProbe.exe "$cases/1000.aswf" "$work/ui" $samples $cases
    if ($LASTEXITCODE) { throw 'Window probe failed' }
} finally { Pop-Location }
```

Проверяются ASWF v1, v2, оба варианта v3, v4 с проверкой CRC, v5, v6 и примеры SDK v7. ConversionProbe проверяет отказ при неверной CRC начального спектра, конфликте приборов в журнале и шести ошибках метаданных. Положительные примеры проверяют флаги ASWT и обе кривые CPS при объединении трёх строк в один столбец. Измерения 10, 10 (повтор) и 90 импульсов за секунду должны дать 50 CPS. При отказе, отмене выбора пути или занятом имени остаётся исходный файл. При согласии проверяется повторное открытие копии без вопроса. В `sdk.aswf` проба переключает три шкалы и проверяет отдельные суммы и CPS, включая канал со значением UInt32.MaxValue.

## Запись спектрограммы

В отдельной копии Release с копией конфигурации запустите пробу с имитатором прибора. Используйте переменную `$bin` из первого примера и новый каталог для результатов. Физическое подключение не требуется.

```powershell
$probe = (Resolve-Path tests/waterfall/RecordingProbe.cs).Path
$trial = Join-Path (Split-Path $bin) ('record-' + [guid]::NewGuid().ToString('N'))
Push-Location $bin
try {
    & 'C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe' /nologo /target:exe /platform:x64 /r:BecquerelMonitor.exe /r:WeifenLuo.WinFormsUI.Docking.dll /out:RecordingProbe.exe $probe
    if ($LASTEXITCODE) { throw 'RecordingProbe compilation failed' }
    & ./RecordingProbe.exe $trial
    if ($LASTEXITCODE) { throw 'RecordingProbe failed' }
} finally { Pop-Location }
$files = (Get-ChildItem "$trial/*.aswf" | Where-Object { $_.Name -notin 'existing.aswf', 'io-error.aswf', 'v7-interrupted.aswf' }).FullName
python -B -X utf8 tests/waterfall/verify_recording.py @files
if ($LASTEXITCODE) { throw 'ASWF verification failed' }
python -B -X utf8 tests/waterfall/verify_recording.py --allow-incomplete "$trial/io-error.aswf" "$trial/v7-interrupted.aswf"
if ($LASTEXITCODE) { throw 'ASWF recovery failed' }
```

Новые измерения записываются в блочном профиле ASWF v7. Для проверки прежней записи отдельно создаётся образец v6. Конвертер создаёт один файл native с историей. Проба дважды продолжает его по тому же пути, проверяет отсутствие вспомогательных файлов, сверяет ASWT, TLV 4, исходные байты времени и датчиков, длительности и номера строк. Отдельно проверяется совместимость с архивами aswf6 из прежних сборок. Python проверяет отсутствие TLV 6 в native и наличие частного поля org.becqmoni.aswf6.clock_sensors.v1 только у перенесённых строк. Чтобы проверить отсутствие повторного диалога при продолжении, вместо 1000.aswf передайте V7WindowProbe файл own-ok.aswf или завершённую запись BecqMoni v6. Примеры own-seq и own-interval должны быть отклонены даже при правильных CRC. Проверяются 70 000 импульсов в одном канале, интервал 70 000 с и восстановление копии с сохранением неизвестных полей JSON. Проба проверяет звуковой детектор с хранением отдельных импульсов и без него, приращения для 1024, 2048, 4096 и 8192 каналов, чтение во время измерения, подключение к работающему прибору, сброс и отказ при запуске. Для каждого числа каналов проверяется повторное продолжение записи, отказ при занятом файле или другом серийном номере, сохранение прежних строк и остановка без данных. После остановки проверяются сохранение полной копии, защита от перезаписи и отказ при обрезанном завершающем блоке. Восстановление проверяется на копии с оборванной последней строкой. Проверяются совпадение исходных байтов, продолжение в восстановленном файле, защита занятого и существующего файлов, отмена и отказ при ошибке CRC в середине записи. Отдельно проверяются серийный номер из актуальной конфигурации прибора, отказ при порче средней строки завершённой записи для сохранения, копирования и продолжения, дробное живое время, насыщение, откат счётчика и смена калибровки между границами интервала, переполнение очереди и отказ диска. Файл `existing.aswf` содержит контрольные данные для проверки защиты от перезаписи. Для дополнительной сверки файлов v6 в команду проверки можно добавить `--wf-recorder <путь к wf_v6.py>`.
