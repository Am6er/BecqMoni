# -*- coding: utf-8 -*-
"""П343: снимок отслеживаемых файлов tools/CORPUS (sha256 + tar) и сверка двух снимков.

  python snap_corpus.py snap <корень дерева> <имя>        -> snap/<имя>.json, snap/<имя>.tar
  python snap_corpus.py diff <корень дерева> <имя-до>     -> сверка дерева со снимком
  python snap_corpus.py restore <корень дерева> <имя-до> <header|eol>
"""
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tarfile

HERE = os.path.dirname(os.path.abspath(__file__))
SNAP = os.path.join(HERE, 'snap')


def tracked(root, sub='tools/CORPUS'):
    out = subprocess.check_output(['git', '-C', root, 'ls-files', '-z', '--', sub])
    return [p for p in out.decode('utf-8').split('\0') if p]


def sha(path):
    h = hashlib.sha256()
    with open(path, 'rb') as fh:
        for block in iter(lambda: fh.read(1 << 20), b''):
            h.update(block)
    return h.hexdigest()


def snap(root, name):
    os.makedirs(SNAP, exist_ok=True)
    files = tracked(root)
    table = {}
    with tarfile.open(os.path.join(SNAP, name + '.tar'), 'w') as tar:
        for rel in files:
            full = os.path.join(root, rel)
            if not os.path.isfile(full):
                table[rel] = None
                continue
            table[rel] = sha(full)
            tar.add(full, arcname=rel)
    with open(os.path.join(SNAP, name + '.json'), 'w', encoding='utf-8') as fh:
        json.dump(table, fh, ensure_ascii=False, indent=0, sort_keys=True)
    print('снимок %s: файлов %d' % (name, len(table)))


def strip_header(data):
    """XML-заголовок и BOM прочь — чтобы отличить «только заголовок» от содержимого."""
    if data.startswith(b'\xef\xbb\xbf'):
        data = data[3:]
    if data.startswith(b'<?xml'):
        end = data.find(b'?>')
        data = data[end + 2:].lstrip(b'\r\n')
    return data


def change_kind(old, new):
    if strip_header(old) == strip_header(new):
        return 'header'
    if old.replace(b'\r\n', b'\n') == new.replace(b'\r\n', b'\n'):
        return 'eol'
    return 'content'


def diff(root, name):
    before = json.load(open(os.path.join(SNAP, name + '.json'), encoding='utf-8'))
    tar = tarfile.open(os.path.join(SNAP, name + '.tar'))
    now = tracked(root)
    same = 0
    header = []
    eol = []
    content = []
    gone = []
    appeared = []
    categories = {'header': header, 'eol': eol, 'content': content}
    for rel in sorted(before):
        full = os.path.join(root, rel)
        if before[rel] is None:
            if os.path.isfile(full):
                appeared.append(rel)
            continue
        if not os.path.isfile(full):
            gone.append(rel)
            continue
        h = sha(full)
        if h == before[rel]:
            same += 1
            continue
        old = tar.extractfile(rel).read()
        new = open(full, 'rb').read()
        categories[change_kind(old, new)].append(rel)
    new_files = sorted(set(now) - set(before))
    print('побайтно те же: %d' % same)
    print('только XML-заголовок/BOM: %d' % len(header))
    print('только переводы строк: %d' % len(eol))
    for rel in eol:
        print('    ' + rel)
    print('ПО СОДЕРЖИМОМУ: %d' % len(content))
    for rel in content:
        print('    ' + rel)
    print('пропало: %d' % len(gone))
    for rel in gone:
        print('    ' + rel)
    print('появилось из отсутствовавших в снимке: %d' % len(appeared))
    for rel in appeared:
        print('    ' + rel)
    print('новых отслеживаемых: %d' % len(new_files))
    with open(os.path.join(SNAP, name + '.diff.json'), 'w', encoding='utf-8') as fh:
        json.dump(dict(header=header, eol=eol, content=content, gone=gone, new=new_files, appeared=appeared), fh,
                  ensure_ascii=False, indent=1)


def restore(root, name, kind):
    """Вернуть побайтно из снимка файлы указанного рода (header / eol)."""
    scripts = os.path.join(os.path.dirname(os.path.dirname(HERE)), 'tools', 'CORPUS', 'scripts')
    sys.path.insert(0, scripts)
    from matrix_install import install_matrices

    pairs = []
    expected = {}
    try:
        if kind not in ('header', 'eol'):
            raise ValueError('принимается только header или eol')
        with open(os.path.join(SNAP, name + '.diff.json'), encoding='utf-8') as fh:
            entries = json.load(fh)[kind]
        with open(os.path.join(SNAP, name + '.json'), encoding='utf-8') as fh:
            before = json.load(fh)
        allowed = set(tracked(root))
        corpus = os.path.realpath(os.path.join(root, 'tools', 'CORPUS'))
        with tarfile.open(os.path.join(SNAP, name + '.tar')) as tar:
            for rel in entries:
                if rel not in allowed or not before.get(rel):
                    raise ValueError(f'нет сохранённого отслеживаемого файла: {rel}')
                target = os.path.join(root, rel)
                resolved = os.path.realpath(target)
                if (os.path.commonpath([corpus, resolved]) != corpus or os.path.islink(target)
                        or not os.path.isfile(target)):
                    raise ValueError(f'не найден обычный файл корпуса: {rel}')
                member = tar.getmember(rel)
                if not member.isfile():
                    raise ValueError(f'необычный элемент в снимке: {rel}')
                with tar.extractfile(member) as fh:
                    old = fh.read()
                if hashlib.sha256(old).hexdigest() != before[rel]:
                    raise ValueError(f'данные снимка не совпали с хешем: {rel}')
                with open(target, 'rb') as fh:
                    current = fh.read()
                if current == old:
                    continue
                if change_kind(old, current) != kind:
                    raise ValueError(f'файл изменён после сверки: {rel}; повторите diff')
                pairs.append(((member, target), target))
                expected[target] = before[rel]

            def copy_member(source, stage):
                member, target = source
                with tar.extractfile(member) as data, open(stage, 'wb') as dst:
                    shutil.copyfileobj(data, dst)
                shutil.copymode(target, stage)

            install_matrices(pairs, copy=copy_member,
                             verify=lambda: all(sha(path) == digest for path, digest in expected.items()))
    except (KeyError, OSError, ValueError, tarfile.TarError, subprocess.SubprocessError) as error:
        print(f'ОТКАЗ восстановления {name}: {error}', file=sys.stderr)
        return 1
    print('возвращено из снимка (%s): %d' % (kind, len(pairs)))
    return 0


if __name__ == '__main__':
    for _s in (sys.stdout, sys.stderr):
        try:
            _s.reconfigure(encoding='utf-8', errors='replace')
        except Exception:
            pass
    cmd, root, name = sys.argv[1:4]
    if cmd == 'snap':
        snap(root, name)
    elif cmd == 'diff':
        diff(root, name)
    elif cmd == 'restore':
        sys.exit(restore(root, name, sys.argv[4]))
