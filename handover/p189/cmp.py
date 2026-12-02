# П186: сравнить два прогона по runs.csv (chi2ndf known/unknown по спектрам), по полям и суммам
# python cmp.py <out_A> <out_B> [--all]
import csv
import glob
import math
import os
import sys
A, B = sys.argv[1], sys.argv[2]
show = '--all' in sys.argv
def ld(d):
    r = {}
    for f in glob.glob(os.path.join(d, '*_spline_runs.csv')):
        with open(f, encoding='utf-8-sig', newline='') as stream:
            for x in csv.DictReader(stream):
                r[x['spectrum']] = x
    return r


def measure(raw):
    if raw == 'ERROR':
        return None, 'ERROR'
    try:
        value = float(raw)
    except (TypeError, ValueError):
        return None, 'некорректный χ²/ndf'
    if not math.isfinite(value):
        return None, 'неконечный χ²/ndf'
    return value, None


a, b = ld(A), ld(B)
same = diff = 0
tot = {'known': [0.0, 0.0], 'unknown': [0.0, 0.0]}
rows = []
excluded = []
for k in sorted(a.keys() & b.keys()):
    x, y = a[k], b[k]
    fa, error_a = measure(x['chi2ndf'])
    fb, error_b = measure(y['chi2ndf'])
    if error_a or error_b:
        excluded.append((k, error_a or 'OK', error_b or 'OK'))
        continue
    tot[x['part']][0] += fa; tot[x['part']][1] += fb
    if x['chi2ndf'] == y['chi2ndf'] and x['gain'] == y['gain'] and x['offset_ch'] == y['offset_ch']:
        same += 1
    else:
        diff += 1
        rows.append((k, x['part'], fa, fb))
print('сопоставлено спектров %d, совпали поля χ²/ndf, gain и offset_ch у %d, расходятся %d'
      % (same + diff, same, diff))
if same + diff == 0:
    print('  нет сопоставимых пар с конечным χ²/ndf')
for label, keys in (('A', a.keys() - b.keys()), ('B', b.keys() - a.keys())):
    if keys:
        print('  только в %s (%d) — %s' % (label, len(keys), ', '.join(sorted(keys))))
if excluded:
    print('  несопоставимых пар %d' % len(excluded))
    for k, error_a, error_b in excluded:
        print('    %s — A %s, B %s' % (k, error_a, error_b))
for part, (base, candidate) in tot.items():
    relative = '%+.3f %%' % (100 * (candidate / base - 1)) if base else '—'
    print('  %-8s Σχ²/ndf %.4f -> %.4f (%s)' % (part, base, candidate, relative))
rows.sort(key=lambda r: (r[3] - r[2]))
for k, p, fa, fb in (rows if show else rows[:6] + rows[-6:]):
    relative = '%+.2f %%' % (100 * (fb / fa - 1)) if fa else '—'
    print('  %-26s %-7s %9.4f -> %9.4f (%s)' % (k, p, fa, fb, relative))
