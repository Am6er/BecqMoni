# -*- coding: utf-8 -*-
# П8: сверка двух каталогов прогона строка в строку; у runs.csv столбцы времени (ms, cpu_ms) маскируются.
import csv, io, os, sys
a, b = sys.argv[1], sys.argv[2]
mask = set(sys.argv[3].split(',')) if len(sys.argv) > 3 else {'ms', 'cpu_ms'}
tot = 0; dif = 0; cols = {}

def files(directory):
    return {os.path.normcase(name): name for name in os.listdir(directory)
            if os.path.isfile(os.path.join(directory, name))}


def read(path):
    with io.open(path, encoding='utf-8-sig', newline='') as source:
        rows = list(csv.reader(source))
    if not rows or not rows[0]:
        raise ValueError('%s: нет заголовка' % path)
    return rows


try:
    left, right = files(a), files(b)
except OSError as exc:
    sys.exit(str(exc))
missing = invalid = 0
if not (left or right):
    print('Нет файлов для сравнения', file=sys.stderr)
    invalid = 1
for key in sorted(left.keys() | right.keys()):
    name = left.get(key) or right[key]
    if key not in left or key not in right:
        print('MISSING %s (только в %s)' % (name, 'A' if key in left else 'B'))
        missing += 1
        continue
    try:
        ra = read(os.path.join(a, left[key]))
        rb = read(os.path.join(b, right[key]))
    except (OSError, ValueError, csv.Error) as exc:
        print(exc, file=sys.stderr)
        invalid += 1
        continue
    hdr = ra[0]
    if set(hdr) != set(rb[0]):
        print('%s: наборы столбцов отличаются: %s' % (name, ','.join(sorted(set(hdr) ^ set(rb[0])))))
    d = 0
    for i in range(max(len(ra), len(rb))):
        xa = ra[i] if i < len(ra) else None
        xb = rb[i] if i < len(rb) else None
        if xa is None or xb is None:
            d += 1; continue
        if key.endswith('_runs.csv') and i > 0:
            for k, h in enumerate(hdr):
                if h in mask and k < len(xa) and k < len(xb):
                    xa = list(xa); xb = list(xb); xa[k] = xb[k] = '*'
        if xa != xb:
            d += 1
            for k in range(max(len(xa), len(xb))):
                va = xa[k] if k < len(xa) else None; vb = xb[k] if k < len(xb) else None
                if va != vb:
                    h = hdr[k] if k < len(hdr) else str(k)
                    cols[(name, h)] = cols.get((name, h), 0) + 1
    tot += len(ra); dif += d
    print('%-34s строк %4d / %4d  расхождений %d' % (name, len(ra), len(rb), d))
print('ИТОГО строк %d, расхождений %d (маска: %s)' % (tot, dif, ','.join(sorted(mask))))
for k, v in sorted(cols.items()):
    print('  столбец %s / %s: %d строк' % (k[0], k[1], v))
sys.exit(int(bool(dif or missing or invalid)))
