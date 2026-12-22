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

Проба проверяет сохранение и чтение настроек спектрограммы, включая шкалы графиков от нуля, через XML в памяти, восстановление графиков датчиков и сброс только параметров отображения. Для блока «Выделенный интервал» проверяет шесть полей, подсказки, отсутствие времени, число импульсов больше Int32 и очистку значений при смене выделения. Перед чтением файлов проба создаёт документ без показа окна и проверяет наличие подсказок в обеих локализациях на вкладках, полях, кнопках, карте, строке состояния, полосах прокрутки, панели инструментов и в контекстном меню. Проверяет связь ползунков усиления и гаммы с точным вводом, все шесть положений сглаживания, отключение всплывающих подсказок на спектрограмме и сброс десяти настроек отображения с сохранением диапазонов, четыре комбинации видимости полос, возврат места графику, прокрутку по обеим осям и позиции за пределами Int32 на модельном диапазоне без создания большого файла.

Примеры ASWF v1, v2, двух вариантов v3 и v5 проверяют время строк, замену нулевой длительности номинальным интервалом, пропуски меток, датчики и кэш. В RadiaCode проверяются текст Android, JSON iOS, укороченные строки, значения больше 65535, исключение начального спектра и отказ при ошибках формата. Экспорт проверяется после дозаписи до очередного обновления вкладки, после усечения и для TXT с калибровкой нулевой степени. При масштабировании у правого края карты проверяется скрытие последнего канала.

Для ASWF v6 проба проверяет CRC, повторы, конфликты, нулевую длительность, неполный хвост, коллизии временного индекса, отмену, температурные пропуски и попадание одиночного всплеска в обзор. Результаты замеров относятся к подготовке данных. Они не включают отрисовку окна. Повторный запрос использует другой способ агрегации карты.

## Сжатие каналов

WaterfallProbe проверяет все ступени от 8192 до 1024, сохранение выбора в XML и сброс. На ASWF v6 проверяет распределение импульсов при переходе с 8192 на 5120, увеличение фрагмента и скрытие последнего канала. V7WindowProbe на обеих локализациях переключает 1024 и 512, сравнивает карту и изображение спектра, проверяет максимум и среднее по времени, графики CPS и все исходные каналы при создании спектра. Снимки вкладки «Отображение» сохраняются рядом с тестовыми файлами.

## Графики ASWF v8

Вкладка «Графики» содержит кнопку со списком выбранных графиков и счётчиком. С исходными настройками включены «Полоса» и «Все каналы». До четырёх графиков можно выбрать одновременно, включая графики K-40 и прогноз. При достижении лимита сначала снимите одну отметку. Поля без доступных данных показаны серым. Пропуски не замещаются нулями.

В дополнение к температуре и мощности дозы доступны энергокомпенсированная мощность дозы, время фикса UTC, высота, скорость, давление в мм рт. ст. и источник координат (0 — другой, 1 — GPS, 2 — сеть). Широта, долгота, погрешности и оценки точности исключены. Для дополнительных полей в меню появляются именованные датчики и коэффициенты шкалы. Время и показания датчиков исходной строки v6 разбираются отдельно, значения насыщения из обычного и расширенного полей попадают на одни графики.

Если экранная строка объединяет несколько измерений, для физических показаний используется среднее с весом по длительности измерения. Время, код источника, флаги, данные насыщения и параметры шкалы берутся из последней строки с соответствующим значением. Учитывается выбранная шкала. У файла v7 номера 11–20 остаются непрозрачными.

Проба V8GraphsProbe создаёт файлы v7 и v8 с одинаковыми номерами полей, открывает окно на русском и английском языках, проверяет меню, пятый выбор, восстановление настроек, разрыв давления, отрицательную высоту и время UTC. Проба открывает оба меню спектрограммы в цикле сообщений WinForms и проверяет закрытие щелчком по кнопке или вне списка. До исправления AMBER347 на версии 2026.12.22.01 при этом возникало исключение ObjectDisposedException. В каталоге пробы сохраняются снимки вкладки, меню и графиков. Запускайте в отдельной сборке с копией конфигурации.

