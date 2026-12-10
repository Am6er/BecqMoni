# -*- coding: utf-8 -*-
"""Соседние куски базы для импортёров.

С 08.08.2026 база разрезана на три файла (`split_db.py`). Читатели в самой
программе разведены так, что ни одному не нужно двух файлов сразу, — а вот
импортёрам иногда нужно: `import_xcom_star` строит `xray_fluorescence`
(вещество) по линиям рентгена из `decay_radiations` (нуклиды), а
`import_photon_evaporation` разбирает схемы (схемы) по символам элементов из
`nuclides` (нуклиды).

Присоединение решает это без правки самих запросов: SQLite ищет таблицу по
всем присоединённым файлам и находит её, пока имя не двоится, — а имена у нас
не двоятся, каждая таблица лежит ровно в одном куске.
"""

from contextlib import closing, contextmanager
import os
from pathlib import Path
import sqlite3


PIECE_FILES = ("matdb.sqlite", "schemedb.sqlite", "nucdb.sqlite")


def attach(connection, db_path, needed, read_only=False):
    """Присоединить перечисленные куски из каталога рядом с `db_path`.

    `needed` — имена файлов. Отсутствие файла — ошибка, а не повод молча
    продолжить: импортёр, не нашедший соседа, соберёт таблицу с дырой, и
    выглядеть это будет как «данных в поставке нет».
    """
    folder = os.path.dirname(os.path.abspath(db_path))
    for i, name in enumerate(needed):
        path = os.path.join(folder, name)
        if not os.path.exists(path):
            raise SystemExit(
                "рядом с %s нет куска %s.\n"
                "База разрезана на три файла (tools/nucdb/split_db.py);\n"
                "импортёру нужен ещё и этот — положите их в один каталог."
                % (os.path.basename(db_path), name))
        location = Path(path).resolve().as_uri() + "?mode=ro" if read_only else path
        connection.execute("attach database ? as piece%d" % i, (location,))
    return connection


def open_with(db_path, needed):
    """Открыть свой кусок на запись и присоединить соседние на чтение."""
    connection = sqlite3.connect(db_path)
    return attach(connection, db_path, needed)


@contextmanager
def import_database(path, apply, needed=(), create=False, vacuum=False):
    """Транзакционный импорт. Без --apply используется копия в памяти."""
    path = Path(path).resolve()
    uri = path.as_uri()
    if not create and not path.is_file():
        raise SystemExit("нет базы: %s" % path)

    mode = "rwc" if create else "rw"
    target = uri + "?mode=" + mode if apply else ":memory:"
    with closing(sqlite3.connect(target, uri=True)) as db:
        if not apply and path.is_file():
            with closing(sqlite3.connect(uri + "?mode=ro", uri=True)) as source:
                source.backup(db)
        attach(db, path, needed, read_only=True)

        with db:
            db.execute("begin immediate" if apply else "begin")
            yield db

        if vacuum and apply:
            db.execute("vacuum")


def apply_schema(db, sql):
    """Выполняет DDL внутри уже открытой транзакции без commits из executescript."""
    start = 0
    for end, char in enumerate(sql):
        if char == ";" and sqlite3.complete_statement(sql[start:end + 1]):
            db.execute(sql[start:end + 1])
            start = end + 1
    if sql[start:].strip():
        db.execute(sql[start:])
