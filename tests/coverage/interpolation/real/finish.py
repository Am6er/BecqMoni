"""Validate independent calculations, compare thresholds and emit the study."""
import json
from results import (keys, WORK, OUT, data, fixed, allrows, methods, modes, matrix, vector,
                     summary, paired, save, np, csv, hashlib)
from html import escape
import base64

assert modes == ['curve', 'matrix']
floor, bins, audit, manifest = [], [], [], []
for mode in modes:
    for label, home in [('control-N',WORK)] + [('trial-'+m,WORK) for m in methods] + [
            ('trial-'+m,WORK/'cross') for m in 'ABCD']:
        name = label+'-'+mode
        path = home/name/'.run.json'
        stamp = json.loads(path.read_text(encoding='utf-8-sig'))
        manifest.append(dict(run=path.parent.relative_to(WORK).as_posix(), head=stamp['head'],
                             sources=stamp['sources'], corpus=stamp['corpus'],
                             binary=hashlib.sha256((home/label.split('-')[0]/'bin/BecquerelMonitor.exe').read_bytes()).hexdigest()))
assert len({r['corpus'] for r in manifest}) == 1
save('provenance.csv',manifest)

for m in methods:
    with (WORK/'cross'/('weights-'+m+'.tsv')).open(encoding='utf-8-sig') as f:
        for kind,k,mode,*row in csv.reader(f, delimiter='\t'):
            if kind=='B':
                bins.append(dict(method=m,spectrum=k,mode=mode, **dict(zip(
                    ['low_keV','high_keV','representative_keV','efficiency','counts','rate_uSv_h','weight','centre_keV','fluence_cm2_s','dose_per_fluence'],map(float,row)))))
                continue
            assert kind=='R'
            r=data[mode,m,k]
            floor.append(dict(method=m,spectrum=k,geometry=r['geometry'],mode=mode,floor_keV=float(row[0]),
                              dose_uSv_h=row[1],coverage=row[2] if len(row)>2 else '',error=row[3] if len(row)>3 else ''))
            if row[1]=='refused':
                assert r['dose_refusal'] and k=='ASN16_Lu176' and mode=='curve'
            else:
                assert float(row[1])==r['dose_uSv_h']
assert len(set((r['method'],r['spectrum'],r['mode']) for r in floor))==len(floor)==6*len(keys)
save('ranges.csv',bins)
save('thresholds.csv',floor)
floors={(r['spectrum'],r['method']):r['floor_keV'] for r in floor if r['mode']=='curve'}
shifts = {k:np.ptp([floors[k,m] for m in 'ABCD']) for k in keys}
assert max(shifts.values())>0 and all(floors[k,'N']==floors[k,'A'] for k in keys)
for f, r in zip(fixed,allrows):
    assert all(f[t]==r[t] for t in ['mode','method','spectrum','ref_Bq','dose_refusal'])
    assert f['dose_uSv_h']==r['dose_uSv_h'] or r['dose_refusal']
    assert r['detected']=='1' and not r['bg_rejected']
    audit.append(dict(mode=r['mode'], method=r['method'], spectrum=r['spectrum'],
                      fixed_Bq=f['activity_Bq'], coupled_Bq=r['activity_Bq'],
                      change_pct=100*(r['activity_Bq']/f['activity_Bq']-1),
                      floor_A_keV=floors[r['spectrum'],'A'], floor_keV=floors[r['spectrum'],r['method']]))
save('threshold_effect.csv',audit)
print('Largest floor shift',max(shifts.values()),'keV',max(shifts,key=shifts.get))
for mode in modes:
    changes=[r for r in audit if r['mode']==mode and r['change_pct']!=0]
    print(mode, 'changes',len(changes),max(changes,key=lambda r:abs(r['change_pct']),default=None))
    for fld in ['activity_Bq','dose_uSv_h']:
        a=matrix(mode,fld)
        b=vector(mode,'N',fld)
        s=np.ptp(a,axis=1)/b*100
        print(mode, fld, np.nanpercentile(s,[50,95,100]),keys[np.nanargmax(s)])
    print('outside sets',len({tuple(r['spectrum'] for r in allrows if r['mode']==mode and r['method']==m and r['outside']) for m in methods}))
for fld in ['activity_Bq','dose_uSv_h']:
    delta=(vector('matrix','N',fld)/vector('curve','N',fld)-1)*100
    print('matrix vs curve',fld,np.nanmedian(delta),np.nanmedian(abs(delta)),np.nanmax(abs(delta)))

