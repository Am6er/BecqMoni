# -*- coding: utf-8 -*-
u"""Взаимный замок пересборки и приёмки корпуса (`A75`).

⛔ **Зачем.** Пересборка переписывает те же 129 файлов `corpus/spectra/<ключ>.xml`,
которые приёмка в это время читает, и ни одна из сторон об этом не знала.
`check_corpus.py` открывает спектр в четырёх местах, `res_apply.rewrite` пишет его
через `tree.write`, `build_corpus.write_copy` — тоже. Запущенные вместе, они дают
отказ на СЛУЧАЙНОМ спектре, и выглядит он не как «файл занят», а как
`OSError 22 Invalid argument` — то есть следующий пойдёт искать порчу данных, а не
встречный процесс. Ровно так 02.09.2026 и вышло: пересборка отказала дважды подряд
на разных файлах и разных шагах, и час ушёл на поиск несуществующей порчи.

⚠ **Тот отказ к этой причине НЕ привязан** — тайминги её сняли (`A74`). Замок стоит
здесь не как объяснение прошлого отказа, а потому что уговор между сессиями
третьего не остановит: в дереве работают до шести заходов разом.

## Что именно он делает

В каталоге корпуса .lock-write отмечает пересборку, а .lock-read.* —
каждую независимую приёмку. Кратковременная блокировка .lock-state
объединяет проверку с публикацией готовой метки. Опубликованные метки держатся
всё время операции. Нечитаемая метка даёт отказ до проверки держателя.

## ⛔ Замок судится ЖИВОСТЬЮ ДЕРЖАТЕЛЯ, а не временем файла

«Свежий файл ≠ правильный файл» — и обратное тоже: старый замок не обязательно
мёртвый, а свежий не обязательно живой. Оборванный заход (их тут хватает — за один
вечер предел сессии убил шестерых агентов из восьми) оставляет метку навсегда, и
замок по времени превратился бы в вечный отказ, который все научатся обходить
ключом. Поэтому держатель проверяется по PID: на Windows — `OpenProcess`, иначе
`os.kill(pid, 0)`. Мёртвый замок снимается молча и работа продолжается, но об этом
ПЕЧАТАЕТСЯ — иначе тихое снятие скроет, что заход оборвался.

⚠ Замок НЕ защищает от третьего, который пишет спектры мимо этих трёх скриптов.
Такого сегодня нет, но если появится — он обязан взять `.lock-write` через
`guard()`, а не обойти его.
"""
import atexit
from contextlib import contextmanager
import io
import json
import os
import sys
import tempfile
import time
import uuid

WRITE = u'write'
READ = u'read'

#: Кто чему мешает: держателю ключа нельзя работать при живом замке из списка.
CONFLICTS = {WRITE: [READ, WRITE], READ: [WRITE]}

_TAKEN = {}
WRITER_TOKEN_ENV = 'BQ_CORPUS_REBUILD_TOKEN'
MAX_PID = 0xffffffff if os.name == 'nt' else 0x7fffffff


@contextmanager
def _lock_state(root):
    # The file stays in place so every process locks the same byte.
    with open(os.path.join(root, '.lock-state'), 'a+b') as state:
        state.seek(0)
        if os.name == 'nt':
            import msvcrt
            msvcrt.locking(state.fileno(), msvcrt.LK_LOCK, 1)
        else:
            import fcntl
            fcntl.flock(state.fileno(), fcntl.LOCK_EX)
        yield


def _markers(root, kind):
    legacy = _path(root, kind)
    yield legacy
    if kind == READ:
        prefix = os.path.normcase(os.path.basename(legacy) + '.')
        names = sorted(os.listdir(root))
        for name in names:
            if os.path.normcase(name).startswith(prefix):
                yield os.path.join(root, name)


def _path(root, kind):
    return os.path.join(root, u'.lock-%s' % kind)


def _alive(pid):
    u"""Жив ли процесс. Ошибка проверки — считаем живым: замок надёжнее ложного
    отказа, чем ложного пропуска."""
    if pid is None:
        return True
    try:
        if os.name == 'nt':
            import ctypes
            SYNCHRONIZE = 0x00100000
            kernel = ctypes.WinDLL('kernel32', use_last_error=True)
            kernel.OpenProcess.argtypes = [ctypes.c_uint32, ctypes.c_int, ctypes.c_uint32]
            kernel.OpenProcess.restype = ctypes.c_void_p
            kernel.CloseHandle.argtypes = [ctypes.c_void_p]
            kernel.WaitForSingleObject.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
            handle = kernel.OpenProcess(SYNCHRONIZE, False, int(pid))
            if handle:
                try:
                    return kernel.WaitForSingleObject(handle, 0) != 0
                finally:
                    kernel.CloseHandle(handle)
            return ctypes.get_last_error() != 87  # ERROR_INVALID_PARAMETER: PID отсутствует.
        os.kill(int(pid), 0)
        return True
    except ProcessLookupError:
        return False
    except Exception:
        return True


