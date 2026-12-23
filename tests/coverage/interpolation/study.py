"""Reproducible comparison on positive, in-domain peak efficiencies only."""
import csv
import hashlib
import io
import subprocess
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parents[3]
WORK = Path(sys.argv[1]).resolve()
OUT = WORK / 'report'
OUT.mkdir(exist_ok=True)
SEED = 271402
methods = ['A', 'B', 'C', 'D']
jobs, curves, manifest = [], {}, []


def add_curve(group, name, path, pairs, index):
    unique = tuple(sorted((e, v) for e, v in pairs if 40 <= e <= 3000))
    if len(unique) < 4 or any(unique == c[2] for c in curves.values()):
        return
    x, y = np.array(unique).T
    assert np.all(np.diff(x) > 0) and np.all((0 < y) & (y <= 1))
    curves[name] = (group, x, unique)
    manifest.append([group, name, path.relative_to(ROOT).as_posix(), index, len(x),
                     x[0], x[-1], hashlib.sha256(path.read_bytes()).hexdigest()])


def get_curves():
    for name, path in [('RC-103', ROOT / 'BecquerelMonitor/config/device/RC-103.xml'),
                       ('RC-110', ROOT / 'handover/amber269/rc110b_60_dev.xml'),
                       ('AS80', ROOT / 'tools/fsa_showcase/config/device/Atom Spectra 80x80.xml'),
                       ('ASN16', next((ROOT / 'tools/fsa_showcase/config/device').glob('1.Atom Spectra Nano*.xml')))]:
        for i, c in enumerate(ET.parse(path).iter('Curve'), 1):
            pairs = [(float(p.findtext('Energy')), float(p.findtext('Efficiency'))) for p in c]
            add_curve('BM', name if name.startswith('RC') else f'{name}-{i}', path, pairs, i)
    for path in sorted((ROOT / 'tools/interspec/gadras').glob('*/Efficiency.csv')):
        if path.parent.name.startswith(('NaI ', 'LaBr ')):
            with path.open(encoding='utf-8-sig') as file:
                rows = list(csv.reader(file))[2:]
            add_curve('GADRAS', path.parent.name, path, [(float(r[0]), float(r[1])/100) for r in rows], 1)
    path = ROOT / 'tools/effmaker/lsrm_points.csv'
    groups = defaultdict(list)
    with path.open(encoding='utf-8-sig') as file:
        for r in csv.DictReader(file):
            if r['used'] == '1':
                groups[r['section']].append((float(r['E_keV']), float(r['eps'])))
    for i, points in enumerate(groups.values(), 1):
        add_curve('LSRM', f'LSRM-{i:02d}', path, points, i)


def job(kind, group, name, x, y, e, truth=None, phase=""):
    e = np.atleast_1d(e)
    assert e.min() >= x[0] and e.max() <= x[-1]
    jobs.append((kind, group, name, x, y, e, truth, phase))


def schedule():
    for name, (group, x, pairs) in curves.items():
        y = np.array(pairs)[:, 1]
        job('nodes', group, name, x, y, x, y)
        for i in range(1, len(x)-1):
            job('loo', group, name, np.delete(x, i), np.delete(y, i), x[i], [y[i]])
        for step in (2, 4, 8):
            # Shift the kept indices through all phases. Always keep both endpoints.
            for phase in range(step):
                keep = np.arange(len(x)) % step == phase
                keep[0] = keep[-1] = True
                job('step'+str(step), group, name, x[keep], y[keep], x[~keep], y[~keep], phase)
        grid = np.arange(np.ceil(x.min()), np.floor(x.max())+1)
        job('grid', group, name, x, y, grid)
        if name == 'RC-103':
            lines = np.array([59.54, 121.78, 209, 356.01, 511, 600, 661.657, 1173.23, 1332.49, 1460.82, 2614.51])
            job('lines', group, name, x, y, lines)
    grid = np.arange(100., 1001.)
    job('analytic', 'model', 'two', np.array([100., 1000.]), np.array([.2, .02]), grid, 20/grid)
    # Independent analytic functions. Uniform weight per keV, no extrapolation.
    grid = np.arange(40., 3001.)
    x = np.array([40., 60., 100., 150., 250., 400., 660., 1000., 1500., 2200., 3000.])
    functions = dict(constant=lambda e: np.full_like(e, 0.1), power=lambda e: 20/e,
                     linear=lambda e: 0.2-0.00005*e,
                     peak=lambda e: 0.4*np.exp(-((90/e)**2))/(1+(e/290)**1.4))
    for name, fn in functions.items():
        job('analytic', 'model', name, x, fn(x), grid, fn(grid))
    rng = np.random.default_rng(SEED)
    for i in range(300):
        sigma = 0.03
        y = functions['peak'](x)*np.exp(rng.normal(-sigma**2/2, sigma, size=x.size))
        job('noise', 'model', str(i), x, y, grid[::10], functions['peak'](grid[::10]))