import matplotlib as mpl
mpl.use('Agg')
import matplotlib.pyplot as plt
from matplotlib.lines import Line2D
ink='#172c44'
muted='#506680'
blue='#2259bf'
gold='#b76b00'
teal='#008276'
red='#bf4051'
colors=[blue,gold,teal,red]
mpl.rcParams.update({'font.family':'DejaVu Sans','axes.spines.top':False,'axes.spines.right':False,
    'axes.spines.left':False,'axes.spines.bottom':False,'text.color':ink,'axes.labelcolor':muted,
    'xtick.color':muted,'ytick.color':ink,'axes.axisbelow':True,'font.size':10,
    'xtick.major.size':0,'ytick.major.size':0,'axes.titleweight':'bold','axes.titlepad':13})
def chart(fig, title, caption, name):
    fig.text(.028,.965,title,weight='bold',size=18,va='top')
    fig.text(.028,.895,caption,size=11,va='top',color=muted)
    fig.savefig(OUT/(name+'.png'),dpi=155,facecolor='white')
    plt.close(fig)

series=[r for r in paired if r['mode']=='curve']
fig, axes=plt.subplots(1,2,figsize=(13,6.6))
fig.subplots_adjust(left=.16,right=.958,top=.75,bottom=.115,wspace=.75)
for ax,fld,title,color in zip(axes,['activity_span_pct','dose_span_pct'],['Активность FSA','Мощность дозы'],[blue,teal]):
    sel=sorted([r for r in series if np.isfinite(r[fld])],key=lambda r:-r[fld])[:10][::-1]
    y=np.arange(len(sel))
    v=[r[fld] for r in sel]
    ax.barh(y,v,height=.56,color=color)
    ax.set_yticks(y,[r['spectrum'] for r in sel],fontsize=9)
    ax.set_xlim(0,max(v)*1.21)
    ax.grid(axis='x',color='#e3eaf0')
    ax.set_title(title,loc='left')
    for i,n in enumerate(v): ax.text(n+max(v)*.021,i,f'{n:.3f}',va='center',fontsize=9)
    ax.set_xlabel('Размах, %')
chart(fig,'Где сильнее всего влияет выбор интерполяции','По десять наибольших размахов. Разность максимума и минимума делится на штатный результат для каждого спектра.','spread')

refkeys=[k for k in keys if data['curve','N',k]['ref_Bq']!='']
refkeys.sort(key=lambda k:data['curve','N',k]['error_pct'])
fig,ax=plt.subplots(figsize=(12,12.7))
fig.subplots_adjust(left=.19,right=.97,top=.84,bottom=.055)
for i,k in enumerate(refkeys):
    tol=data['curve','N',k]['tolerance_pct']
    ax.barh(i,2*tol,left=-tol,color='#e7f2ef',height=.91)
    x=[data['curve',m,k]['error_pct'] for m in 'ABCD']
    ax.plot([min(x),max(x)],[i,i],color=blue,lw=2)
    ax.scatter(x,[i]*4,color=blue,s=13,zorder=3)
    ax.scatter(data['matrix','N',k]['error_pct'],i,marker='D',color=gold,s=19,zorder=3)
ax.axvline(0,color=ink,lw=.8)
ax.set_yticks(range(len(refkeys)),refkeys,fontsize=9)
ax.set_ylim(len(refkeys)-.6,-.6)
ax.grid(axis='x',color='#dfe6ee')
ax.set_xlabel('Отклонение от паспортной активности на дату измерения, %')
ax.legend(handles=[Line2D([],[],marker='o',color=blue,label='Кривая A–D'),Line2D([],[],color=gold,ls='',marker='D',label='Матрица, штатный расчёт'),
    mpl.patches.Patch(color='#e7f2ef',label='Допуск проекта')],loc='lower left',bbox_to_anchor=(0,1.005),ncol=3,frameon=False)
chart(fig,'Активность на 39 спектрах с паспортом','Синие точки A–D часто перекрываются. Каждая строка соответствует отдельному измерению.','passport')

cd='G1S16_Cd109_P5'
parts={}
for m in 'ABCD':
    rr=[r for r in bins if r['method']==m and r['spectrum']==cd]
    low=min(rr,key=lambda r:r['low_keV'])
    mid=sorted(rr,key=lambda r:r['low_keV'])[1]
    parts[m]=np.array([low['rate_uSv_h'],mid['rate_uSv_h'],sum(r['rate_uSv_h'] for r in rr if r not in [low,mid])])*1000
