# ASWF 7 для Python

Установка из корня комплекта `aswf` в активное окружение Python 3.9 или новее. Для работы пакета достаточно стандартной библиотеки.

~~~powershell
python -m pip install --no-index --no-deps ./packages/python/aswf-7.0.0-py3-none-any.whl
python examples/python/example.py read samples/demo.aswf
python examples/python/example.py slice samples/demo.aswf 5 9
python examples/python/example.py write new.aswf
~~~

## Запись

~~~python
from aswf import AswfWriter, Grid, Spectrum

with AswfWriter("run.aswf", channels=5, calibration=[0, 3],
                grids={1: Grid(3, [1, 2.5])},
                metadata={"title": "Измерение"},
                baseline=[17, 0, 0, 0, 0]) as writer:
    writer.write([1, 0, 3, 4, 0], duration_us=1_000_000, temperature=21.5)
    writer.write(Spectrum([0, 4_294_967_295, 2], duration_us=1_000_000, grid=1))
    writer.write([0]*64 + [42], duration_us=1_000_000, grid=255,
                 calibration=[0.25, 4],
                 telemetry={"org.example.pressure.v1": {"value": 101325, "unit": "Pa"}})
~~~

`write` принимает последовательность целых отсчётов 0…4294967295 либо `Spectrum`. Длительность задаётся в микросекундах. Для неизвестного времени окончания оставьте `end_ticks` по умолчанию. При наличии метки передавайте целое число интервалов по 100 нс от Unix epoch UTC. По умолчанию `session=1`, номер `sequence` совпадает с физическим номером строки. Если запись длится более 2³² строк, задайте следующие сессии и номера явно.

Профиль по умолчанию — minor=1, mask=1, kind=export, source=native. Для базового профиля задайте `minor=0`. Для начального спектра поддерживаются u32 и f64 (`baseline_type=1` и `2`). Калибровка содержит коэффициенты по возрастанию степени. Только при `grid=255` новая калибровка задаётся в строке. Дополнительные поля можно передать как `fields={16500: b"xyz"}`, предварительно объявив `metadata={"fields":{"16500":"org.example.custom.v1"}}`.

Запись идёт во временный файл рядом с целевым, индекс свыше 1 МиБ переносится из памяти на диск. При выходе из `with` без исключения файл закрывается и публикуется. При ошибке записи или исключении в блоке результат отбрасывается. Существующий файл остаётся нетронутым. Для ручного управления есть `close()` и `abort()`. На POSIX для публикации требуются жёсткие ссылки в этом каталоге.

## Чтение

~~~python
from aswf import AswfReader

with AswfReader("samples/demo.aswf") as src:
    print(len(src), src.channels, src.baseline[0], src.metadata["title"])
    print(src[4].counts[300])                    # 70004
    print([s.energy(300) for s in src[5:9]])    # 871, 938, 900, 900 кэВ
    print(src[-1].index)                        # 15
    for s in src.iter_slice(5, 9):
        print(s.index, s.grid, s.temperature, s.telemetry)
    for s in src.read_all():
        print(s.index, len(s.counts), sum(s.counts))
~~~

- `src[i]` и `src[a:b]` поддерживают стандартные отрицательные индексы и шаг Python. Срез возвращает список. `read_row(i)` и `read_slice(a,b)` строго проверяют границы от нуля до числа строк.
- `iter_slice(a,b)` читает диапазон потоком. `read_all()` и `for s in src` дополнительно проверяют CRC всего индекса. Дойдите до конца итератора для проверки всех строк. `verify()` выполняет полный проход и возвращает число строк. Отдельный экземпляр на каждый поток.
- `s.energy(j)` вычисляет энергию в кэВ по калибровке данной строки или возвращает `None` без пригодной шкалы. `s.fields` содержит исходные байты TLV по полному тегу, включая обязательный бит. `s.telemetry` содержит разбор поля 8, дробные значения JSON доступны как `Decimal`.
- Неизвестные поля метаданных доступны в `src.metadata`. Для копирования без изменения заголовка передавайте в `AswfWriter` исходные `metadata=src.metadata_json`, `minor=src.minor`, `mask=src.mask`, `baseline=src.baseline`, `baseline_type=src.baseline_type` и `channels=src.channels`. Так сохраняется исходное написание JSON-чисел. При замене температуры, телеметрии или шкалы удалите из `fields` прежний дублирующий тег 3, 8 или 0x8009, иначе возможен отказ из-за противоречия.
- Ошибки формата приводят к `AswfError` (подкласс `ValueError`), неверный номер строки к `IndexError`, ошибки файловой системы к `OSError`. SDK выдаёт физические строки. Дедупликация, пересчёт шкал и правила переноса данных из других форматов остаются задачей приложения.

[Пример CLI](../../examples/python/example.py) · [Тесты API](../../tests/python_api.py) · [Описание полей](../../EXTENSIONS.md)

Для сборки wheel без сети запустите `./sdk/python/build.ps1` в PowerShell 7.3+ с Python 3.11+. Для обычной установки пересборка не требуется.