def write_csv(name, header, rows):
    with (OUT/name).open('w', encoding='utf-8-sig', newline='') as f:
        writer = csv.writer(f)
        writer.writerow(header)
        writer.writerows(rows)


def run():
    def numbers(a):
        return ','.join(format(v, '.17g') for v in a)
    text = ''.join('\t'.join(map(numbers, j[3:6]))+'\n' for j in jobs)
    proc = subprocess.run([WORK/'bin/Compare.exe'], input=text, stdout=subprocess.PIPE,
                          text=True, timeout=180, check=True, cwd=WORK/'bin')
    values = np.loadtxt(io.StringIO(proc.stdout), delimiter=',')
    assert np.all(np.isfinite(values)) and np.all(values > 0)
    rows, results = [], {}
    start = 0
    for kind, group, name, x, y, e, truth, phase in jobs:
        part = values[start:start+len(e)]
        start += len(e)
        pred = part[:, :4]
        if kind == 'nodes':
            # 5e-12 relative tolerance covers log/exp and printed-double conversion.
            np.testing.assert_allclose(pred, np.broadcast_to(truth[:, None], pred.shape), rtol=5e-12, atol=0)
        if kind == 'analytic':
            if name in ('power', 'two', 'constant'):
                np.testing.assert_allclose(pred[:, [0, 2]], np.broadcast_to(truth[:, None], (len(e), 2)), rtol=5e-12)
            if name in ('linear', 'constant'):
                np.testing.assert_allclose(pred[:, [1, 3]], np.broadcast_to(truth[:, None], (len(e), 2)), rtol=5e-12)
        i = np.clip(np.searchsorted(x, e), 1, len(x)-1)
        low, high = np.minimum(y[i-1], y[i]), np.maximum(y[i-1], y[i])
        assert np.all(pred >= low[:, None]*(1-5e-12)) and np.all(pred <= high[:, None]*(1+5e-12))
        if kind not in ('loo', 'step2', 'step4', 'step8'):
            results[kind, name] = (e, pred, truth, part[:, 4])
        if kind in ('grid', 'noise', 'nodes'):
            continue
        for k, energy in enumerate(e):
            rows.append([kind, group, name, energy, truth[k] if truth is not None else '',
                         *pred[k], part[k, 4], x[i[k]-1], x[i[k]], phase])
    assert start == len(values)
    write_csv('sources.csv', ['group', 'name', 'source', 'index', 'n', 'min', 'max', 'sha256'], manifest)
    write_csv('predictions.csv', ['sample', 'group', 'name', 'energy_keV', 'reference', *methods,
                                  'dose_factor', 'left_keV', 'right_keV', 'phase'], rows)
    print(len(manifest), 'curves', start, 'energies checked')
    return rows, results


get_curves()
schedule()
rows, results = run()