assert all(abs(sum(parts[m])-1000*data['curve',m,cd]['dose_uSv_h'])<1e-8 for m in 'ABCD')
fig,axes=plt.subplots(1,2,figsize=(12,5.6))
fig.subplots_adjust(left=.08,right=.975,top=.72,bottom=.16,wspace=.34)
ax=axes[0]
for j,m in enumerate('ABCD'):
    val=sum(parts[m])
    ax.scatter(j,val,c=colors[j],s=90)
    ax.text(j,val+.26,f'{val:.3f}',ha='center',weight='bold')
ax.set(xticks=range(4),xticklabels=list('ABCD'),ylim=(76.5,82.3),xlim=(-.5,3.5))
ax.set_title('Суммарная мощность дозы, нЗв/ч',loc='left')
ax.grid(axis='y',color='#e3eaf0')
ax=axes[1]
v=parts['D']-parts['A']
contribution=v[0]/v.sum()*100
ax.bar(range(4),[*v,v.sum()],color=[teal,red,red,ink],width=.6)
ax.set_xticks(range(4),[f"{low['low_keV']:.1f}–{low['high_keV']:.1f}",f"{mid['low_keV']:.1f}–{mid['high_keV']:.1f}","Остальные","Итого"],fontsize=9)
ax.axhline(0,color=ink,lw=.75)
ax.set_xlabel('Интервалы энергии, кэВ')
ax.set_title('Разность D − A по вкладам, нЗв/ч',loc='left')
for i,n in enumerate([*v,v.sum()]):
    ax.text(i,n+(.12 if n>0 else -.12),f'{n:+.3f}',ha='center',va='bottom' if n>0 else 'top')
ax.set_ylim(-.75,4.85)
ax.grid(axis='y',color='#e3eaf0')
chart(fig,'Почему выделяется G1S16_Cd109_P5','Слева показаны итоговые значения. Справа видно, какая часть спектра даёт разницу между крайними методами.','cadmium')
print('Cd low bin',contribution,v)

fig, axes=plt.subplots(1,2,figsize=(12,5.9))
fig.subplots_adjust(left=.085,right=.97,top=.74,bottom=.17,wspace=.27)
for ax,fld,base,title in zip(axes,['activity_Bq','dose_uSv_h'],'AB',['Активность, 43 измерения','Мощность дозы, 42 измерения']):
    base_values=vector('curve','N',fld)
    for i,m in enumerate('ABCD'):
        if m==base: continue
        change=np.sort(np.abs(vector('curve',m,fld)/base_values-1)*100)
        change=change[np.isfinite(change)]
        ax.plot(np.arange(1,len(change)+1),change,lw=2,marker='o',ms=3,c=colors[i],label=m+' против '+base)
    ax.set_yscale('log')
    ax.set_title(title,loc='left')
    ax.set_xlabel('Порядковый номер после сортировки')
    ax.grid(axis='y',color='#dce6ef')
    ax.set_ylabel('Модуль изменения, %')
    ax.legend(loc='upper left',frameon=False)
chart(fig,'Как часто меняется результат относительно штатного','Для каждого метода спектры упорядочены отдельно. Логарифмическая шкала по вертикали помогает различить малые изменения.','relative')

def fmt(n,d=3):
    return '—' if n=='' or not np.isfinite(n) else f'{n:.{d}f}'.replace('.',',')
def img(name,desc):
    b64=base64.b64encode((OUT/(name+'.png')).read_bytes()).decode('ascii')
    return '<figure><img alt="'+escape(desc)+'" src="data:image/png;base64,'+b64+'"><figcaption>'+desc+'</figcaption></figure>'
def table(headers, rows, ident=''):
    return '<div class="scroll"><table id="'+ident+'"><thead><tr>'+''.join('<th>'+t+'</th>' for t in headers)+'</tr></thead><tbody>'+''.join(
        '<tr>'+''.join('<td>'+str(v)+'</td>' for v in row)+'</tr>' for row in rows)+'</tbody></table></div>'
def metrics(m,field):
    return next(r for r in summary if r['field']==field and r['mode']=='curve' and r['method']==m)
labels=['Линейная в log–log','Монотонная кубическая','Монотонная кубическая в log–log','Линейная']
rows=[]
for m,label in zip('ABCD',labels):
    a,d=metrics(m,'activity_Bq'),metrics(m,'dose_uSv_h')
    rows.append([m+' · '+label,*[fmt(x) for x in [a['mae_ref'],a['median_abs_ref'],a['bias_ref'],a['median_abs'],a['max_abs'],
               d['median_abs'],d['max_abs']]],a['outside']])
