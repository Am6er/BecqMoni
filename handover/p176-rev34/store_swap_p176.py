# -*- coding: utf-8 -*-
r"""П176 (28.09.2026, физика 24, формат 10) — перенос склада П161 в живой склад. Копия П140 store_swap_p140.py.

  python handover/p176-rev34/store_swap_p176.py verify_before
        живой склад = снимок D:\BqMoni_Claude\p161\store_backup (rev33, физика 23; снят П161 24.09.2026)
  python handover/p176-rev34/store_swap_p176.py swap
        D:\BqMoni_Claude\p161\store\*.rmx (49, формат 10, phys=24, блок Q_k полон) -> живой склад по ключам,
        и response/<guid>.rmx по index.csv в одной установке с откатом
  python handover/p176-rev34/store_swap_p176.py verify_after

Сцены .in склада П161 = живым после слияния (сверено cmp 49 из 49 до переноса), index.csv тот же.
Разделитель дробной части — точка, newline=''.
"""
import hashlib
import io
import os
import shutil
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), 'p140-night'))
import rmx_qk  # noqa: E402

# The archive is also launched with python -I from outside the repository.
sys.path.insert(0, os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..', 'tools', 'CORPUS', 'scripts')))
import mx_swap  # noqa: E402
from matrix_install import install_with_diagnostics  # noqa: E402

for _s in (sys.stdout, sys.stderr):
    try:
        _s.reconfigure(encoding='utf-8', errors='replace')
    except (AttributeError, ValueError):
        pass

ROOT = r'C:\Users\moroz\source\repos\BQ Eng res .NET 4.8'
LIVE = os.path.join(ROOT, 'tools', 'CORPUS', 'corpus', 'geometries')
STORE = r'D:\BqMoni_Claude\p161\store'
BACKUP = r'D:\BqMoni_Claude\p161\store_backup'
ART = r'D:\BqMoni_Claude\p176\art'
N = 49
FORMAT = 10
PHYS = 'phys=24'


def sha(path):
    h = hashlib.sha256()
    with open(path, 'rb') as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b''):
            h.update(chunk)
    return h.hexdigest()


def files(d, ext):
    return sorted(f for f in os.listdir(d) if f.lower().endswith(ext)) if os.path.isdir(d) else []


def listing(d, ext):
    return dict((f, sha(os.path.join(d, f))) for f in files(d, ext))


def write_list(rows, path):
    with io.open(path, 'w', encoding='utf-8', newline='') as fh:
        for f in sorted(rows):
            fh.write(u'%s  %s\n' % (rows[f], f))


def verify_before():
    bad = 0
    for ext, sub in (('.rmx', ''), ('.in', ''), ('.rmx', 'response')):
        live = listing(os.path.join(LIVE, sub), ext)
        bk = listing(os.path.join(BACKUP, sub), ext)
        diff = [f for f in set(live) | set(bk) if live.get(f) != bk.get(f)]
        print(u'%-10s %-4s живой %d, снимок %d, расхождений %d' % (sub or 'склад', ext, len(live), len(bk), len(diff)))
        if diff:
            print(u'   %s' % sorted(diff)[:8])
        if ext == '.rmx':
            bad += len(diff)
            if len(live) != N:
                bad += 1
    print(u'ЖИВЫЕ RMX = СНИМОК' if bad == 0 else u'⛔ РАСХОЖДЕНИЯ RMX: %d' % bad)
    print(u'⚠ сцены .in В СНИМКЕ — rev33; если слияние их меняло, расхождение по .in'
          u' ОЖИДАЕМО и отказом не считается (отказ — только .rmx и response/).')
    return 0 if bad == 0 else 1


def response_installation(src):
    response = os.path.join(LIVE, 'response')
    corpus = os.path.dirname(LIVE)
    rows = mx_swap.read_scene_index(corpus)
    expected = {row['geometry'] for row in rows}
    if {os.path.normcase(key) for key in expected} != {os.path.normcase(name[:-4]) for name in src}:
        raise OSError(u'ключи склада полосы и index.csv не совпадают')
    return mx_swap.plan_response(STORE, response, expected, mx_swap.key_to_guid(rows, corpus))


