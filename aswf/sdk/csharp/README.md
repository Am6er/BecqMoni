# ASWF 7 и 8 SDK для C#

Для .NET Framework 4.8 можно добавить ссылку на `packages/csharp/Aswf.dll` через Visual Studio. В NuGet-пакете `Aswf.8.0.0.nupkg` находятся сборки для .NET Framework 4.8 и .NET Standard 2.1, в том числе для проектов .NET 5 и новее. Используйте папку `packages/csharp` как локальный источник. Сторонних зависимостей времени выполнения нет.

~~~powershell
dotnet add .\MyApp\MyApp.csproj package Aswf --version 8.0.0 --source .\packages\csharp
~~~

Фрагменты ниже выполняются внутри метода с директивами `using System;` и `using Aswf;`. Пути указаны относительно корня комплекта.

## Создание ASWF 8

`AswfWriter.CreateV8` создаёт экспорт, `CreateLiveV8` и `CreateAppendOnlyV8` — длительную запись с масками 15 и 31. `AswfReader.Open` и `OpenLive` определяют версию по заголовку. `CreateLike`, `Resume` и `Recover` сохраняют значение `Major`. Версия 7 остаётся доступной через прежние методы создания.

~~~csharp
using (var dst = AswfWriter.CreateLiveV8("dose.aswf", 2))
{
    var row = new Spectrum { Counts = new uint[] { 1, 2 }, DurationUs = 1000000, Session = 1 };
    row.Fields.Add(2, BitConverter.GetBytes(0.125f));
    row.Fields.Add(11, BitConverter.GetBytes(5f));
    row.Fields.Add(18, BitConverter.GetBytes(760f));
    dst.Write(row);
    dst.Complete();
}
using (var src = AswfReader.Open("dose.aswf"))
    Console.WriteLine(BitConverter.ToSingle(src.ReadRow(0).Fields[18], 0));
~~~

Передавайте значения полей в little endian. Пример рассчитан на машину с этим порядком байтов. В v7 не интерпретируйте номера 11–20 по правилам v8.

## Длительная запись и продолжение

~~~csharp
using (var dst = AswfWriter.CreateLive("run.aswf", 2))
{
    dst.Write(new uint[] { 5, 0 }, 1000000);
    using (var snapshot = AswfReader.OpenLive("run.aswf"))
        Console.WriteLine(snapshot.ReadRow(snapshot.RowCount - 1).Counts[0]);
    dst.Complete();
}

// Следующий запуск программы
using (var dst = AswfWriter.Resume("run.aswf"))
{
    dst.Write(new uint[] { 6, 0 }, 1000000);
    dst.Complete();
}
~~~

`CreateLive` принимает необязательные JSON и начальный спектр u32. Для начального спектра f64 используйте `CreateLiveWithDoubleBaseline`. Упрощённая перегрузка `Write` продолжает последнюю сессию с `NextSequence`. При последовательной записи можно повторно заполнять массив отсчётов после возврата из `Write`. Писатель сравнивает размеры RAW и G64 и формирует только выбранный вариант в своём буфере. Для явной смены сессии передайте `Spectrum` с `Session` и `Sequence`. У `segment` сессия одна.

`OpenLive` фиксирует число видимых строк. Старый снимок остаётся пригодным после продолжения записи. Проверяйте `RowCount` перед доступом к последней строке. `IsComplete` относится к моменту открытия. Чтобы получить новые строки, откройте следующий снимок и вызовите `ReadSlice` от прежнего номера. В интерфейсе запускайте чтение в фоне, отменяйте ожидание следующего снимка через `CancellationToken` и завершайте перечисление при отмене. У каждого читателя свой дескриптор.

`Resume` открывает штатно закрытую блочную запись, `Recover` проверяет также незавершённую. Оба удерживают блокировку писателя до `Dispose`. В файле с маской 7 `Resume` восстанавливает состояние из `STA7` и проверяет последний блок. Для проверки всех старых строк полностью перечислите `ReadAll()`. При маске 15 (minor=4) `Resume` и `Recover` начинают с последнего подтверждённого блока. При масках 3 и 7 `Recover` проверяет всю историю, а при маске 3 это делает и `Resume`. `IncompleteTailBytes` показывает длину неполного хвоста. После осмотра можно выйти без изменения файла через `Dispose`. Первая принятая строка или явный `Complete()` при восстановлении удалит этот хвост. При отказе синхронизации продолжать работу с тем же писателем нельзя. После сбоя используйте новый снимок и явное восстановление. Не отправляйте прежнюю строку повторно без сверки номера.

### Контрольные записи в конце потока

Для файлов с флеш-накопителя доступна маска 31. Обычный вызов `CreateLive` по-прежнему создаёт маску 15. Для нового файла с неизменяемым заголовком используйте `CreateAppendOnly`. По умолчанию он создаёт `segment/native` со случайным `record_id`. `CreateLike` для такого файла тоже создаёт новый идентификатор.

~~~csharp
using (var dst = AswfWriter.CreateAppendOnly("device.aswf", 1024))
{
    dst.Write(new uint[1024], 1000000);
    dst.Complete();
}
using (var dst = AswfWriter.Resume("device.aswf"))
{
    dst.Write(new uint[1024], 1000000);
    dst.Complete();
}
~~~

`Resume` определяет раскладку по заголовку. При маске 31 он проверяет всю историю под блокировкой и дописывает после прежней пары STA7 и CKP7. Закрытый пустой файл продолжить нельзя. Писатель вызывает `Flush(true)` после каждой строки, перед публикацией контрольной записи и после неё. Долговечность данных зависит также от носителя и файловой системы.

