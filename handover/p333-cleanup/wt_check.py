# -*- coding: utf-8 -*-
"""Проверить незакоммиченные изменения worktree по истории refs/heads/master."""
import argparse
import os
from pathlib import Path
import stat
import subprocess
import sys


def git(worktree, *args, data=None):
    return subprocess.run(
        ['git', '--literal-pathspecs', '--no-replace-objects', *args],
        cwd=worktree, input=data, capture_output=True, check=True,
    ).stdout


def raw_changes(data):
    records = data.split(b'\0')
    if records[-1] or len(records) % 2 != 1:
        raise ValueError('неполный вывод Git --raw -z')
    for header, path in zip(records[0:-1:2], records[1::2]):
        fields = header.split()
        if not header.startswith(b':') or len(fields) != 5 or not path:
            raise ValueError('неизвестная запись Git --raw: ' + repr(header))
        _, mode, _, oid, status = fields
        yield os.fsdecode(path), mode, oid, status


def history(worktree, master, path):
    return list(raw_changes(git(
        worktree, 'log', master, '--format=', '--raw', '-z', '--no-abbrev',
        '--no-renames', '--full-history', '-m', '--', path,
    )))


def working_blob(worktree, path, mode=None):
    file = worktree / path
    info = file.lstat()
    if stat.S_ISLNK(info.st_mode):
        return b'120000', git(
            worktree, 'hash-object', '--no-filters', '--stdin',
            data=os.fsencode(os.readlink(file)),
        ).strip()
    if stat.S_ISREG(info.st_mode):
        if mode is None:
            mode = b'100755' if info.st_mode & stat.S_IXUSR else b'100644'
        return mode, git(worktree, 'hash-object', '--', path).strip()
    return None


def changes(worktree):
    raw_options = ('--raw', '-z', '--no-abbrev', '--no-renames', '--ignore-submodules=none')
    staged = list(raw_changes(git(worktree, 'diff', '--cached', *raw_options)))
    working = list(raw_changes(git(worktree, 'diff-files', *raw_options)))
    conflicts = {path for path, _, _, status in staged + working if status == b'U'}
    for path in sorted(conflicts):
        yield 'конфликт', path, None
    for source, records in (('индекс', staged), ('worktree', working)):
        for path, mode, oid, status in records:
            if path in conflicts:
                continue
            if status == b'D':
                yield source + ' D', path, ()
            elif status in (b'A', b'M', b'T') and mode != b'160000':
                blob = (mode, oid) if source == 'индекс' else working_blob(worktree, path, mode)
                yield source + ' ' + status.decode('ascii'), path, blob
            else:
                yield source + ' ' + status.decode('ascii'), path, None
    for path in git(worktree, 'ls-files', '--others', '--exclude-standard', '-z').split(b'\0'):
        if path:
            path = os.fsdecode(path)
            yield 'новый', path, working_blob(worktree, path)


def check(worktree):
    worktree = Path(os.fsdecode(git(worktree, 'rev-parse', '--show-toplevel').rstrip(b'\r\n')))
    master = git(worktree, 'rev-parse', '--verify', 'refs/heads/master^{commit}').strip().decode('ascii')
    histories = {}
    confirmed = 0
    missing = []
    for source, path, blob in changes(worktree):
        if blob is not None and path not in histories:
            histories[path] = history(worktree, master, path)
        versions = histories.get(path, ())
        if blob == ():
            valid = (
                any(old_path == path and status == b'D' for old_path, _, _, status in versions)
                and not git(worktree, 'ls-tree', '-z', master, '--', path)
            )
        else:
            valid = any(
                old_path == path and status != b'D' and (mode, oid) == blob
                for old_path, mode, oid, status in versions
            )
        if valid:
            confirmed += 1
        else:
            missing.append((source, path))
    print(f'{worktree}: в истории master {confirmed}, не подтверждено {len(missing)}')
    for source, path in missing:
        print(f'    {source}: {path!r}')
    return not missing


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('worktree', nargs='+', help='путь к проверяемой рабочей копии')
    args = parser.parse_args()
    result = 0
    for worktree in args.worktree:
        try:
            if not check(worktree):
                result = 1
        except subprocess.CalledProcessError as error:
            print(f'{worktree}: Git завершился с кодом {error.returncode}: {error.cmd!r}', file=sys.stderr)
            for output in (error.stderr, error.stdout):
                if output:
                    print(os.fsdecode(output).rstrip(), file=sys.stderr)
            result = 1
        except (OSError, ValueError) as error:
            print(f'{worktree}: {error}', file=sys.stderr)
            result = 1
    return result


if __name__ == '__main__':
    sys.exit(main())