def describe():
    stats, doses, deviations, by_curve = [], [], [], []
    def metrics(mode, family, sample, name=''):
        eps = np.array([s[5:9] for s in sample])
        truth = np.array([s[4] for s in sample])[:, None]
        delta = (eps / truth - 1)*100
        ae = np.abs(delta)
        inv = (truth/eps-1)*100
        for i, method in enumerate(methods):
            record = [mode, family, name, method, len(sample), delta[:, i].mean(), ae[:, i].mean(),
                      *np.percentile(ae[:, i], [50, 95, 100]), *np.percentile(np.abs(inv[:, i]), [50, 95])]
            (by_curve if name else stats).append(record)

    for mode in ('loo', 'step2', 'step4', 'step8'):
        for family in ('BM', 'GADRAS', 'LSRM'):
            sample = [s for s in rows if s[0] == mode and s[1] == family]
            if sample:
                metrics(mode, family, sample)
                for name in sorted(set(s[2] for s in sample)):
                    metrics(mode, family, [s for s in sample if s[2] == name], name)
            if mode == 'loo':
                for lo, hi in [(40, 100), (100, 500), (500, 3001)]:
                    subset = [s for s in sample if lo <= s[3] < hi]
                    if subset:
                        metrics(f'{lo}-{hi}', family, subset)
    for name in ('constant', 'two', 'power', 'linear', 'peak'):
        metrics(name, 'model', [s for s in rows if s[0] == 'analytic' and s[2] == name])
    noise = [results['noise', str(i)] for i in range(300)]
    metrics('noise', 'model', [[None]*4 + [v, *p] for e, pred, t, factor in noise for v, p in zip(t, pred)])
    for name in curves:
        e, pred, _, factor = results['grid', name]
        delta = (pred / pred[:, 0:1]-1)*100
        for i, m in enumerate(methods):
            k = np.argmax(abs(delta[:, i]))
            deviations.append([name, m, e[k], delta[k, i], np.percentile(abs(delta[:, i]), 95)])
    # With equal incident fluence at each energy, counts are proportional to true efficiency.
    # Geometry and unit factors cancel in these ratios, which are not full FSA or dose reconstructions.
    for name in ('two', 'power', 'linear', 'peak'):
        e, pred, truth, h = results['analytic', name]
        for label, weight in [('uniform', np.ones_like(e)), ('low', np.exp(-e/150)),
                              ('high', (e/e.max())**2)]:
            ratio = truth[:, None] / pred
            effect = (np.average(ratio, axis=0, weights=weight*h)-1)*100
            doses.append([name, label, *effect])
    header = ['mode', 'group', 'curve', 'method', 'n', 'bias_pct', 'mae_pct', 'median_abs_pct',
              'p95_abs_pct', 'max_abs_pct', 'inverse_median_abs_pct', 'inverse_p95_abs_pct']
    write_csv('metrics.csv', header, stats)
    write_csv('by_curve.csv', header, by_curve)
    write_csv('difference_vs_fsa.csv', ['name', 'method', 'energy_max', 'signed_max_pct', 'p95_abs_pct'], deviations)
    write_csv('weighted.csv', ['shape', 'weight', *methods], doses)
    return {(r[0], r[1], r[3]): r for r in stats}


stats = describe()

# Static scientific figures. Use a single legend and the same colour per method throughout.
import matplotlib
matplotlib.use('Agg')
import matplotlib.pyplot as plt
from matplotlib.lines import Line2D
from matplotlib.ticker import FixedLocator, FuncFormatter, NullLocator

colors = ['#1555A0', '#CE561A', '#00816E', '#8650A7']
labels = ['A   FSA · log–log', 'B   Доза · кубическая', 'C   Кубическая log–log', 'D   Линейная']
ink = '#142B43'
plt.rcParams.update({'font.family': 'DejaVu Sans', 'font.size': 11, 'text.color': ink, 'axes.labelcolor': ink,
                     'xtick.color': '#46596C', 'ytick.color': '#46596C', 'axes.spines.top': False,
                     'axes.spines.right': False, 'axes.edgecolor': '#BBCBD7', 'axes.titleweight': 'bold',
                     'axes.titlelocation': 'left', 'axes.titlepad': 11, 'axes.axisbelow': True})
def fmt(n, digits=2):
    return f'{n:.{digits}f}'.replace('.', ',')


