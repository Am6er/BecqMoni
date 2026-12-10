# -*- coding: utf-8 -*-
r"""Правка `TODO.md` по заданию из JSON — закрыть строки и вставить новые.

    python todo_edit.py задание.json [--todo TODO.md]

Задание:

    {
      "cols3":  ["A50"],
      "cols4":  [],
      "status": {"A89": "~~открыто~~ **СДЕЛАНО 04.09.2026**"},
      "prepend": {"A89": "⛔ **НЕ БРАТЬ В РАБОТУ до решения Amber.** "},
      "append": {"A89": " ✅ **СДЕЛАНО.** Мерено пробой …"},
      "replace": {"T143": [["~~`T142`~~", "`T142`"]], "A89": ["старое", "новое"]},
      "files":  {"A89": "`BecquerelMonitor/EfficiencyMaker/MaterialDatabase.cs`"},
      "after":  [["A104", "| **A105** | открыто | … | файл |"]]
    }

`status` заменяет ВТОРУЮ клетку, `append` дописывает в КОНЕЦ клетки ОПИСАНИЯ,
`prepend` — в её НАЧАЛО, `replace` меняет подстроку ВНУТРИ описания (`T171`;
пара «старое → новое» либо список пар; старое обязано встречаться в описании
РОВНО ОДИН РАЗ — при 0 или больше одного вхождений отказ словами, файл не
тронут), `files` заменяет последнюю клетку, `after` вставляет строки за
названной. `cols3` перечисляет строки без колонки файлов (три клетки вместо
четырёх). Число колонок обычной строки берётся из разделителя таблицы.
Для правки хвоста в смешанной четырёхколоночной таблице или в отдельной
строке без заголовка укажи `cols3` или `cols4`. В строке с `cols3`, если
заголовок не подтверждает три колонки, вне фрагмента кода экранируй
внутреннюю трубу как `\|`.
Порядок правок одной строки: `status`, `prepend`, `replace`,
`append`, `files` — `replace` видит описание уже с `prepend`, но без `append`.

`prepend` нужен для того, что читатель обязан увидеть ПЕРВЫМ, — например
«не брать в работу, пока не решено». Дописанное в конец длинной строки
реестра не читает никто.

Почему так, а не `sed`:

⛔ Внутри описаний есть СВОИ трубы, и счёт клеток слева даёт не ту клетку.
   Считаем с конца: у строки из четырёх клеток описание кончается в
   `parts[-3]`, у строки из трёх — в `parts[-2]`. При внутренней трубе
   `parts[-3]` всё равно указывает на ХВОСТ описания, и дописка попадает
   куда надо.
⚠ НАЧАЛО описания — всегда `parts[3]`, и внутренние трубы ему не мешают:
   слева от описания стоят ровно две клетки, номер и состояние.
⛔ Читаем и пишем с `newline=''`: питон рвёт текст на одиночном CR, а в
   реестре он встречается.
⚠ Скрипт НЕ идемпотентен: `append` дописывает при каждом запуске. Если запуск
   оборвался на выводе — проверь, записался ли файл, и только потом повторяй.
   Признак двойного применения — дописанный кусок стоит в строке дважды.
"""
import argparse
from contextlib import contextmanager
import hashlib
import io
import json
import os
from pathlib import Path
import re
import shutil
import stat
import sys
import tempfile

# T137: cp1251-консоль не роняет печать знаков вне неё (⛔, →, σ): приговор кодом важнее вида.
for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(encoding='utf-8', errors='replace')
    except (AttributeError, ValueError):  # поток подменён (StringIO) или закрыт
        pass


def row_index(lines, rid):
    head = '| **' + rid + '** |'
    for i, ln in enumerate(lines):
        if ln.startswith(head):
            return i
    return None


# Чётное число обратных косых черт оставляет трубу разделителем.
PIPE = re.compile(r'(?<!\\)(?:\\\\)*\|')
RULE_CELL = re.compile(r'\s*:?-{3,}:?\s*')
CODE_SPAN = re.compile(r'(?<![\\`])(?:\\\\)*(`+)(?!`)(.*?)(?<!`)\1(?!`)')


def split_cells(line):
    parts = []
    start = 0
    code_spans = iter(CODE_SPAN.finditer(line))
    code = next(code_spans, None)
    for hit in PIPE.finditer(line):
        end = hit.end() - 1
        while code and end >= code.end():
            code = next(code_spans, None)
        if code and code.start() <= end < code.end():
            continue
        parts.append(line[start:end])
        start = end + 1
    parts.append(line[start:])
    return parts


def cells_of(line, rid):
    parts = split_cells(line)
    if len(parts) < 5 or parts[0].strip() or parts[-1].strip():
        sys.exit('строка %s должна содержать хотя бы три клетки и быть обрамлена трубами' % rid)
    return parts


def table_schema(lines, index):
    for i in range(index - 1, -1, -1):
        line = lines[i]
        if not line.lstrip().startswith('|'):
            break
        parts = split_cells(line)
        if parts[1:-1] and all(RULE_CELL.fullmatch(cell) for cell in parts[1:-1]):
            width = len(parts) - 2
            mixed = False
            if width == 4:
                for j in range(i + 1, len(lines)):
                    if not lines[j].lstrip().startswith('|'):
                        break
                    if len(split_cells(lines[j])) == 5:
                        mixed = True
                        break
            return width, mixed
    return None, False


