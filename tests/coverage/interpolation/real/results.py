"""Paired results, one row per real spectrum, detector-specific geometry and algorithm."""
import csv
import hashlib
import struct
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
import numpy as np

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[3]
WORK = Path(sys.argv[1]).resolve()
CORPUS = ROOT/'tools/CORPUS/corpus'
OUT = WORK/'report'
OUT.mkdir(exist_ok=True)
sys.path.insert(0, str(ROOT/'tools/pie'))
import passport

with (CORPUS/'mini.csv').open(encoding='utf-8-sig') as f:
    geometry = {r['spectrum']: r['geometry'] for r in csv.DictReader(line for line in f if not line.startswith('#'))
                if r['part'] == 'known' and not r['spectrum'].startswith('ASN16_Cs137')}
keys = sorted(geometry)
assert len(keys) == 43 and len(set(geometry.values())) == 8
ids, meta = {}, {}
for k in keys:
    path = CORPUS/'spectra'/(k+'.xml')
    r = ET.parse(path).find('.//ResultData')
    s, eff = r.find('EnergySpectrum'), r.find('Efficiency')
    a = [int(c.text) for c in s.find('Spectrum')]
    identity = hashlib.sha256(struct.pack('<%di'%len(a), *a)).hexdigest()
    assert identity not in ids
    ids[identity] = k
    guid = eff.findtext('Guid')
    matrix = CORPUS/'geometries/response'/(guid+'.rmx')
    meta[k] = dict(spectrum=k, geometry=geometry[k], guid=guid, points=len(eff.find('Curve')),
                   counts=sum(a), live_s=float(s.findtext('LiveTime')), bins_hash=identity,
                   file_hash=hashlib.sha256(path.read_bytes()).hexdigest(),
                   matrix_hash=hashlib.sha256(matrix.read_bytes()).hexdigest())


def save(name, table):
    with (OUT/name).open('w', newline='', encoding='utf-8-sig') as f:
        writer = csv.DictWriter(f, fieldnames=list(table[0]))
        writer.writeheader()
        writer.writerows({k: ('' if isinstance(v, float) and not np.isfinite(v) else v)
                          for k, v in row.items()} for row in table)


def load(d, kind):
    result = []
    for path in sorted(d.glob('*_spline_'+kind+'.csv')):
        with path.open(encoding='utf-8-sig') as f:
            result.extend(csv.DictReader(f))
    return result


def primary(d):
    runs = {r['spectrum']: r for r in load(d, 'runs')}
    limits = {r['spectrum']: r for r in load(d, 'limits')}
    assert len(load(d, 'runs')) == len(keys)
    assert sorted(runs) == sorted(limits) == keys and len(load(d, 'limits')) == len(keys)
    assert all(not r['error'] and r['library'] == 'sample' for r in runs.values())
    comp = {(r['spectrum'], r['component']): r for r in load(d, 'components') if r['kind'] != 'nuisance'}
    return runs, limits, comp


def traced(mode, method, base, home=WORK):
    d = home/('trial-'+method+'-'+mode)
    runs, limits, comp = primary(d)
    R, C = {}, {}
    for fields in csv.reader(d.with_suffix('.tsv').open(encoding='utf-8-sig'), delimiter='\t'):
        k = ids[fields[1]]
        if fields[0] == 'C':
            if fields[3].lower() != 'nuisance':
                C[k,fields[2]] = float(fields[4])
            continue
        _, _, arm, guid, count, live, used, effused, absolute, why, dose, refusal = fields
        assert k not in R and arm == method and guid == meta[k]['guid'] and int(count) == meta[k]['points']
        assert abs(float(live)-meta[k]['live_s']) < 1e-8
        assert (used == 'True') == (mode == 'matrix') == (runs[k]['matrix_applied']=='1')
        assert absolute == 'True' and bool(refusal) != bool(dose), (k, why, refusal)
        assert not dose or float(dose)>0
        R[k] = dict(dose=float(dose) if dose else np.nan, reason=refusal, efficiency_used=effused, matrix_used=used)
    assert sorted(R) == keys
    output = []
    for k in keys:
        nuc = limits[k]['component']
        assert nuc == base[1][k]['component']
        value = C.get((k,nuc),np.nan)
        if value > 0:
            assert abs(float(comp[k,nuc]['decay_s'])/value-1) <= 5.1e-5
        else:
            assert limits[k]['detected'] == '0', k
            value = np.nan
        row = dict(mode=mode, method=method, spectrum=k, detector=runs[k]['det'], geometry=geometry[k],
                   nuclide=nuc, activity_Bq=value, dose_uSv_h=R[k]['dose'], dose_refusal=R[k]['reason'], detected=limits[k]['detected'],
                   matrix=R[k]['matrix_used'], efficiency=R[k]['efficiency_used'], bg_rejected=runs[k]['bg_rejected'],
                   chi2_ndf=runs[k]['chi2ndf'], residual_pct=runs[k]['model_residual_pct'], z=comp.get((k,nuc),{}).get('z',''),
                   mda_Bq=limits[k]['mda_decay_s'], ref_Bq='', error_pct='', tolerance_pct='', outside='')
        output.append(row)
    refs, rejected, unparsed = passport.collect(
        {r['spectrum']:[dict(det=r['detector'], component=r['nuclide'], decay_s=r['activity_Bq'])] for r in output},
        set(keys), ruled=passport.ruled_in(str(d)))
    assert not rejected and not unparsed and len(refs)==39, (rejected, unparsed)
    ref = {r['key']:r for r in refs}
    for r in output:
        p = ref.get(r['spectrum'])
        if p:
            r.update(ref_Bq=p['a_ref'], error_pct=(p['ratio']-1)*100, tolerance_pct=p['tol']*100, outside=int(p['out']) if np.isfinite(r['activity_Bq']) else '')
    return output