details=[]
for r in sorted(series,key=lambda r:-r['dose_span_pct'] if np.isfinite(r['dose_span_pct']) else 1):
    k=r['spectrum']
    alt=data['matrix','N',k]
    details.append([escape(k),fmt(r['ref_Bq'],2),*[fmt(r['Bq_'+m],2) for m in 'ABCD'],fmt(alt['activity_Bq'],2),
                    fmt(r['activity_span_pct']),*[fmt(r['uSv_h_'+m],6) for m in 'ABCD'],fmt(alt['dose_uSv_h'],6),fmt(r['dose_span_pct'])])

assert all(data['curve',m,k]['outside']==data['curve','N',k]['outside'] for k in keys for m in methods)
assert all(r['change_pct']==0 for r in audit)
assert all(np.ptp(matrix('matrix',field),axis=1).max()==0 for field in ('activity_Bq','dose_uSv_h'))
assert sum(bool(r['dose_refusal']) for r in allrows)==5
# The interpretation below is dated. Never attach it to changed measurements.
if hashlib.sha256((OUT/'paired.csv').read_bytes()).hexdigest() != '5f56a41a65f85779a2dd3bd47b49afa1e4fc58feeadd69d090eb6f6d541a1f64':
    raise ValueError('New paired results. Review CSVs and plots before publishing the dated interpretation.')