~~~powershell
$probe = (Resolve-Path tests/waterfall/V8GraphsProbe.cs).Path
$trial = Join-Path (Split-Path $bin) ('graphs-' + [guid]::NewGuid().ToString('N'))
Push-Location $bin
try {
    & 'C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe' /nologo /target:exe /platform:x64 /r:BecquerelMonitor.exe /r:WeifenLuo.WinFormsUI.Docking.dll /out:V8GraphsProbe.exe $probe
    if ($LASTEXITCODE) { throw 'V8GraphsProbe compilation failed' }
    & ./V8GraphsProbe.exe $trial
    if ($LASTEXITCODE) { throw 'V8GraphsProbe failed' }
} finally { Pop-Location }
~~~

## Открытие и конвертация ASWF

В каталоге примеров из первого шага нужен также файл `1.aswf`. Для проверки обеих ветвей вопроса окно открывается за пределами рабочего стола. Ответ подставляется через AppUi.Probe, путь назначения через тот же обработчик, что и у диалога сохранения. Снимки остаются в каталоге пробы. Для запуска из корня проекта используйте PowerShell 7.

```powershell
$tests = (Resolve-Path tests/waterfall).Path
$samples = (Resolve-Path aswf/samples).Path
$work = Join-Path (Split-Path $bin) ('migration-' + [guid]::NewGuid().ToString('N'))
Push-Location $bin
try {
    foreach ($name in 'ConversionProbe', 'V7WindowProbe') {
        & 'C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe' /nologo /target:exe /platform:x64 /r:BecquerelMonitor.exe /r:WeifenLuo.WinFormsUI.Docking.dll /r:WeifenLuo.WinFormsUI.Docking.ThemeVS2015.dll "/out:$name.exe" "$tests/$name.cs"
        if ($LASTEXITCODE) { throw "$name compilation failed" }
    }
    & ./ConversionProbe.exe $cases "$work/conversion"
    if ($LASTEXITCODE) { throw 'Conversion failed' }
    & ./V7WindowProbe.exe "$cases/1000.aswf" "$work/ui" $samples $cases
    if ($LASTEXITCODE) { throw 'Window probe failed' }
} finally { Pop-Location }
```

Проверяются ASWF v1, v2, оба варианта v3, v4 с проверкой CRC, v5, v6 и примеры SDK v7. ConversionProbe проверяет отказ при неверной CRC начального спектра, конфликте приборов в журнале и шести ошибках метаданных. Положительные примеры проверяют флаги ASWT и обе кривые CPS при объединении трёх строк в один столбец. Измерения 10, 10 (повтор) и 90 импульсов за секунду должны дать 50 CPS. При отказе, отмене выбора пути или занятом имени остаётся исходный файл. При согласии проверяется повторное открытие копии без вопроса. В `sdk.aswf` проба переключает три шкалы и проверяет отдельные суммы и CPS, включая канал со значением UInt32.MaxValue.

### Создание спектра во время записи

V7WindowProbe проверяет начальное выделение всех строк, ручную смену границ и кнопку «Выделить всё» после увеличения участка карты и после дозаписи. Сумма и создаваемый спектр сверяются по всем исходным каналам. Отдельно проверяются одноканальная запись, карта со скрытым последним каналом и без него, независимый выбор видимости канала в разных вкладках, общие настройки палитры, усиления и времени, а также явный сброс отображения.

V7WindowProbe в обеих локализациях нажимает «Создать спектр» до очередного опроса растущего файла. При включённых FSA и пиках проверяются три режима фона, отдельные импульсы и живое время пробы и фона, запрет пересечения и отсутствие вопроса о незавершённой записи. Для предупреждения о качестве проверяются отказ и согласие с обновлением файла во время вопроса.

После 11 строк проба переписывает файл с добавлением 12-й строки. Пять контрольных точек совпадают. При неизменных данных создание разрешено, при замене строки пробы или фона и при усечении запрещено. WaterfallProbe отдельно проверяет ASWF v6 с прежними отсчётами и новым флагом потери данных.

### Обновление при дозаписи

14.12.2026, AMBER344. «При обновлении спектрограммы происходит очень неприятное искажение текущей картинки и графиков CPS. Можно ли сделать эту перерисовку более плавной и менее заметной?»

При автослежении после дозаписи карта и обе кривые CPS на короткое время строились по выборке до 256 строк. Теперь прежний кадр остаётся видимым до готовности полного обзора. Быстрый просмотр сохраняется при открытии и ручной навигации.