def description_tail(rid, parts, schema, cols3, cols4):
    width, mixed = schema
    if width not in (None, 3, 4):
        sys.exit('у %s неподдерживаемая таблица из %d колонок' % (rid, width))
    if rid in cols3:
        if width != 3 and len(parts) > 5:
            sys.exit('%s: по cols3 нельзя однозначно найти конец описания; '
                     'проверь клетку файлов и экранируй внутренние трубы' % rid)
        return -2
    if rid in cols4:
        if width == 3 or len(parts) < 6:
            sys.exit('%s: cols4 задан для строки без клетки файлов' % rid)
        return -3
    if width == 3 or (width is None and len(parts) == 5):
        return -2
    if width == 4 and len(parts) >= 6 and not mixed:
        return -3
    if width == 4 and len(parts) == 5:
        sys.exit('%s: нет клетки файлов; для старой трёхклеточной строки укажи cols3' % rid)
    sys.exit('%s: хвост описания неоднозначен; укажи cols3 или cols4' % rid)


def validate_job(job):
    if not isinstance(job, dict):
        sys.exit('задание должно быть объектом JSON')
    for section in ('status', 'prepend', 'append', 'files', 'replace'):
        if section not in job:
            continue
        if not isinstance(job[section], dict):
            sys.exit('%s: ожидался объект с номерами строк' % section)
        if section != 'replace':
            for rid, value in job[section].items():
                if not isinstance(value, str) or '\n' in value or '\r' in value:
                    sys.exit('%s %s: ожидался однострочный текст' % (section, rid))
    for section in ('cols3', 'cols4'):
        values = job.get(section, [])
        if not isinstance(values, list) or not all(isinstance(value, str) for value in values):
            sys.exit('%s: ожидался список номеров строк' % section)
    if set(job.get('cols3', [])) & set(job.get('cols4', [])):
        sys.exit('один номер указан одновременно в cols3 и cols4')
    after = job.get('after', [])
    if not isinstance(after, list):
        sys.exit('after: ожидался список вставок')
    for item in after:
        if not isinstance(item, list) or len(item) < 2 or not all(isinstance(value, str) for value in item):
            sys.exit('after: ожидались номер опоры и одна или несколько строк')
        if any('\n' in line or '\r' in line.rstrip('\r') for line in item):
            sys.exit('after: один элемент содержит несколько строк')


@contextmanager
def registry_lock(path):
    # Блокировка привязана к реестру и не зависит от TEMP процесса.
    if os.name != 'nt':
        import fcntl
        lock_path = path.with_name('.' + path.name + '.lock')
        with lock_path.open('a+b') as lock:
            fcntl.flock(lock.fileno(), fcntl.LOCK_EX)
            yield
        return

    import ctypes
    from ctypes import wintypes

    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    create = kernel.CreateMutexW
    create.argtypes = (wintypes.LPVOID, wintypes.BOOL, wintypes.LPCWSTR)
    create.restype = wintypes.HANDLE
    wait = kernel.WaitForSingleObject
    wait.argtypes = (wintypes.HANDLE, wintypes.DWORD)
    wait.restype = wintypes.DWORD
    release = kernel.ReleaseMutex
    release.argtypes = (wintypes.HANDLE,)
    release.restype = wintypes.BOOL
    close = kernel.CloseHandle
    close.argtypes = (wintypes.HANDLE,)
    close.restype = wintypes.BOOL

    key = hashlib.sha256(os.fsencode(os.path.normcase(str(path)))).hexdigest()
    handle = create(None, False, 'Global\\BecqMoniRegistry-' + key)
    if not handle:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        wait_object_0 = 0
        wait_abandoned = 0x80
        wait_timeout = 0x102
        result = wait(handle, 10000)
        if result == wait_timeout:
            raise TimeoutError('Не дождались блокировки реестра ' + str(path))
        if result not in (wait_object_0, wait_abandoned):
            raise ctypes.WinError(ctypes.get_last_error())
        try:
            yield
        finally:
            release(handle)
    finally:
        close(handle)


