# -*- coding: utf-8 -*-
# П24: сверка двух каталогов прогона ПО КЛЮЧУ (spectrum + прочие именующие графы), а не по номеру строки —
# чтобы вставка нового спектра (диск) не сдвигала счёт расхождений у соседей. Маска: ms, cpu_ms.
import csv, io, os, sys
sys.stdout.reconfigure(encoding='utf-8')
a, b = sys.argv[1], sys.argv[2]
mask = {'ms', 'cpu_ms'}
KEYS = {'runs': ['spectrum'], 'components': ['spectrum', 'component'], 'anchors': ['spectrum', 'line_kev', 'energy_kev', 'kev', 'nuclide'], 'limits': ['spectrum', 'component', 'nuclide']}
tot = dif = onlya = onlyb = 0
difspec = {}

def files(directory):
    return {os.path.normcase(name): name for name in os.listdir(directory)
            if os.path.normcase(name).endswith('.csv') and os.path.isfile(os.path.join(directory, name))}


def read(path):
    with io.open(path, encoding='utf-8-sig', newline='') as source:
        reader = csv.DictReader(source)
        header = reader.fieldnames or []
        if not header or len(header) != len(set(header)):
            raise ValueError('%s: неверный заголовок CSV' % path)
        rows = list(reader)
        if any(None in row or None in row.values() for row in rows):
            raise ValueError('%s: неверное число столбцов CSV' % path)
    return header, rows


try:
    left, right = files(a), files(b)
except OSError as exc:
    sys.exit(str(exc))
missing = invalid = schemas = 0
if not (left or right):
    print('Нет CSV для сравнения', file=sys.stderr)
    invalid = 1
for file_key in sorted(left.keys() | right.keys()):
    name = left.get(file_key) or right[file_key]
    if file_key not in left or file_key not in right:
        print('MISSING %s (только в %s)' % (name, 'A' if file_key in left else 'B'))
        missing += 1
        continue
    kind = file_key.split('_')[-1][:-4]
    try:
        hdr, ra = read(os.path.join(a, left[file_key]))
        rhs_header, rb = read(os.path.join(b, right[file_key]))
    except (OSError, ValueError, csv.Error) as exc:
        print(exc, file=sys.stderr)
        invalid += 1
        continue
    different_columns = (set(hdr) ^ set(rhs_header)) - mask
    if different_columns:
        print('%s: наборы столбцов отличаются: %s' % (name, ','.join(sorted(different_columns))))
        schemas += 1
    keycols = [c for c in KEYS.get(kind, ['spectrum']) if c in hdr]
    def key(r, i, seen):
        k = tuple(r.get(c, '') for c in keycols)
        n = seen.get(k, 0); seen[k] = n + 1
        return k + (n,)
    sa, sb = {}, {}
    da = {key(r, i, sa): r for i, r in enumerate(ra)}
    db = {key(r, i, sb): r for i, r in enumerate(rb)}
    d = 0
    for k in da:
        if k not in db: onlya += 1; difspec.setdefault(str(k[0]), set()).add(name + ':только в A'); continue
        x, y = dict(da[k]), dict(db[k])
        for m in mask: x.pop(m, None); y.pop(m, None)
        if x != y:
            d += 1
            cols = [c for c in dict.fromkeys((*x, *y)) if x.get(c) != y.get(c)]
            difspec.setdefault(str(k[0]), set()).add(name + ':' + ','.join(cols))
    for k in db:
        if k not in da: onlyb += 1; difspec.setdefault(str(k[0]), set()).add(name + ':только в B')
    tot += len(ra); dif += d
    print('%-34s строк %4d / %4d  расхождений по ключу %d' % (name, len(ra), len(rb), d))
print('ИТОГО строк A %d, расхождений %d, только в A %d, только в B %d (ключи: %s)' % (tot, dif, onlya, onlyb, KEYS))
for s in sorted(difspec):
    print('  %s: %s' % (s, '; '.join(sorted(difspec[s]))[:300]))
sys.exit(int(bool(dif or onlya or onlyb or missing or invalid or schemas)))