def figure(title, subtitle, height=7.6):
    fig = plt.figure(figsize=(12, height), facecolor='white')
    fig.text(.073, .93, title, size=20, weight='bold')
    fig.text(.073, .878, subtitle, color='#415B72', size=12)
    artists = [Line2D([0], [0], color=c, lw=3, label=t) for c, t in zip(colors, labels)]
    fig.legend(handles=artists, ncol=4, frameon=False, loc='upper left', bbox_to_anchor=(.064, .85),
               columnspacing=1.6, fontsize=11)
    return fig


def save(fig, name, footer):
    fig.text(.073, .033, footer, color='#475E70', size=10.4)
    fig.savefig(OUT/(name+'.png'), dpi=160)
    plt.close(fig)


def energy_axis(ax, ticks):
    ax.set_xscale('log')
    ax.set_xlim(ticks[0], ticks[-1])
    ax.xaxis.set_major_locator(FixedLocator(ticks))
    ax.xaxis.set_major_formatter(FuncFormatter(lambda x, _: f'{x:g}'))
    ax.xaxis.set_minor_locator(NullLocator())
    ax.grid(color='#e1e9ef', linewidth=.85)


def figures():
    fig = figure('Какая ошибка остаётся при пропуске одной точки',
                 'Каждый внутренний узел предсказан по остальным. Ошибка эффективности в %, меньше — лучше.', 7)
    axes = fig.subplots(1, 3)
    fig.subplots_adjust(left=.077, right=.965, bottom=.185, top=.685, wspace=.34)
    for ax, family, title in zip(axes, ['BM', 'GADRAS', 'LSRM'], ['BecqMoni', 'GADRAS', 'ЛСРМ']):
        values = [stats['loo', family, m] for m in methods]
        ax.set_title(f'{title}   ·   {values[0][4]} узлов', size=13)
        ax.set_yticks(range(4), methods, weight='bold')
        ax.set_ylim(3.54, -.55)
        xmax = max(r[8] for r in values)
        ax.set_xlim(0, xmax*1.35)
        ax.grid(axis='x', color='#e1e9ef')
        for i, (_, _, _, _, _, _, mean, _, p95, *_) in enumerate(values):
            ax.hlines(i, 0, p95, color=colors[i], alpha=.48, lw=3)
            ax.plot(mean, i, 'o', ms=10, color=colors[i])
            ax.plot(p95, i, '|', ms=14, mew=2, color=colors[i])
            ax.annotate(fmt(mean), (mean, i), xytext=(0, 11), textcoords='offset points',
                        ha='center', color=colors[i], weight='bold', size=10)
            ax.annotate(fmt(p95), (p95, i), xytext=(6, -4), textcoords='offset points', size=10)
        ax.set_xlabel('Абсолютная ошибка, %', labelpad=9)
    save(fig, 'holdout', 'Круг — средняя абсолютная ошибка. Засечка — 95-й процентиль. У каждой группы своя шкала.')

    fig = figure('RC-103   /   Где расходятся расчёты',
                 '34 опоры из поставочной кривой. Сетка сравнения от 40 до 3000 кэВ с шагом 1 кэВ.', 8)
    top, bottom = fig.subplots(2, 1)
    fig.subplots_adjust(left=.105, right=.954, top=.755, bottom=.14, hspace=.26)
    e, pred, _, _ = results['grid', 'RC-103']
    xy = np.array(curves['RC-103'][2])
    for ax in [top, bottom]:
        energy_axis(ax, [40, 60, 100, 150, 200, 300, 500, 800, 1200, 2000, 3000])
    for i in [3, 2, 1, 0]:
        top.plot(e, 100*pred[:, i], color=colors[i], lw=1.6)
        bottom.plot(e, 100*(pred[:, i]/pred[:, 0]-1), color=colors[i], lw=1.65 if i in (0, 1) else 1.25)
    top.scatter(xy[:, 0], xy[:, 1]*100, facecolor='white', edgecolor=ink, s=22, zorder=10)
    top.set_yscale('log')
    top.set_yticks([.01, .03, .1, .3, 1], ['0,01', '0,03', '0,1', '0,3', '1'])
    top.set_ylabel('Эффективность, %')
    bottom.set_ylabel('Отклонение от A, %')
    bottom.set_xlabel('Энергия, кэВ', labelpad=7)
    for point, offset in [(209, (-106, 23)), (1332, (-105, 28))]:
        j = int(point-e[0])
        value = 100*(pred[j, 1]/pred[j, 0]-1)
        bottom.scatter(point, value, s=36, color=colors[1], zorder=8)
        bottom.annotate(f'{point} кэВ   +{fmt(value)}%', (point, value), xytext=offset,
                        textcoords='offset points', color=colors[1], weight='bold', fontsize=10,
                        arrowprops=dict(arrowstyle='-', color=colors[1]))
    bottom.set_ylim(-1.85, 4)
    save(fig, 'rc103', 'Кружки на верхнем графике — опоры. Нижний график показывает расхождение методов, а не физическую погрешность.')

    fig = figure('Как влияет расстояние между опорами',
                 'Оставляем каждый второй, четвёртый или восьмой узел. Перебираем все смещения и сохраняем края.', 7)
    left, right = fig.subplots(1, 2)
    fig.subplots_adjust(left=.084, right=.925, top=.69, bottom=.19, wspace=.32)
    for ax, family, title in [(left, 'BM', 'BecqMoni  ·  12 кривых'), (right, 'GADRAS', 'GADRAS  ·  10 кривых')]:
        ax.set_title(title, size=13)
        for i in [3, 0, 1, 2]:
            values = [stats[k, family, methods[i]][6] for k in ('loo', 'step2', 'step4', 'step8')]
            ax.plot(range(4), values, color=colors[i], marker=['o', 's', 'D', '^'][i], markersize=6, lw=2)
            ax.text(3.08, values[-1]+[.18, -.19, 0, 0][i], fmt(values[-1]), color=colors[i],
                    va='center', weight='bold', size=10)
        ax.set_ylim(0, 9)
        ax.set_xlim(-.12, 3.52)
        ax.set_xticks(range(4), ['По одной', 'Каждая 2-я', 'Каждая 4-я', 'Каждая 8-я'], fontsize=9.6)
        ax.grid(axis='y', color='#e1e9ef')
        ax.set_ylabel('Средняя абсолютная ошибка, %')
    save(fig, 'spacing', '«По одной» — скрываем один узел за раз. Остальные подписи показывают, какие опоры оставлены для расчёта.')

    fig = figure('Две опоры   /   Четыре метода дают два ответа',
                 'Аналитический пример ε = 20/E. Известны только 20% при 100 кэВ и 2% при 1000 кэВ.', 7)
    a, b = fig.subplots(1, 2)
    fig.subplots_adjust(left=.086, right=.957, top=.69, bottom=.17, wspace=.32)
    e, pred, truth, _ = results['analytic', 'two']
    for ax in (a, b):
        ax.grid(color='#e1e9ef')
        ax.set_xticks([100, 300, 600, 800, 1000])
        ax.set_xlabel('Энергия, кэВ', labelpad=7)
        ax.set_xlim(100, 1000)
        ax.axvline(600, color='#758BA0', ls=':')
    for i in range(4):
        for ax, v in [(a, pred[:, i]*100), (b, 100*(truth/pred[:, i]-1))]:
            ax.plot(e, v, color=colors[i], lw=3.0 if i < 2 else 1.8, ls='-' if i < 2 else (0, (4, 6)))
    a.scatter([100, 1000], [20, 2], s=40, zorder=9, color=ink, clip_on=False)
    a.set_title('Эффективность, %', size=13)
    b.set_title('Ошибка величины 1/ε, %', size=13)
    a.set_ylim(0, 21)
    b.set_ylim(-74, 8)
    for ax, y, text, col in [(a, 10, 'B, D   10%', 1), (a, 100/30, 'A, C   3,33%', 0),
                             (b, 0, 'A, C   0%', 0), (b, -200/3, 'B, D   −66,67%', 1)]:
        ax.annotate(text, (600, y), xytext=(8, 59 if y < 0 else 8), textcoords='offset points',
                    arrowprops=dict(arrowstyle='->', color=colors[col]) if y < 0 else None,
                    weight='bold', fontsize=10, color=colors[col])
    save(fig, 'two', 'При двух точках B переходит к прямой D, а C — к степенной зависимости A. Для иной формы истинной кривой ответ изменится.')


