#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Скоринг полноспектральной декомпозиции (pie) против истины корпуса.

Читает tools/CORPUS/corpus/manifest.csv и out/<группа>_<режим>_components.csv,
считает по каждому спектру попадания (все ли компоненты истины найдены)
и фантомы (найденные компоненты, которых в образце нет).

Критерий «найден»: share >= S_THR (доля в «пироге») И z >= Z_THR.

⛔ РЕШЕНИЕ ОДНО НА ЦЕПОЧКУ (`A280`, решение Amber 10.09.2026, дословно:
«Решение одно на цепочку»). Порог применяется к ЦЕПОЧКЕ ЦЕЛИКОМ: у неё одна
свободная амплитуда и один `z`, поэтому она принимается или отсеивается
целиком, поштучного отсева членов нет. Доля цепочки — СУММА долей её членов,
`z` — общий (при связке равновесием он у всех один; без связки берётся
наибольший).

Прежняя мерка спрашивала `share >= sthr and z >= zthr` у КАЖДОГО члена, то есть
судила поштучно величину, которая поцепочечная. Признак структурный и проверен
на двух приборах: число РАЗНЫХ значений `z` в спектре равно числу ЦЕПОЧЕК, а не
компонентов (`ASN16_Th232` 9 компонентов / 1 значение, `AS80_Th232WT20` 9 / 1).
На `AS80_Charoite` одно и то же z = 1.74 стояло и у `Bi-214` (доля 70.455 %), и
у `Po-210` (0.001 %), и все девять членов отваливались разом независимо от доли.

⚠ Следствие, которое надо знать, читая фантомы: цепочка теперь считается ОДНИМ
фантомом, а не своими членами поимённо, и в строке спектра называется именем
СЕМЕЙСТВА. Плечо А (прежняя поштучная мерка) — ключ `--per-member`.

Промахи разведены на ДВА РАЗРЯДА (`A279`, решение Amber 07.09.2026 «оставить
порог 4, но развести „не найден“ и „ниже предела обнаружения“»):

  MISS           — компонента в разборе нет вовсе либо его доля ниже S_THR;
  НИЖЕ-ПРЕДЕЛА   — компонент в разборе ЕСТЬ и доля проходит, а z ниже Z_THR:
                   набор просто не позволяет его различить (МДА).

⛔ Это МЕТКА, а не исключение из счёта: recall, фантомы и подавленные считаются
ровно как прежде, до последней цифры. Разряд виден в строке спектра и в сводке
под «итого», без ключей.

Соответствие истине. Цепочка манифеста разворачивается в компоненты pie
по CHAIN_MAP: равновесный «U-238» манифеста = «U-238 (голова)» + «Ra-226»,
и найти требуется ОБА; «U-238u» (урановое стекло) — только голова. Th-228
и Th-232 — одно семейство (подцепочка засчитывается за цепочку и
наоборот). Для спектров без вычтенного/встроенного фона комнатные
Th-232/Ra-226/K-40 считаются «мягкими» фантомами: физически они в
спектре есть.

Покрытие. Ожидаемые спектры задаёт манифест после отбора по части,
разрешению и явному списку --only. Спектр без строк в components.csv
попадает в таблицу как «НЕТ РЕЗУЛЬТАТА» и целиком считается промахом,
даже если группа вообще не оставила файлов. Для намеренного подмножества
передайте --only с тем же списком, что использовался при прогоне.

Часть корпуса (`--part`). С 09.08.2026 корпус разделён `corpus/parts.csv` на
«понятную» часть (геометрия восстановлена, матрица отклика есть) и
«непонятную» (ни того, ни другого); германий помечен `excluded` и не
считается никогда (приказ Amber 08.08.2026). Это две разные модели, и
общее число по ним — среднее двух разных вещей, поэтому часть печатается
в шапке и в итоговой строке ВСЕГДА, даже когда взят весь корпус.

Состав приложения (`--members`). `tools/pie` раскладывает спектр на ЦЕПОЧКИ
(компонент «Th-232»), а полноспектральный разбор в самой программе
(`CorpusFsaProbe`) — на ДОЧЕРНИЕ нуклиды: состав задаёт поиск пиков, а он
подписывает пики Ac-228, Pb-212, Tl-208. Ключ разворачивает цепочку
манифеста в её членов; цепочка засчитана, если найден хоть один из них.
Список членов взят из `nucdb` (`tools/CORPUS/scripts/chains.py`,
`chain_branches` с отсечкой 1e-4), а не выдуман.

Запуск:  python tools/pie/score.py [--sthr 3] [--zthr 4] [--mode snip]
                                   [--part known|unknown|all] [--members]

✅ ПОРОГ `--sthr` = 0.30 % ВЫВЕДЕН РАЗВЁРТКОЙ 23.08.2026 (`S90`, решение Amber
«по самой слабой части»). Колонка `share_pct` с этого дня несёт ДОЛЮ СЛОЯ —
вклад компонента в полный счёт модели с разнесённой подложкой (`S76`), ту же
величину, что печатает легенда; прежде там был «пирог» по пиковым отсчётам среди
нуклидных образов, и прежнее умолчание 3 % относилось к нему.

⛔ **Развёртка вышла ПЛОСКОЙ по жёстким фантомам — их НОЛЬ при любом пороге от
0.1 до 10 % в обеих частях**, и это не удача, а следствие `S56`: библиотека
собирается по объявленной пробе, фантому взяться неоткуда. Значит правило
«самый низкий порог с наименьшим числом фантомов» здесь не работает вовсе, и
выбирать пришлось по ДРУГОМУ размену — recall против «комнатных».

⛔ **Части требуют РАЗНОГО, и это тоже находка.** У понятной recall держится
99 % до порога 7 %, а комнатные падают 56 → 0 бесплатно; у непонятной recall
падает уже с 0.5 % (98 → 96 %) и к 7 % доходит до 77 %. Выбран **самый высокий
порог, который не стоит recall НИ ОДНОЙ части** — 0.30 %: понятная 99 %,
непонятная 98 %. Цена — 44 и 47 комнатных.

Развёртка: `python tools/pie/sweep_sthr.py --out-dir=<каталог прогона>`.