def save_registry(path, original, updated):
    staged = None
    try:
        with tempfile.NamedTemporaryFile(mode='wb', dir=path.parent, prefix='.' + path.name + '-',
                                         suffix='.tmp', delete=False) as stream:
            staged = Path(stream.name)
            stream.write(updated)
            stream.flush()
            os.fsync(stream.fileno())
        with registry_lock(path):
            if path.read_bytes() != original:
                sys.exit('Реестр изменился после чтения. Перечитайте его перед повтором правки.')
            shutil.copymode(path, staged)
            os.replace(staged, path)
    finally:
        if staged is not None:
            try:
                try:
                    staged.unlink(missing_ok=True)
                except PermissionError:
                    staged.chmod(stat.S_IMODE(staged.stat().st_mode) | stat.S_IWUSR)
                    staged.unlink(missing_ok=True)
            except OSError as error:
                print('Не удалось удалить временный файл %s — %s' % (staged, error), file=sys.stderr)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('job')
    ap.add_argument('--todo', default='TODO.md')
    args = ap.parse_args()

    with io.open(args.job, 'r', encoding='utf-8') as f:
        job = json.load(f)

    validate_job(job)
    todo = Path(args.todo).resolve()
    original = todo.read_bytes()
    lines = original.decode('utf-8').split('\n')
    messages = []

    cols3 = set(job.get('cols3', []))
    cols4 = set(job.get('cols4', []))
    touched = (set(job.get('status', {})) | set(job.get('append', {}))
               | set(job.get('prepend', {})) | set(job.get('files', {}))
               | set(job.get('replace', {})))

    # (`T171`) Замены разбираются ДО первой правки: отказ на второй строке
    # задания не должен оставлять первую уже записанной.
    plan_replace = {}
    for rid, pairs in job.get('replace', {}).items():
        if not isinstance(pairs, list):
            sys.exit('replace %s: ждали пару [старое, новое] или список пар' % rid)
        if (len(pairs) == 2
                and all(isinstance(x, str) for x in pairs)):
            pairs = [pairs]
        for pair in pairs:
            if not (isinstance(pair, list) and len(pair) == 2 and all(isinstance(x, str) for x in pair)):
                sys.exit('replace %s: ждали пару [старое, новое] или список пар' % rid)
            if not pair[0]:
                sys.exit('replace %s: пустое «старое» — заменять нечего' % rid)
            if '\n' in pair[1] or '\r' in pair[1]:
                sys.exit('replace %s: новое значение должно быть однострочным' % rid)
        plan_replace[rid] = pairs

    for rid in sorted(touched):
        i = row_index(lines, rid)
        if i is None:
            sys.exit('НЕ НАЙДЕНА строка ' + rid)
        parts = cells_of(lines[i], rid)
        before = len(parts)
        tail = None
        if any(rid in job.get(section, {}) for section in ('append', 'replace', 'files')):
            tail = description_tail(rid, parts, table_schema(lines, i), cols3, cols4)
        if rid in job.get('status', {}):
            parts[2] = ' ' + job['status'][rid] + ' '
        if rid in job.get('prepend', {}):
            parts[3] = ' ' + job['prepend'][rid] + parts[3].lstrip()
        if rid in plan_replace:
            # Описание — всё между клеткой состояния и клеткой файлов, с
            # ВНУТРЕННИМИ трубами: вхождение считается по нему целиком, иначе
            # подстрока, лежащая через трубу, была бы не видна.
            body = '|'.join(parts[3:tail + 1])
            for old, new in plan_replace[rid]:
                n = body.count(old)
                if n != 1:
                    sys.exit('replace %s: «%s» встречается в описании %d раз, а надо ровно 1 — '
                             'файл не тронут' % (rid, old, n))
                body = body.replace(old, new, 1)
            parts[3:tail + 1] = split_cells(body)
        if rid in job.get('append', {}):
            parts[tail] = parts[tail].rstrip() + job['append'][rid] + ' '
        if rid in job.get('files', {}):
            if tail == -2:
                sys.exit('у %s нет клетки файлов, а она задана' % rid)
            parts[-2] = ' ' + job['files'][rid] + ' '
        updated = '|'.join(parts)
        if len(split_cells(updated)) != before:
            sys.exit('у %s изменилось число клеток — правка порвала строку' % rid)
        lines[i] = updated
        messages.append('правлена ' + rid)

    # Вставки — снизу вверх, чтобы уже найденные места не съезжали.
    plan = {}
    for item in job.get('after', []):
        anchor, rows = item[0], item[1:]
        i = row_index(lines, anchor)
        if i is None:
            sys.exit('НЕ НАЙДЕНА опора ' + anchor)
        for r in rows:
            cells_of(r, 'новая за ' + anchor)
        plan.setdefault(i, []).extend(rows)
    for i, rows in sorted(plan.items(), reverse=True):
        # Строки режутся по '\n', и у каждой остаётся свой хвостовой '\r';
        # вставленной строке его надо дать самой, иначе в файле CRLF появляется
        # одинокий LF (18.09.2026, `AMBER48`: git сказал «LF will be replaced
        # by CRLF», а сторожа этого не видят).
        at_end = i == len(lines) - 1
        tail = '\r' if lines[i].endswith('\r') or (at_end and i > 0 and lines[i - 1].endswith('\r')) else ''
        if at_end and tail and not lines[i].endswith(tail):
            lines[i] += tail
        rows = [r.rstrip('\r') + tail for r in rows]
        if at_end:
            rows[-1] = rows[-1].rstrip('\r')
        lines[i + 1:i + 1] = rows
        messages.append('вставлено %d за строкой %d' % (len(rows), i + 1))

    try:
        save_registry(todo, original, '\n'.join(lines).encode('utf-8'))
    except OSError as error:
        sys.exit('Не удалось записать реестр %s — %s' % (todo, error))
    for message in messages:
        print(message)
    print('готово')


main()