В приведённой выше команде V7WindowProbe открывает растущий ASWF v7 из 1000 строк, добавляет одну строку и вызывает штатную проверку источника. При открытии ожидаются выборочный и полный кадры, при дозаписи только один полный. Проба сверяет конец диапазона и обе величины CPS в последней группе строк с известными импульсами и живым временем.

В отдельном опыте в окне Release с 8192 каналами и 9000 исходных строк выполнены три дозаписи по две строки. Исходная версия трижды показывала выборку перед полным кадром, исправленная ни разу. SHA-256 всех четырёх пар итоговых PNG совпали. При масштабировании сохранился быстрый просмотр, при выключенном слежении дозапись оставила кадр на месте. Проверка проведена на синтетической записи без прибора.

### Группировка предупреждений

14.12.2026, AMBER344. «Объедини однотипные предупреждения, чтобы они не перекрывали спектрограмму и графики CPS.»

Соседние строки обзора с одинаковым кодом события образуют одну метку слева от карты и одну запись во вкладке «События». Чистая строка или другой код разделяет серии. Выбор записи выделяет весь диапазон исходных строк, для разрыва сохраняется предшествующий интервал. Отдельные события показаны засечками, ошибки CRC выделены лососевым цветом. Границы для сглаживания и графиков CPS сохранены.

V7WindowProbe проверяет группировку, выбор строк 1–1001, соседство разных событий, разрывы и смену цвета метки за пределами графиков. В отдельной проверке Release на 9002 строках без времени все 558 строк обзора дали одну запись «1–9002   Время неизвестно». При замене типа предупреждений на ошибку CRC и при чередовании этих кодов пиксели карты и графиков совпали с первым вариантом. Проверены русская и английская вкладки «События».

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

## Перезапуск после обновления

В отдельной портативной Release-сборке с копией конфигурации и без пользовательских документов проба открывает спектр и спектрограмму. Она передаёт результат установки локально, отвечает на штатные диалоги WinForms и проверяет состояние после возврата из `Application.Run`. Сервер ClickOnce и запуск новой версии в пробе не используются.

```powershell
$probe = (Resolve-Path tests/waterfall/UpdateRestartProbe.cs).Path
Push-Location $bin
try {
    Copy-Item BecquerelMonitor.exe.config UpdateRestartProbe.exe.config
    & 'C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe' /nologo /target:exe /platform:x64 /r:BecquerelMonitor.exe /r:WeifenLuo.WinFormsUI.Docking.dll /out:UpdateRestartProbe.exe $probe
    if ($LASTEXITCODE -eq 0) { & ./UpdateRestartProbe.exe }
} finally { Pop-Location }
```

При отсутствии обновления и при откладывании перезапуска окно должно остаться открытым. Отмена в вопросе о сохранении должна сохранить обе вкладки и признак изменения спектра. После повторного подтверждения выхода и отказа от сохранения тестового спектра должны закрыться все окна и остаться запрос на перезапуск. Успех даёт код 0 и строку `PASS`. Тайм-аут ожидания диалога даёт код 2.

## Спектрограмма на плате AtomSpectra

Проба поднимает имитатор платы на 127.0.0.1. Настоящая плата и сеть не нужны. Запускайте её в отдельной копии Release.

```powershell
$probe = (Resolve-Path tests/waterfall).Path
$trial = Join-Path (Split-Path $bin) ('board-' + [guid]::NewGuid().ToString('N'))
Push-Location $bin
try {
    & 'C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe' /nologo /target:exe /platform:x64 /r:BecquerelMonitor.exe /out:BoardProbe.exe "$probe/BoardProbe*.cs"
    if ($LASTEXITCODE) { throw 'BoardProbe compilation failed' }
    & ./BoardProbe.exe $trial
    if ($LASTEXITCODE) { throw 'BoardProbe failed' }
} finally { Pop-Location }
```

