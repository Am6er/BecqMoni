# ASWF 7 SDK · 7.0.0

В [packages](packages/) лежат готовые библиотеки для чтения и записи спектрограмм. Выберите пакет своей платформы. Для работы не требуется устанавливать BecqMoni, клонировать репозиторий или собирать SDK. Пакеты распространяются локально.

| Платформа | Что подключить | Документация | Готовый пример |
|---|---|---|---|
| Java 8+ | [aswf-7.0.0.jar](packages/java/aswf-7.0.0.jar) | [Java API](sdk/java/README.md) | [Example.java](examples/java/Example.java) |
| Android API 26+ | [aswf-7.0.0.aar](packages/android/aswf-7.0.0.aar) | [Android](examples/android/README.md) | [AndroidExample.java](examples/android/AndroidExample.java) |
| Python 3.9+ | [aswf-7.0.0-py3-none-any.whl](packages/python/aswf-7.0.0-py3-none-any.whl) | [Python API](sdk/python/README.md) | [example.py](examples/python/example.py) |
| C# · .NET Framework 4.8 | [Aswf.dll](packages/csharp/Aswf.dll) | [C# API](sdk/csharp/README.md) | [Example.cs](examples/csharp/Example.cs) |
| C# · NuGet для net48 и .NET Standard 2.1 | [Aswf.7.0.0.nupkg](packages/csharp/Aswf.7.0.0.nupkg) | [C# API](sdk/csharp/README.md) | [Example.cs](examples/csharp/Example.cs) |

## Запуск за несколько минут

Команды выполняются из папки `aswf`. Для записи всегда выбирайте свободный путь. После успешной записи получается закрытый файл с индексом. Приведённые примеры работают с [готовой записью](samples/demo.aswf) и создают собственные спектры.

### Python

~~~powershell
python -m pip install --no-index --no-deps .\packages\python\aswf-7.0.0-py3-none-any.whl
~~~

~~~python
from aswf import AswfReader, AswfWriter

with AswfWriter("python.aswf", channels=5, calibration=[0, 3]) as out:
    out.write([1, 0, 3, 4, 0], duration_us=1_000_000, temperature=21.5)

with AswfReader("samples/demo.aswf") as src:
    print(src[4].counts[300])                    # 70004
    print([sum(s.counts) for s in src[5:9]])    # [1536, 49, 7680, 0]
    print(sum(sum(s.counts) for s in src))      # 390000317688
~~~

### Java и Android

Для Java добавьте JAR в classpath или в каталог `libs` модуля Gradle. Для Android скопируйте только AAR в `app/libs`. Подключите одну зависимость в `build.gradle.kts` нужного модуля.

~~~kotlin
dependencies {
    implementation(files("libs/aswf-7.0.0.jar"))  // Java
    // implementation(files("libs/aswf-7.0.0.aar"))  // Android, вместо строки выше
}
~~~

В Java импортируйте `aswf.AswfReader`, `aswf.AswfWriter`, `aswf.Spectrum`, `java.util.Collections`. Фрагмент выполняется внутри метода с обработкой исключений. На Android используйте пути в каталоге приложения и выполняйте ввод-вывод в рабочем потоке.

~~~java
Spectrum row = Spectrum.of(new long[]{1, 0, 3, 4, 0}, 1000000, 0);
AswfWriter.write("java.aswf", 5, Collections.singletonList(row));
try (AswfReader src = AswfReader.open("samples/demo.aswf")) {
    System.out.println(src.readRow(4).counts[300]);
    src.readSlice(5, 9, s -> System.out.println(s.index));
    src.readAll(s -> System.out.println(s.counts.length));
}
~~~

### C#

Для .NET Framework 4.8 добавьте ссылку на DLL через Visual Studio. Для проекта с NuGet укажите локальный источник. Команда выполняется из каталога комплекта, путь к проекту замените своим.

~~~powershell
dotnet add .\MyApp\MyApp.csproj package Aswf --version 7.0.0 --source .\packages\csharp
~~~

Добавьте `using Aswf;` и `using System;`. При записи вызовите `Complete()` после последней успешной строки.

~~~csharp
using (var dst = AswfWriter.Create("csharp.aswf", 5))
{
    dst.Write(new uint[] { 1, 0, 3, 4, 0 }, 1000000);
    dst.Complete();
}
using (var src = AswfReader.Open("samples/demo.aswf"))
{
    Console.WriteLine(src.ReadRow(4).Counts[300]);
    foreach (var s in src.ReadSlice(5, 9)) Console.WriteLine(s.Counts.Length);
    foreach (var s in src.ReadAll()) Console.WriteLine(s.Grid);
}
~~~

