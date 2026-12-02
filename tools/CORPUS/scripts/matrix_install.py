# -*- coding: utf-8 -*-
"""Пакетная установка матриц с откатом при ошибке ввода-вывода.

Копии находятся рядом с назначением, чтобы os.replace не пересекал тома.
Откат рассчитан на отказ внутри работающего процесса. От одновременной
записи другим процессом, аварийного завершения и отключения питания
такая установка не защищает.
"""
import os
import shutil
import stat
import sys
import tempfile


def _make_writable(path):
    mode = stat.S_IMODE(os.lstat(path).st_mode)
    if mode & stat.S_IWRITE:
        return False
    os.chmod(path, mode | stat.S_IWRITE)
    return True


def _unlink_owned(path):
    try:
        os.unlink(path)
    except PermissionError:
        if not _make_writable(path):
            raise
        os.unlink(path)


def _restore_backup(backup, target):
    try:
        os.replace(backup, target)
    except PermissionError:
        if not _make_writable(target):
            raise
        os.replace(backup, target)


def _remove_stage(directory):
    for name in os.listdir(directory):
        _unlink_owned(os.path.join(directory, name))
    os.rmdir(directory)


def install_matrices(pairs, *, copy=shutil.copyfile, verify=None, require_new=False, remove=()):
    """Install each (source, destination[, copy]) pair, or roll back.

    verify, when supplied, runs before discarding the previous files and must
    return true. If rollback fails, its diagnostic names every retained backup.
    require_new publishes new files without overwriting an existing destination.
    remove lists obsolete files to delete in the same transaction.
    """
    stages = {}
    retained = set()
    prepared = []
    installed = []
    destinations = set()
    operations = list(pairs)
    operations.extend((None, target) for target in remove)
    try:
        for pair in operations:
            source, target = pair[:2]
            copier = pair[2] if len(pair) == 3 else copy
            target = os.path.abspath(target)
            identity = os.path.normcase(os.path.realpath(target))
            if identity in destinations:
                raise OSError(f'повторное назначение: {target}')
            destinations.add(identity)

            try:
                previous = os.lstat(target)
            except FileNotFoundError:
                previous = None
            if source is None and previous is None:
                continue
            if require_new and source is not None and previous is not None:
                raise FileExistsError(f'назначение уже существует: {target}')
            if previous is not None and not stat.S_ISREG(previous.st_mode):
                raise OSError(f'назначение не является обычным файлом: {target}')

            parent = os.path.dirname(target)
            if parent not in stages:
                stages[parent] = tempfile.mkdtemp(prefix='.matrix-install-', dir=parent)
            directory = stages[parent]
            stem = os.path.join(directory, str(len(prepared)))
            staged = stem + '.new' if source is not None else None
            backup = stem + '.bak' if previous is not None else None
            if staged is not None:
                copier(source, staged)
            if backup is not None:
                shutil.copy2(target, backup)
                if staged is not None and copier is shutil.copyfile:
                    shutil.copymode(target, staged)
            prepared.append((staged, target, backup))

        try:
            for staged, target, backup in prepared:
                if staged is None:
                    os.unlink(target)
                elif require_new:
                    if os.name == 'nt':
                        os.rename(staged, target)
                    else:
                        os.link(staged, target)
                else:
                    os.replace(staged, target)
                installed.append((target, backup))
            if verify is not None and not verify():
                raise OSError('установленные матрицы не прошли проверку')
        except BaseException as error:
            failures = []
            for target, backup in reversed(installed):
                try:
                    if backup is None:
                        _unlink_owned(target)
                    else:
                        _restore_backup(backup, target)
                except OSError as rollback_error:
                    if backup is not None:
                        retained.add(os.path.dirname(backup))
                        recovery = f'сохранённая копия: {backup}'
                    else:
                        recovery = 'до установки файла не было, требуется удалить новую копию'
                    failures.append(f'{target}: {rollback_error}; {recovery}')
            if failures:
                raise OSError(f'{error}\nОшибка отката:\n' + '\n'.join(failures)) from error
            raise
    finally:
        for directory in stages.values():
            if directory not in retained:
                try:
                    _remove_stage(directory)
                except OSError as error:
                    print(f'не удалось удалить временный каталог {directory}: {error}', file=sys.stderr)



def install_with_diagnostics(pairs, *, copy=shutil.copyfile, verify=None):
    try:
        install_matrices(pairs, copy=copy, verify=verify)
    except OSError as error:
        print(f'ОТКАЗ установки матриц: {error}', file=sys.stderr)
        return False
    return True