⛔ **Признак `ПОДАВЛЕН` (`S95`, 24.08.2026): приборный образ пересилил ВЕСЬ
объявленный нуклидный состав.** Заведён потому, что мерка этого не видела ПО
ПОСТРОЕНИЮ: строки `kind == 'nuisance'` просто пропускались, а recall спрашивает
«нуклид назван?», а не «нуклид ли объясняет спектр». Так мимо прошли `B24`
(`G1S16_Ba133_P5`: `Esc-NaI` 61 % и НИ ОДНОЙ нуклидной строки у бария от
бариевого источника — recall при этом 99 %) и `G1S24_Cd109_P5` (`Xray-I` 82 %
против Cd-109 14 %).

Сравнивается со ВСЕЙ суммой нуклидных долей, а не с крупнейшей строкой: у
цепочки доля разложена по десятку дочерних, и обратное рассеяние 33 % больше
любой одной из них, не будучи больше их суммы (проверено: с «крупнейшей»
признак срабатывал 17 раз из 120, со «всей суммой» — 10, и лишние были ряды).
`Ann-511` исключена всегда (`SUPPRESS_EXEMPT`): у β⁺-излучателя 511 кэВ —
излучение самой пробы, и четыре спектра Na-22 кричали бы вечно.

Счёт по базам: `out_v3` понятная **2** (в том числе сам дефект `B24`), `out_v5`
**1**, непонятная `out_v5` **5**; прогон с сеткой нуля ±16 кэВ — **2** (ловит
порчу `G1S16_Cd109_P5`, где recall остаётся 99 %).

⛔ **`СОСТАВА НЕТ ВОВСЕ` (`T118`) — отдельный разряд внутри подавленных, а не
их частный случай на глаз.** Сумма нуклидных долей РОВНО ноль при живом
приборном образе значит не «состав слабее», а «спектр назвать нечем», и это
самое важное число случая; в сравнении долей оно пряталось за «(61.0%>0.0%)» и
читалось как «один образ больше прочих». Строка печатается всегда, нулём в том
числе, и на recall, фантомы и счёт подавленных не влияет ничем.

