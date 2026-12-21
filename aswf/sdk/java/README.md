# Java и Android SDK для ASWF 7 и 8

Пакет уже собран в `../../packages/java/aswf-8.0.0.jar` и `../../packages/android/aswf-8.0.0.aar`. Источники находятся в `src/main/java/aswf`. В обоих пакетах есть читатель, писатель и G64 кодек. Java JAR содержит org.json 20250517. Android AAR использует `org.json` платформы Android и включает `minSdkVersion 26`.

## Выбор версии

В JAR и AAR находятся два пакета. Для сигнатуры `ASW8` и major 8 используйте `aswf8`. Для `ASW7` и major 7 используйте `aswf`. Оба пакета проверяют заголовок при открытии. Фабрики и способы чтения совпадают. Скрипт сборки создаёт пакет `aswf8` из общего исходного кода с помощью [генератора](../generate-v8.py) и Python 3.

Команда `Example demo8 PATH` создаёт файл v8 со всеми десятью дополнительными полями, читает его и выводит давление и источник координат. См. [пример для Java](../../examples/java/Example.java) и метод `record8` в [примере для Android](../../examples/android/AndroidExample.java). Используйте `Spectrum.fields` с полными номерами тегов и значениями в little endian.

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
    implementation files('libs/aswf-8.0.0.jar')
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

Положите AAR в `app/libs/aswf-8.0.0.aar`:

```gradle
dependencies {
    implementation files('libs/aswf-8.0.0.aar')
}
```

AAR собран против Android SDK 36 с минимальным API 26. В него не включён `org.json`: используется реализация Android. Для работы с URI из системного диалога см. [AndroidExample](../../examples/android/README.md). Сеть и native-библиотеки не нужны.

## Запись

Для чтения до завершения и продолжения после закрытия используйте блочный профиль ASWF v7 с minor=4 и маской 15.

```java
try (AswfWriter.WriterSession writer = AswfWriter.createLive("live.aswf", 5)) {
    writer.write(Spectrum.of(new long[] {1, 0, 3, 4, 0}, 1_000_000, 0));
    System.out.println("rows=" + writer.rowCount());
    // writer.complete() закрывает запись контрольным снимком; END7 и общий индекс не добавляются.
    writer.complete();
}
try (AswfReader snapshot = AswfReader.openLive("live.aswf")) {
    System.out.println("rows=" + snapshot.rowCount() + ", complete=" + snapshot.isComplete());
    snapshot.readRow(0);
}
```

`openLive` фиксирует число видимых строк. Для обновления откройте следующий снимок. В снимок попадают полные строки за последней контрольной записью. `AswfReader.open` принимает блочный файл только после закрытия без дополнительного хвоста.

`AswfWriter.resume(path)` проверяет `STA7` и последний блок закрытого файла с маской 7. Для отдельной проверки всех строк используйте `readAll` с обработчиком. При маске 15 `resume` и `recover` начинают с последнего подтверждённого блока и сверяют состояние писателя. При масках 3 и 7 `recover` проверяет всю историю, а при маске 3 это делает и `resume`. Для прерванной записи используйте `AswfWriter.recover(path)`. Писатель удаляет доказанный неполный хвост при первой принятой строке или `complete()`. Выход из `try` без записи и завершения оставляет файл неизменным. При ошибке синхронизации закройте дескриптор и проверьте файл заново. Поддерживаются до 65 536 интервалов номеров и до 65 536 имён датчиков.

Для непрерывной записи, где начальные контрольные записи должны оставаться неизменными, используйте маску 31:

```java
try (AswfWriter.WriterSession writer = AswfWriter.createAppendOnly("append.aswf", 5)) {
    writer.write(new long[] {1, 0, 3, 4, 0}, 1_000_000);
    writer.complete(); // добавляет STA7 и закрытую CKP7 в конец
}
try (AswfReader snapshot = AswfReader.openLive("append.aswf")) {
    System.out.println("rows=" + snapshot.rowCount() + ", confirmed=" + snapshot.confirmedRowCount());
}
```