def _valid_pid(pid):
    return type(pid) is int and 0 < pid <= MAX_PID


def _read(path):
    try:
        with io.open(path, encoding='utf-8') as f:
            value = json.load(f)
        if isinstance(value, dict) and _valid_pid(value.get('pid')):
            if 'child_pid' not in value or _valid_pid(value['child_pid']):
                return value
        return None
    except (OSError, ValueError):
        return None


def _busy(root, kind, out, writer_token=None):
    """Текст отказа и признак, что операцию уже защищает родительская запись."""
    for other in CONFLICTS[kind]:
        for path in _markers(root, other):
            try:
                os.lstat(path)
            except FileNotFoundError:
                continue
            held = _read(path)
            if held is None:
                return ('⛔ ОТКАЗ: корпус занят или метка %s нечитаема. '
                        'Проверьте держателя перед удалением метки.' % path), False
            parent = held['pid']
            child = held.get('child_pid')
            owner = parent if _alive(parent) else None
            if owner is None and child is not None and _alive(child):
                owner = child
            if owner is None:
                out.write('⚠ замок %s остался от мёртвого процесса (pid %s, взят %s), снимаю.\n'
                          % (os.path.basename(path), held['pid'], held.get('started')))
                _drop(path)
                continue
            if (other == WRITE and writer_token and writer_token == held.get('token')
                    and child == os.getpid()):
                return None, True
            return ('⛔ ОТКАЗ: корпус занят. Замок %s держит живой процесс pid %s (%s), '
                    'взят %s. Дождитесь его конца.'
                    % (os.path.basename(path), owner, held.get('what'), held.get('started'))), False
    return None, False


def check(root, kind, out=None):
    """Проверить занятость, не создавая метки держателя."""
    try:
        with _lock_state(root):
            return _busy(root, kind, out or sys.stderr)[0]
    except OSError as exc:
        return '⛔ ОТКАЗ: не удалось проверить замок корпуса: %s' % exc


def _take(root, kind, what):
    """Опубликовать целую метку под кратковременной блокировкой состояния."""
    token = uuid.uuid4().hex
    path = _path(root, kind)
    if kind == READ:
        path += '.' + token
    body = {'pid': os.getpid(), 'what': what, 'kind': kind, 'token': token,
            'started': time.strftime('%Y-%m-%d %H:%M:%S')}
    _publish(path, body)
    _TAKEN[path] = (os.fspath(root), token)


def _publish(path, body):
    temp = None
    try:
        with tempfile.NamedTemporaryFile(mode='w', encoding='utf-8', dir=os.path.dirname(path),
                                         prefix='.lock-tmp-', delete=False) as fh:
            temp = fh.name
            json.dump(body, fh, ensure_ascii=False, indent=1)
        os.replace(temp, path)
    finally:
        if temp is not None:
            _drop(temp)


def _drop(path):
    try:
        os.remove(path)
    except OSError:
        pass


def release(path=None):
    for held in ([path] if path else list(_TAKEN)):
        item = _TAKEN.get(held)
        if item is None:
            continue
        root, token = item
        try:
            with _lock_state(root):
                metadata = _read(held)
                if metadata is not None and metadata.get('token') == token:
                    child = metadata.get('child_pid')
                    if child is None or not _alive(child):
                        _drop(held)
                _TAKEN.pop(held, None)
        except OSError as exc:
            sys.stderr.write('⚠ не удалось снять замок корпуса %s: %s\n' % (held, exc))


atexit.register(release)


def writer_token(root):
    """Токен своего замка пересборки для дочернего шага."""
    return _TAKEN[_path(root, WRITE)][1]


def attach_writer(root, token):
    # Регистрирует дочерний этап до чтения или записи корпуса.
    try:
        with _lock_state(root):
            path = _path(root, WRITE)
            held = _read(path)
            if (held is None or not token or held.get('token') != token
                    or held['pid'] != os.getppid() or not _alive(held['pid'])):
                return '⛔ ОТКАЗ: нет действующего замка родительской пересборки.'
            child = held.get('child_pid')
            if child is not None and _alive(child):
                return '⛔ ОТКАЗ: предыдущий этап пересборки ещё выполняется (pid %d).' % child
            held['child_pid'] = os.getpid()
            _publish(path, held)
            return None
    except OSError as exc:
        return '⛔ ОТКАЗ: не удалось зарегистрировать этап пересборки: %s' % exc


def guard(root, kind, what, out=None, writer_token=None):
    """Проверить и взять метку под одной блокировкой состояния."""
    try:
        with _lock_state(root):
            refusal, already_held = _busy(root, kind, out or sys.stderr, writer_token)
            if refusal is None and not already_held:
                _take(root, kind, what)
            return refusal
    except OSError as exc:
        return '⛔ ОТКАЗ: не удалось взять замок корпуса: %s' % exc
