# -*- coding: utf-8 -*-
u"""Подменить матрицы отклика в каталоге прогона (`T35`).

Зачем. Вопрос `T35` — «как шум матрицы переходит в невязку разбора»: порог 5 %
НАЗНАЧЕН, а не выведен, и пока не измерено, что бывает при его превышении,
резать число историй вдесятеро нельзя. Чтобы это измерить, нужен прогон корпуса
на матрицах, посчитанных ДЕШЕВЛЕ, против той же базы.

⚠ Разбор берёт матрицу НЕ из корпуса. `ResponseMatrixStore` ищет её в
`config\\device\\response` РАБОЧЕГО КАТАЛОГА (`mk_appwd.ps1` их туда и
раскладывает), и имя файла — guid кривой, а не ключ геометрии. Поэтому подмена
делается здесь, а корпус не трогается вовсе.

Соответствие «ключ геометрии → guid» берётся из самих спектров: `index.csv`
называет спектры каждой геометрии, а guid стоит в узле `<Efficiency>` спектра.
Придумывать его иначе нельзя — на этом уже обжигались (`B14`: приёмка смотрела
`geometries/*.rmx`, а разбор берёт `geometries/response/<guid>.rmx`).

    python tools/CORPUS/scripts/mx_swap.py --from=<каталог с key.rmx> --wd=<каталог прогона>
    python tools/CORPUS/scripts/mx_swap.py --from=<каталог с key.rmx> --store

Для --store обязательны все сцены из index.csv. В локальном плече (--into
или --wd) по умолчанию берутся найденные матрицы известных сцен, как в
рецептах А/Б. Передайте --only=<ключи через запятую>, чтобы проверить все
ожидаемые сцены плеча, или --all для полной перекладки в локальный каталог.
Если ожидаемой матрицы нет, перекладка не начинается.

⛔ **`--store` кладёт матрицы В САМ КОРПУС** (`geometries/response/<guid>.rmx`),
откуда их берёт `mk_appwd.ps1` для КАЖДОГО прогона. Ключ заведён 23.08.2026 при
`B20`: до него шага «перенести посчитанные матрицы в склад» не было ВООБЩЕ — он
делался руками, и потому не сделался. Цена этого измерена дважды: 18.08.2026
весь корпус (81 спектр понятной части) считался БЕЗ МАТРИЦЫ, потому что склад
остался от физики 11, а матрицы физики 12 лежали в `wd_p12_geom` под именами
геометрий. Отказ при этом не молчал — `matrix_note` писал «отпечаток НЕ
сошёлся», — но на него натыкались заново, пока шага не появилось.

⚠ `--wd` и `--store` НЕ взаимозаменяемы: первый правит ОДИН прогон и корпуса не
трогает (так измеряют A/B), второй меняет то, с чем поедут все следующие.
"""
import argparse
import csv
import io
import os
import shutil
import sys
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
CORPUS = os.path.abspath(os.path.join(HERE, os.pardir, 'corpus'))

# python -I does not put the script directory on sys.path.
sys.path.insert(0, HERE)
from matrix_install import install_with_diagnostics  # noqa: E402


def read_scene_index(corpus=None):
    path = os.path.join(CORPUS if corpus is None else corpus, 'geometries', 'index.csv')
    with io.open(path, encoding='utf-8-sig', newline='') as fh:
        return list(csv.DictReader(fh))


def key_to_guid(index_rows=None, corpus=None):
    u"""{ключ геометрии: guid кривой} по спектрам, на которые она ссылается."""
    corpus = CORPUS if corpus is None else corpus
    if index_rows is None:
        index_rows = read_scene_index(corpus)
    out = {}
    for row in index_rows:
        key = row['geometry']
        if key in out:
            continue
        spectrum = os.path.join(corpus, 'spectra', row['spectrum'] + '.xml')
        if not os.path.isfile(spectrum):
            continue
        rd = ET.parse(spectrum).getroot().find('ResultDataList/ResultData')
        eff = rd.find('Efficiency') if rd is not None else None
        guid = eff.findtext('Guid') if eff is not None else None
        if guid:
            out[key] = guid
    return out


