# -*- coding: utf-8 -*-
"""Разбор стекового профиля PerfView: включительное и собственное время по функциям.

Плоский CSV, которым мы пользовались, приписывает сэмпл ИМЕНИ ВЕРХНЕГО ФРЕЙМА, и
на инлайненном коде это врёт — дважды за заход снятие работы с «горячей строки»
дало ноль. Здесь берутся полные стеки: у каждой функции считается ВКЛЮЧИТЕЛЬНОЕ
время (сэмпл засчитывается функции, если она где-то есть в стеке — по одному разу,
даже если рекурсия) и СОБСТВЕННОЕ (функция на вершине стека).
"""
import io, re, sys, collections

if not 2 <= len(sys.argv) <= 3:
    print('usage: stacks.py <perfview.xml> [top]', file=sys.stderr)
    sys.exit(2)

path = sys.argv[1]
try:
    top = int(sys.argv[2]) if len(sys.argv) > 2 else 30
    if top <= 0:
        raise ValueError('top: нужно положительное число строк')
    with io.open(path, encoding='utf-8-sig') as source:
        txt = source.read()
except (OSError, ValueError) as error:
    print('%s: %s' % (path, error), file=sys.stderr)
    sys.exit(2)

frames = {}
for m in re.finditer(r'<Frame ID="(\d+)">(.*?)</Frame>', txt, re.S):
    frames[int(m.group(1))] = m.group(2)

caller, frame_of = {}, {}
for m in re.finditer(r'<Stack ID="(\d+)" CallerID="(-?\d+)" FrameID="(\d+)"', txt):
    sid = int(m.group(1))
    caller[sid] = int(m.group(2))
    frame_of[sid] = int(m.group(3))

samples = collections.Counter()
for m in re.finditer(r'<Sample ID="\d+" Time="[\d.]+" StackID="(\d+)"', txt):
    samples[int(m.group(1))] += 1

total = sum(samples.values())
if not total:
    print('%s: нет сэмплов в профиле' % path, file=sys.stderr)
    sys.exit(2)


def short(name):
    name = re.sub(r'^.*?!', '', name)
    name = re.sub(r'BecquerelMonitor\.EfficiencyMaker\.', '', name)
    name = re.sub(r'\(.*$', '', name)
    return name


inc = collections.Counter()
exc = collections.Counter()
incomplete = 0
for sid, n in samples.items():
    leaf = frames.get(frame_of.get(sid))
    if leaf is not None:
        exc[short(leaf)] += n
    seen, visited, cur = set(), set(), sid
    has_gap = False
    while cur >= 0:
        if cur in visited or cur not in caller:
            has_gap = True
            break
        visited.add(cur)
        frame = frames.get(frame_of.get(cur))
        if frame is None:
            has_gap = True
        else:
            f = short(frame)
            if f not in seen:
                seen.add(f)
                inc[f] += n
        cur = caller[cur]
    if has_gap:
        incomplete += n

print('%s: сэмплов %d' % (path.split('\\')[-1], total))
print()
print('=== ВКЛЮЧИТЕЛЬНОЕ время (функция где-то в стеке) ===')
for name, n in inc.most_common(200):
    if name.startswith(('ROOT', 'Process', 'Thread', 'BROKEN')):
        continue
    if n * 100.0 / total < 1.0:
        break
    print('%6.1f %%  %s' % (n * 100.0 / total, name[:95]))
print()
print('=== СОБСТВЕННОЕ время (вершина стека) ===')
for name, n in exc.most_common(top):
    print('%6.1f %%  %s' % (n * 100.0 / total, name[:95]))
if incomplete:
    print('неполных стеков: %d сэмплов из %d, итоги частичные' % (incomplete, total), file=sys.stderr)
    sys.exit(1)
