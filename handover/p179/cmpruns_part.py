# сравнение двух прогонов по chi2ndf, часть known/unknown; печать: изменилось, суммы, лучше/хуже, все строки
import csv
import glob
import math
import os
import sys


def load(d, part):
    out = {}
    for f in glob.glob(os.path.join(d, '*_runs.csv')):
        with open(f, encoding='utf-8-sig', newline='') as stream:
            for r in csv.DictReader(stream):
                if r['part'] == part:
                    out[r['spectrum']] = r['chi2ndf']
    return out


def score(raw):
    try:
        value = float(raw)
    except (TypeError, ValueError):
        return None
    return value if math.isfinite(value) else None


part = sys.argv[3] if len(sys.argv) > 3 else 'known'
a = load(sys.argv[1], part)
b = load(sys.argv[2], part)
pairs = []
invalid = []
for name, raw_a in a.items():
    if name not in b:
        continue
    raw_b = b[name]
    va, vb = score(raw_a), score(raw_b)
    if va is None or vb is None:
        invalid.append((name, raw_a, raw_b))
    else:
        pairs.append((name, va, vb))

changed = [(name, va, vb) for name, va, vb in pairs if abs(vb - va) > 1e-9]
better = sum(vb < va for _, va, vb in changed)
worse = len(changed) - better
print(f'part={part} n={len(pairs)} changed={len(changed)} better={better} worse={worse} '
      f'sumA={sum(va for _, va, _ in pairs):.4f} sumB={sum(vb for _, _, vb in pairs):.4f} '
      f'delta={sum(vb - va for _, va, vb in pairs):+.4f}')
if not pairs:
    print('нет сопоставимых пар с конечным χ²/ndf')
for label, keys in (('A', a.keys() - b.keys()), ('B', b.keys() - a.keys())):
    if keys:
        print(f'только в {label}: {sorted(keys)}')
for name, raw_a, raw_b in invalid:
    print(f'{name} — нет сопоставимого χ²/ndf, A={raw_a!r}, B={raw_b!r}')
for name, va, vb in sorted(changed, key=lambda row: -(row[2] - row[1])):
    relative = f'{100 * (vb / va - 1):+7.2f}%' if va else '—'
    print(f'{name:28s} {va:9.4f} {vb:9.4f} {vb-va:+8.4f} {relative}')
