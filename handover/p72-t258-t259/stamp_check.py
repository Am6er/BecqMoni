# -*- coding: utf-8 -*-
"""П72 (T258): приёмка генератора КЛЕЙМОМ. Для каждой живой сцены корпуса — три клейма через
`MatrixStampProbe`: живого `.in` (при умолчаниях), построенного генератором `.in` и матрицы `.rmx`
живого склада. Сцена принята, когда все три равны.

    python handover/p72-t258-t259/stamp_check.py <каталог генератора> <каталог сборки проб> [--live=<geometries>] [--index=<csv>] [--out=<csv>]

Набор .in должен совпадать с полем geometry из index.csv выбранного склада.
При архивной сверке можно передать отдельный индекс через --index.
Код 0 — весь набор сошёлся по трём клеймам; 1 — несоответствие или отказ.
"""
import argparse
import csv
import io
import os
import re
import subprocess
import sys

def stamps(exe, geometry, matrix):
    try:
        p = subprocess.run([exe, '--geometry=' + geometry, '--matrix=' + matrix],
                           stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    except OSError as error:
        print('ОТКАЗ пробы для %s: %s' % (geometry, error))
        return None, None, False
    text = p.stdout.decode('utf-8', 'replace')
    if p.returncode != 0:
        print('ОТКАЗ пробы для %s: код %d' % (geometry, p.returncode))
        if text.strip():
            print(text.rstrip())
        return None, None, False
    m1 = re.search(r'клеймо при умолчаниях\s*:\s*(phys=\S+)', text)
    m2 = re.search(r'клеймо в файле\s*:\s*(phys=\S+)', text)
    return (m1.group(1) if m1 else None), (m2.group(1) if m2 else None), True

def expected_scenes(index):
    with io.open(index, encoding='utf-8-sig', newline='') as stream:
        rows = csv.DictReader(stream)
        if (rows.fieldnames or []).count('geometry') != 1:
            raise ValueError('в индексе нужен ровно один столбец geometry')
        names = set()
        for row in rows:
            key = (row.get('geometry') or '').strip()
            if not key or key in ('.', '..') or '/' in key or '\\' in key:
                raise ValueError('некорректный ключ geometry в строке %d' % rows.line_num)
            names.add(os.path.normcase(key + '.in'))
    if not names:
        raise ValueError('индекс не содержит сцен')
    return names


def main():
    here = os.path.dirname(os.path.abspath(__file__))
    default_live = os.path.abspath(os.path.join(here, '..', '..', 'tools', 'CORPUS', 'corpus', 'geometries'))
    parser = argparse.ArgumentParser(description='П72: приёмка генератора по трём клеймам')
    parser.add_argument('gen')
    parser.add_argument('build')
    parser.add_argument('--live', default=default_live)
    parser.add_argument('--index', help='CSV со столбцом geometry; по умолчанию index.csv в --live')
    parser.add_argument('--out')
    args = parser.parse_args()
    index = args.index or os.path.join(args.live, 'index.csv')
    try:
        expected = expected_scenes(index)
        scenes = sorted(name for name in os.listdir(args.live) if os.path.normcase(name).endswith('.in')
                        and os.path.isfile(os.path.join(args.live, name)))
    except (OSError, ValueError, csv.Error) as error:
        print('ОТКАЗ: %s (%s)' % (error, index))
        return 1
    actual = {os.path.normcase(name) for name in scenes}
    if len(scenes) != len(actual):
        print('ОТКАЗ: одинаковые имена сцен с разным регистром в %s' % args.live)
        return 1
    if expected != actual:
        print('ОТКАЗ: набор сцен в %s не совпал с индексом %s' % (args.live, index))
        print('  отсутствуют: %s' % (', '.join(sorted(expected - actual)) or 'нет'))
        print('  лишние: %s' % (', '.join(sorted(actual - expected)) or 'нет'))
        return 1

    exe = os.path.join(args.build, 'MatrixStampProbe.exe')
    rows = []
    bad = 0
    for n in scenes:
        key = n[:-3]
        rmx = os.path.join(args.live, key + '.rmx')
        s_live, s_rmx, live_ok = stamps(exe, os.path.join(args.live, n), rmx)
        g = os.path.join(args.gen, n)
        generated = os.path.isfile(g)
        s_gen, _, gen_ok = stamps(exe, g, rmx) if generated else (None, None, True)
        if not live_ok or not gen_ok:
            verdict = 'ОШИБКА ПРОБЫ'
        elif not generated:
            verdict = 'НЕТ У ГЕНЕРАТОРА'
        elif s_rmx is None:
            verdict = 'НЕТ КЛЕЙМА МАТРИЦЫ'
        elif s_live != s_gen or s_live != s_rmx:
            verdict = 'РАЗОШЛОСЬ'
        else:
            verdict = 'СОШЛОСЬ'
        if verdict != 'СОШЛОСЬ':
            bad += 1
        rows.append((key, s_live, s_gen, s_rmx, verdict))
        print('%-30s живой %s  генератор %s  матрица %s  %s' % (key, (s_live or '?')[:24], (s_gen or '?')[:24], (s_rmx or 'нет .rmx')[:24], verdict))
    print()
    print('сцен %d: сошлось %d, не сошлось %d' % (len(rows), len(rows) - bad, bad))
    if args.out:
        with io.open(args.out, 'w', encoding='utf-8', newline='') as fh:
            fh.write('scene,stamp_live_in,stamp_generated_in,stamp_rmx,verdict\n')
            for r in rows:
                fh.write(','.join(x or '' for x in r) + '\n')
    return 0 if rows and bad == 0 else 1

if __name__ == '__main__':
    for s in (sys.stdout, sys.stderr):
        try: s.reconfigure(encoding='utf-8', errors='replace')
        except Exception: pass
    sys.exit(main())