def swap():
    src = listing(STORE, '.rmx')
    if len(src) != N:
        print(u'⛔ в складе полосы %d .rmx, ждали %d' % (len(src), N))
        return 1
    live_before = listing(LIVE, '.rmx')
    if set(src) != set(live_before):
        print(u'⛔ имена не совпадают: только в складе полосы %s, только в живом %s'
              % (sorted(set(src) - set(live_before)), sorted(set(live_before) - set(src))))
        return 1
    for f in sorted(src):
        m = rmx_qk.read(os.path.join(STORE, f))
        if m['format'] != FORMAT or not m['stamp'].startswith(PHYS + ';') \
                or not m['qk'] or len(m['qk']) != m['nodes']:
            print(u'⛔ %s: формат %d, клеймо %s, узлов Q_k %d из %d — не переношу'
                  % (f, m['format'], m['stamp'][:12], len(m['qk'] or []), m['nodes']))
            return 1
    response = os.path.join(LIVE, 'response')
    try:
        response_pairs = response_installation(src)
        write_list(live_before, os.path.join(ART, 'live_store_before_swap_sha256.txt'))
        write_list(listing(response, '.rmx'),
                   os.path.join(ART, 'live_response_before_swap_sha256.txt'))
        os.makedirs(response, exist_ok=True)
    except OSError as error:
        print(u'⛔ %s' % error, file=sys.stderr)
        return 1

    keys = [(os.path.join(STORE, name), os.path.join(LIVE, name), shutil.copy2)
            for name in sorted(src)]
    pairs = keys + response_pairs

    hashes = {os.path.normcase(name): digest for name, digest in src.items()}

    def installed_matches():
        return all(sha(target) == hashes[os.path.normcase(os.path.basename(source))]
                   for source, target, *_ in pairs)

    if not install_with_diagnostics(pairs, copy=shutil.copyfile, verify=installed_matches):
        return 1
    print(u'перенесено: %d по ключам, %d response' % (len(keys), len(response_pairs)))
    return 0


def verify_after():
    src = listing(STORE, '.rmx')
    live = listing(LIVE, '.rmx')
    resp = listing(os.path.join(LIVE, 'response'), '.rmx')
    try:
        pairs = response_installation(src)
    except OSError as error:
        print(u'⛔ %s' % error, file=sys.stderr)
        return 1
    diff = sorted(name for name in src.keys() | live.keys() if src.get(name) != live.get(name))
    print(u'живых .rmx %d, = складу полосы по sha256: %d, расхождений %d'
          % (len(live), sum(live.get(name) == digest for name, digest in src.items()), len(diff)))

    source_hashes = {os.path.normcase(name): digest for name, digest in src.items()}
    expected_response = {os.path.normcase(os.path.basename(target)): source_hashes[os.path.normcase(os.path.basename(source))]
                         for source, target in pairs}
    actual_response = {os.path.normcase(name): digest for name, digest in resp.items()}
    response_diff = sorted(name for name in actual_response.keys() | expected_response.keys()
                           if actual_response.get(name) != expected_response.get(name))
    print(u'response/: %d; расхождения по GUID и sha256: %d' % (len(resp), len(response_diff)))
    for name in response_diff:
        print(u'   %s: ожидается %s, фактически %s'
              % (name, expected_response.get(name, u'нет'), actual_response.get(name, u'нет')))
    fmts = {}
    phys = {}
    noqk = 0
    for f in sorted(live):
        m = rmx_qk.read(os.path.join(LIVE, f))
        fmts[m['format']] = fmts.get(m['format'], 0) + 1
        p = m['stamp'].split(';')[0]
        phys[p] = phys.get(p, 0) + 1
        if not m['qk'] or len(m['qk']) != m['nodes']:
            noqk += 1
    print(u'форматы живых: %s; клейма: %s; без блока Q_k: %d' % (fmts, phys, noqk))
    write_list(live, os.path.join(ART, 'live_store_after_swap_sha256.txt'))
    write_list(resp, os.path.join(ART, 'live_response_after_swap_sha256.txt'))
    ok = (not diff and not response_diff and fmts == {FORMAT: N}
          and phys == {PHYS: N} and noqk == 0 and len(resp) == N)
    print(u'ПЕРЕНОС ПРИНЯТ' if ok else u'⛔ ПЕРЕНОС НЕ ПРИНЯТ')
    return 0 if ok else 1


if __name__ == '__main__':
    cmd = sys.argv[1] if len(sys.argv) > 1 else ''
    sys.exit({'verify_before': verify_before, 'swap': swap, 'verify_after': verify_after}
             .get(cmd, lambda: 2)())
