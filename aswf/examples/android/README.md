# Подключение ASWF 7 на Android

1. Скопируйте [aswf-7.1.0.aar](../../packages/android/aswf-7.1.0.aar) в `app/libs`. Минимальный API 26. На Android используется системный `org.json`. Подключение десктопного JAR вместе с AAR приведёт к дублированию классов.
2. Добавьте строку в `app/build.gradle.kts` и синхронизируйте Gradle.

~~~kotlin
dependencies {
    implementation(files("libs/aswf-7.1.0.aar"))
}
~~~

3. Скопируйте [AndroidExample.java](AndroidExample.java) в `app/src/main/java/example/` и вызовите в фоновом потоке. Пример использует приватное хранилище приложения.

~~~java
File file = AndroidExample.record(context);
Spectrum first = AndroidExample.readLocal(file, 0);
long count = first.counts[2]; // 3
~~~

## Чтение во время записи

Вызовите в рабочем потоке. Пример записывает 513 спектров в три блока и читает диапазон [255, 258) из отдельного снимка до закрытия писателя. Значения канала 7 равны 256, 257 и 258. Для следующей строки тот же массив можно заполнять после возврата `writer.write(counts, 1000000)`.

~~~java
File target = new File(context.getFilesDir(), UUID.randomUUID() + ".aswf");
AndroidExample.recordLive(target, row -> android.util.Log.d("ASWF", "count=" + row.counts[7]));
~~~

Проверка на ART вызывает этот метод и сверяет последнюю строку закрытого файла. Консольная команда `demo PATH` дополнительно воспроизводит [общий образец](../../samples/live.aswf) со всеми кодами и двумя переходами через границы блоков.

## Файл из системного диалога

Передайте полученный от `ACTION_OPEN_DOCUMENT` объект `Uri` в `readSelected`. Системный поставщик может вернуть поток без позиционирования. Пример копирует его в кэш приложения, читает требуемый диапазон и удаляет копию. Вызов ниже ограничивает копирование 128 МиБ. Выберите бюджет с учётом свободного места и размера записи.

~~~java
AndroidExample.readSelected(context, uri, 5, 9, 128L * 1024 * 1024, row -> {
    android.util.Log.d("ASWF", "N=" + row.counts.length);
});
~~~

Для многократного чтения большого файла стоит сохранить один локальный экземпляр и использовать `AswfReader.open(file.getAbsolutePath())`. Тогда каждый срез требует только доступа к индексу и нужным строкам. Строки с разными калибровками нельзя автоматически объединять по номеру канала.

## Запись без изменения заголовка

Для нового файла в приватном хранилище вызовите `AswfWriter.createAppendOnly(file.getAbsolutePath(), channels)`. Для существующего закрытого файла вызовите `AswfWriter.resume(file.getAbsolutePath())`. Выполняйте обе операции в фоновом потоке. При маске 31 SDK проверяет всю запись, оставляет прежние байты на месте и синхронизирует каждую добавленную строку. Вызов `createLive` по-прежнему создаёт маску 15.

~~~java
try (AswfWriter.WriterSession writer = AswfWriter.resume(file.getAbsolutePath())) {
    writer.write(counts, durationUs);
    writer.complete();
}
~~~

## Как повторить проверку

В Windows из корня комплекта выполните `adb devices`, затем `./verify-sdk.ps1 -AndroidSerial emulator-5554`, подставив серийный номер тестового устройства. Нужны Android SDK Platform 36, Build Tools 36.0.0 и Platform Tools в стандартном каталоге `%LOCALAPPDATA%\Android\Sdk`.

[Скрипт](../../tests/android.ps1) извлекает классы из готового AAR, проверяет manifest и отсутствие лишнего `org.json`, компилирует оба примера и собирает DEX. Через ART с `-Xmx64m` он запускает [консольный пример](../java/Example.java), проверяет чтение и запись на выбранном устройстве, затем возвращает файл для проверки на ПК. Системный диалог и экран приложения в этот тест не входят.
