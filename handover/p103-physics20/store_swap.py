# -*- coding: utf-8 -*-
r"""П103 (физика 20) — перенос склада полосы в живой склад. Образец — П97 store_swap.py.

  python store_swap.py verify_before  -- живой склад = снимок D:\BqMoni_Claude\p103\store_backup (49 .rmx, 49 .in, response/ 49)
  python store_swap.py swap           -- D:\BqMoni_Claude\p103\store\*.rmx (49, phys=20, блок Q_k) -> живой склад по ключам
                                         и response/<guid>.rmx в одной установке с откатом
  python store_swap.py verify_after   -- 49 живых .rmx = склад полосы по sha256; множество sha256 response/ = множеству
                                         по ключам; формат 9 и phys=20 у всех; блок Q_k у всех

Ничего не добавляется: ключи те же, guid от имени сцены тот же, сирот не остаётся. Точка — разделитель, newline=''.
"""
import hashlib
import io
import os
import shutil
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import rmx_qk  # noqa: E402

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
STORE = r'D:\BqMoni_Claude\p103\store'
BACKUP = r'D:\BqMoni_Claude\p103\store_backup'
ART = r'D:\BqMoni_Claude\p103\art'
N = 49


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
        bad += len(diff)
        if len(live) != N:
            bad += 1
    print(u'ЖИВОЙ СКЛАД = СНИМОК' if bad == 0 else u'⛔ РАСХОЖДЕНИЯ: %d' % bad)
    return 0 if bad == 0 else 1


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
        if m['format'] != 9 or not m['stamp'].startswith('phys=20;') or not m['qk'] or len(m['qk']) != m['nodes']:
            print(u'⛔ %s: формат %d, клеймо %s, узлов Q_k %d из %d — не переношу'
                  % (f, m['format'], m['stamp'][:12], len(m['qk'] or []), m['nodes']))
            return 1
    corpus = os.path.dirname(LIVE)
    response = os.path.join(LIVE, 'response')
    try:
        rows = mx_swap.read_scene_index(corpus)
        expected = {row['geometry'] for row in rows}
        if {os.path.normcase(key) for key in expected} != {os.path.normcase(name[:-4]) for name in src}:
            raise OSError(u'ключи склада полосы и index.csv не совпадают')
        response_pairs = mx_swap.plan_response(STORE, response, expected, mx_swap.key_to_guid(rows, corpus))
        write_list(live_before, os.path.join(ART, 'live_store_before_swap_sha256.txt'))
        write_list(listing(response, '.rmx'), os.path.join(ART, 'live_response_before_swap_sha256.txt'))
        os.makedirs(response, exist_ok=True)
    except OSError as error:
        print(u'⛔ %s' % error, file=sys.stderr)
        return 1

    key_pairs = [(os.path.join(STORE, name), os.path.join(LIVE, name), shutil.copy2) for name in sorted(src)]
    pairs = key_pairs + response_pairs
    hashes = {os.path.normcase(name): digest for name, digest in src.items()}

    def installed_matches():
        return all(sha(target) == hashes[os.path.normcase(os.path.basename(source))]
                   for source, target, *_ in pairs)

    if not install_with_diagnostics(pairs, verify=installed_matches):
        return 1
    print(u'перенесено: %d по ключам, %d response' % (len(key_pairs), len(response_pairs)))
    return 0


def verify_after():
    src = listing(STORE, '.rmx')
    live = listing(LIVE, '.rmx')
    resp = listing(os.path.join(LIVE, 'response'), '.rmx')
    diff = [f for f in src if live.get(f) != src[f]]
    print(u'живых .rmx %d, = складу полосы по sha256: %d, расхождений %d' % (len(live), len(src) - len(diff), len(diff)))
    print(u'response/: %d; множество sha256 response = множеству по ключам: %s'
          % (len(resp), 'ДА' if set(resp.values()) == set(live.values()) else 'НЕТ'))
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
    ok = (len(diff) == 0 and set(resp.values()) == set(live.values()) and fmts == {9: N}
          and phys == {'phys=20': N} and noqk == 0 and len(resp) == N)
    print(u'ПЕРЕНОС ПРИНЯТ' if ok else u'⛔ ПЕРЕНОС НЕ ПРИНЯТ')
    return 0 if ok else 1


if __name__ == '__main__':
    cmd = sys.argv[1] if len(sys.argv) > 1 else ''
    sys.exit({'verify_before': verify_before, 'swap': swap, 'verify_after': verify_after}.get(cmd, lambda: 2)())
