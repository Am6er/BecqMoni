# -*- coding: utf-8 -*-
"""П64 (AMBER29): весь разбор чисел FSA одним движением (после run_shots.ps1).

    python handover/p64-amber29/analyze.py [<D:\\BqMoni_Claude\\p64>]

Порядок: collect_rates по плечам A_noeq / B_noeq / A_eq / A_bg2 → decay_fit по Pb-214, Bi-214
(обе сцены), Pb-212, Ra-226 → bateman (ранние съёмки, торон) → vessels (два сосуда).
Всё пишется в handover/p64-amber29/ (rates/ — копии rates_*.csv, tables/ — своды),
вывод — analysis.txt.
"""
import io
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

from collect_rates import NUCLIDES

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, str(Path(HERE).parents[1] / 'tools' / 'CORPUS' / 'scripts'))
from matrix_install import install_matrices

P = sys.argv[1] if len(sys.argv) > 1 else r'D:\BqMoni_Claude\p64'
OUT = os.path.join(P, 'out')
RATES = os.path.join(HERE, 'rates')
TABLES = os.path.join(HERE, 'tables')
LOG = io.open(os.path.join(HERE, 'analysis.txt'), 'w', encoding='utf-8', newline='\n')
FIT_ARMS = ('A_noeq', 'B_noeq')
ARMS = FIT_ARMS + ('A_eq', 'A_bg2')
FIT_NUCLIDES = ('Pb-214', 'Bi-214', 'Pb-212', 'Ra-226', 'Tl-208', 'Bi-212')


def report_failure(message):
    print(message)
    LOG.write(message + '\n')
    return 1


def run(args, title, output):
    LOG.write('\n### ' + title + '\n$ ' + ' '.join(args) + '\n')
    print('### ' + title)
    env = dict(os.environ, PYTHONIOENCODING='utf-8')
    r = subprocess.run([sys.executable] + args, capture_output=True, text=True, encoding='utf-8', env=env)
    LOG.write(r.stdout)
    if r.stderr:
        LOG.write('[stderr]\n' + r.stderr)
    print(r.stdout)
    if r.returncode != 0:
        print('⛔ код %d: %s' % (r.returncode, r.stderr[-2000:]))
        LOG.write('⛔ код %d\n' % r.returncode)
        return r.returncode
    if not os.path.isfile(output):
        return report_failure('Нет результата этапа «%s»: %s' % (title, os.path.basename(output)))
    return 0


def analyze(rates, tables):
    status = 0
    collected = set()
    tl = os.path.join(HERE, 'timeline.csv')
    for arm in ARMS:
        result = run([os.path.join(HERE, 'collect_rates.py'), rates, arm, tl, tables], 'свод плеча ' + arm,
                     os.path.join(tables, 'activities_%s.csv' % arm))
        if result == 0:
            collected.add(arm)
        status = status or result

    fits_a = set()
    for arm in FIT_ARMS:
        if arm not in collected:
            continue
        for nuc in FIT_NUCLIDES:
            series = os.path.join(tables, 'series_%s_%s.csv' % (nuc, arm))
            if not os.path.isfile(series):
                continue
            fit = os.path.join(tables, 'decay_%s_%s.csv' % (nuc, arm))
            result = run([os.path.join(HERE, 'decay_fit.py'), series, '--label=%s %s' % (nuc, arm),
                          '--out=' + fit], 'фит распада %s (%s)' % (nuc, arm), fit)
            if arm == 'A_noeq' and result == 0:
                fits_a.add(nuc)
            status = status or result

    required = ('Pb-214', 'Bi-214')
    missing = [nuc for nuc in required if nuc not in fits_a]
    if missing:
        result = report_failure('Расчёт Бейтмана пропущен: нет текущего фита A_noeq для ' + ', '.join(missing))
        status = status or result
    else:
        for nuc in required:
            shutil.copy(os.path.join(tables, 'decay_%s_A_noeq.csv' % nuc),
                        os.path.join(tables, 'decay_%s.csv' % nuc))
        bateman = os.path.join(tables, 'bateman_A_noeq.csv')
        result = run([os.path.join(HERE, 'bateman.py'), os.path.join(tables, 'activities_A_noeq.csv'), tables,
                      '--out=' + bateman], 'Бейтман, ранние съёмки (A_noeq)', bateman)
        status = status or result

    if collected.issuperset(FIT_ARMS):
        vessels = os.path.join(tables, 'vessels.csv')
        result = run([os.path.join(HERE, 'vessels.py'), os.path.join(P, 'spectra_ab'), tables,
                      '--out=' + vessels], 'два сосуда', vessels)
        status = status or result
    return status


def main():
    with LOG, tempfile.TemporaryDirectory(prefix='.p64-analysis-', dir=HERE) as work:
        current_rates = os.path.join(work, 'rates')
        tables = os.path.join(work, 'tables')
        try:
            rates = sorted(f for f in os.listdir(OUT) if f.startswith('rates_') and f.endswith('.csv'))
            if not rates:
                return report_failure('В текущем прогоне нет rates_*.csv: ' + OUT)
            os.mkdir(current_rates)
            os.mkdir(tables)
            for f in rates:
                shutil.copy2(os.path.join(OUT, f), current_rates)
        except OSError as error:
            return report_failure('Не удалось прочитать результаты текущего прогона П64: ' + str(error))
        status = analyze(current_rates, tables)
        if status != 0:
            return status
        try:
            os.makedirs(RATES, exist_ok=True)
            os.makedirs(TABLES, exist_ok=True)
            published = {f for f in os.listdir(tables) if f.endswith('.csv')}
            optional = {'ratio_BiPb_%s.csv' % arm for arm in ARMS}
            optional.update('series_%s_%s.csv' % (nuc, arm) for arm in ARMS for nuc in NUCLIDES)
            optional.update('decay_%s_%s.csv' % (nuc, arm) for arm in FIT_ARMS for nuc in FIT_NUCLIDES)
            pairs = [(os.path.join(current_rates, f), os.path.join(RATES, f)) for f in rates]
            pairs += [(os.path.join(tables, f), os.path.join(TABLES, f)) for f in sorted(published)]
            install_matrices(pairs, remove=[os.path.join(TABLES, f) for f in sorted(optional - published)])
        except OSError as error:
            return report_failure('Не удалось сохранить результаты П64: ' + str(error))
        LOG.write('скопировано rates_*.csv: %d\n' % len(rates))
        return 0


if __name__ == '__main__':
    sys.exit(main())
