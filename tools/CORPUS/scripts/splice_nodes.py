# -*- coding: utf-8 -*-
"""Гибридный корпус: шкала из одного прогона, ПШПВ из другого.

⛔ **Зачем.** Пересборка корпуса меняет ДВЕ вещи разом, и они связаны по
построению: правка выбора энергокалибровки меняет набор ПРИНЯТЫХ ЛИНИЙ, а
модель разрешения группы строится ровно по ним. Поэтому «пересобрали — Σχ²
выросло на 17 %» не называет причину: виновата шкала или ПШПВ, из этого числа
не видно. Разводится это только подменой узлов.

    python tools/CORPUS/scripts/splice_nodes.py --base=<корпус-А> --take=<корпус-Б>
                                                --node=ecal|fwhm --out=<куда>

Берётся ВСЁ из `--base`, и только названный узел заменяется на такой же из
`--take`. Остальные файлы корпуса (манифест, части, приборы, геометрии)
копируются из `--base` — разбор читает их, и подменять их незачем.

⚠ Узел ПШПВ бывает ТРЁХ видов (`SqrtFwhmCalibration`, `SimpleSqrtFwhmCalibration`,
`PowerFwhmCalibration`, см. `V2`), и в файле их может стоять несколько — на
`ResultData` и в корне. Меняются ВСЕ, иначе разбор возьмёт чужой (`B18`).
"""
from collections import defaultdict
import os
import re
import shutil
import sys
from xml.parsers import expat

# T137: cp1251-консоль не роняет печать знаков вне неё (⛔, →, σ): приговор кодом важнее вида.
for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(encoding='utf-8', errors='replace')
    except (AttributeError, ValueError):  # поток подменён (StringIO) или закрыт
        pass

FWHM_TAGS = ('SqrtFwhmCalibration', 'SimpleSqrtFwhmCalibration',
             'PowerFwhmCalibration')


XML_START = re.compile(rb"<(?:[^<>\x22\x27]|\x22[^\x22]*\x22|\x27[^\x27]*\x27)*>")


def nodes_by_slot(data, tags):
    parser = expat.ParserCreate(encoding='UTF-8', namespace_separator=' ')
    by_slot = defaultdict(list)
    stack = []
    next_result = 0
    namespaces = defaultdict(list)

    def start_namespace(prefix, uri):
        namespaces[prefix].append(uri)

    def end_namespace(prefix):
        namespaces[prefix].pop()

    def begin(tag, attrs):
        nonlocal next_result
        result, spectrum = stack[-1][:2] if stack else (-1, '')
        if tag == 'ResultData':
            result, spectrum = next_result, ''
            next_result += 1
        elif tag in ('EnergySpectrum', 'BackgroundEnergySpectrum'):
            spectrum = tag
        span = XML_START.match(data, parser.CurrentByteIndex) if tag in tags else None
        signature = [] if span is not None else stack[-1][3] if stack else None
        if signature is not None:
            xsi_type = attrs.get('http://www.w3.org/2001/XMLSchema-instance type')
            uri = None
            if xsi_type:
                prefix, delimiter, _ = xsi_type.strip().partition(':')
                binding = namespaces.get(prefix if delimiter else None)
                uri = binding[-1] if binding else None
            signature.append((tag, tuple(sorted(attrs.items())), uri))
        stack.append((result, spectrum, span, signature))

    def end(tag):
        result, spectrum, span, signature = stack.pop()
        if span is not None:
            start = span.start()
            stop = span.end() if span.group().endswith(b'/>') else data.index(b'>', parser.CurrentByteIndex) + 1
            by_slot[(result, spectrum)].append((start, stop, data[start:stop], tag, signature))

    parser.StartNamespaceDeclHandler = start_namespace
    parser.EndNamespaceDeclHandler = end_namespace
    parser.StartElementHandler = begin
    parser.EndElementHandler = end
    parser.Parse(data, True)
    return by_slot


def splice(base_text, take_text, node):
    tags = ('EnergyCalibration',) if node == 'ecal' else FWHM_TAGS
    base_data = base_text.encode('utf-8')
    try:
        base = nodes_by_slot(base_data, tags)
        take = nodes_by_slot(take_text.encode('utf-8'), tags)
    except expat.ExpatError as exc:
        return None, 'некорректный XML: %s' % exc
    if base.keys() != take.keys():
        return None, 'калибровочные узлы находятся в разных частях спектра'

    replacements = []
    for slot, old in base.items():
        new = take[slot]
        if len(old) != len(new):
            return None, 'узлов %d против %d в части %s' % (len(old), len(new), slot)
        if len(old) > 1:
            old = sorted(old, key=lambda span: span[3])
            new = sorted(new, key=lambda span: span[3])
            if [span[3] for span in old] != [span[3] for span in new]:
                return None, 'не совпадают типы нескольких калибровок в части %s' % (slot,)
        for (start, end, _, _, _), (_, _, piece, _, signature) in zip(old, new):
            replacements.append((start, end, piece, signature))

    out = base_data
    for start, end, piece, _ in sorted(replacements, reverse=True):
        out = out[:start] + piece + out[end:]
    if replacements:
        # Смена контекста может изменить смысл префикса, сохранив корректность XML.
        try:
            result = nodes_by_slot(out, tags) if out != base_data else base
        except expat.ExpatError as exc:
            return None, 'после подмены получился некорректный XML: %s' % exc
        actual = sorted((start, signature) for nodes in result.values()
                        for start, _, _, _, signature in nodes)
        expected = []
        delta = 0
        for start, end, piece, signature in sorted(replacements):
            expected.append((start + delta, signature))
            delta += len(piece) - (end - start)
        if actual != expected:
            return None, 'пространства имён переносимой калибровки различаются'
    return out.decode('utf-8'), None

def main():
    base = take = out = node = None
    for a in sys.argv[1:]:
        if a.startswith('--base='):
            base = a.split('=', 1)[1]
        elif a.startswith('--take='):
            take = a.split('=', 1)[1]
        elif a.startswith('--out='):
            out = a.split('=', 1)[1]
        elif a.startswith('--node='):
            node = a.split('=', 1)[1]
    if not (base and take and out and node in ('ecal', 'fwhm')):
        print(__doc__)
        return 2

    if os.path.exists(out):
        shutil.rmtree(out)
    shutil.copytree(base, out)
    sb, st = os.path.join(base, 'spectra'), os.path.join(take, 'spectra')
    done = skipped = incompatible = 0
    for name in sorted(os.listdir(sb)):
        if not name.endswith('.xml'):
            continue
        p_take = os.path.join(st, name)
        if not os.path.isfile(p_take):
            skipped += 1
            continue
        with open(os.path.join(sb, name), encoding='utf-8', newline='') as h:
            tb = h.read()
        with open(p_take, encoding='utf-8', newline='') as h:
            tt = h.read()
        res, err = splice(tb, tt, node)
        if res is None:
            print('  %-26s ПРОПУЩЕН: %s' % (name, err))
            skipped += 1
            incompatible += 1
            continue
        if res == tb:
            print('  %-26s ПРОПУЩЕН: калибровка без изменений' % name)
            skipped += 1
            continue
        with open(os.path.join(out, 'spectra', name), 'w',
                  encoding='utf-8', newline='') as h:
            h.write(res)
        done += 1
    print('узел %s подменён у %d спектров, пропущено %d -> %s'
          % (node, done, skipped, out))
    return 1 if incompatible else 0


if __name__ == '__main__':
    sys.exit(main())
