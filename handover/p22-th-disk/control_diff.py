# -*- coding: utf-8 -*-
"""Положительный контроль П22: прогон `out_p22_disk` против базы `out_rev18_mini`
СТРОКА В СТРОКУ по `*_spline_runs.csv` и `*_spline_components.csv`, без столбцов
времени (`ms`, `cpu_ms`). Печатает расхождения поимённо; диск (`AS80_Th232Medal`)
ожидаемо расходится (был ERROR без геометрии) и печатается отдельно.

    python handover/p22-th-disk/control_diff.py [база] [плечо]
"""
import csv
import glob
import os
import sys

if hasattr(sys.stdout, 'reconfigure'):
    sys.stdout.reconfigure(encoding='utf-8')

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
BASE = sys.argv[1] if len(sys.argv) > 1 else os.path.join(ROOT, 'tools', 'pie', 'out_rev18_mini')
ARM = sys.argv[2] if len(sys.argv) > 2 else os.path.join(ROOT, 'tools', 'pie', 'out_p22_disk')
SKIP = {'ms', 'cpu_ms'}
NEW = {'AS80_Th232Medal'}


def rows(d, suffix):
    out = {}
    columns = None
    for path in sorted(glob.glob(os.path.join(glob.escape(d), '*_spline_%s.csv' % suffix))):
        with open(path, encoding='utf-8-sig', newline='') as source:
            reader = csv.DictReader(source)
            fields = reader.fieldnames or []
            if 'spectrum' not in fields or len(fields) != len(set(fields)):
                raise ValueError('%s: неверный заголовок CSV' % path)
            current_columns = set(fields) - SKIP
            if columns is None:
                columns = current_columns
            elif columns != current_columns:
                raise ValueError('%s: столбцы отличаются от других файлов %s: %s'
                                 % (path, suffix, ', '.join(sorted(columns ^ current_columns))))
            for row in reader:
                if None in row or None in row.values():
                    raise ValueError('%s:%d: неверное число столбцов CSV' % (path, reader.line_num))
                key = (row['spectrum'], row.get('component', ''), row.get('kind', ''))
                out.setdefault(key, []).append(row)
    return out, columns or set()


def compare(suffix):
    a, columns_a = rows(BASE, suffix)
    b, columns_b = rows(ARM, suffix)
    common = a.keys() & b.keys()
    failed = not common or columns_a != columns_b
    if not common:
        print('%s: нет общих строк для контроля' % suffix)
    for label, columns in (('базе', columns_a - columns_b), ('плече', columns_b - columns_a)):
        if columns:
            print('%s: столбцы только в %s: %s' % (suffix, label, ', '.join(sorted(columns))))
    same = diff = 0
    only_a = sorted(set(a) - set(b))
    only_b = sorted(set(b) - set(a))
    for k in sorted(common):
        ra, rb = a[k], b[k]
        columns = dict.fromkeys(column for row in ra + rb for column in row if column not in SKIP)
        differences = [column for column in columns if any(x.get(column) != y.get(column) for x, y in zip(ra, rb))]
        if len(ra) != len(rb):
            differences.append('число строк')
        if not differences:
            same += 1
        else:
            diff += 1
            failed |= k[0] not in NEW
            tag = '(диск, ожидаемо)' if k[0] in NEW else '⛔ КОНТРОЛЬ РАЗОШЁЛСЯ'
            print('  %s %s: %s' % (tag, k[0] + (' ' + k[1] if k[1] else ''), ', '.join(differences[:8])))
    print('%s: совпало %d, разошлось %d, только в базе %d, только в плече %d'
          % (suffix, same, diff, len(only_a), len(only_b)))
    for k in only_b:
        print('  только в плече: %s %s %s %s' % (k[0], k[1], k[2], '(диск, ожидаемо)' if k[0] in NEW else '⛔'))
    for k in only_a:
        print('  только в базе: %s %s %s ⛔' % k)
    return failed or bool(only_a) or any(k[0] not in NEW for k in only_b)


try:
    results = [compare(suffix) for suffix in ('runs', 'components')]
except (OSError, ValueError, csv.Error) as exc:
    print(exc, file=sys.stderr)
    sys.exit(1)
sys.exit(int(any(results)))