`createAppendOnly(path, channels)` создаёт профиль minor=4 с metadata `kind=segment`, `source=native` и случайным `record_id`. Перегрузка принимает `JSONObject metadata`, число каналов и необязательный u32 baseline. `openRawHeader(..., minor=4, mask=31, ...)` также назначает новый `record_id`, сохраняя исходные JSON токены остальных полей. Строки синхронизируются по одной; контрольная запись публикуется каждые 256 строк и при закрытии. Продолжение закрытой записи не меняет прежние байты. Для прерванного файла используйте `resume` только если он закрыт, либо явный `recover`; неоднозначный хвост приводит к ошибке без усечения. `confirmedRowCount()` показывает строки последней исправной CKP7, а `ambiguousTail()` отмечает хвост, границу которого нельзя доказать.

На системах с процессными блокировками закрытие стороннего дескриптора в процессе писателя может снять блокировку. Для того же файла используйте читатели SDK в одном загрузчике классов или отдельный процесс. SDK повторно использует свободные дескрипторы читателей до закрытия писателя. На время проверки истории читатели сохраняют доступ к данным.

Писатель атомарно занимает целевой путь и сразу пишет в единственный `.aswf`. Если путь уже существует, запись отвергается. Рядом не создаются временные файлы.

Для обычной, не live-записи используйте `AswfWriter.open(...)` или `openRawHeader(...)`. После некорректной строки можно исправить вход и вызвать `write` повторно на том же `WriterSession`. Ошибка проверки не добавляет строку и не меняет счётчик, уникальность и сведения о единицах датчиков. Вызов `complete()` дописывает общий индекс и `END7`. Закрытие без `complete()` сохраняет заголовок и все полностью записанные строки как незакрытый префикс.

Для строк без дополнительных полей используйте `writer.write(counts, durationUs)`: перегрузка сразу кодирует переданный массив, назначает сессию 1 и следующий номер строки (для live-продолжения — следующий номер последней сессии). Она не копирует массив и не создаёт карту полей. Массив обрабатывается синхронно; после возврата его можно менять.

```java
try (AswfWriter.WriterSession writer = AswfWriter.open("live.aswf", 5)) {
    writer.write(Spectrum.of(new long[] {1, 0, 3, 4, 0}, 1000000, 0));
    writer.complete(); // индекс и END7
}
```

Статический метод `write(..., Iterable<Spectrum>)` является удобной обёрткой для одной записи. Если итератор или проверка строки выбрасывает исключение после записи нескольких строк, целевой файл и уже записанные полные строки сохраняются. Файл остаётся незакрытым и может быть восстановлен отдельным инструментом. Ошибка физической записи откатывается к предыдущей границе строки, если файловая система позволяет усечение; если откат не удался, писатель прекращает работу, сохраняя файл для восстановления.

Обычная запись синхронизирует данные при `complete()`. Live-запись синхронизирует данные каждой строки и публикует контрольный снимок после каждых 256 строк и при `complete()`.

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

[Пример CLI](../../examples/java/Example.java) принимает команды `write PATH`, `read PATH`, `slice PATH START STOP`, `row PATH I`, `copy INPUT OUTPUT`, `demo PATH`, `live PATH`, `peek PATH`, `resume PATH` и `recover PATH`. `copy` потоково передаёт строки через `readAll(dst::write)`. `demo PATH` воспроизводит `samples/live.aswf`. Команды `live`, `peek`, `resume` и `recover` показывают live-запись, снимок, продолжение и восстановление. В новых записях используйте уникальные пары сессии и номера строки.

## JSON и лицензия

Для точного переноса неизвестных полей используйте `metadataJson()` и `openRawHeader`. На Android системный `org.json` отклоняет числа, выходящие за диапазон `double`. В этом случае `metadata()` показывает на их месте `JSONObject.NULL`. В исходном JSON сохраняются все цифры. Неконечные значения калибровки и показаний датчиков запрещены.

Обычный Java JAR включает классы `org.json` из JSON-java 20250517, поскольку metadata API принимает `JSONObject`. Классы не перемещены в другой namespace. Если приложение содержит несовместимую версию `org.json`, оставьте на runtime только одну версию. Для Android используйте AAR с системным `org.json`.

JSON-java опубликован как Public Domain в [официальном репозитории](https://github.com/stleary/JSON-java/blob/master/LICENSE). Его текст лицензии приведён в `THIRD-PARTY-NOTICES.md`. Исходная реализация ASWF SDK распространяется по лицензии этого репозитория.

## Поддержка

Приложение проверяет соответствие прибора и калибровки, управляет ожиданием следующего снимка и отменой. Сшивку и устранение повторов при импорте экспортного файла выполняет приложение.
