# Проверка водопада ASWF и RadiaCode

Для Release-сборки в отдельном каталоге на диске D создайте пустой каталог данных рядом с ней. Из корня репозитория в PowerShell 7 можно выполнить следующий пример, заменив пути своими.

```powershell
$bin = 'D:/BqMoni_Claude/WF26-main/BecqMoni'
$cases = 'D:/BqMoni_Claude/WF26-main/fresh-cases'
$generator = (Resolve-Path tests/waterfall/fixtures.py).Path
$probe = (Resolve-Path tests/waterfall/WaterfallProbe.cs).Path
New-Item $cases -ItemType Directory -ErrorAction Stop
Push-Location $cases
try { python $generator 1000 100000 } finally { Pop-Location }
Push-Location $bin
try {
    & 'C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe' /nologo /target:exe /platform:x64 /r:BecquerelMonitor.exe /r:WeifenLuo.WinFormsUI.Docking.dll /out:WaterfallProbe.exe $probe
    if ($LASTEXITCODE -eq 0) { & ./WaterfallProbe.exe $cases 1000 100000 }
} finally { Pop-Location }
```

Для проверки миллиона строк добавьте 1000000 в обе команды. Дополнительный файл займёт около 15,3 ГиБ. Генератор не перезаписывает существующие примеры. Для холодного прохода нужен новый путь к файлу.

Проба проверяет сохранение и чтение настроек спектрограммы, включая шкалы графиков от нуля, через XML в памяти, восстановление графиков датчиков и сброс только параметров отображения. Для блока «Выделенный интервал» проверяет шесть полей, подсказки, отсутствие времени, число импульсов больше Int32 и очистку значений при смене выделения. Перед чтением файлов проба создаёт документ без показа окна и проверяет наличие подсказок в обеих локализациях на вкладках, полях, кнопках, карте, строке состояния, полосах прокрутки, панели инструментов и в контекстном меню. Проверяет связь ползунков усиления и гаммы с точным вводом, все шесть положений сглаживания, сброс восьми настроек отображения с сохранением диапазонов, четыре комбинации видимости полос, возврат места графику, прокрутку по обеим осям и позиции за пределами Int32 на модельном диапазоне без создания большого файла.

Примеры ASWF v1, v2, двух вариантов v3 и v5 проверяют время строк, замену нулевой длительности номинальным интервалом, пропуски меток, датчики и кэш. В RadiaCode проверяются текст Android, JSON iOS, укороченные строки, значения больше 65535, исключение начального спектра и отказ при ошибках формата.

Для ASWF v6 проба проверяет CRC, повторы, конфликты, нулевую длительность, неполный хвост, коллизии временного индекса, отмену, температурные пропуски и попадание одиночного всплеска в обзор. Результаты замеров относятся к подготовке данных. Они не включают отрисовку окна. Повторный запрос использует другой способ агрегации карты.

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
$files = (Get-ChildItem "$trial/*.aswf" | Where-Object { $_.Name -notin 'existing.aswf', 'io-error.aswf' }).FullName
python -B -X utf8 tests/waterfall/verify_recording.py @files
if ($LASTEXITCODE) { throw 'ASWF verification failed' }
python -B -X utf8 tests/waterfall/verify_recording.py --allow-incomplete "$trial/io-error.aswf"
if ($LASTEXITCODE) { throw 'ASWF recovery failed' }
```

Проба проверяет звуковой детектор с хранением отдельных импульсов и без него, приращения для 1024, 2048, 4096 и 8192 каналов, чтение во время измерения, подключение к работающему прибору, сброс и отказ при запуске. Для каждого числа каналов проверяется повторное продолжение записи, отказ при занятом файле или другом серийном номере, сохранение прежних строк и остановка без данных. После остановки проверяются сохранение полной копии, защита от перезаписи и отказ при обрезанном завершающем блоке. Восстановление проверяется на копии с оборванной последней строкой. Проверяются совпадение исходных байтов, продолжение в восстановленном файле, защита занятого и существующего файлов, отмена и отказ при ошибке CRC в середине записи. Отдельно проверяются дробное живое время, насыщение, откат счётчика, переполнение очереди и отказ диска. Файл `existing.aswf` содержит контрольные данные для проверки защиты от перезаписи. Для дополнительной сверки в обе команды проверки можно добавить `--wf-recorder <путь к wf_v6.py>`.