report="""<!doctype html><html lang="ru"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>Четыре интерполятора на 43 спектрах BecqMoni</title>
<style>
*{box-sizing:border-box}body{margin:0;color:#172c44;background:#f3f6fa;font:17px/1.53 "Segoe UI",sans-serif}main{max-width:1220px;margin:auto;padding:3vw}
h1,h2{line-height:1.13;letter-spacing:-.025em}h1{font-size:clamp(34px,4vw,55px);max-width:980px;margin:15px 0}
h2{font-size:29px;margin:40px 0 15px}p,li{max-width:95ch}p{margin:12px 0}strong{color:#154da0}
.k{font-size:14px;color:#00766a;font-weight:700;letter-spacing:1.5px}a{color:#125db0}nav{display:flex;gap:24px;flex-wrap:wrap}
figure,.scroll,aside{background:white;border-radius:12px;margin:18px 0;overflow:auto}img{width:100%;display:block}
figcaption,aside{padding:14px 20px}figcaption{color:#445a6f;font-size:15px}aside{border-left:5px solid #008276}
table{width:100%;border-collapse:collapse;font-size:14px;font-variant-numeric:tabular-nums}th,td{text-align:right;padding:10px;border-bottom:1px solid #dfe9ef}
th{background:#19334f;color:white;position:sticky;top:0}td{white-space:nowrap}td:first-child,th:first-child{text-align:left;position:sticky;left:0}
td:first-child{background:white;font-weight:600}th:first-child{z-index:2}tbody tr:hover td{background:#e2f5ee}
.scroll{max-height:70vh}input{font:inherit;padding:9px 16px;border:1px solid #789;border-radius:6px;max-width:100%}
@media print{body{background:white}main{padding:0}figure,aside,tr{break-inside:avoid}nav,input{display:none}.scroll{max-height:none;overflow:visible}table{font-size:8px}td,th{padding:2px;position:static!important}img{max-height:85vh;object-fit:contain}}
</style><main><div class=k>BECQMONI　 /　 T271　 /　 23.12.2026</div>
<h1>Как интерполяция эффективности влияет на активность и мощность дозы</h1>
<p>43 реальных спектра, 4 группы детекторов и 8 геометрий. Для каждого спектра рассчитаны четыре варианта с кривой пиковой эффективности и четыре с матрицей отклика.</p>
<nav><a href="#methods">Сравнение методов</a><a href="#fsa">Паспорт</a><a href="#dose">Доза</a><a href="#all">Все спектры</a><a href="#design">Методика</a></nav>
<aside><b>На этой выборке нет основания менять штатные методы.</b> В расчёте по кривой медианный размах активности равен 0,148%, мощности дозы 0,160%. У отдельных источников Cd-109 и Am-241 разброс дозы превышает 2%. С матрицей все четыре метода дали одинаковые активности и мощности дозы на каждом из 43 спектров.</aside>
<p>Размах равен разности максимального и минимального результата A–D, делённой на штатное значение того же спектра. Для FSA это A, для мощности дозы B. Это мера чувствительности. Ошибку относительно известной активности оцениваем отдельно.</p>
"""
report+=img('spread','95-й процентиль размаха равен 0,417% для активности и 2,251% для мощности дозы. Графики имеют разные шкалы.')
report+='<h2 id="methods">Что меняется при переходе к одному методу</h2><p>Все числовые столбцы, кроме последнего, даны в процентах. Первые три сравнивают активность с паспортом на 39 измерениях. Смещение — среднее со знаком. Далее приведены медиана и максимум абсолютного изменения относительно штатного расчёта по кривой.</p>'
report+=table(['Метод','Средняя |ошибка|','Медиана |ошибки|','Смещение','FSA мед.','FSA макс.','Доза мед.','Доза макс.','Вне допуска'],rows)
report+='<p>Метод C ближе всего сохраняет штатную дозу среди альтернатив B. Замена A на C в FSA немного уменьшает медиану абсолютной ошибки, но повышает её среднее. У D самое большое изменение дозы относительно B. Выигрыша по числу попаданий в допуск нет.</p>'
report+=img('relative','Положение одной точки по горизонтали не связывает её с тем же спектром на другой линии. Точные пары приведены в таблице ниже.')
report+="""
<h2 id="fsa">Проверка по паспорту</h2>
<p>Максимальный размах активности при расчёте по кривой получен для AS80_Lu176, от 750,37 до 755,74 Бк. Паспорта для этого измерения нет. Среди 39 паспортных измерений наибольший размах у G1S24_Co60_P5, 0,500%.</p>
<p>Для G1S16_Ba133_P5 паспорт даёт 26 720,72 Бк. Интерполяторы дают 20 702–20 747 Бк, матрица 25 821,68 Бк. Во всех четырёх вариантах с кривой одни и те же 14 измерений выходят за допуск. С матрицей все 39 попадают в допуск, средняя абсолютная относительная ошибка 1,731%, медиана 1,244%.</p>
"""
report+=img('passport','Допуск взят из tools/pie/passport.py. К указанной для источника относительной погрешности добавлены 3 процентных пункта. Это критерий проекта.')
report+="""
<h2 id="dose">Мощность амбиентного эквивалента дозы H*(10)</h2>
<p>У 42 измерений доступны все четыре оценки по кривой. Самые большие размахи получены для G1S16_Cd109_P5 (4,970%), G1S16_Am241_P5 (2,664%), G1S24_Cd109_P5 (2,255%), G1S24_Am241_P5 (2,179%) и G1S16_Am241_P25 (2,042%). У остальных размах меньше 0,62%.</p>
<p>При восстановлении потока изменение малой эффективности на нижнем участке кривой заметно влияет на вес зарегистрированных импульсов. В G1S16_Cd109_P5 в диапазоне 13,12–17,22 кэВ у каждого метода 47 645 отсчётов. Вклад диапазона меняется от 44,872 до 48,912 нЗв/ч. Остальная часть спектра компенсирует около 0,150 нЗв/ч этой разности. Это интервал зарегистрированной энергии, его нельзя автоматически отождествлять с отдельной линией источника.</p>
"""
cdrows=[]
for m in 'ABCD':
    b=min((r for r in bins if r['method']==m and r['spectrum']==cd),key=lambda r:r['low_keV'])
    if m=='A':
        baseline_weight=b['weight']
    cdrows.append([m,fmt(b['weight'],6),fmt(1000*b['rate_uSv_h'],3),
                   fmt(1000*b['rate_uSv_h']*baseline_weight/b['weight'],3),fmt(sum(parts[m]),3)])