## Что проверять на образцах

| Образец | Содержимое | Контрольный результат |
|---|---|---|
| [demo.aswf](samples/demo.aswf) | 16 строк, все пять кодов, температура, давление, влажность | Полное чтение даёт 390000317688 импульсов, срез [5, 9) даёт 9265 |
| [sample.aswf](samples/sample.aswf) | Базовый профиль, одна строка из пяти каналов | [1, 0, 3, 4, 0] |
| [mixed.aswf](samples/mixed.aswf) | 10 строк, от 1 до 65536 каналов, начальный спектр f64 | 55 импульсов |
| [sdk.aswf](samples/sdk.aswf) | Три строки из примеров SDK, шкалы 0, 1, 255 | 4294967347 импульсов, во второй строке есть значение 4294967295 |

Индексация начинается с нуля, правая граница диапазона исключается. Чтение строки и среза проверяет CRC выбранных строк и не требует распаковки предыдущих. Срез [5, 9) в demo.aswf пересекает три шкалы. В строках 5 и 7 одинаковые 1024 канала, но энергия канала 300 равна 871 и 900 кэВ соответственно. Строка 6 хранит 1001 канал и собственную калибровку.

Полный проход проверяет также CRC индекса. Для ленивых API важно завершить перебор. Один экземпляр читателя предназначен для одного потока. Для больших записей обходите строки по очереди. Начальный спектр хранится отдельно. Приведённые суммы нужны для сверки физического содержимого тестовых файлов. При обработке измерений отдельно учитывайте сессии, повторы и нулевые длительности. Складывайте каналы только в пределах совместимой шкалы.

## Копирование и ограничения

Команда `copy INPUT OUTPUT` в примерах читает и заново кодирует небольшой файл с сохранением полей. Например, `python examples/python/example.py copy samples/mixed.aswf copy.aswf`. Для новой записи используйте уникальные пары сессии и номера. Писатели отклоняют повторы. Полное чтение запоминает идентификаторы для проверки конфликтов, поэтому затраты памяти зависят от числа строк. Спектры при потоковом чтении выдаются по одному. В приложении обрабатывайте ошибку до публикации результатов полного прохода.

## Проверка и исходный код

[Протокол совместимости 5 × 5](TESTING.md) · [Контрольные суммы пакетов](packages/SHA256SUMS.txt)

[verify-sdk.ps1](verify-sdk.ps1) в PowerShell 7.3+ на Windows создаёт изолированное окружение, устанавливает wheel без сети и собирает программы-потребители с готовыми библиотеками. Нужны Python 3.9+, JDK 17+ и .NET Framework 4.8. Параметр `-Net9` добавляет проверку NuGet на .NET SDK 9, `-AndroidSerial` проверяет AAR на выбранном устройстве через ADB.

~~~powershell
.\verify-sdk.ps1
.\verify-sdk.ps1 -Net9 -AndroidSerial emulator-5554
~~~

Тесты записывают файлы каждым SDK и открывают их остальными. Проверяются точные значения каналов, поля и временные метки записанных файлов, чтение границ, индексация на 8194 строках, отказы при повреждениях и запрет перезаписи. [Скрипт перекрёстной проверки](tests/interop.py) также создаёт некорректные строки с пересчитанной CRC для проверки декодеров. Сборочные каталоги по умолчанию находятся в `D:\BqMoni_Claude`, их можно изменить параметром `-BuildRoot`.

[Исходники Python](sdk/python/) · [Java и Android](sdk/java/) · [C#](sdk/csharp/) · [Учебные реализации без SDK](FORMAT-EXAMPLES.md)

SDK работает с закрытыми файлами ASWF 7. Преобразование ASWF 6, TXT и RCSPG, восстановление после обрыва, чтение растущей записи и научная обработка спектров в API не входят. Проверка структуры и CRC не удостоверяет происхождение данных и корректность всех научных метаданных.

## Формат

[Спецификация](SPEC.md) · [Шкалы и датчики](EXTENSIONS.md) · [Перенос данных](MAPPING.md) · [Сравнение с ASWF 6 и TXT](COMPARISON.md) · [Измерения вариантов формата](RESULTS.md)

Версия пакетов 7.0.0 и версия формата — отдельные значения. В файле major=7. Базовый профиль использует minor=0, расширенный — minor=1.
