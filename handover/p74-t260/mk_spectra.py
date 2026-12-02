# -*- coding: utf-8 -*-
u"""П74 (`T260`): сборка КОПИЙ спектров витрины FSA — `tools/fsa_showcase/spectra/`.

Исходники на YandexDisk и в OneDrive — ТОЛЬКО ЧТЕНИЕ; корпус — только чтение.

  * `ASN16_Cs137_house.xml`   — `!ASN16\\Cs 137 в домике 24.11.2022.xml` байт в байт:
    фон ВСТРОЕН (`<BackgroundEnergySpectrum>`), кривая «Точка в защите» guid
    `c482e3bc-…` с геометрией (точка, домик, CsI 15×18×60) — та, что видит Amber.
    Матрица — по этой геометрии, в складе витрины (`scenes/ASN16_point_house.in`,
    выписан `ExportScene.cs`; круг Render сошёлся побайтно).
  * `AS80_Th232_disk.xml`     — `!AS80x80\\калибровка 08.09.2026\\Th-232.xml`, фон
    встроен; узел `<Efficiency>` ЗАМЕНЁН узлом корпусного `AS80_Th232Medal.xml`
    (сцена `AS80_th_disk`, guid `c2b5212c-…`, ториевое стекло 4.345 г/см³ по
    `AMBER3`): у Amber в файле лежит геометрия того же диска, но с веществом
    «Glass, plate» 2.4 г/см³ (клеймо `0772361e…` против `24850bda…` сцены),
    и матрица корпусной сцены к ней не подошла бы. Матрица — живой склад корпуса
    по guid (ссылка, не копия).
  * `ASN16_Radon_filter2.xml` — `!ASN16\\Радон деревня 11 часов спустя.xml` байт в
    байт; узел `<Efficiency>` (сцена `ASN16_rn_side`, широкая грань, вата 0.15)
    вписывает `CorpusEffProbe` при `rebuild_store.ps1` — здесь его нет.

Уголь `G1S24_Rn222Coal_Mar_eq01` и `ASN16_Cs137_10cm` витрина берёт из
`tools/CORPUS/corpus/spectra/` по пути (в манифесте `showcase.json`), копий не держит.

  python handover/p74-t260/mk_spectra.py
"""
import hashlib
import os
import re
import sys
from pathlib import Path
from xml.parsers import expat

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, os.pardir, os.pardir))
OUT = os.path.join(REPO, 'tools', 'fsa_showcase', 'spectra')
YD = u'D:\\YandexDisk\\Спектры'
SRC = {
    u'ASN16_Cs137_house.xml': os.path.join(YD, u'!ASN16', u'Cs 137 в домике 24.11.2022.xml'),
    u'ASN16_Radon_filter2.xml': os.path.join(YD, u'!ASN16', u'Радон деревня 11 часов спустя.xml'),
    u'AS80_Th232_disk.xml': os.path.join(YD, u'!AS80x80', u'калибровка 08.09.2026', u'Th-232.xml'),
}
CORPUS_TH = os.path.join(REPO, 'tools', 'CORPUS', 'corpus', 'spectra', 'AS80_Th232Medal.xml')


def sha(data):
    return hashlib.sha256(data).hexdigest()[:16]


def efficiency_node(document, label):
    u"""Байтовые границы первого узла Efficiency с прямым первым элементом Guid."""
    parser = expat.ParserCreate(encoding='UTF-8', namespace_separator=' ')
    stack = []
    start = end = depth = None
    has_response = False

    def open_element(name, attributes):
        nonlocal start, depth, has_response
        if stack:
            parent, parent_start, has_children = stack[-1]
            stack[-1] = (parent, parent_start, True)
            if start is None and parent == 'Efficiency' and name == 'Guid' and not has_children:
                start = parent_start
                depth = len(stack)
        if end is None and len(stack) == depth and name == 'UseResponseMatrix':
            has_response = True
        stack.append((name, parser.CurrentByteIndex, False))

    def close_element(name):
        nonlocal end
        if end is None and len(stack) == depth and name == 'Efficiency':
            end = document.index(b'>', parser.CurrentByteIndex) + 1
        stack.pop()

    parser.StartElementHandler = open_element
    parser.EndElementHandler = close_element
    try:
        parser.Parse(document, True)
    except expat.ExpatError as error:
        raise ValueError('%s — неверный XML %s' % (label, error)) from error
    if start is None:
        return None
    if not has_response:
        raise ValueError(u'%s — узел Efficiency без UseResponseMatrix' % label)
    return start, end


def main():
    th = u'AS80_Th232_disk.xml'
    try:
        documents = {name: Path(src).read_bytes() for name, src in SRC.items()}
        messages = [u'%s <- %s  sha %s' % (name, src, sha(documents[name])) for name, src in SRC.items()]

        # Th-232: узел Efficiency из корпусной сцены AS80_th_disk.
        original = documents[th]
        corpus = Path(CORPUS_TH).read_bytes()
        mine = efficiency_node(original, SRC[th])
        theirs = efficiency_node(corpus, CORPUS_TH)
        if mine is None or theirs is None:
            raise ValueError(u'узел Efficiency не найден: свой %r, корпусный %r' % (mine, theirs))
        donor = corpus[theirs[0]:theirs[1]]
        node = donor.decode('utf-8')
        guid = re.search(r'<Guid>([^<]+)</Guid>', node)
        gname = re.search(r'<Name>([^<]+)</Name>', node)
        old = re.search(r'<Guid>([^<]+)</Guid>', original[mine[0]:mine[1]].decode('utf-8'))
        if not guid or not gname or not old:
            raise ValueError(u'в узле Efficiency не хватает Guid или Name')
        documents[th] = original[:mine[0]] + donor + original[mine[1]:]
        # Префикс донора может быть объявлен за пределами узла.
        efficiency_node(documents[th], th)

        sys.path.insert(0, os.path.join(REPO, 'tools', 'CORPUS', 'scripts'))
        from matrix_install import install_matrices

        Path(OUT).mkdir(parents=True, exist_ok=True)
        install_matrices([(data, Path(OUT) / name) for name, data in documents.items()],
                         copy=lambda data, path: Path(path).write_bytes(data))
    except (OSError, ValueError) as error:
        print(u'Не удалось собрать копии витрины — %s' % error, file=sys.stderr)
        return 1

    for message in messages:
        print(message)
    print(u'AS80_Th232_disk.xml: узел Efficiency %s (%s) заменён корпусным %s (%s); sha %s'
          % (old.group(1), u'Amber', guid.group(1), gname.group(1), sha(documents[th])))
    return 0


if __name__ == '__main__':
    sys.exit(main())