figures()

def report():
    import base64
    import zipfile
    # The interpretation below is a dated snapshot. Do not mix it with changed inputs.
    fingerprint = hashlib.sha256(repr(manifest).encode()).hexdigest()
    if fingerprint != 'e09c357d8bb82f593d3b4f099e862dd77a1de2c0fbb19cc614eadb4ad80d9a78':
        print('Inputs changed. Updated charts and CSV files only. Review the dated conclusions.')
        return
    expected = [1.026, 1.039, 1.031, 1.179, 0.445, 0.264, 0.216, 0.829, 11.664, 14.106, 13.832, 12.838]
    observed = [stats['loo', group, m][6] for group in ('BM', 'GADRAS', 'LSRM') for m in methods]
    if not np.allclose(expected, observed, atol=0.00051, rtol=0):
        print('Method results changed. Updated charts and CSV files only. Review the dated conclusions.')
        return
    def chart(name, alt):
        png = base64.b64encode((OUT/(name+'.png')).read_bytes()).decode('ascii')
        return f'<img src="data:image/png;base64,{png}" alt="{alt}">'
    def table(groups, column=6):
        html = '<table><thead><tr><th>Выборка</th><th>Точек</th>' + ''.join(
            f'<th style="color:{color}">{m}</th>' for m, color in zip(methods, colors))+'</tr></thead><tbody>'
        for title, group, mode in groups:
            values = [stats[mode, group, m] for m in methods]
            html += f'<tr><td>{title}</td><td>{values[0][4]}</td>'
            for r in values:
                html += '<td>'+fmt(abs(r[column]), 3)+'</td>'
            html += '</tr>'
        return html+'</tbody></table>'

    groups = [('BecqMoni', 'BM', 'loo'), ('GADRAS', 'GADRAS', 'loo'), ('ЛСРМ', 'LSRM', 'loo')]
    models = [('Постоянная', 'model', 'constant'), ('Степенная', 'model', 'power'),
              ('Прямая', 'model', 'linear'), ('С максимумом', 'model', 'peak'), ('С шумом 3%', 'model', 'noise')]
    curves_table = [(title+' · 1 из '+str(k), group, 'step'+str(k)) for title, group, _ in groups for k in (2, 4, 8)]
    html = """<!doctype html><html lang="ru"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Четыре интерполятора эффективности | BecqMoni</title>
<style>
*{box-sizing:border-box}body{margin:auto;max-width:1070px;padding:4% 5%;font:17px/1.6 "Segoe UI",sans-serif;color:#142b43}
h1,h2{line-height:1.2;letter-spacing:-.03em}h1{font-size:clamp(34px,5vw,52px);margin:.3em 0}
h2{font-size:29px;margin:1.6em 0 .4em;border-top:1px solid #d3dfe9;padding-top:1em}
p{max-width:86ch}small{color:#456177}header{color:#066d61;font-weight:650;letter-spacing:.1em;font-size:14px}
aside{background:#e8f5f2;padding:1em 1.3em;border-left:4px solid #00816e;margin:1.6em 0}
img{display:block;width:100%;margin:1em 0}table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums;margin:1em 0}
th,td{text-align:right;border-bottom:1px solid #d3dfe9;padding:.45em .7em}th{background:#f0f5f9}
td:first-child,th:first-child{text-align:left}code{font-size:.9em}summary{cursor:pointer;color:#1555a0;font-weight:650}
@media(max-width:620px){body{font-size:15px}table{font-size:12px}th,td{padding:4px}}
@media print{img,table,aside{break-inside:avoid}h2{break-after:avoid}}
</style>
<header>BECQMONI　 /　 T271　 /　 23.12.2026</header>
<h1>Четыре способа восстановить эффективность между опорами</h1>
<p>Что происходит с эффективностью пика полного поглощения при редких узлах, шуме и резких изменениях формы кривой. Сравнение на 28 таблицах и аналитических примерах. Расчёты выполнены вне приложения.</p>
<aside><b>Вывод.</b> На плотных кривых BecqMoni методы A, B и C близки. На сильно разреженных гладких кривых лучше всего проявил себя C. Для разрозненных точек ЛСРМ с пропуском одного узла надёжнее оказался A. Единого победителя для всех задач нет.</aside>
<p><b>A</b> — действующий FSA, прямая в координатах ln E и ln ε. Между двумя опорами получается степенная функция. <b>B</b> — действующий расчёт дозы, монотонный кубический сплайн MathNet на исходных осях. <b>C</b> — тот же сплайн в координатах ln E и ln ε. <b>D</b> — обычная прямая в E и ε. Для двух опор B совпадает с D, C совпадает с A.</p>
<h2>01　Скрываем известные значения</h2>
<p>В каждой кривой по очереди убираем одну внутреннюю точку. Оба края сохраняем. Сравниваем прогноз с исходной таблицей. Средняя абсолютная относительная ошибка в процентах равна среднему значению 100 × |ε<sub>прогноз</sub>/ε<sub>узел</sub> − 1|. Каждый скрытый узел получает одинаковый вес.</p>"""
    html += chart('holdout', 'Средняя ошибка и 95-й процентиль для трёх групп') + table(groups)
    html += """<p>В 12 расчётных кривых BecqMoni A выиграл по средней ошибке на шести, C на пяти и B на одной. Между A и C в общей средней всего 0,005 процентного пункта. У C меньше 95-й процентиль. В GADRAS наименьшая средняя ошибка у C на всех десяти таблицах, при этом B немного лучше по 95-му процентилю по группе. На пяти из шести секций ЛСРМ по средней ошибке выиграл A.</p>
<p>В ЛСРМ всего 64 внутренние точки. Погрешность самих опор, неодинаковые интервалы и возможное расхождение близких линий входят в остаток вместе с ошибкой интерполяции. Эти числа не являются оценкой точности прибора.</p>
<details><summary>95-й процентиль абсолютной ошибки ε, %</summary>""" + table(groups, 8) + """</details>
<h2>02　Одна кривая, два действующих расчёта</h2>"""
    html += chart('rc103', 'Относительные отклонения от FSA для RC-103')
    html += """<p>В RC-103 максимальная разница B относительно A на целых кэВ равна +1,679% при 209 кэВ. Для 661,657 кэВ она составляет +0,003%, для 1332,49 кэВ +1,382%. Если всё остальное одинаково, то при 209 кэВ величина, пропорциональная 1/ε, изменится на −1,652%. Это не сравнение активности в Бк с дозой в мкЗв/ч.</p>
<p>При последовательном исключении 32 внутренних узлов RC-103 средняя абсолютная ошибка составила 2,548% у A, 2,349% у B, 2,311% у C и 3,529% у D. Преимущество C перед B на этой небольшой выборке мало.</p>
<h2>03　Разрежаем сетку</h2>"""
    html += chart('spacing', 'Средняя ошибка при разрежении опор') + table(curves_table)
    html += """<p>Сохраняем оба края и каждый k-й узел, перебирая все k смещений. Каждый внутренний узел предсказывается k − 1 раз. Повторные прогнозы зависимы. В коротких сериях ЛСРМ иногда остаются только две крайние опоры.</p>
<p>При k = 8 у C наименьшая средняя ошибка на всех 12 кривых BecqMoni и всех 10 кривых GADRAS. Для BecqMoni 95-й процентиль составляет 7,84% у C, 10,40% у A и 11,25% у B. Даже лучший метод иногда промахивается на 23,47%.</p>
<aside><b>Самый показательный разрыв.</b> Если в RC-103 оставить между 150 и 583 кэВ пустой промежуток, при 352 кэВ вместо исходных 0,263% получаем 0,236% у A, 0,592% у B, 0,288% у C и 0,566% у D. На штатной полной сетке это опорная точка. Здесь ошибка создана намеренным удалением данных.</aside>
<h2>04　Проверка с известной формулой</h2>"""
    html += chart('two', 'Две опоры для степенной функции и ошибка обратной эффективности') + table(models)
    html += """<p>В таблице приведена средняя абсолютная ошибка ε в процентах. Для постоянной функции ε = 0,1 все ответы совпадают с точностью вычислений. Для 20/E точны A и C, а для 0,2 − 0,00005E точны B и D. Гладкая кривая с максимумом задана как 0,4 exp[−(90/E)²] / [1 + (E/290)<sup>1,4</sup>]. Это проверочная функция, не калибровка детектора.</p>
<p>Использовано 11 опор от 40 до 3000 кэВ. В варианте с шумом каждая опора умножена на независимое логнормальное число со средним 1 и σ логарифма 0,03. Для 300 повторов с seed 271402 проверены 297 энергий с шагом 10 кэВ. Среднее преимущество C над A при шуме сократилось до 0,066 процентного пункта, а медиана у A лучше.</p>
<h2>05　Как это связано с активностью и дозой</h2>
<p>Для изолированной линии при фиксированных площади, времени, геометрии и выходе изменение части результата, пропорциональной 1/ε, равно ε<sub>ист</sub>/ε<sub>прогноз</sub> − 1. Для упрощённой суммы по энергиям использованы веса заданного флюенса, умноженные на коэффициент BecqMoni <code>DoseRatePerFluenceRate</code>. При равномерном распределении по энергии для гладкой модели с максимумом смещение суммы составляет +0,283% у A, +0,387% у B, −0,015% у C и −2,786% у D.</p>
<p>Сумма может скрывать разнонаправленные локальные ошибки. Модель не включает перекрытие пиков, обратную задачу FSA, отклик матрицы, неопределённость геометрии и перераспределение комптоновского континуума. Числа описывают чувствительность к выбору ε, а не метрологическую проверку дозы или активности.</p>
<h2>06　Что проверить до изменения программы</h2>
<p>Сравнить A и C на независимых линиях, которые не участвовали в калибровке, с учётом погрешностей исходных точек. Отдельно проверить области максимумов и резких перегибов. На больших промежутках важнее добавить опоры. При двух точках нельзя установить форму по одним только значениям на краях.</p>
<p>Для новых расчётов по гладким таблицам C стоит рассмотреть первым. Для старых документов нужно сохранить способ интерполяции, с которым получен результат. Интерполяция матриц отклика требует самостоятельной проверки. Рабочие алгоритмы в этом исследовании не изменялись.</p>
<small>Выборка ограничена 40–3000 кэВ и диапазоном каждой таблицы. Использованы расчётные кривые из конфигураций BecqMoni и проектных примеров, столбец Peak таблиц GADRAS NaI и LaBr, а также секции ЛСРМ с used = 1 и минимум четырьмя опорами. Точные дубликаты удалены. Все методы получили одинаковые положительные точки. Проверены совпадение в узлах, положительность и отсутствие выхода за диапазон соседних значений в проверенных точках с относительным допуском 5 × 10⁻¹². Внешняя экстраполяция исключена. Показатели не взвешены по неопределённости. Исходные пути и контрольные суммы записаны в sources.csv.</small></html>"""
    (OUT/'report.html').write_text(html, encoding='utf-8')
    with zipfile.ZipFile(WORK/'interpolation.zip', 'w', compression=zipfile.ZIP_DEFLATED) as z:
        for path in sorted(OUT.iterdir()):
            if path.suffix in ('.csv', '.png', '.html'):
                z.write(path, path.name)
        for name in ('Study.ps1', 'Compare.cs', 'study.py', 'README.md'):
            z.write(Path(__file__).with_name(name), 'reproduce/'+name)


report()