- `BoardProbe.Mac.cs`: разбор MAC, запоминание MAC в конфигурации устройства, поиск платы при смене адреса, отказ для чужой платы и неизменность адреса прокси.
- `BoardProbe.Client.cs`: загрузка сегмента, обрыв, неверный размер, ответы 404, 500 и 503, отмена.
- `BoardProbe.Join.cs`: склейка сегментов в ASWF v8, сохранение v7 для непрозрачных полей 11–20, отказ до записи при несовместимых полях, дозапись без повторов, отказ для чужого, повреждённого и исчезнувшего файла.
- `BoardProbe.Sync.cs`: повторное получение только новых строк, занятая плата, удалённый платой и повреждённый сегменты.
- `BoardProbe.Commands.cs`: запуск, остановка и интервал. Выполнение проверяется по состоянию платы, ответа `ok` недостаточно. При идущей записи, в режиме наблюдения и чужой плате команда не отправляется.
- `BoardProbe.Window.cs`: окно в двух локализациях, автообновление, смена калибровки, закрытие во время загрузки. Снимки окна остаются в каталоге пробы.
- `BoardProbe.Reviewed.cs`: стёртая память платы с теми же именами сегментов, старая и чужая копия файла на ПК, та же строка с другими отсчётами, обрыв одного и нескольких сегментов, недочитанный сегмент, команда неопознанной плате, адрес платы в открытой форме настроек.
- `BoardProbe.Reviewed2.cs`: сетевое имя и прокси при смене платы, файл другого спектрометра или другой платы, предел времени, заданный с ПК, закрытие вкладки другого окна.
- `BoardProbe.Reviewed3.cs`: сегмент с другой единицей датчика, повреждённый открытый сегмент, точность калибровки после повторного открытия.
- `BoardProbe.Reviewed4.cs`: подмена файла, проверка шкалы после отказа от калибровки и при её отсутствии у прибора, сверка времени и полей TLV, очистка flash, повторный опрос после сетевого сбоя и смена REST-порта.

Выбор «Последняя запись» или «Всё» действует при создании файла и хранится в нём. При дозаписи границу задаёт файл.

<a id="device31"></a>
## Файлы с платы и маска 31

