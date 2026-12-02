# -*- coding: utf-8 -*-
"""Перенос правок КОДА из worktree p50 в основное дерево — sha-copy-back (П50, 14.09.2026; образец — П37).

Правило распорядителя: файл копируется ТОЛЬКО если его версия в основном дереве равна
версии `1dbdb4bb` (`git diff --quiet 1dbdb4bb -- <файл>`); отличается — НЕ копировать и
назвать. `.rmx`, кривые (`corpus/spectra/*.xml`, `response/`) и `TODO.md`/`DONE.md` не
переносятся вовсе — это П51. Файлы П49 (FullSpectrumAnalysis/*.cs, CorpusFsaProbe.cs,
FsaCascadeProbe.cs, appwd_plan.ps1) в списке отсутствуют и не трогаются. Переводы строк: у каждого файла сохраняется соглашение
ОСНОВНОГО дерева (там часть файлов лежит LF-целиком, worktree — CRLF), сверка — байтами.

Пакет переносится целиком. Изменённое назначение или ошибка проверки отменяют весь перенос.

  python copy_back.py [--apply]      (без --apply — только проверка и печать)
"""
import hashlib
from pathlib import Path
import shutil
import subprocess
import sys

for _s in (sys.stdout, sys.stderr):
    try:
        _s.reconfigure(encoding='utf-8', errors='replace')
    except (AttributeError, ValueError):
        pass

ROOT = r'C:\Users\moroz\source\repos\BQ Eng res .NET 4.8'
WT = r'D:\BqMoni_Claude\p50\wt'
BASE = '1dbdb4bb'
FILES = [
    'BecquerelMonitor/EfficiencyMaker/ResponseMatrix.cs',
    'BecquerelMonitor/EfficiencyMaker/EfficiencySimulator.cs',
    'BecquerelMonitor/EfficiencyMaker/ElectronData.cs',
    'BecquerelMonitor/EfficiencyMaker/EstarCalculator.cs',
    'BecquerelMonitor/EfficiencyMaker/BremsstrahlungData.cs',
    'tools/check_matrix_keys.py',
    'tools/effmaker/probes/CorpusMatrixProbe.cs',
    'tools/effmaker/probes/CorpusEffProbe.cs',
    'tools/effmaker/probes/G4RawProbe.cs',
    'database/scheme.md',
    'tools/effmaker/handover-response-matrix.md',
]


def sha(b):
    return hashlib.sha256(b).hexdigest()


def endings(b):
    crlf = b.count(b'\r\n')
    lf = b.count(b'\n') - crlf
    return crlf, lf


def main(argv):
    apply = '--apply' in argv
    rows = []
    pending = []
    for rel in FILES:
        src = Path(WT, *rel.split('/'))
        dst = Path(ROOT, *rel.split('/'))
        cmd = ['git', 'diff', '--quiet', BASE, '--', rel]
        try:
            local = subprocess.call(cmd, cwd=ROOT)
            if local not in (0, 1):
                raise ValueError('git diff в основном дереве: код %s' % local)
            worktree = subprocess.call(cmd, cwd=WT)
            if worktree not in (0, 1):
                raise ValueError('git diff в worktree: код %s' % worktree)
            if local == 1 and worktree == 1:
                raise ValueError('ОТЛИЧАЕТСЯ ОТ %s — НЕ КОПИРУЮ' % BASE)
            sb = src.read_bytes()
            db = dst.read_bytes()
        except (OSError, ValueError) as error:
            print(f'ОТКАЗ {rel}: {error}', file=sys.stderr)
            return 1

        crlf_d, lf_d = endings(db)
        crlf_s, lf_s = endings(sb)
        if crlf_d == 0 and lf_d > 0:
            out = sb.replace(b'\r\n', b'\n')
            conv = 'CRLF->LF'
        else:
            out = sb
            conv = 'как есть'
        status = 'ЧИСТ' if local == 0 else 'ОТЛИЧАЕТСЯ ОТ %s — НЕ КОПИРУЮ' % BASE
        if worktree == 0:
            action = 'в worktree не менялся' if local == 0 else 'нет'
        elif apply:
            pending.append(((dst, out), dst))
            action = 'скопирован'
        else:
            action = 'скопировался бы'
        rows.append((rel, status, action, conv, sha(out)[:16], (crlf_s, lf_s), (crlf_d, lf_d)))

    if pending:
        scripts = Path(__file__).resolve().parents[2] / 'tools' / 'CORPUS' / 'scripts'
        sys.path.insert(0, str(scripts))
        from matrix_install import install_matrices

        def copy_payload(source, stage):
            target, data = source
            Path(stage).write_bytes(data)
            shutil.copymode(target, stage)

        try:
            install_matrices(pending, copy=copy_payload,
                             verify=lambda: all(target.read_bytes() == data for (_, data), target in pending))
        except OSError as error:
            path = error.filename2 or error.filename
            location = f' {path}' if path else ''
            print(f'ОТКАЗ переноса{location}: {error.strerror or error}', file=sys.stderr)
            return 1

    for r in rows:
        print('%-58s %-40s %-22s %-9s sha16 %s  wt(CRLF,LF)=%s  main(CRLF,LF)=%s' % r)
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv))
