# Java и Android SDK для ASWF 7

Пакет уже собран в `../../packages/java/aswf-7.0.0.jar` и `../../packages/android/aswf-7.0.0.aar`. Источники находятся в `src/main/java/aswf`. В обоих пакетах есть читатель, писатель и G64 кодек. Java JAR содержит org.json 20250517. Android AAR использует `org.json` платформы Android и включает `minSdkVersion 26`.

## Java

Короткая запись с неизвестной калибровкой и временем окончания, сессией 1 и номером строки 0. Для коротких файлов `readAll()` и `readSlice(start, stop)` возвращают список. Для длинных используйте перегрузку с обработчиком строки.

~~~java
Spectrum spectrum = Spectrum.of(new long[]{1, 0, 3, 4, 0}, 1000000, 0);
AswfWriter.write("simple.aswf", 5, java.util.Collections.singletonList(spectrum));
try (AswfReader src = AswfReader.open("simple.aswf")) {
    System.out.println(src.readSlice(0, 1).get(0).counts[2]);
}
~~~

Скопируйте JAR в папку `libs` и добавьте зависимость Gradle.

```gradle
dependencies {
    implementation files('libs/aswf-7.0.0.jar')
}
```

```java
try (AswfReader file = AswfReader.open("samples/demo.aswf")) {
    System.out.println("rows=" + file.rowCount());
    Spectrum one = file.readRow(4);
    System.out.println(one.counts[42]); // unsigned u32 хранится как long
    file.readSlice(5, 9, row -> System.out.println(row.index));
    file.readAll(row -> System.out.println(row.grid)); // дополнительно проверяет CRC всего индекса
}
```

`readSlice(start, stop, consumer)` использует нумерацию с нуля и полуоткрытый диапазон. Читатель читает только нужные страницы индекса и строки. Для каждой строки доступны `counts`, `calibration`, `grid`, время окончания, длительность, сессия, последовательность, код спектра и дополнительные поля TLV. `baseline()` возвращает начальный спектр либо `null`. Не используйте один экземпляр читателя из нескольких потоков одновременно.

## Android

Положите AAR в `app/libs/aswf-7.0.0.aar`:

```gradle
dependencies {
    implementation files('libs/aswf-7.0.0.aar')
}
```

AAR собран против Android SDK 36 с минимальным API 26. В него не включён `org.json`: используется реализация Android. Для работы с URI из системного диалога см. [AndroidExample](../../examples/android/README.md). Сеть и native-библиотеки не нужны.

## Запись

Писатель создаёт закрытый файл и отказывает, если целевой путь уже существует; существующий файл не заменяется. Строки пишутся в соседний файл `<имя>.<UUID>.part`, который переименовывается в целевой только после записи индекса и синхронизации.

Если запись не удалась, исключение уходит вызывающему, а целевой путь не появляется:

- без единой записанной строки `.part` удаляется;
- после отказа строки или ошибки ввода-вывода `.part` обрезается до последней целой строки и остаётся. Индекса в нём нет, `AswfReader` его не откроет;
- если не удалось только переименование, `.part` остаётся целиком, с индексом.

Путь оставшегося `.part` возвращает `AswfWriter.partialFile(e)` (`null`, если ничего не осталось). Он берётся из исключения `AswfWriter.PartialFileException`, добавленного к исходному через `addSuppressed`; тип исходного исключения не меняется. Статический `write` не продолжает запись после отказа строки: для повторной попытки нужен новый вызов.

Вне Windows публикация идёт через жёсткую ссылку. Где она недоступна (например, exFAT или часть хранилищ Android), имя сначала занимается пустым файлом и затем заменяется готовым: в этот момент, а при аварии процесса и после неё, по целевому пути может быть пустой файл. Аварийное завершение процесса может оставить `.part`.

`Spectrum.of` создаёт объект строки. Для `grid=255` функция сама формирует обязательный TLV 9 из калибровки строки.

```java
JSONObject metadata = new JSONObject()
    .put("kind", "export")
    .put("source", "native")
    .put("calibration", new JSONArray().put(0).put(3))
    .put("grids", new JSONObject().put("1",
        new JSONObject().put("channels", 65).put("calibration", new JSONArray().put(0.25).put(45))));

Map<Integer, byte[]> tlv = new HashMap<>();
tlv.put(3, ByteBuffer.allocate(4).order(ByteOrder.LITTLE_ENDIAN).putFloat(21.5f).array());
Iterable<Spectrum> rows = () -> IntStream.range(0, 1000).mapToObj(i ->
    Spectrum.of((i + 1L) * 10_000_000, 1_000_000, 1, i, 0,
        new long[] {1, 0, 3, 4, 0}, new double[] {0, 3}, tlv)).iterator();
AswfWriter.write("new.aswf", metadata, 5, 1, new long[] {17, 0, 0, 0, 0}, rows);
```

`Iterable<Spectrum>` позволяет формировать строки по мере записи. Поддерживаются нулевой, RAW8, RAW16, RAW32 и G64 кодировки, uint32 счётчики, начальный спектр u32, объявленные шкалы и inline шкала, двоичные TLV и дополнительное поле телеметрии. В объекте metadata должны быть `kind` и `source`. Поля калибровки должны совпадать с объявленной шкалой строки. Для меняющихся шкал передайте `mask=1` и укажите `grids` в metadata. Для постоянной шкалы используйте `grid=0` и `mask=0` либо `1`.

Для проверки примера используйте `examples/java/Example.java`. Скрипт `build.ps1 -BuildRoot <каталог>` собирает JAR и AAR и кладёт их в общий каталог `packages`.

## Копирование

`channels()`, `minor()`, `mask()` и `baselineType()` описывают заголовок. Для сохранения исходного написания чисел вызовите `metadataJson()` и передайте полученную строку в `AswfWriter.writeRawHeader`. Для передачи начального спектра f64 при новой записи используйте `writeWithDoubleBaseline`. У `Spectrum` значения каналов представлены типом `long`, длительность `durationUs` содержит разряды беззнакового u64. Для её вывода используйте `Long.toUnsignedString`.

[Пример CLI](../../examples/java/Example.java) принимает команды `write PATH`, `read PATH`, `slice PATH START STOP`, `row PATH I` и `copy INPUT OUTPUT`. Последняя команда загружает весь небольшой тестовый образец в память. В новых записях используйте уникальные пары сессии и номера строки.

## JSON и лицензия

Обычный Java JAR включает классы `org.json` из JSON-java 20250517, поскольку metadata API принимает `JSONObject`. Классы не перемещены в другой namespace. Если приложение содержит несовместимую версию `org.json`, оставьте на runtime только одну версию. Для Android используйте AAR с системным `org.json`.

JSON-java опубликован как Public Domain в [официальном репозитории](https://github.com/stleary/JSON-java/blob/master/LICENSE). Его текст лицензии приведён в `THIRD-PARTY-NOTICES.md`. Исходная реализация ASWF SDK распространяется по лицензии этого репозитория.

## Поддержка

Компактный SDK проверяет границы, структуру строк и CRC. Полная семантическая проверка метаданных исходного оборудования, сшивка, устранение повторов, живое чтение и восстановление остаются на уровне приложения.