При маске 31 `Open` и `OpenLive` проходят файл от начала. `OpenLive` останавливается на первом несовпадении. `ConfirmedRowCount` показывает число подтверждённых строк, `RowCount` включает также все следующие проверенные строки. `TailOffset` и `IncompleteTailBytes` задают начало и длину непринятого остатка в байтах. При `HasAmbiguousTail` восстановление на месте запрещено. Примером служит неполная строка с непроверенными расширениями или частично записанными сжатыми данными. `Recover` сохраняет проверенные строки и публикации, а доказанный обрыв удаляет только при первой принятой строке или `Complete()`.

## Короткая запись

~~~csharp
using (var dst = AswfWriter.Create("new.aswf", 5))
{
    dst.Write(new uint[] { 1, 0, 3, 4, 0 }, 1000000);
    dst.Write(new uint[] { 2, 1, 0, 0, 5 }, 1000000);
    dst.Complete();
}
~~~

В этой перегрузке задаются отсчёты и длительность в микросекундах. Идентификатор сессии равен 1, последовательность нумеруется автоматически с нуля. Неизвестное время конца обозначается `long.MinValue`. `Complete()` записывает индекс и завершитель, синхронизирует файл и закрывает поток. Для нового файла используйте уникальные пары сессии и номера.

## Обработка ошибок при обычном экспорте

`AswfWriter.Create` сразу создаёт один файл по указанному пути с `FileMode.CreateNew`. Занятый путь вызывает исключение. Заголовок и каждая принятая строка передаются в ОС. Для синхронизации с носителем при завершении служит `Complete()`.

- Если данные строки неверны, перехватите исключение рядом с `Write`, исправьте строку и повторите запись с тем же номером. Отклонённая строка не меняет ни индекс, ни единицы датчиков.
- После ошибки записи строки, индекса или завершителя писатель пытается вернуть длину файла к концу последней целой строки. При успешном откате операцию можно повторить. При отказе отката дальнейшие `Write` и `Complete` блокируются.
- `Dispose()` без `Complete()` закрывает поток, сохраняя незавершённый файл по тому же пути. Ошибка закрытия передаётся вызывающему коду. Само наличие файла не подтверждает успешное завершение. `AswfReader` требует индекс и `END7`.

## Чтение по индексу

~~~csharp
using (var src = AswfReader.Open("samples/demo.aswf"))
{
    Console.WriteLine(src.RowCount);               // 16
    Console.WriteLine(src.ReadRow(4).Counts[300]); // 70004
    foreach (var s in src.ReadSlice(5, 9))
        Console.WriteLine("{0} N={1}", s.Index, s.Counts.Length);
    foreach (var s in src.ReadAll())
        Console.WriteLine("{0} {1}", s.Grid, String.Join(",", s.Calibration));
}
~~~

`ReadRow` и `ReadSlice` проверяют CRC выбранных строк и читают нужные смещения индекса. `ReadAll` проверяет весь индекс и каждую физическую строку при полном переборе. Завершайте обход в пределах блока `using`. `MetadataJson` содержит исходный JSON. Для переноса неизвестных полей без потерь используйте его или `CreateLike`. Числа в `Metadata` представлены как double, за пределами диапазона возможна бесконечность. `Channels` задаёт число каналов основной шкалы. В конкретной строке используйте `Counts.Length`. Начальный спектр доступен в `Baseline` для u32 или в `BaselineF64` для f64.

## Несколько шкал

~~~csharp
string metadata = "{\"kind\":\"export\",\"source\":\"native\",\"calibration\":[0,3]}";
using (var dst = AswfWriter.Create("two-grids.aswf", 3, metadata))
{
    dst.Write(new Spectrum { Session = 1, Sequence = 0, DurationUs = 1000000,
        Counts = new uint[] { 1, 2, 3 } });
    dst.Write(new Spectrum { Session = 1, Sequence = 1, DurationUs = 1000000,
        Grid = 255, Calibration = new double[] { 0.25, 4 }, Counts = new uint[65] });
    dst.Complete();
}
~~~

У `Spectrum` время окончания `EndTicks` задаётся в интервалах по 100 нс от Unix epoch UTC. `Fields` хранит словарь полных тегов и исходных байтов. Для `Grid=255` писатель строит обязательный TLV 9 из длины массива и коэффициентов. Для заранее объявленных шкал передайте `grids` в JSON. В `Create` есть дополнительная перегрузка с начальным спектром u32 и флагом расширенного профиля. Для f64 используйте `CreateWithDoubleBaseline`.

## Копирование и сборка

При переносе без изменения схемы используйте `AswfWriter.CreateLike(path, reader)`. Сохраняются исходный JSON и начальный спектр. Для блочного источника создаётся новый блочный файл с маской 15. Пример `examples/csharp/Example.cs` принимает `write PATH`, `read PATH`, `slice PATH START STOP`, `row PATH I`, `copy INPUT OUTPUT`, `live PATH`, `peek PATH`, `resume PATH` и `recover PATH`. Команда `demo PATH` воспроизводит `samples/live.aswf` со всеми кодами и проверяет срез через границу блока при работающем писателе.

Сборка из корня комплекта в PowerShell 7.3+ требует .NET Framework 4.8 с csc.exe и .NET SDK 9. Команда `.\sdk\csharp\build.ps1` обновляет DLL и NuGet. Для проверки с отдельной программой выполните `.\verify-sdk.ps1 -Net9`.