Соберите `RecordingProbe.exe` и `V7WindowProbe.exe` по инструкциям выше. Используйте изолированный каталог Release с копией конфигурации. Первая проба работает с копией образца, вторая открывает исходник в окне вне рабочего стола и проверяет доступность продолжения без диалога конвертации. Для внешнего контроля используйте C-писатель из [PR №44](https://github.com/Am6er/BecqMoni/pull/44) и GCC. Пример из корня проекта после получения коммита PR в локальный Git.

~~~powershell
$trial = Join-Path 'D:/BqMoni_Claude' ('device31-' + [guid]::NewGuid().ToString('N'))
New-Item $trial -ItemType Directory -ErrorAction Stop
git archive -o "$trial/src.zip" f2f0e2eb aswf/sdk/c aswf/tests/c_writer_fixture.c
Expand-Archive "$trial/src.zip" $trial
Push-Location $trial
try {
    gcc -std=c99 -Iaswf/sdk/c aswf/tests/c_writer_fixture.c aswf/sdk/c/aswf7_writer.c -o fixture.exe
    ./fixture.exe
} finally { Pop-Location }
Push-Location $bin
try {
    ./V7WindowProbe.exe "$trial/mask31.aswf" "$trial/ui" --device31
    ./RecordingProbe.exe "$trial/record" "$trial/mask31.aswf"
} finally { Pop-Location }
~~~

`RecordingProbe` без второго аргумента сам создаёт файл с маской 31. Материалы этой проверки лежат в подкаталоге `append-only`. Проба сверяет все исходные байты, калибровку новой строки, число импульсов и живое время, копию, экспорт при обрыве закрытия и отказ при ошибке CRC.

## Поиск и сравнение спектрограмм

Для `AnalysisProbe.cs` используйте ту же отдельную Release-сборку с копией поставочного конфига и те же переменные `$bin` и `$cases`, что и в начале документа. В примере файлы создаются в новых каталогах. Для повторного прогона выберите другое имя каталога.

~~~powershell
$probe = (Resolve-Path tests/waterfall/AnalysisProbe.cs).Path
$out = Join-Path $cases ('analysis-' + [Guid]::NewGuid().ToString('N'))
Push-Location $bin
try {
    & 'C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe' /nologo /target:exe /platform:x64 /r:BecquerelMonitor.exe /r:WeifenLuo.WinFormsUI.Docking.dll /out:AnalysisProbe.exe $probe
    if ($LASTEXITCODE) { throw 'AnalysisProbe compilation failed' }
    & ./AnalysisProbe.exe --live "$out/live" ru-RU
    if ($LASTEXITCODE) { throw 'Live prefix check failed' }
    & ./AnalysisProbe.exe --restore-long "$out/restore" ru-RU
    if ($LASTEXITCODE) { throw 'Long selection restore failed' }
    & ./AnalysisProbe.exe --pulse "$out/pulse" en-US
    if ($LASTEXITCODE) { throw 'Pulse check failed' }
    & ./AnalysisProbe.exe --steady "$out/steady" ru-RU
    if ($LASTEXITCODE) { throw 'Steady check failed' }
    & ./AnalysisProbe.exe "$cases/v5good.aswf" "$out/nominal" ru-RU
    if ($LASTEXITCODE) { throw 'Nominal exposure check failed' }
} finally { Pop-Location }
~~~

Проверяется настоящий документ WinForms с отдельной правой панелью. Проба запускает цикл обработки сообщений, читает строки, нажимает кнопки и сохраняет локальные снимки окон. Для ASWF v7 генерируются две записи по 96 строк с переменной экспозицией и разрывом. На плоском спектре не должно быть опоры K-40 и кандидатов. В положительном контроле добавлено 1000 имп/с в канал 588 на строках 25–40. Проверяются точные границы и полоса, экспозиции 24 и 48 с, вычитание, запрет пересекающегося фона, профиль изменчивости, передача исходных спектров, возврат к выделению и отмена. В обоих тестах проверены направление поправки и сохранение суммы с учётом краёв при сдвиге на ±5 каналов. В `v5good.aswf` одна из двух строк имеет только номинальную длительность.

Для архивной записи вместо режима укажите путь к ASWF, каталог снимков и культуру. Можно добавить четвёртым аргументом номер строки от единицы, которая должна попасть в событие. Пятый аргумент `aligned` проверяет выравнивание фона, `mixed` проверяет отказ от коррекции. При этом дополнительно снимаются окна сравнения пиков и стабильности. Снимки реальных данных держите вне Git.

Режим `--restore-long` проверяет восстановление исходного выделения всех 513 строк и ручного выделения строк 301–401 после временной смены интервала. В обоих случаях сравниваются границы и поканальные суммы.

Режим `--live` дописывает 7 строк через штатный ASWF writer после начала чтения 98 строк. Для блоков по 5 с проверяются неизменность границы текущего поиска, 3 отложенные строки и 21 полный блок при повторном открытии. На синтетической добавке `--pulse` дополнительно проверены численное значение карты, строка курсора, SVG, CSV и отмена экспорта.

## Численные контроли AMBER346

[Прогноз и разбиение](forecast-validation.md) · [Реальные записи](archive-validation.md) · [Периоды и компоненты](research-validation.md) · [Журнал реализации](../../docs/spectrogram-analysis/implementation-log.md#implementation).

Следующий пример запускается из корня проекта в PowerShell 7. Пробы используют исходные файлы алгоритмов с минимальными заменами чтения. Для проверки интеграции с интерфейсом нужна также AnalysisProbe.

```powershell
$root = $PWD.Path
$lane = 'D:/BqMoni_Claude'
$d=Join-Path $lane ("controls-"+[guid]::NewGuid().ToString("N"))
$w=Join-Path $root 'BecquerelMonitor/Waterfall'
$t=Join-Path $root 'tests/waterfall'
$csc='C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe'
New-Item -ItemType Directory -Path $d -ErrorAction Stop | Out-Null
& $csc /nologo "/out:$d/CalibrationProbe.exe" "$t/CalibrationProbe.cs" "$w/WaterfallCalibrationStudy.cs" "$w/WaterfallScaleModels.cs" "$w/WaterfallScaleTime.cs"
if ($LASTEXITCODE) { throw 'Calibration compilation' }
& "$d/CalibrationProbe.exe"
if ($LASTEXITCODE) { throw 'Calibration' }
& $csc /nologo /main:ResearchProbe "/out:$d/ResearchProbe.exe" "$t/ResearchProbe.cs" "$w/WaterfallResearch.cs"
if ($LASTEXITCODE) { throw 'Research compilation' }
& "$d/ResearchProbe.exe"
if ($LASTEXITCODE) { throw 'Research' }
& $csc /nologo /main:ExternalProbe "/out:$d/ExternalProbe.exe" "$t/ExternalProbe.cs" "$t/ResearchProbe.cs" "$w/WaterfallResearch.cs" "$w/WaterfallExternal.cs"
if ($LASTEXITCODE) { throw 'External compilation' }
& "$d/ExternalProbe.exe" $d
if ($LASTEXITCODE) { throw 'External' }
```

## Глобальные критерии поиска

См. [научную проверку и условия применения порогов](search-criteria-validation.md). Для проверки настроек на частной сборке используйте отдельный каталог для каждого запуска. Проба перенаправляет файл записи в этот каталог, проверяет XML и делает снимки двух вкладок.

```powershell
$probe = (Resolve-Path tests/waterfall/SearchPreferencesProbe.cs).Path
Push-Location $bin
try {
    & 'C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe' /nologo /target:exe /platform:x64 /r:BecquerelMonitor.exe /r:WeifenLuo.WinFormsUI.Docking.dll /out:SearchPreferencesProbe.exe $probe
    if ($LASTEXITCODE) { throw 'Compilation failed' }
    foreach ($lang in 'ru-RU','en-US') {
        $dir = Join-Path $cases ([guid]::NewGuid().ToString('N') + '-' + $lang)
        & ./SearchPreferencesProbe.exe $dir $lang
        if ($LASTEXITCODE) { throw "Preferences failed $lang" }
    }
} finally { Pop-Location }
```

<a id="scale-audit"></a>
### Повторная проверка диагностики шкалы

[Методика и результаты](../../docs/spectrogram-analysis/scale-audit-repeat.md). Для прогона нужны Python с NumPy, .NET Framework 4.8, три исходные записи из аудита и отдельная тестовая сборка. Перед запуском задайте `$app` как полный путь к собранному EXE, `$aug16`, `$aug22`, `$dec10` как пути к файлам. Новые каталоги создаются вне проекта. Извлечение использует индексы с нуля включительно. В описании эпизодов и Python-драйвере нумерация с единицы.

```powershell
$t = Join-Path $PWD 'tests/waterfall'
$d = Join-Path 'D:/BqMoni_Claude' ('scale-audit-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $d -ErrorAction Stop | Out-Null
$csc = 'C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe'
foreach ($name in 'ScaleAuditExtract','ScaleAuditRunner') {
    & $csc /nologo /platform:x64 "/out:$d/$name.exe" "$t/$name.cs"
    if ($LASTEXITCODE) { throw $name }
}
& "$d/ScaleAuditExtract.exe" $app $aug22 "$d/left.bin" 0 21 55 63
if ($LASTEXITCODE) { throw 'Read background' }
python -B -c "import numpy as np,sys; x=np.fromfile(sys.argv[1],dtype='<i8').reshape(2,8192); x.sum(axis=0).astype('<i8').tofile(sys.argv[2])" "$d/left.bin" "$d/rate.bin"
if ($LASTEXITCODE) { throw 'Combine background' }
$common = @('--assembly',$app,'--runner',"$d/ScaleAuditRunner.exe",'--extract',"$d/ScaleAuditExtract.exe")
python -B "$t/ScaleAuditDriver.py" --stage all --output "$d/pairs" --results "$d/results" @common --rate-pair "$d/rate.bin" --rate-seconds 18600 --rate-side sample --aug16 $aug16 --aug25 $aug22 --dec10 $dec10
if ($LASTEXITCODE) { throw 'Audit' }
python -B "$t/ScaleAuditCheck.py" "$d/results"
if ($LASTEXITCODE) { throw 'Scale acceptance' }
```

При наличии декабрьского файла из раздела 8 аудита проверьте SHA-256, извлеките `0 16177 0 16177` в отдельный файл пар и передайте его с `--rate-side sample --rate-seconds 81020`. Коэффициенты файла находятся в последней строке сопутствующего текста. Для собственной калибровки укажите их через `--coefficients`. Для дополнительных 100 шестёрок используйте `--short-recording` и `--short-sha256`. Для запуска только шестёрок предусмотрен `--short-only`. Для сравнения версий используйте `--stage evaluate` и те же `--output`, но новый каталог `--results` и путь к другой сборке. Не применяйте приёмочный тест новой версии к старой сборке.

Проверка контролирует полноту сценариев, инвариантность решений при маскировании, число предупреждений, совмещения и отказы. Допуск для стабильных серий 5% по каждому из двух флагов, для одиночного сдвига максимум 3 ложные смеси из 60. При 1200 и 6660 с минимум 80% стабильных и одиночных пар должны совмещаться с ошибкой коэффициента до 0,01. Для сильной смеси при 6660 с минимум 54 из 60 и ни одного совмещения, для непрерывного дрейфа минимум 54 предупреждения и максимум 3 смеси. Это диагностические критерии тестового набора. Связь со всем поиском событий проверяется отдельно через AnalysisProbe.

Для точного модельного повтора исходного декабрьского опыта после компиляции задайте `$dec` как путь к записи 19–20 декабря. Обе исходные записи декабря должны быть разными. Для `$dec10` используется запись с событием в строке 155.

```powershell
$sha = 'd36ed566fb973cd3ab7c5d26fc8f26f162e22426e23f39e27dbb76a20bb295bf'
if ((Get-FileHash -LiteralPath $dec).Hash -ne $sha) { throw 'Unexpected recording' }
& "$d/ScaleAuditExtract.exe" $app $dec "$d/dec-total.bin" 0 16177 0 16177
if ($LASTEXITCODE) { throw 'Read December' }
$coef = Get-Content "$d/dec-total.bin.txt" -Tail 1
& "$d/ScaleAuditExtract.exe" grid $app $dec "$d/grid.txt"
if ($LASTEXITCODE) { throw 'Select six-row blocks' }
python -B "$t/ScaleAuditDriver.py" --stage all --output "$d/dec-pairs" --results "$d/dec-results" @common --rate-pair "$d/dec-total.bin" --rate-seconds 81020 --rate-side sample --aug16 $aug16 --aug25 $aug22 --dec10 $dec10 --short-recording $dec --short-sha256 $sha --short-starts "$d/grid.txt" "--coefficients=$coef"
if ($LASTEXITCODE) { throw 'December audit' }
python -B "$t/ScaleAuditCheck.py" "$d/dec-results"
if ($LASTEXITCODE) { throw 'December acceptance' }
& "$d/ScaleAuditExtract.exe" $app $dec "$d/day.bin" 5741 10055 0 2872
if ($LASTEXITCODE) { throw 'Read long windows' }
& "$d/ScaleAuditRunner.exe" $app "$d/day.bin" "$d/day-raw.csv" 21575 14398 $coef --raw --lines
if ($LASTEXITCODE) { throw 'Compare long windows' }
& "$d/ScaleAuditRunner.exe" $app "$d/day.bin" "$d/day-aligned.csv" 21575 14398 $coef --lines
if ($LASTEXITCODE) { throw 'Compare aligned windows' }
```

Команда `grid` создаёт сетку со второй строки и с шагом шесть, выбирает 100 равномерно распределённых индексов с включением концов. Команда `blocks` возобновляет отбор после каждого разрыва и берёт начало каждой сотой доли массива пригодных шестёрок. При отсутствии `--short-starts` действует второй способ. Для сравнения натурных эпизодов в интерфейсе запустите AnalysisProbe с номерами 6318, 9389, 10133, 11087 без пятого аргумента. Сводки `summary.csv` не содержат исходных спектров. Файлы пар и протоколы со сведениями об источниках оставляйте в измерительном каталоге.

## Event audit

[Приёмка AMBER346/2](../../docs/spectrogram-analysis/event-audit-repeat.md) использует отдельную Release-сборку с копией поставочного справочника и конфигурации. До запуска задайте абсолютные пути в `$bin`, `$out` (новый каталог в полосе задачи), `$aug` (22 августа), `$aug16` (16 августа), `$dec11` (11 декабря), `$snapshot` (декабрьский снимок на 262650 строк) и `$dec` (19–20 декабря). Запускайте из корня проекта через PowerShell 7. Проверка X/Y меняет снимок справочника только в памяти формы.

```powershell
$probe = (Resolve-Path tests/waterfall/AnalysisProbe.cs).Path
$audit = (Resolve-Path tests/waterfall/EventAuditProbe.cs).Path
$csc = 'C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe'
New-Item $out -ItemType Directory -ErrorAction Stop | Out-Null
& $csc /nologo /target:exe "/out:$out/Trend.exe" BecquerelMonitor/Waterfall/WaterfallEventTrend.cs tests/waterfall/EventTrendProbe.cs
if ($LASTEXITCODE) { throw 'Trend compile' }
& "$out/Trend.exe"
if ($LASTEXITCODE) { throw 'Trend control' }
Push-Location $bin
try {
    & $csc /nologo /target:exe /platform:x64 /define:EVENT_AUDIT /r:BecquerelMonitor.exe /r:WeifenLuo.WinFormsUI.Docking.dll /out:Events.exe $probe $audit
    if ($LASTEXITCODE) { throw 'Probe compile' }
    foreach ($case in @(
        @($aug, '23', 'audit'), @($aug, '525'), @($aug16, '621', 'audit'),
        @($dec11, '155'), @($dec11, 'manual155'), @($snapshot, 'snapshot'),
        @($dec, '6318'), @($dec, '9389', 'audit'), @($dec, '10133'), @($dec, '11087', 'audit')
    )) {
        $mode = $case[1]
        $options = $case[1..($case.Length - 1)]
        & ./Events.exe $case[0] "$out/$mode" ru-RU @options
        if ($LASTEXITCODE) { throw "Event $mode" }
    }
    & ./Events.exe $aug "$out/english" en-US 23 aligned library
    if ($LASTEXITCODE) { throw 'English UI' }
} finally { Pop-Location }
```

Запуск без `EVENT_AUDIT` по-прежнему требует только `AnalysisProbe.cs`. Сохраняйте выгрузки и снимки интерфейса вне git. К параметрам `--pulse`, `--steady`, `--live` применяются обычные проверки из этого документа.

## Проверка шкал спектра и карты

Соберите `PlotScaleProbe.cs` вместе с `AnalysisProbe.cs` в отдельном каталоге приложения с копией конфигурации. Переменные `$bin`, `$out`, `$aug`, `$snapshot` и `$csc` соответствуют разделу Event audit. Команды запускаются из корня проекта.

```powershell
$analysis = (Resolve-Path tests/waterfall/AnalysisProbe.cs).Path
$plots = (Resolve-Path tests/waterfall/PlotScaleProbe.cs).Path
Push-Location $bin
try {
    & $csc /nologo /target:exe /platform:x64 /define:PLOT_SCALE /r:BecquerelMonitor.exe /r:WeifenLuo.WinFormsUI.Docking.dll /out:Scale.exe $analysis $plots
    if ($LASTEXITCODE) { throw 'Plot probe compile' }
    & ./Scale.exe $aug "$out/aug-plots" ru-RU scales
    if ($LASTEXITCODE) { throw 'Archive plots' }
    & ./Scale.exe $snapshot "$out/dec-plots" en-US scales forecast
    if ($LASTEXITCODE) { throw 'Forecast plots' }
} finally { Pop-Location }
```

Проба сравнивает пиксели внутри графика при LOG → POW → LIN → LOG. Заголовки и кнопки в сравнение не входят. Для нулевой разности ожидается неизменное изображение. Для карты положительных отклонений требуется 300 предшествующих ячеек без разрыва. Её проверяют также на участке декабрьской записи и на искусственном ряду. В окне K-40 и Tl-208 отдельно сверяются обе панели и синхронизация выбора с основной панелью.

## Отзывчивость окна исследований

Для проверки нужен длинный архив с несколькими независимыми компонентами. На короткой или постоянной записи расчёт может закончиться до срабатывания таймера. Переменные соответствуют проверке шкал выше. Используйте отдельную сборку с копией конфигурации.

```powershell
$analysis = (Resolve-Path tests/waterfall/AnalysisProbe.cs).Path
Push-Location $bin
try {
    & $csc /nologo /target:exe /platform:x64 /r:BecquerelMonitor.exe /r:WeifenLuo.WinFormsUI.Docking.dll /out:ResearchUI.exe $analysis
    if ($LASTEXITCODE) { throw 'Research UI compile' }
    foreach ($lang in 'ru-RU','en-US') {
        & ./ResearchUI.exe $snapshot "$out/research-$lang" $lang research
        if ($LASTEXITCODE) { throw "Research UI $lang" }
    }
} finally { Pop-Location }
```

Проба запускает поиск, открывает окно кнопкой на вкладке анализа и переключает графики во время вычислений. Она проверяет отмену кнопкой и закрытие крестиком, отсутствие неполного результата, сохранение выбора, доступность 16 моделей, повторное открытие из памяти и иконку. Время отмены отсчитывается от нажатия до возврата из окна. Снимки сохраняются только в каталоге пробы.