⛔ **МЕТРИКА ПАСПОРТА (`AMBER153` (а), П214 02.10.2026) — после всех итогов,
ВСЕГДА.** Recall и χ² спрашивают «назван ли нуклид» и «как легла модель», но не
«сколько его»; активность против паспорта (`manifest.why`, приведённого распадом
на начало набора; объёмные эталоны — × масса по сосуду файла) не читал никто, и
занижение на 5…40 % не было видно ни в одном заглавном числе. Счёт —
`passport.py` (там же правило и шаблоны опор); порог ±(dA + 3 %). Это МЕТКА: ни
одна графа выше от неё не меняется, строки итога её не содержат (читатели
`check_declared_base.py`, `sweep_sthr.py` разбирают «итого» и «sum chi2/ndf»).
"""
import argparse
import csv
import io
import math
import os
import sys
from collections import defaultdict

HERE = os.path.dirname(os.path.abspath(__file__))
MANIFEST = os.path.join(HERE, '..', 'CORPUS', 'corpus', 'manifest.csv')
# Правило метки-члена ряда — общее с приложением (`T259`, `chain_labels.py`).
sys.path.insert(0, os.path.join(HERE, '..', 'CORPUS', 'scripts'))
import chain_labels                                   # noqa: E402
import chains                                         # noqa: E402
DETECTORS = os.path.join(HERE, '..', 'CORPUS', 'corpus', 'detectors.csv')
PARTS = os.path.join(HERE, '..', 'CORPUS', 'corpus', 'parts.csv')
OUT = os.path.join(HERE, 'out')

# манифест -> компоненты. Компонент U-238 в pie — только голова ряда
# (радиевая ветвь вырезана и живёт в Ra-226), поэтому равновесный «U-238»
# манифеста означает оба компонента, а «U-238u» (стекло) — только голову.
CHAIN_MAP = {
    'Th-232': ['Th-232'], 'Th-228': ['Th-228'], 'Ra-226': ['Ra-226'],
    'U-238': ['U-238', 'Ra-226'], 'U-238u': ['U-238'], 'U-235': ['U-235'],
}
# (`T259`) Метка-ЧЛЕН ряда («Rn-222», «Rn-220», «Pb-214»…) — подряд от этого
# члена по правилу приложения (`FsaSampleChain.FromLabel`; здесь —
# `chain_labels.chain_root`: разбор «Xx-NNN», распадается ли по nucdb, обрыв
# по периоду). В истине pie такой член засчитывается СЕМЕЙСТВОМ того ряда из
# `CHAIN_MAP`, в чей обход он входит (Rn-222 → Ra-226; Rn-220 → торий): разбор
# приложения называет дочерние (Pb-214, Bi-214), и семейство у них то же, что у
# всего ряда. Неизвестная база метка — отказ словами, как у `CHAIN_MAP`.
# Кэш — чтобы не ходить в базу на каждой строке манифеста.
_MEMBER_CHAIN = {}


def chain_components(label):
    """Метка ряда манифеста → компоненты pie (истина)."""
    if label in CHAIN_MAP:
        return CHAIN_MAP[label]
    if label in _MEMBER_CHAIN:
        return _MEMBER_CHAIN[label]
    root, _ = chain_labels.chain_root(label)          # ValueError — неизвестная метка
    c = chains.conn()
    try:
        for series in CHAIN_MAP:
            if series == chain_labels.GLASS_LABEL:
                continue
            if root in chains.chain_branches(chains.CHAINS[series], c):
                _MEMBER_CHAIN[label] = CHAIN_MAP[series]
                return CHAIN_MAP[series]
    finally:
        c.close()
    raise ValueError('метка ряда %r: нуклид %s не входит ни в один ряд CHAIN_MAP (%s) — '
                     'семейство истины назначить нечем (T259)'
                     % (label, root, ', '.join(k for k in CHAIN_MAP if k != chain_labels.GLASS_LABEL)))
# ⛔ Ключ обязан быть здесь у КАЖДОГО нуклида манифеста: отсутствие ключа и
# явный `None` раньше значили одно и то же — молчаливый пропуск, — и девять
# нуклидов корпуса в истину не попадали вовсе (`S59`, найдено 18.08.2026).
# Пока библиотеку задавал поиск пиков по поставочному конфигу, это было почти
# безобидно: компонента всё равно не возникало. С `S56` компонент строится из
# `nucdb` для любого объявленного нуклида, и такой пропуск превращает НАЙДЕННЫЙ
# нуклид в ФАНТОМ — у Cd-109, Y-88, Zn-65 и прочих разом, примерно на двадцати
# спектрах понятной части.
#
# `None` оставлен осмысленным значением: «в истину не идёт» (таких сейчас нет).
# Неизвестный ключ теперь РОНЯЕТ прогон, как это давно сделано у `CHAIN_MAP`.
NUCLIDE_MAP = {
    '40K': 'K-40', '137CS': 'Cs-137', '241AM': 'Am-241', '60CO': 'Co-60',
    '131I': 'I-131', '152EU': 'Eu-152', '133BA': 'Ba-133', '176LU': 'Lu-176',
    '88Y': 'Y-88', '139CE': 'Ce-139', '109CD': 'Cd-109', '207BI': 'Bi-207',
    '22NA': 'Na-22', '44TI': 'Ti-44', '54MN': 'Mn-54', '57CO': 'Co-57',
    '65ZN': 'Zn-65',
}
# компонент -> семейство (взаимозачёт при коллинеарных цепочках)
FAMILY = {
    'Th-232': 'thorium', 'Th-228': 'thorium',
}
# ⛔ Вездесущие ряды: найденные, но не названные истиной, считаются МЯГКИМИ
# («комнатными»), а не фантомами — решение Amber 18.08.2026 на прямой вопрос
# `S59` «б»: «по сути да, там NORM». То есть природный ряд, обнаруженный в
# пробе после вычитания фона, — это не выдумка разбора, а либо NORM самой
# пробы, либо недовычтенный фон; и то и другое физически есть.
#
# ⚠ Прежде это правило НЕ РАБОТАЛО ВООБЩЕ, по двум причинам сразу, и обе
# исправлены здесь: (1) оно стояло под условием «у спектра нет фона», а
# спектров без фона в корпусе-129 ровно ноль; (2) сравнение было `c in ROOM`,
# где `c` — имя компонента, а под `--members` компоненты называются ДОЧЕРНИМИ
# (`Ac-228`, `Pb-214`), и ни одно из них в множество не входило. Сравнивать
# надо СЕМЕЙСТВО. До `S56` это было почти безобидно — вездесущие попадали в
# библиотеку редко; после `S56` они предъявляются каждому спектру, и все 55
# «фантомов» понятной части оказались ими.
#
# Считаются они отдельной колонкой («+N комнатных»), а не молча прощаются:
# рост этого числа — сигнал про фон и про пробу, и терять его нельзя.
ROOM = {'Th-232', 'Ra-226', 'K-40'}
ROOM_FAMILIES = {'thorium', 'Ra-226', 'K-40'}

# ⛔ ПОРОГИ КРИТЕРИЯ «НАЙДЕН» — ОДНО ОБЪЯВЛЕНИЕ НА ВЕСЬ ПРОЕКТ (`A282`).
# Прежде умолчание жило только в `argparse` этого файла, а `compare.py` держал
# свою копию — и когда развёртка `S90` (23.08.2026) сменила 3 % на 0.30 %, копия
# осталась старой на полгода: два читателя одного прогона печатали recall по
# РАЗНЫМ критериям и оба молча. Значение выведено развёрткой, объяснение — в
# шапке файла; менять его здесь, а не в двух местах.
S_THR = 0.30
Z_THR = 4.0

#: `S95`: приборный образ, аннигиляция ИСКЛЮЧЕНА из признака «состав подавлен».
#: У β⁺-излучателя (Na-22 корпуса) 511 кэВ — излучение САМОЙ пробы, а не образ
#: прибора: Ann-511 там законно держит две трети счёта, и признак кричал бы на
#: четырёх спектрах всегда. Отличить эту аннигиляцию от рождённой парами в
#: защите по одной доле нельзя, поэтому исключается всегда — и это ограничение
#: признака, а не его настройка.
SUPPRESS_EXEMPT = {'Ann-511'}

# Члены цепочек для `--members`: разбор в приложении раскладывает спектр на
# ДОЧЕРНИЕ нуклиды, потому что состав библиотеки задаёт поиск пиков, а он
# подписывает пики Ac-228, Pb-212, Tl-208 (см. FsaLibrary.BuildFromPeaks —
# «разрез цепочки получается сам»). Списки сняты из nucdb:
#
#   python -c "import chains; print(chains.chain_branches('232TH', chains.conn(), 1e-4))"
#
# Радиевая ветвь у U-238 не повторяется нарочно: манифест уже разворачивает
# равновесный «U-238» в «U-238 + Ra-226» через CHAIN_MAP, и дочерние радия
# принадлежат семейству Ra-226 в обоих случаях. Стабильные концы (Pb-206,
# Pb-207, Pb-208) выброшены — у них нет ни распада, ни линий.
CHAIN_MEMBERS = {
    'Th-232': ['Th-232', 'Ra-228', 'Ac-228', 'Th-228', 'Ra-224', 'Rn-220',
               'Po-216', 'Pb-212', 'Bi-212', 'Tl-208', 'Po-212'],
    'Th-228': ['Th-228', 'Ra-224', 'Rn-220', 'Po-216', 'Pb-212', 'Bi-212',
               'Tl-208', 'Po-212'],
    'Ra-226': ['Ra-226', 'Rn-222', 'Po-218', 'At-218', 'Pb-214', 'Bi-214',
               'Po-214', 'Pb-210', 'Bi-210', 'Po-210', 'Tl-210'],
    'U-238': ['U-238', 'Th-234', 'Pa-234m', 'Pa-234', 'U-234', 'Th-230'],
    'U-235': ['U-235', 'Th-231', 'Pa-231', 'Ac-227', 'Th-227', 'Fr-223',
              'Ra-223', 'Rn-219', 'Po-215', 'Pb-211', 'Bi-211', 'Tl-207',
              'Po-211'],
}
# дочерний -> семейство цепочки; заполняется при --members
MEMBER_FAMILY = {}


def family(comp):
    if MEMBER_FAMILY:
        return MEMBER_FAMILY.get(comp, FAMILY.get(comp, comp))
    return FAMILY.get(comp, comp)


def enable_members():
    """Развернуть цепочки в дочерние нуклиды (состав приложения)."""
    for chain, members in CHAIN_MEMBERS.items():
        fam = FAMILY.get(chain, chain)
        for member in members:
            # Столкновений быть не должно: радиевая ветвь названа один раз.
            # Если появится — молчать нельзя, иначе дочерний уедет в чужое
            # семейство и станет то промахом, то фантомом.
            if MEMBER_FAMILY.get(member, fam) != fam:
                sys.exit('дочерний %s принадлежит двум семействам: %s и %s'
                         % (member, MEMBER_FAMILY[member], fam))
            MEMBER_FAMILY[member] = fam


def read_only(spec):
    """Множество ключей из `--only`: список через запятую либо файл (`S136`).

    Файл читается как csv/txt, где ключ — ПЕРВЫЙ столбец; строки, начинающиеся
    с `#`, и заголовок `spectrum,...` пропускаются. Так один и тот же
    `corpus/mini.csv` служит и определением базы, и её списком для счёта: два
    списка разошлись бы молча, а одного разойтись не с чем.
    """
    if os.path.exists(spec):
        names = set()
        with io.open(spec, encoding='utf-8-sig') as f:
            for line in f:
                line = line.strip()
                if not line or line.startswith('#'):
                    continue
                key = line.split(',')[0].strip()
                if not key or key == 'spectrum':
                    continue
                names.add(key)
        return names
    return {x.strip() for x in spec.split(',') if x.strip()}


def load_parts():
    """Спектр -> часть корпуса (known / unknown / excluded)."""
    parts = {}
    if not os.path.exists(PARTS):
        return parts
    with open(PARTS, encoding='utf-8-sig', newline='') as fh:
        for row in csv.DictReader(fh):
            if row.get('spectrum'):
                parts[row['spectrum']] = row['part']
    return parts


def load_resolutions():
    """Группа -> ПШПВ на 662 кэВ, % (последняя колонка detectors.csv)."""
    res = {}
    with open(DETECTORS, encoding='utf-8-sig') as fh:
        for row in csv.reader(fh):
            if len(row) < 2 or not row[0] or row[0].startswith('#'):
                continue
            try:
                resolution = float(row[-1])
            except ValueError:
                resolution = math.nan
            if math.isfinite(resolution) and resolution > 0.0:
                res[row[0]] = resolution
            else:
                res.pop(row[0], None)
    return res


def load_truth(manifest=None):
    truth = {}
    with open(manifest or MANIFEST, encoding='utf-8-sig') as fh:
        for row in csv.DictReader(fh):
            comps = set()
            for ch in (row['chains'] or '').split(';'):
                ch = ch.strip()
                if not ch:
                    continue
                try:
                    comps.update(chain_components(ch))
                except ValueError as why:
                    sys.exit('манифест: неизвестная цепочка %r у %s — %s' % (ch, row['key'], why))
            for nu in (row['nuclides'] or '').split(';'):
                nu = nu.strip()
                if not nu:
                    continue
                if nu not in NUCLIDE_MAP:
                    # Молчать нельзя: пропущенный нуклид не просто выпадает из
                    # recall — он же появляется в разложении и считается там
                    # фантомом, то есть обе мерки едут в разные стороны разом.
                    sys.exit('манифест: неизвестный нуклид %r у %s — допишите его '
                             'в NUCLIDE_MAP (S59)' % (nu, row['key']))
                if NUCLIDE_MAP[nu]:
                    comps.add(NUCLIDE_MAP[nu])
            truth[row['key']] = {
                'components': comps,
                'has_bg': row['background'] not in ('', 'нет', '-'),
                'det': row['det'],
            }
    return truth


def component_number(row, field, path, line):
    value = row.get(field)
    try:
        number = float(value)
    except (TypeError, ValueError):
        number = math.nan
    if not math.isfinite(number):
        sys.exit(f'{path}:{line}: конец записи. Спектр {row.get("spectrum")}, компонент '
                 f'{row.get("component")}, колонка {field}: ожидалось конечное число, получено {value!r}')
    return number


def load_results(mode, out_dir, validate_for=None):
    """(spectrum -> строки components.csv, группы из имён файлов,
    спектры с ERROR в парном *_runs.csv, chi2/ndf, невязка, ОТКАЗЫ ФОНА)."""
    suffix = '_%s_components.csv' % mode
    results = defaultdict(list)
    source = {}
    groups = set()
    errors = set()
    chi2 = {}
    eps = {}
    bg_rej = {}
    for name in sorted(os.listdir(out_dir)):
        if not name.endswith(suffix):
            continue
        group = name[:-len(suffix)]
        groups.add(group)
        with open(os.path.join(out_dir, name), encoding='utf-8-sig') as fh:
            reader = csv.DictReader(fh)
            for row in reader:
                spec = row['spectrum']
                if validate_for is not None and spec in validate_for:
                    row['share_pct'] = component_number(row, 'share_pct', fh.name, reader.reader.line_num)
                    if row['kind'] != 'nuisance':
                        row['z'] = component_number(row, 'z', fh.name, reader.reader.line_num)
                if spec in source and source[spec] != name:
                    print('ВНИМАНИЕ: %s есть и в %s, и в %s — строки смешаны'
                          % (spec, source[spec], name), file=sys.stderr)
                source[spec] = name
                results[spec].append(row)
        runs = os.path.join(out_dir, '%s_%s_runs.csv' % (group, mode))
        if os.path.exists(runs):
            with open(runs, encoding='utf-8-sig') as fh:
                for row in csv.DictReader(fh):
                    if row.get('chi2ndf') == 'ERROR':
                        errors.add(row['spectrum'])
                        continue
                    try:
                        chi2[row['spectrum']] = float(row['chi2ndf'])
                    except (TypeError, ValueError):
                        pass
                    # S51: невязка модели. Колонка молодая — у прежних прогонов
                    # её нет, и это не повод падать: сводка тогда печатает
                    # только chi2/ndf, как раньше.
                    try:
                        eps[row['spectrum']] = float(row['model_residual_pct'])
                    except (TypeError, ValueError, KeyError):
                        pass
                    # S44: ФОН ПОДАН И НЕ ВЗЯТ. Колонка `bg_rejected`
                    # заведена 15.08.2026, читателя у неё до сих пор не
                    # было НИ ОДНОГО: `CorpusFsaProbe` печатает строку в
                    # свой лог, а сводка — то, по чему судят о прогоне, —
                    # молчала. Двенадцать спектров G1S разобрались без
                    # вычитания фона именно так: числа вышли ровные, и
                    # никто не спросил. Колонка молодая — у прежних
                    # прогонов её нет, и это не повод падать.
                    note = (row.get('bg_rejected') or '').strip()
                    if note:
                        bg_rej[row['spectrum']] = note
    return results, groups, errors, chi2, eps, bg_rej


def warn_members(results, members_on):
    """Сказать, если состав назван ДОЧЕРНИМИ, а считают по цепочкам.

    Ошибка старая и дорогая: выход `CorpusFsaProbe` называет состав дочерними
    нуклидами (Ac-228, Pb-212, Tl-208 — так их подписывает поиск пиков), а
    манифест — цепочками (Th-232). Без `--members` цепочка не засчитывается ни
    разу, и recall выходит примерно вдвое хуже правды. В завещаниях это
    записано словами трижды, но словами: сам скрипт молчал и выдавал ровные
    неверные числа, по которым делались выводы.

    Признак — прямой: среди названных компонентов есть ЧЛЕНЫ цепочек, которые
    сами цепочками не являются. Пусто — считают выход `tools/pie` (он раскладывает
    на цепочки), и ключ действительно не нужен.
    """
    if members_on:
        return

    daughters = set()
    for chain, members in CHAIN_MEMBERS.items():
        for member in members:
            if member not in CHAIN_MEMBERS:
                daughters.add(member)

    seen = set()
    for rows in results.values():
        for row in rows:
            name = row.get('component')
            if name in daughters:
                seen.add(name)

    if not seen:
        return

    print('⚠ СОСТАВ НАЗВАН ДОЧЕРНИМИ, А СЧИТАЕТСЯ ПО ЦЕПОЧКАМ — добавьте --members',
          file=sys.stderr)
    print('   встречены: %s%s'
          % (', '.join(sorted(seen)[:8]), ' …' if len(seen) > 8 else ''),
          file=sys.stderr)
    print('   без ключа цепочка не засчитывается ни разу: recall выйдет примерно '
          'вдвое хуже правды', file=sys.stderr)


def main():
    ap = argparse.ArgumentParser()
    # Умолчание ВЫВЕДЕНО развёрткой 23.08.2026 под нынешнюю меру доли (`S90`,
    # шапка файла): самый высокий порог, не стоящий recall ни одной части.
    ap.add_argument('--sthr', type=float, default=S_THR, help='порог доли, %%')
    ap.add_argument('--zthr', type=float, default=Z_THR, help='порог z')
    ap.add_argument('--mode', default='snip', choices=['snip', 'spline'])
    ap.add_argument('--out-dir', default=OUT,
                    help='каталог с <группа>_<режим>_{components,runs}.csv')
    ap.add_argument('--verbose', action='store_true')
    # Приборы с разрешением лучше 3 % (HPGe, CZT) — вне предмета: там пик
    # разрешается сам, и полноспектральная декомпозиция решает другую задачу.
    # Порог 0 возвращает весь корпус.
    ap.add_argument('--min-fwhm', type=float, default=0.0,
                    help='нижняя граница ПШПВ на 662 кэВ, %% (3 — только сцинтилляторы)')
    ap.add_argument('--part', default='all', choices=['all', 'known', 'unknown'],
                    help='часть корпуса по corpus/parts.csv; германий (excluded) '
                         'не считается никогда')
    ap.add_argument('--members', action='store_true',
                    help='состав назван ДОЧЕРНИМИ нуклидами (разбор приложения), '
                         'а не цепочками: развернуть цепочки манифеста в их членов')
    # ⛔ `A280`, решение Amber 10.09.2026: «Решение одно на цепочку». Умолчание
    # — поцепочечное; ключ ниже возвращает ПРЕЖНЮЮ поштучную мерку и нужен
    # ровно для плеча А/Б. Обоснование — в шапке файла.
    ap.add_argument('--per-member', action='store_true',
                    help='ПЛЕЧО А: судить порогом КАЖДОГО члена цепочки '
                         'по отдельности (мерка до A280)')
    # Для намеренного подмножества (`S137`) передаётся список прогона.
    # Объявленный спектр без результата считается промахом даже при --only.
    ap.add_argument('--only', default=None,
                    help='ограничить объявленным списком: имена через запятую '
                         'либо путь к csv/txt, где ключ — первый столбец '
                         '(строки с # и заголовок пропускаются)')
    # (`T259`) Плечо с ДРУГОЙ истиной судится по КОПИИ манифеста, а не по
    # правке живого: смена истины меняет отпечаток объявленной базы.
    ap.add_argument('--manifest', default=None,
                    help='манифест истины (умолчание — corpus/manifest.csv); '
                         'копия с изменённой истиной для плеча')
    args = ap.parse_args()
    if not math.isfinite(args.min_fwhm):
        ap.error("--min-fwhm: порог должен быть конечным числом")

    if args.members:
        enable_members()

    truth = load_truth(args.manifest)

    # Что вообще есть в манифесте — запоминается ДО отбора по части: иначе
    # спектр, выброшенный отбором, попадает в предупреждение «есть в
    # результатах, но не в манифесте», которое означает совсем другое (ключ
    # разошёлся с описью). Полсотни ложных строк подряд гасят настоящую.
    in_manifest = set(truth)

    # Часть корпуса. Отбор идёт ДО скоринга, потому что покрытие считается по
    # тем же строкам: спектр, выброшенный из истины, не должен всплыть в
    # «НЕТ РЕЗУЛЬТАТА».
    parts = load_parts()
    if parts:
        truth = {k: t for k, t in truth.items()
                 if parts.get(k, 'unknown') != 'excluded'
                 and (args.part == 'all' or parts.get(k, 'unknown') == args.part)}
    elif args.part != 'all':
        sys.exit('нет %s — часть корпуса выбрать нечем' % PARTS)

    # Подмножество (`S136`) — ПОСЛЕ отбора по части, чтобы «объявлено» и
    # «судится» считались в одних и тех же границах.
    if args.only:
        declared = read_only(args.only)
        if not declared:
            sys.exit('--only=%s: не нашлось ни одного имени' % args.only)
        unknown_names = sorted(declared - in_manifest)
        if unknown_names:
            print('ВНИМАНИЕ: в списке --only есть имена, которых нет в манифесте '
                  '(%d): %s' % (len(unknown_names), ', '.join(unknown_names[:5])),
                  file=sys.stderr)
        truth = {k: t for k, t in truth.items() if k in declared}
        if not truth:
            sys.exit('--only: в части «%s» не осталось ни одного спектра списка'
                     % args.part)
        print('подмножество: объявлено %d, в части «%s» судится %d'
              % (len(declared), args.part, len(truth)))
    resolution = load_resolutions()
    if args.min_fwhm > 0.0:
        unknown = sorted((key, t['det']) for key, t in truth.items() if t['det'] not in resolution)
        if unknown:
            names = ', '.join(f'{key} ({det or "пустой прибор"})' for key, det in unknown)
            sys.exit(f'--min-fwhm: нет разрешения прибора для {len(unknown)} спектров: {names}')
        dropped = sorted(d for d, f in resolution.items() if f < args.min_fwhm)
        truth = {k: t for k, t in truth.items()
                 if resolution[t['det']] >= args.min_fwhm}
        print('исключены по разрешению < %.1f %%: %s'
              % (args.min_fwhm, ', '.join(dropped) or '-'))

    results, _, errors, chi2, eps, bg_rej = load_results(args.mode, args.out_dir, validate_for=truth)
    if not results:
        sys.exit('нет результатов режима %s в %s' % (args.mode, args.out_dir))
    warn_members(results, args.members)

    for s in sorted(results):
        if s not in in_manifest:
            print('ВНИМАНИЕ: %s есть в результатах, но не в манифесте — не скорится'
                  % s, file=sys.stderr)

    # пятая клетка (`S95`): спектров, где приборный образ пересилил ВЕСЬ
    # объявленный нуклидный состав
    per_det = defaultdict(lambda: [0, 0, 0, 0, 0])  # hits, truths, phantoms, spectra, suppressed
    total_soft = 0
    # `A279`: промахи разряда «ниже предела обнаружения», поимённо. Счёт
    # разрядов ведётся ЗДЕСЬ, а не в `per_det`: таблица по детекторам не
    # меняется ни одним знаком, и объявленные числа сравнимы побитово.
    lod_rows = []
    # `T118`: спектры, где нуклидного состава НЕТ ВОВСЕ. Разряд `ПОДАВЛЕН`
    # (`S95`) отвечает на вопрос «что больше», и ноль внутри него читается как
    # «один образ больше прочих», а не как «называть нечего». Собирается
    # отдельным списком; на recall, фантомы и счёт подавленных не влияет ничем.
    empty_rows = []
    print('режим=%s, часть корпуса=%s%s, критерий: share>=%.2f%% и z>=%.1f, '
          'решение %s (A280)'
          % (args.mode, args.part, ', состав по дочерним' if args.members else '',
             args.sthr, args.zthr,
             'ПОШТУЧНОЕ (плечо А)' if args.per_member else 'ОДНО НА ЦЕПОЧКУ'))
    print()
    print('%-22s %-28s %-34s %s' % ('спектр', 'истина', 'найдено (доля%/z)', 'вердикт'))
    # Ожидаемый набор задан фильтрами манифеста. Имена выходных файлов
    # не определяют покрытие: при отказе целой группы файлов может не быть.
    for spectrum in sorted(truth):
        t = truth[spectrum]
        truth_fams = {family(c) for c in t['components']}
        acc = per_det[t['det']]

        if spectrum not in results:
            why = 'ERROR в runs.csv' if spectrum in errors else 'нет строк в components.csv'
            print('%-22s %-28s %-34s %s' % (
                spectrum, '+'.join(sorted(t['components'])) or '-', '-',
                'НЕТ РЕЗУЛЬТАТА (%s) — весь спектр в промах' % why))
            acc[1] += len(truth_fams)
            acc[3] += 1
            continue

        detected = {}
        # `A279`: компоненты, чья ДОЛЯ проходит, а `z` — нет. Это не «не
        # найден»: нуклид в разборе ЕСТЬ и назван, просто набор не позволяет
        # его различить. Разряды разводятся ниже; на recall это не влияет.
        below = {}
        # `S95`: приборные образы БОЛЬШЕ НЕ ВЫБРАСЫВАЮТСЯ молча. Прежде строка
        # `kind == 'nuisance'` просто пропускалась, и мерка по построению не
        # могла увидеть худший из исходов — когда образ прибора забирает счёт
        # у объявленного нуклида. Так прошли мимо нас `B24` (`Esc-NaI` 61 % и
        # НИ ОДНОЙ нуклидной строки у бария от бариевого источника) и
        # `G1S24_Cd109_P5` (`Xray-I` 82 % против Cd-109 14 %): recall спрашивает
        # «нуклид назван?», а не «нуклид ли объясняет спектр».
        nuisance_top = ('', 0.0)
        nuclide_sum = 0.0
        # `A280`: строки нуклидов раскладываются ПО СЕМЕЙСТВАМ ещё до порога —
        # решение принимается один раз на цепочку, а не на каждого её члена.
        fam_rows = defaultdict(list)      # семейство -> [(компонент, доля, z)]
        for row in results[spectrum]:
            share = row['share_pct']
            if row['kind'] == 'nuisance':
                if (row['component'] not in SUPPRESS_EXEMPT
                        and share > nuisance_top[1]):
                    nuisance_top = (row['component'], share)
                continue
            nuclide_sum += share
            fam_rows[family(row['component'])].append(
                (row['component'], share, row['z']))

        for fam, members in fam_rows.items():
            if args.per_member:
                # ПЛЕЧО А (мерка до `A280`): порог у каждого члена свой.
                for comp, share, z in members:
                    if share >= args.sthr:
                        if z >= args.zthr:
                            detected[comp] = (share, z)
                        else:
                            below[comp] = (share, z)
                continue

            # ⛔ `A280`, РЕШЕНИЕ ОДНО НА ЦЕПОЧКУ (Amber 10.09.2026, дословно:
            # «Решение одно на цепочку»). У цепочки ОДНА свободная амплитуда и
            # ОДИН `z`, проставленный каждому её члену, — значит порог судит
            # величину, которой у члена нет вовсе. Мерка спрашивала
            # `share >= sthr and z >= zthr` у КАЖДОГО, и девять членов ряда
            # отваливались разом независимо от доли: на `AS80_Charoite` одно и
            # то же z = 1.74 стояло и у `Bi-214` (70.455 %, 471.3 отсчёта в
            # пике), и у `Po-210` (0.001 %, 0.0 отсчёта).
            #
            # Доля цепочки — СУММА долей её членов: доля одного члена не
            # величина цепочки, а её кусок, и порог 0.30 % отсекал цепочку,
            # чьи одиннадцать членов дают вместе процент, ни один по
            # отдельности не набирая трети процента.
            #
            # ⚠ `z` берётся НАИБОЛЬШИЙ, и это единственное место, где пришлось
            # выйти за дословную формулировку: при связке равновесием z у всех
            # членов ОДИН И ТОТ ЖЕ, и максимум равен ему; без равновесия у
            # членов свои амплитуды и свои z, и тогда за цепочку говорит
            # лучше всех определённый её член.
            share = sum(m[1] for m in members)
            z = max(m[2] for m in members)
            if share >= args.sthr:
                if z >= args.zthr:
                    detected[fam] = (share, z)
                else:
                    below[fam] = (share, z)

        det_fams = {family(c) for c in detected}

        hits = truth_fams & det_fams
        misses = truth_fams - det_fams

        # `A279`: ПРОМАХ ПРОМАХУ РОЗНЬ — метка, а не исключение из счёта.
        # `hits` и `misses` выше НЕ ТРОГАЮТСЯ: recall остаётся прежним до
        # последней цифры (решение Amber 07.09.2026 «цена нулевая»). Здесь
        # промахи лишь РАЗМЕЧАЮТСЯ на два разряда:
        #   не найден           — компонента в разборе нет вовсе либо его доля
        #                         ниже `--sthr`;
        #   ниже предела обн.   — компонент в разборе есть, доля проходит, а
        #                         `z` ниже `--zthr`, то есть набор не позволяет
        #                         его различить.
        # Из семейства берётся член с НАИБОЛЬШИМ z — тот, что ближе всех к
        # порогу: он и говорит, чего не хватило.
        below_fams = {}
        for c, (s, z) in below.items():
            f = family(c)
            if f not in misses:
                continue                      # семейство и так засчитано
            if f not in below_fams or z > below_fams[f][2]:
                below_fams[f] = (c, s, z)
        lod = sorted(below_fams)
        notfound = sorted(misses - set(below_fams))
        phantom_comps = [c for c in detected if family(c) not in truth_fams]
        hard, soft = [], []
        for c in phantom_comps:
            if family(c) in ROOM_FAMILIES:
                soft.append(c)
            else:
                hard.append(c)

        det_str = ', '.join('%s(%.0f/%.0f)' % (c, s, z)
                            for c, (s, z) in sorted(detected.items(), key=lambda kv: -kv[1][0]))
        verdict = []
        if notfound:
            verdict.append('MISS:' + '+'.join(notfound))
        # `A279`: второй разряд промаха виден ПРЯМО В СТРОКЕ спектра и без
        # ключей — вместе с тем, чего не хватило (доля есть, z мал).
        if lod:
            def _lod_str(f):
                # Имя компонента показывается, только когда оно ОТЛИЧАЕТСЯ от
                # семейства: у цепочки под `--members` это дочерний (Ac-228 у
                # thorium), у одиночного нуклида повтор был бы шумом.
                c, s, z = below_fams[f]
                return '%s(%s%.2f%%/z%.2f)' % (f, '' if c == f else c + ' ', s, z)
            verdict.append('НИЖЕ-ПРЕДЕЛА:' + '+'.join(_lod_str(f) for f in lod))
            for f in lod:
                c, s, z = below_fams[f]
                lod_rows.append((spectrum, f, c, s, z))
        if hard:
            verdict.append('PHANTOM:' + '+'.join(sorted(hard)))
        if soft:
            verdict.append('room:' + '+'.join(sorted(soft)))
        # `S95`: сравнивается со ВСЕМ нуклидным составом, а не с крупнейшей его
        # строкой. Иначе признак кричал бы на каждой цепочке: у Th-232 доля
        # разложена по десятку дочерних, и обратное рассеяние 33 % оказывается
        # больше любой одной из них, не будучи больше их суммы.
        if nuisance_top[1] > nuclide_sum:
            # ⛔ `T118`: НУЛЬ — ЭТО ДРУГОЕ СОБЫТИЕ, И У НЕГО СВОЁ СЛОВО.
            # «Состав слабее образа» и «состава нет вовсе» — не одна беда разной
            # силы: первое говорит про разнос долей, второе про то, что назвать
            # спектр НЕЧЕМ, и это самое важное число случая. В сравнении долей
            # оно пряталось под «(61.0%>0.0%)» и читалось как «один образ больше
            # прочих». Счёт подавленных при этом НЕ меняется ни на единицу:
            # разряд — метка, а не исключение (та же мерка, что у `A279`).
            if nuclide_sum <= 0.0:
                verdict.append('СОСТАВА НЕТ:%s(%.1f%%) — нуклидных долей ноль'
                               % (nuisance_top[0], nuisance_top[1]))
                empty_rows.append((spectrum, nuisance_top[0], nuisance_top[1]))
            else:
                # Десятая доля процента нужна: у `ASN8_Th232_3000` это 45.1 против
                # 44.8, и с целыми процентами признак печатал бы «45%>45%».
                verdict.append('ПОДАВЛЕН:%s(%.1f%%>%.1f%%)'
                               % (nuisance_top[0], nuisance_top[1], nuclide_sum))
            acc[4] += 1
        if not verdict:
            verdict.append('ok')
        print('%-22s %-28s %-34s %s' % (
            spectrum, '+'.join(sorted(t['components'])) or '-', det_str or '-', ' '.join(verdict)))

        acc[0] += len(hits)
        acc[1] += len(truth_fams)
        acc[2] += len(hard)
        acc[3] += 1
        total_soft += len(soft)

    print()
    print('%-10s %8s %10s %10s %10s'
          % ('детектор', 'спектров', 'recall', 'фантомов', 'подавлен'))
    th = tt = tp = ts = tsup = 0
    for det in sorted(per_det):
        h, t_, p, n, sup = per_det[det]
        th += h; tt += t_; tp += p; ts += n; tsup += sup
        print('%-10s %8d %9.0f%% %10d %10d'
              % (det, n, 100.0 * h / t_ if t_ else 0, p, sup))
    # Итог ВСЕГДА называет свою часть: числа понятной и непонятной частей
    # относятся к разным моделям (образ с матрицей против образа из одних
    # пиков), и строка «итого» без имени части читается как корпусная.
    print('%-10s %8d %9.0f%% %10d %10d  (+%d комнатных)  часть: %s' % (
        'итого', ts, 100.0 * th / tt if tt else 0, tp, tsup, total_soft,
        args.part))
    # `A279`: РАЗБОРКА ПРОМАХОВ НА ДВА РАЗРЯДА — решение Amber 07.09.2026
    # «оставить порог 4, но развести „не найден“ и „ниже предела обнаружения“».
    #
    # Почему это метка, а не вычет: измерено 07.09.2026 (`A279`, П28), что σ
    # НЕ сломана и порог мерки не покупает ничего (фантомов 0 при любом пороге
    # от 1 до 8), — значит порог остаётся 4, и recall остаётся прежним. Но
    # промах «нуклида в разборе нет вовсе» и промах «нуклид назван, доля
    # проходит, а набора не хватило на различение» — разные события, и
    # смешивать их в одном слове `MISS` значит терять единственный признак
    # того, что мерка упёрлась в СТАТИСТИКУ, а не в модель.
    #
    # Строка печатается ВСЕГДА, в том числе нулями: разряд, который видно
    # только когда он сработал, неотличим от незаведённого (`T101`, `T76`).
    #
    # ⚠ Окно разряда узкое по построению: отсев самой модели `FsaAnalyzer.RefitZ`
    # = 3 удаляет компонент раньше мерки, поэтому «ниже предела» ловится лишь
    # при z в [3, 4). Всё, что слабее, не доживает до мерки и честно числится
    # ненайденным.
    misses_total = tt - th
    print('       ПРОМАХОВ %d: не найдено %d, ниже предела обнаружения %d'
          ' (доля >= %.2f%%, но z < %.1f) (A279)'
          % (misses_total, misses_total - len(lod_rows), len(lod_rows),
             args.sthr, args.zthr))
    for sp_name, fam, comp, share, z in lod_rows:
        print('         %-24s %-10s доля %.2f %%  z %.2f%s'
              % (sp_name, fam, share, z,
                 '' if comp == fam else '  (компонент %s)' % comp))
    # S44: ОТКАЗ ВЫЧИТАНИЯ ФОНА — отдельной строкой и ПОИМЁННО, сразу
    # под итогом. Спектр, чей фон подан и не взят, разобран по
    # неочищенному счёту: recall его не замечает (нуклид назван), chi2/ndf
    # почти не шевелится, а в состав приходит комната. Измерено впрыском
    # 25.08.2026: обрезанный до 1004 каналов фон `G1S24_K40_Mar` добавил
    # ШЕСТЬ комнатных нуклидов ряда Th-232 (31 -> 37 по части) при
    # chi2/ndf 1.475 -> 1.549 — и невязка модели при этом УЛУЧШИЛАСЬ
    # (9.1 -> 6.0 %), то есть все заглавные числа говорят «стало не хуже».
    # Считать сюда только спектры своей части: числа частей не складывают.
    rejected = sorted(k for k in bg_rej if k in truth)
    if rejected:
        print('       ФОН НЕ ВЗЯТ у %d из %d: разбор идёт по НЕВЫЧТЕННОМУ'
              ' счёту (S44)' % (len(rejected), ts))
        for k in rejected:
            print('         %-24s %s' % (k, bg_rej[k]))

    if tsup:
        # `S95`: не тонуть в подвале. Спектр, чей объявленный состав пересилен
        # приборным образом, разобран НЕВЕРНО, даже если recall его засчитал.
        print('       ПОДАВЛЕННЫХ %d: объявленный состав слабее приборного'
              ' образа — recall этого не видит (S95)' % tsup)
    # ⛔ `T118`: СОСТАВА НЕТ ВОВСЕ — своя строка, и печатается ВСЕГДА, нулём в
    # том числе. Разряд, который видно только когда он сработал, неотличим от
    # незаведённого (`T101`, `T76`); а нулевой нуклидный состав при живом
    # приборном образе — не «слабее», а «спектр назвать нечем», и это самое
    # важное число случая. Из `ПОДАВЛЕННЫХ` он НЕ вычтен: там метка, а не отбор.
    print('       СОСТАВА НЕТ ВОВСЕ у %d из %d: сумма нуклидных долей ноль,'
          ' спектр объяснён приборным образом (T118)' % (len(empty_rows), ts))
    for sp_name, image, share in empty_rows:
        print('         %-24s %-12s %.1f %%' % (sp_name, image, share))

    # χ²/ndf по тем же спектрам, что вошли в скоринг: сумма — чтобы сравнивать
    # прогоны между собой, медиана — чтобы один тяжёлый спектр не решал всё.
    scored = sorted(chi2[s] for s in chi2 if s in truth)
    if scored:
        mid = scored[len(scored) // 2] if len(scored) % 2 else \
            0.5 * (scored[len(scored) // 2 - 1] + scored[len(scored) // 2])
        # без греческих букв: консоль под cp1251 их не печатает
        print('%-10s %8d  sum chi2/ndf %.1f   медиана %.2f'
              % ('', len(scored), sum(scored), mid))

    # S51: НЕВЯЗКА МОДЕЛИ — рядом с chi2/ndf, а не вместо. Сумма для неё
    # бессмысленна (это доля, а не вклад), поэтому медиана и квартили:
    # chi2/ndf растёт со статистикой и между спектрами несравним, невязка
    # сравнима. Измерено по корпусу: r(lg отсчётов, lg chi2/ndf) = +0.72,
    # r(lg отсчётов, невязка) = -0.03.
    se = sorted(eps[s] for s in eps if s in truth)
    if se:
        def quant(p):
            i = max(0, min(len(se) - 1, int(round(p * (len(se) - 1)))))
            return se[i]
        print('%-10s %8d  model residual медиана %.1f %%   кварт. %.1f .. %.1f %%'
              % ('', len(se), quant(0.5), quant(0.25), quant(0.75)))

    # ⛔ `AMBER153` (а): МЕТРИКА ПАСПОРТА — тем же списком спектров, что судится
    # выше (часть, `--only`, разрешение), и печатается ВСЕГДА, нулём в том числе.
    import passport                                   # noqa: E402
    p_rows, p_refused, p_unparsed = passport.collect(
        results, set(truth), ruled=passport.ruled_in(args.out_dir))
    passport.report(p_rows, p_refused, p_unparsed)
    passport.report_upper(*passport.upper_scale(
        args.out_dir, {r['key'] for r in p_rows}, args.mode))


if __name__ == '__main__':
    # T137: cp1251-консоль не роняет печать знаков вне неё (⛔, →, σ): приговор кодом важнее вида.
    for _stream in (sys.stdout, sys.stderr):
        try:
            _stream.reconfigure(encoding='utf-8', errors='replace')
        except (AttributeError, ValueError):  # поток подменён (StringIO) или закрыт
            pass
    main()