save('inputs.csv', list(meta.values()))
modes, methods = (['curve'] if '--curve-only' in sys.argv else ['curve','matrix']), 'NABCD'
allrows, fixed = [], []
for mode in modes:
    base = primary(WORK/('control-N-'+mode))
    for method in methods:
        rows = traced(mode, method, base)
        fixed.extend(rows)
        allrows.extend(rows if method == 'N' else traced(mode, method, base, WORK/'cross'))
save('fixed.csv', fixed)
save('results.csv', allrows)
data = {(r['mode'],r['method'],r['spectrum']):r for r in allrows}


def vector(mode, method, field):
    return np.array([float(data[mode,method,k][field]) for k in keys if data[mode,method,k][field] != ''])


def matrix(mode, field):
    return np.array([vector(mode,m,field) for m in 'ABCD']).T


summary, paired = [], []
for mode in modes:
    native = primary(WORK/('control-N-'+mode))
    for method in 'NA':
        trial = primary(WORK/('trial-'+method+'-'+mode))
        assert set(native[2]) == set(trial[2])
        for item, fitted in native[2].items():
            assert fitted['decay_s'] == trial[2][item]['decay_s'], (item, fitted, trial[2][item])
    a, d = (matrix(mode, field) for field in ('activity_Bq','dose_uSv_h'))
    for i, k in enumerate(keys):
        r = data[mode,'A',k]
        p = dict(mode=mode, spectrum=k, nuclide=r['nuclide'], detector=r['detector'], geometry=r['geometry'], ref_Bq=r['ref_Bq'])
        for j, method in enumerate('ABCD'):
            p['Bq_'+method] = a[i,j]
            p['uSv_h_'+method] = d[i,j]
            p['activity_change_pct_'+method] = (a[i,j]/a[i,0]-1)*100
            p['dose_change_pct_'+method] = (d[i,j]/d[i,1]-1)*100
        p['activity_span_pct'] = np.ptp(a[i])/a[i,0]*100
        p['dose_span_pct'] = np.ptp(d[i])/d[i,1]*100
        paired.append(p)
    for field in ('activity_Bq', 'dose_uSv_h'):
        v = matrix(mode,field)
        baseline = vector(mode,'N',field)
        original = 0 if field=='activity_Bq' else 1
        assert np.allclose(v[:,original], baseline, rtol=1e-10, atol=0, equal_nan=True)
        ok = np.isfinite(v).all(axis=1) & np.isfinite(baseline)
        for j,m in enumerate('ABCD'):
            delta = (v[ok,j]/baseline[ok]-1)*100
            kmax = np.argmax(abs(delta))
            metrics = dict(mode=mode, field=field, method=m, n=len(delta), median_signed=np.median(delta),
                           median_abs=np.median(abs(delta)), mean_abs=np.mean(abs(delta)),
                           p95_abs=np.percentile(abs(delta),95), max_abs=abs(delta[kmax]),
                           worst=np.array(keys)[ok][kmax] if abs(delta[kmax])>0 else '', signed_at_worst=delta[kmax], mae_ref='', bias_ref='', median_abs_ref='', outside='')
            if field == 'activity_Bq':
                err = vector(mode,m,'error_pct')
                err = err[np.isfinite(err)]
                metrics.update(mae_ref=np.mean(abs(err)), bias_ref=np.mean(err), median_abs_ref=np.median(abs(err)),
                               outside=int(vector(mode,m,'outside').sum()))
            summary.append(metrics)
save('paired.csv', paired)
save('summary.csv', summary)
print('Rows, paired comparisons, summaries', len(allrows),len(paired),len(summary))