def plan_response(source, store, expected, mapping):
    if not expected:
        raise OSError(u'нет матриц известных сцен для перекладки из %s' % source)
    keys = sorted(expected)
    without_guid = [key for key in keys if key not in mapping]
    if without_guid:
        raise OSError(u'нет guid для сцен: %s' % ', '.join(without_guid))
    if len({mapping[key].casefold() for key in keys}) != len(keys):
        raise OSError(u'несколько ожидаемых сцен имеют один guid')

    missing = [key for key in keys if not os.path.isfile(os.path.join(source, key + '.rmx'))]
    if missing:
        raise OSError(u'не нашлось в источнике: %d\n   %s' % (len(missing), '\n   '.join(missing)))
    return [(os.path.join(source, key + '.rmx'), os.path.join(store, mapping[key] + '.rmx'))
            for key in keys]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--from', dest='src', required=True, help=u'каталог с <ключ>.rmx')
    ap.add_argument('--wd', help=u'каталог прогона (копия wd_app)')
    ap.add_argument('--store', action='store_true',
                    help=u'класть в СКЛАД КОРПУСА geometries/response, а не в прогон')
    # `S138`: третья цель — ЧУЖОЙ склад (склад ПЛЕЧА). Нужна потому, что
    # плечо считается в свой каталог сцен, а оснастка берёт матрицы из его
    # `response`; без этого ключа плечо пришлось бы класть в склад корпуса,
    # то есть портить базу ради замера.
    ap.add_argument('--into', default=None,
                    help=u'каталог склада ПЛЕЧА: кладём в <каталог>/response')
    scope = ap.add_mutually_exclusive_group()
    scope.add_argument('--only', help=u'ожидаемые ключи сцен плеча через запятую')
    scope.add_argument('--all', action='store_true',
                       help=u'требовать все сцены из index.csv и в локальном назначении')
    args = ap.parse_args()

    picked = [bool(args.wd), bool(args.store), bool(args.into)]
    if sum(1 for x in picked if x) != 1:
        print(u'⛔ нужен РОВНО ОДИН из --wd, --store и --into: первый правит один'
              u' прогон, второй — склад корпуса (с ним поедут все следующие),'
              u' третий — склад отдельного плеча')
        return 2

    corpus_store = os.path.join(CORPUS, 'geometries', 'response')
    if args.into:
        store = os.path.join(os.path.abspath(args.into), 'response')
    elif args.store:
        store = corpus_store
    else:
        store = os.path.join(os.path.abspath(args.wd), 'config', 'device', 'response')
        if not os.path.isdir(store):
            print(u'⛔ нет %s — это не каталог прогона' % store)
            return 1

    live_store = os.path.normcase(os.path.realpath(corpus_store))
    writes_to_corpus = os.path.normcase(os.path.realpath(store)) == live_store
    if writes_to_corpus and args.only is not None:
        ap.error(u'--only используется для отдельного плеча; склад корпуса требует все сцены')

    source = os.path.abspath(args.src)
    if not os.path.isdir(source):
        print(u'⛔ нет каталога источника: %s' % source)
        return 1

    rows = read_scene_index()
    indexed = {row['geometry'] for row in rows}
    mapping = key_to_guid(rows)
    print(u'геометрий в index.csv с guid: %d' % len(mapping))

    if args.only is not None:
        expected = {key.strip() for key in args.only.split(',') if key.strip()}
        if not expected:
            ap.error(u'--only: укажите хотя бы один ключ сцены')
        unknown = sorted(expected - indexed)
        if unknown:
            ap.error(u'--only: нет ключей в index.csv: %s' % ', '.join(unknown))
    elif writes_to_corpus or args.all:
        expected = indexed
    else:
        expected = {key for key in indexed if os.path.isfile(os.path.join(source, key + '.rmx'))}

    try:
        pairs = plan_response(source, store, expected, mapping)
        if not args.wd:
            os.makedirs(store, exist_ok=True)
    except OSError as error:
        print(u'⛔ %s' % error, file=sys.stderr)
        return 1

    print(u'куда: %s' % store)
    if not install_with_diagnostics(pairs, copy=shutil.copyfile):
        return 1
    print(u'подменено матриц: %d' % len(pairs))
    return 0


if __name__ == '__main__':
    # T137: cp1251-консоль не роняет печать знаков вне неё (⛔, →, σ): приговор кодом важнее вида.
    for _stream in (sys.stdout, sys.stderr):
        try:
            _stream.reconfigure(encoding='utf-8', errors='replace')
        except (AttributeError, ValueError):  # поток подменён (StringIO) или закрыт
            pass
    sys.exit(main())
