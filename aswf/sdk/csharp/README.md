# ASWF 7 SDK для C#

Для .NET Framework 4.8 можно добавить ссылку на `packages/csharp/Aswf.dll` через Visual Studio. В NuGet-пакете `Aswf.7.0.0.nupkg` находятся сборки для .NET Framework 4.8 и .NET Standard 2.1, в том числе для проектов .NET 5 и новее. Используйте папку `packages/csharp` как локальный источник. Сторонних зависимостей времени выполнения нет.

~~~powershell
dotnet add .\MyApp\MyApp.csproj package Aswf --version 7.0.0 --source .\packages\csharp
~~~

Фрагменты ниже выполняются внутри метода с директивами `using System;` и `using Aswf;`. Пути указаны относительно корня комплекта.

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

## Один файл и обработка ошибок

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

При переносе без изменения схемы используйте `AswfWriter.CreateLike(path, reader)`. Сохраняются профиль, исходный JSON и начальный спектр. Пример `examples/csharp/Example.cs` принимает `write PATH`, `read PATH`, `slice PATH START STOP`, `row PATH I`, `copy INPUT OUTPUT`.

Сборка из корня комплекта в PowerShell 7.3+ требует .NET Framework 4.8 с csc.exe и .NET SDK 9. Команда `.\sdk\csharp\build.ps1` обновляет DLL и NuGet. Для проверки с отдельной программой выполните `.\verify-sdk.ps1 -Net9`.