report+='<p>В этом интервале работает плавное ограничение <code>DoseRateManager.FloorWeight</code>. Вес зависит от отношения эффективности в центре интервала (15,168 кэВ) к максимальной эффективности. Он умножает восстановленный поток. Для проверки отдельно заменим только этот последний множитель на вес A, сохранив рассчитанные каждым методом энергию и остальные величины. При одинаковом весе вклад D был бы даже на 0,706 нЗв/ч ниже A. Значит, именно изменение веса определяет направление и основную величину разности. Это разложение результата по множителям, без повторной подгонки.</p>'
report+=table(['Метод','Вес','Вклад, нЗв/ч','Вклад при весе A, нЗв/ч','Суммарная мощность дозы, нЗв/ч'],cdrows)
report+=img('cadmium','Для удобства на этом графике использованы нЗв/ч. В таблице и выгрузке использованы мкЗв/ч.')
report+="""
<p>Для ASN16_Lu176 все методы по кривой выдали предусмотренный отказ. По расчёту до кристалла доходит около 46% нерассеянного потока с учётом весов по дозе. При таком самопоглощении приближение для тонкой пробы неприменимо. Этот отказ исключён только из статистики дозы по кривой. Матричный расчёт дал 0,193199 мкЗв/ч.</p>
<aside><b>Граница вывода.</b> Независимого эталона мощности дозы для этих измерений нет. Медиана абсолютного изменения при переходе от штатной кривой к матрице составила 32,15% по дозе и 2,91% по активности. В этом сравнении меняется вся модель отклика. По близости к матричной дозе выбирать лучший интерполятор нельзя.</aside>
<h2 id="all">Результаты по каждому спектру</h2>
<p>Сначала приведена активность в Бк, далее мощность дозы в мкЗв/ч. М — матрица, Δ — размах в процентах. Прочерк в паспорте обозначает отсутствие эталона, в дозе — отказ. Для прокрутки таблицы по горизонтали используйте полосу внизу.</p>
<input id="filter" type="search" aria-label="Поиск по спектру" placeholder="Например, Cd109 или G1S24"> <span id="counter">43 из 43</span>
"""
report+=table(['Спектр','Паспорт, Бк',*['Бк '+m for m in 'ABCDМ'],'Δ Бк, %',*['мкЗв/ч '+m for m in 'ABCDМ'],'Δ дозы, %'],details,'measured')
report+="""
<h2 id="design">Как проведено сравнение</h2>
<ol>
<li>Взяты все 43 измерения с известной геометрией из части known малой базы после исключения ASN16_Cs137. Состав выборки — G1S16 (23), G1S24 (15), AS80x80 (3), ASN16 (2). Массивы каналов различны. Повторные измерения одних и тех же источников не являются независимыми эталонами.</li>
<li>Использованы полные кривые из файлов, без разрежения. A — кусочно-линейная интерполяция ln ε по ln E, B — монотонный кубический сплайн ε по E, C — монотонный кубический сплайн ln ε по ln E, D — кусочно-линейная ε по E. Для кубических вариантов использован MathNet CubicSplineMonotone.</li>
<li>Для каждого спектра сохранены исходные каналы, калибровка, живое время, геометрия, настройка фона FSA и проектные ограничения полосы. В шести случаях по правилам корпуса нижняя граница подгонки 30 кэВ. Отдельно пересчитано пересечение кривой с 10% её максимума, используемое при отборе линий. Максимальный сдвиг порога относительно A для B, C и D равен 0,171, 0,076 и 0,403 кэВ. Дополнительный прогон с порогом A дал те же целевые активности.</li>
<li>В FSA использована библиотека образца. В таблице одна целевая компонента на спектр, без повторного суммирования дочерних нуклидов. Цель обнаружена во всех вариантах. Слепая идентификация смесей не проверялась. Для 39 эталонов паспортная активность приведена к дате измерения проектным расчётом. Из них 38 приходятся на G1S. Нет эталона для AS80_Lu176, AS80_Th232Medal, ASN16_Lu176 и ASN16_Lu176_P0. Для этих четырёх файлов загрузчик сообщил о пропуске старого поля ROIConfigReference во всех вариантах.</li>
<li>Результаты штатной сборки сопоставлены с инструментированной по выгрузке компонент FSA. Мощность дозы независимо пересчитана прямым вызовом DoseRateManager из исходного XML и проверена суммой вкладов диапазонов. В матричном режиме проверены соответствие геометрии, фактическое использование матрицы и режим дозы.</li>
<li>Пары сравнивались до округления. Каждое измерение имеет одинаковый вес. Процентили рассчитаны с линейной интерполяцией между порядковыми статистиками. Разница между методами не задаёт неопределённость физического измерения. Вывод ограничен этой выборкой и этими сетками эффективности.</li>
</ol>
<p>Для решения о смене метода полезнее всего измерения Cd-109 и Am-241 с независимо определённой мощностью дозы в той же геометрии и дополнительными опорами эффективности в диапазоне 13–23 кэВ.</p>
<script>
const input=document.querySelector('#filter'),rows=[...document.querySelectorAll('#measured tbody tr')];
input.oninput=()=>{let n=0;for(const row of rows){row.hidden=!row.cells[0].textContent.toLowerCase().includes(input.value.toLowerCase().trim());if(!row.hidden)n++}document.querySelector('#counter').textContent=n+' из '+rows.length}
</script></main></html>"""
(OUT/'report.html').write_text(report,encoding='utf-8')
