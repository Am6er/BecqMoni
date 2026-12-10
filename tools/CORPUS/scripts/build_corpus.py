# -*- coding: utf-8 -*-
"""Собрать корпус: рабочие копии спектров в tools/CORPUS/corpus.

Что делается с каждым исходным файлом (оригинал не трогается):

1. Вынимается ОДИН ResultData (в сборных «калибровках» их несколько) и
   выбрасывается PulseCollection — у поверочных источников «КИ от Жени» это
   base64-список импульсов на 20-50 МБ, для поиска пиков бесполезный.
2. Если фона в файле нет, а рядом (та же папка или выше, но не выше папки
   первого уровня библиотеки) лежит подходящий — он вкладывается в копию как
   BackgroundEnergySpectrum.
3. Энергетическая калибровка проверяется и при нужде перефитывается
   (corpus_calib). Список опорных линий строится по СОДЕРЖИМОМУ образца, а не
   только по цепочкам: у спектра Cs-137 или Co-60 нет ни одной ториевой линии.
   Хранившаяся калибровка остаётся, если поправка её заметно не улучшила.
4. FWHM-калибровка считается по модели разрешения детектора, одной на группу
   det, — разрешение принадлежит кристаллу, а не образцу.
5. Форма пика приводится к гауссиане (PeakType = 0), как у исходной девятки:
   иначе сравнение детекторов смешается с разными хвостами ExpGaussExp.

Девять спектров исходного исследования копируются БАЙТ-В-БАЙТ из
scripts/spectra: их калибровки — те, на которых посчитаны все числа отчёта,
и пересчитывать их заново значит потерять воспроизводимость.

⛔ ПЕРЕСБОРКА ТРЕБУЕТ РАЗРЕШЕНИЯ. Корпус держит свои копии сам (corpus/spectra,
126 файлов в коммите), и всё, что их читает, работает без библиотеки. Лезть в
рабочую папку сопровождающего (corpus_def.LIB) можно только по явному ключу —
правило Amber 16.08.2026 «не лезть в мою папку, если я этого не разрешил»:

Запуск:  python build_corpus.py --from-library [--only=KEY,KEY]
"""
import csv
import glob
import hashlib
import io
import json
import os
import re
import shutil
import sys
import xml.etree.ElementTree as ET

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
LAB = os.path.dirname(HERE)
CORPUS = os.path.join(LAB, 'corpus')
OUT_SPECTRA = os.path.join(CORPUS, 'spectra')
OUT_DEVICES = os.path.join(CORPUS, 'devices')
RAW = os.path.join(HERE, '_corpus_raw')
LEGACY_DIR = os.path.join(HERE, 'spectra')

# Закреплённые исходники (`from_corpus`): копии, которые пересборка НЕ пишет.
# Отдельный каталог, а не сама `corpus/spectra`, — потому что ту пересборка
# перезаписывает, и отпечаток входа стал бы гоняться за собственным выходом.
PINNED = os.path.join(CORPUS, 'pinned')

sys.path.insert(0, HERE)

import calibrate                                     # noqa: E402
import corpus_calib                                  # noqa: E402
import corpus_lock                                   # noqa: E402
import corpus_def                                    # noqa: E402
import corpus_stamp                                  # noqa: E402
from corpus_paths import atomic_output, resolve                     # noqa: E402
from spectrum import Spectrum                        # noqa: E402
from chains import (chain_lines, CHAINS,             # noqa: E402
                    LEVEL_CLAUSE, LEVEL_PARAM, SUPPLY_ONLY, NOT_LIMIT,
                    warn_level_fallback as chains_warn_level_fallback)
import sqlite3                                       # noqa: E402

# ---------------------------------------------------------------------------
# Конфигурации устройств: одна на группу det.
#
# Для трёх детекторов исходной девятки берётся ТА ЖЕ конфигурация, с которой
# считался отчёт (побайтная копия), иначе Min_Range/Max_Range/Tolerance/
# Max_Items поедут и числа перестанут совпадать. Остальные группы получают
# конфигурацию, написанную здесь: у части исходных файлов ссылки на устройство
# нет вовсе, у части GUID указывает на конфиг, которого в дереве нет — именно
# из-за этого прогон «по всем спектрам трёх каталогов» терял 30 файлов из 121
# на «Device config not found».
# ---------------------------------------------------------------------------
APPDATA_DEV = os.path.join(os.environ.get('APPDATA', ''), 'BecqMoni', 'config', 'device')
ASN8_DEV = r'D:\YandexDisk\Спектры\ASN8_Configs'

#: Личность прибора — guid, имя, тип, — ЗАКРЕПЛЁННАЯ В РЕПОЗИТОРИИ (`B8`).
#:
#: ⛔ Зачем. Раньше эти три поля читались из рабочего каталога сопровождающего
#: (`%AppData%\BecqMoni`) и с Яндекс-диска, то есть состав корпуса зависел от
#: настроек ОДНОЙ машины: любая правка прибора в приложении заезжала в корпус
#: при первой же пересборке, без чьего-либо решения и без следа в журнале. На
#: чужой машине пересборка вообще не воспроизводилась — исходников там нет.
#:
#: Настройки поиска пиков сюда НЕ входят и не входили: они считаются из модели
#: разрешения самого корпуса (см. сборку `pcfg` в `main`). Из чужого каталога
#: брались ровно эти три поля, и теперь они свои.
#:
#: Значения сняты 16.08.2026 с тех самых файлов, на которых корпус и построен,
#: поэтому guid'ы совпадают с уже лежащими в рабочих копиях и переклеивать
#: ничего не потребовалось.
DEVICE_IDENTITY = {
    'AS80x80':   ('33100348-421f-475d-adda-33736e6af7f8',
                  'Atom Spectra 80x80', 'AtomSpectraVCP'),
    'ASN16':     ('1a0651a2-0b84-4c4e-8be8-c2d286eb82eb',
                  '1.Atom Spectra Nano 16 Pro RadiaScan 701A', 'AtomSpectraVCP'),
    'ASN8_1024': ('3d3bef77-7c91-47a8-9787-393afc84ad99', 'ASN8 1024 ch', 'AudioInputDevice'),
    'ASN8_2048': ('04175d72-7429-421e-aa42-7db9f490f5e5', 'ASN8 2048 ch', 'AudioInputDevice'),
    'ASN8_3000': ('8091632c-f120-451a-9fcf-7880d1b0208d', 'ASN8 3000 ch', 'AudioInputDevice'),
    'ASN8_4096': ('0590408c-d909-4ce7-87f8-1c6e7f3bc9ed', 'ASN8 4096 ch', 'AudioInputDevice'),
    'ASN8_8192': ('a6e969ae-9f09-4512-843d-358137b20c5f', 'ASN8 8192 ch', 'AudioInputDevice'),
    'OBS':       ('cf61ba09-b2fe-46df-97c6-3acac82c9283', 'Obsidian', 'Obsidian'),
    'RC101':     ('71687ebf-6c58-47b8-85d2-aece957edbdf', 'RC-101', 'RadiaCode'),
    'RC103':     ('7fe39199-d0fe-455a-aef7-ac98e1cd58ec', 'RC-103', 'RadiaCode'),
}

#: Откуда эта личность взялась исторически. Пути остались ТОЛЬКО ради сверки:
#: если файл на месте и разошёлся с закреплённым — пересборка скажет об этом
#: вслух, но возьмёт закреплённое. Отсутствие файла не мешает: единственное
#: место, где путь ЧИТАЕТСЯ, — `write_devices`, и там он под `os.path.isfile`.
#:
#: ⚠ До 06.09.2026 это обещание было неверным (`B28`): guid ссылки на прибор
#: брал `device_guid` тем же путём и БЕЗ проверки, то есть на машине без
#: `%AppData%\BecqMoni` пересборка падала `FileNotFoundError` у пяти групп из
#: пяти. Замер обоих плеч — `handover/f75-corpus/b28_probe.py`.
COPY_DEVICE = {
    'ASN16': (APPDATA_DEV, '1.Atom Spectra Nano 16 Pro RadiaScan 701A.xml'),
    'AS80x80': (APPDATA_DEV, 'Atom Spectra 80x80.xml'),
    'RC103': (APPDATA_DEV, 'RC-103.xml'),
    'RC101': (APPDATA_DEV, 'RC-101.xml'),
    'OBS': (APPDATA_DEV, 'Obsidian.xml'),
    'ASN8_1024': (ASN8_DEV, 'ASN8 1024 ch.xml'),
    'ASN8_2048': (ASN8_DEV, 'ASN8 2048 ch.xml'),
    'ASN8_3000': (ASN8_DEV, 'ASN8 3000 ch.xml'),
    'ASN8_4096': (ASN8_DEV, 'ASN8 4096 ch.xml'),
    'ASN8_8192': (ASN8_DEV, 'ASN8 8192 ch.xml'),
}

# Группы, для которых конфигурация пишется здесь.
# guid — тот, что уже стоит в файлах группы (если он один и осмысленный),
# иначе выдуманный детерминированный: рабочие копии всё равно переклеиваются
# на него, а исходные файлы не меняются.
NEW_DEVICE = {
    'HPGE':    dict(guid='9e5a1c00-0001-4a00-9000-11c0de000001', name='HPGe 16384 (corpus)',
                    channels=16384, dtype='AudioInput', lo=20.0, hi=2700.0),
    'LaBr3':   dict(guid='9e5a1c00-0002-4a00-9000-11c0de000002', name='LaBr3 8192 (corpus)',
                    channels=8192, dtype='AtomSpectraVCP', lo=20.0, hi=2800.0),
    'CZT':     dict(guid='9e5a1c00-0003-4a00-9000-11c0de000003', name='CZT 5x5x5 4096 (corpus)',
                    channels=4096, dtype='AudioInput', lo=30.0, hi=2800.0),
    'SrI2':    dict(guid='379b5443-f07f-4ddb-afcc-59d95222d295', name='SrI2 8192 (corpus)',
                    channels=8192, dtype='AtomSpectraVCP', lo=20.0, hi=2800.0),
    'GS4000':  dict(guid='27cc6fd0-ec1d-457e-baf2-33fe07ff3064', name='Gamma-Spectra 4000 (corpus)',
                    channels=4000, dtype='AudioInput', lo=20.0, hi=2800.0),
    'ASN3':    dict(guid='9e5a1c00-0004-4a00-9000-11c0de000004', name='Atom Spectra Nano 3 2500 (corpus)',
                    channels=2500, dtype='AtomSpectraVCP', lo=20.0, hi=2800.0),
    'AS1PRO':  dict(guid='9e5a1c00-0006-4a00-9000-11c0de000006', name='Atom Spectra 1 Pro 8192 (corpus)',
                    channels=8192, dtype='AtomSpectraVCP', lo=20.0, hi=2800.0),
    'RC103g':  dict(guid='17280748-6c91-49e6-a001-3c074db3750e', name='RC-103g 1024 (corpus)',
                    channels=1024, dtype='RadiaCode', lo=15.0, hi=2800.0),
    # --- Гамма-1С УДС-ГЦ 63x63, поверочные эталоны ЛСРМ ---
    # Группа делится по ЭПОХЕ поверки (решение Amber 15.08.2026): ширина линии
    # 2024 года на 10.4 % больше ширины 2016-го при ОДНОМ И ТОМ ЖЕ приборе, а
    # модель разрешения — одна на группу. Подробности и мера — `corpus_def.py`,
    # раздел раздела групп, и `scripts/g1s_split_check.py`.
    # Прежний общий `G1S` носил guid `…0007`; он отдан поверке 2016, чтобы у
    # старших спектров группы ссылка не менялась без нужды.
    'G1S16':   dict(guid='9e5a1c00-0007-4a00-9000-11c0de000007',
                    name='Gamma-1S UDS-GC 63x63 1024 (corpus, поверка 2016)',
                    channels=1024, dtype='AudioInput', lo=30.0, hi=2800.0),
    'G1S24':   dict(guid='9e5a1c00-000c-4a00-9000-11c0de00000c',
                    name='Gamma-1S UDS-GC 63x63 1024 (corpus, поверка 2024)',
                    channels=1024, dtype='AudioInput', lo=30.0, hi=2800.0),
    'HPGE_GMX': dict(guid='9e5a1c00-0008-4a00-9000-11c0de000008',
                     name='HPGe GMX 8192 (corpus)',
                     channels=8192, dtype='AudioInput', lo=20.0, hi=2800.0),
    'HPGE_GEM': dict(guid='9e5a1c00-0009-4a00-9000-11c0de000009',
                     name='HPGe GEM20P4 8192 (corpus)',
                     channels=8192, dtype='AudioInput', lo=20.0, hi=2800.0),
    'LABR_BRIL': dict(guid='9e5a1c00-000a-4a00-9000-11c0de00000a',
                      name='LaBr3 BrilLanCe380 1024 (corpus)',
                      channels=1024, dtype='AudioInput', lo=30.0, hi=2800.0),
    'CZT_TECD': dict(guid='9e5a1c00-000b-4a00-9000-11c0de00000b',
                     name='CZT Te(Cd) 4095 (corpus)',
                     channels=4095, dtype='AudioInput', lo=30.0, hi=2800.0),
}

def device_guid(det):
    """Guid группы для ссылки `DeviceConfigReference` рабочей копии.

    ⛔ Берётся ИЗ РЕПОЗИТОРИЯ (`B28`, 06.09.2026). До этого guid читался
    `ET.parse` прямо из `%AppData%\\BecqMoni` — то есть последний живой
    читатель чужого каталога стоял ровно здесь и звался на КАЖДОЙ копии
    спектра, мимо заморозки `B8`. Замер (`handover/f75-corpus/b28_probe.py`):
    у всех десяти групп `COPY_DEVICE` guid файла и закреплённый совпадают
    (10 из 10), поэтому правка не меняет в рабочих копиях ни байта; а с
    уведённым `%APPDATA%` прежний код падал `FileNotFoundError` у пяти групп
    из пяти — обещание строки 116 «отсутствие файла больше не мешает» было
    неверным именно из-за него.
    """
    if det in NEW_DEVICE:
        return NEW_DEVICE[det]['guid']
    return DEVICE_IDENTITY[det][0]


# ---------------------------------------------------------------------------
# Линии: что образец в принципе может излучать
# ---------------------------------------------------------------------------
AMBIENT = [(1460.82, 3.0, 'K-40'), (511.0, 2.0, 'annih')]
W_XRAY = [(57.98, 30.0, 'W Ka2'), (59.32, 52.0, 'W Ka1'), (67.24, 18.0, 'W Kb')]
_NUC_CACHE = {}
_ROOM_CACHE = []

# Доля, с которой природные ряды комнаты подмешиваются к образцу. Нужна не для
# физики, а для калибровки: у спектра Cs-137 или Am-241 своих линий одна-две, и
# полином по ним не построить, зато 1461 (K-40), 2614 (Tl-208) и 609 (Bi-214)
# видны в любом достаточно длинном измерении в помещении. measure() всё равно
# берёт только те линии, которые реально нашлись с sig >= 4, так что для
# спектра, где комнаты не видно, добавка ничего не меняет.
ROOM_SCALE = 0.05


def nuclide_lines(nucid):
    """Гамма-линии одиночного нуклида из nucdb — тем же запросом, что chains.py.

    Зажим по уровню родителя берётся из `chains.LEVEL_CLAUSE`, а тот читает
    его у приложения (`DecayParentRule.LevelClause`). Своей копии выражения
    здесь нет и быть не должно: она уже разошлась с приложением однажды
    (`T74`).
    """
    if nucid in _NUC_CACHE:
        return _NUC_CACHE[nucid]
    c = sqlite3.connect(chains_db())
    if chains_warn_level_fallback(nucid, c):
        # (`T93`) Признак ПРОЧИТАН, а не выброшен: он копится в
        # `chains.level_fallback_hits()`, и приёмка `check_corpus.py`
        # (`check_level_fallback`) роняет корпус, собранный на нём, кодом 1.
        print(u'⚠ %s: линии взяты с СОСЕДНЕГО уровня родителя — приёмка '
              u'check_corpus.py откажет (T93)' % nucid)
    rows = c.execute(
        "select energy_num, intensity_num from decay_radiations "
        "where parent_nucid = $n and type_a = 'G' and energy_num not null "
        "and intensity_num not null and intensity_num > 0.5"
        + SUPPLY_ONLY + NOT_LIMIT + LEVEL_CLAUSE, {LEVEL_PARAM: nucid}).fetchall()
    c.close()
    from chains import pretty
    out = [(float(e), float(i), pretty(nucid)) for e, i in rows]
    # 44Ti в равновесии со своим 44Sc: линия 1157 приходит от дочернего
    if nucid == '44TI':
        out.extend((float(e), float(i), 'Sc-44') for e, i in
                   [(1157.02, 99.9)])
    _NUC_CACHE[nucid] = out
    return out


def chains_db():
    import chains
    return chains.DB


# ---------------------------------------------------------------------------
# Опора НИЗА шкалы: рентген (`B25`, решение Amber 10.09.2026)
# ---------------------------------------------------------------------------
#: ⛔ **Ниже этой энергии у опор шкалы нет ни одной гамма-линии — и потому шкала
#: там ЭКСТРАПОЛИРОВАНА.** Число взято из заглавия строки `B25` («шкала G1S ниже
#: ~45 кэВ»), переписанного решением Amber 31.08.2026: медиана промаха −0.79
#: ПШПВ на 14 спектрах G1S с чистой группой рентгена, хуже 0.5 ПШПВ у 11 из 14,
#: при положительном контроле выше 100 кэВ −0.01 ПШПВ.
#:
#: ⚠ Порог НЕ режет впритык ни одной частой опоры: ближайшие снизу — K-рентген
#: европия (центр 40.1) и цезия (32.2), ближайшие сверху — гамма Ba-133 53.16 и
#: Am-241 59.54. Порог 60 резал бы Am-241 по касательной (59.54), и переключение
#: правила зависело бы от третьего знака в таблице.
LOW_ANCHOR_KEV = 45.0

#: ⛔ **Нижняя граница опоры низа.** Ниже неё стоит не физика, а ПОРОГ АЦП:
#: разрядный вал, у которого нет ни центра, ни энергии, зато есть локальный
#: максимум — и поиск по максимуму садится на него. Измерено 10.09.2026 на
#: полном корпусе: без границы девять спектров стали хуже, и худшие из них —
#: ровно L-серии в зоне порога (`ASN16_Lu176` на 9.1 кэВ, `G1S24_Th232_Denta120`
#: на 14.6). Число то же, что у `corpus_calib.E_MIN_PHYSICAL`, и по той же
#: причине: ниже 15 кэВ корпус ничего не меряет.
LOW_ANCHOR_MIN_KEV = 15.0

#: Какую долю группы обязан занимать сам рентген, чтобы группа шла в опоры.
#: `blend` считает чистоту как долю СИЛЬНЕЙШЕЙ ЛИНИИ, и для K-серии она мала по
#: построению (у серебра сильнейшая 22.163 держит 46 % группы) — но это не
#: загрязнение, а одна физическая структура одного элемента. Загрязнение здесь
#: другое: посторонняя ГАММА, попавшая в ту же группу; её и меряем.
LOW_ANCHOR_MIN_PURITY = 0.80

#: Суммарный выход группы, ниже которого её не видно. Тот же порог 3 %, что у
#: `wanted_lines` для гаммы, но на ГРУППУ, а не на линию: K-серия цезия у Cs-137
#: — это 1.99 + 3.67 % на Kα, порознь ни одна порога не берёт.
LOW_ANCHOR_MIN_INTENSITY = 3.0

_XRAY_CACHE = {}


def xray_lines(nucid):
    """Рентгеновские линии одиночного нуклида из nucdb.

    Тем же запросом и с тем же зажимом уровня родителя, что `nuclide_lines`, —
    отличается только `type_a`. Своей копии зажима здесь нет и быть не должно
    по той же причине, что там (`T74`).

    ⚠ Ниже 5 кэВ линии отброшены: это M- и L-серии, которых нет в рабочем
    диапазоне ни одного прибора корпуса, а в группировку они лезут.
    """
    if nucid in _XRAY_CACHE:
        return _XRAY_CACHE[nucid]
    c = sqlite3.connect(chains_db())
    # (`AMBER151`, П202) Строки L-серии — правилом вытеснения ПРИЛОЖЕНИЯ (подлинии, иначе
    # итоги подоболочек, иначе сводная): с 01.10.2026 сводная `L` поставки лежит в базе
    # рядом со своими подлиниями, и без правила рентген образца брал бы обе. Порог выхода
    # — после вытеснения, на линию. Пока генератор зажат строками поставки
    # (`chains.SUPPLY_ONLY`, там же довод), подлиний он не видит и правило ничего не меняет;
    # оно стоит, чтобы снятие зажима не удвоило L-рентген.
    rows = c.execute(
        "select energy_num, intensity_num, type_c from decay_radiations "
        "where parent_nucid = $n and type_a = 'X' and energy_num not null "
        "and intensity_num not null"
        + SUPPLY_ONLY + NOT_LIMIT + LEVEL_CLAUSE, {LEVEL_PARAM: nucid}).fetchall()
    c.close()
    from chains import drop_superseded_l, k_series_rule
    rows = drop_superseded_l(rows, lambda r: r[2])
    # (`S209`, П205 01.10.2026) Kβ — ОДИН раз, правилом приложения
    # (`chains.k_series_rule` ← `KSeriesRule.cs`): до этого дня итог `KB` шёл
    # вместе со своим разложением `KpB1` + `KpB2`, и центр K-опоры низа уезжал
    # вверх на 1.7…2.2 % (Ba-133 32.29 кэВ вместо 31.70).
    rows = k_series_rule(rows, lambda r: r[2], lambda r: r[0], lambda r: r[1],
                         lambda r, e: (e,) + tuple(r[1:]))
    # Порог выхода 0.5 % — на ЛИНИЮ, кроме K-серии: её линии — одна физическая
    # структура элемента и в опору идут ГРУППОЙ (довод `LOW_ANCHOR_MIN_PURITY`),
    # поэтому порог у неё — на сумму K-серии родителя. Иначе слабая часть группы
    # выпадала бы по-линейно и тянула центр вниз: у Cs-137 `KpB2` 0.27 % —
    # −0.17 кэВ центра K-опоры (замер П205).
    k_sum = sum(float(i) for e, i, tc in rows if (tc or '').strip().startswith('K'))
    rows = [(e, i) for e, i, tc in rows
            if float(i) > 0.0
            and (k_sum > 0.5 if (tc or '').strip().startswith('K') else float(i) > 0.5)]
    from chains import pretty
    out = [(float(e), float(i), pretty(nucid) + ' X')
           for e, i in rows if float(e) >= 5.0]
    out.sort()
    _XRAY_CACHE[nucid] = out
    return out


def sample_xrays(entry):
    """Весь рентген образца: одиночные нуклиды плюс цепочки."""
    rows = []
    for ch in entry.get('chains') or []:
        # (`T259`) метка-член ряда («Rn-222») — подряд от члена по правилу
        # приложения (`chain_labels`); метки `CHAINS` и `U-238u` — как прежде.
        if ch == 'U-238u' or ch in CHAINS:
            root = '238U' if ch == 'U-238u' else CHAINS[ch]
            xrows = chain_lines(root, kinds=('X',))
        else:
            import chain_labels
            xrows = chain_labels.chain_lines(ch, kinds=('X',))
        for r in xrows:
            if r['energy'] >= 5.0:
                rows.append((r['energy'], r['i_chain'], r['name'] + ' X'))
    for nucid in entry.get('nuclides') or []:
        rows.extend(xray_lines(nucid))
    rows.sort()
    return rows


def xray_candidates(entry, res_fn, e_max=None):
    u"""Кандидаты в опоры из рентгена — в том же виде, что даёт `curate`.

    Группировка — та же, что у гаммы: всё, что ближе полуширины, детектор видит
    одним пиком, и калиброваться надо на взвешенный по выходу центроид группы.
    Отличаются два правила:

      * **чистота считается по ПРОИСХОЖДЕНИЮ, а не по сильнейшей линии** — доля
        рентгена в полной интенсивности группы (см. `LOW_ANCHOR_MIN_PURITY`);
      * **порог выхода — на группу**, а не на линию (`LOW_ANCHOR_MIN_INTENSITY`).

    `e_max` — верхняя граница: рентген берётся только НИЖЕ самой нижней
    гамма-опоры, иначе он не опора низа, а ещё одна опора рядом с гаммой.
    """
    xrays = sample_xrays(entry)
    if not xrays:
        return []
    gammas = sample_lines(entry)
    out = []
    for e_seed, _i_seed, label in xrays:
        if e_max is not None and e_seed >= e_max:
            continue
        fwhm = res_fn(e_seed)
        grp_x = [(e, i) for e, i, _ in xrays if abs(e - e_seed) <= fwhm]
        grp_g = [(e, i) for e, i, _ in gammas if abs(e - e_seed) <= fwhm]
        den_x = sum(i for _, i in grp_x)
        den_all = den_x + sum(i for _, i in grp_g)
        if den_all <= 0 or den_x < LOW_ANCHOR_MIN_INTENSITY:
            continue
        purity = den_x / den_all
        if purity < LOW_ANCHOR_MIN_PURITY:
            continue
        e_eff = (sum(e * i for e, i in grp_x) + sum(e * i for e, i in grp_g)) / den_all
        if e_max is not None and e_eff >= e_max:
            continue
        out.append((e_eff, label, purity, e_seed))
    out.sort()
    dedup = []
    for item in out:
        if dedup and abs(item[0] - dedup[-1][0]) < 0.3 * res_fn(item[0]):
            if item[2] > dedup[-1][2]:
                dedup[-1] = item
            continue
        dedup.append(item)
    return dedup


#: Допуск поиска опоры низа, в полуширинах. ⛔ **Штатным допуском рентген не
#: находится ВОВСЕ, и это не мелочь.** У `G1S16_Cd109_P5` K-серия серебра
#: (23.01 кэВ) стоит в канале 9, а поставочная шкала кладёт её в 12.5 — промах
#: 3.7 канала при полуширине 2.77. Окно самого фита (`fit_peak_ex`, ±2.2σ =
#: 2.6 канала) пика не захватывает вовсе: гауссиана садится на монотонный спад
#: и уходит в предел σ. То есть поиск слеп ровно там, где дефект worst —
#: ловушка, на которой уже стояли мерки `B24` (см. шапку `ecal_compare.py`).
LOW_ANCHOR_TOL_FWHM = 3.0

#: Ширина найденного пика относительно модели разрешения группы. Допуск шире
#: штатного (0.45…2.0) НАМЕРЕННО: модель `a·sqrt(E)` строится по гамма-линиям
#: выше 100 кэВ и внизу шкалы не годится — это отдельно измеренная беда
#: (`calibration-extrapolation-lies`, форма ПШПВ² не гнётся внизу). Требовать
#: от группы 23 кэВ ширину по ней — значит отбраковать верную опору.
LOW_ANCHOR_WIDTH = (0.30, 3.0)

#: Значимость пика, ниже которой опора низа не берётся. Выше штатной (5.0):
#: опора низа ищется широким окном, и цена ложной находки здесь больше.
LOW_ANCHOR_MIN_SIG = 8.0

#: ⛔ **Порога «не порти прежние опоры» здесь НЕТ, и это измерено, а не забыто.**
#: Правило перестраивает всю кривую, и выигрыш внизу оплачивается верхом (замер
#: 10.09.2026: низ Σ|промах| 54.95 -> 37.77, середина 155.38 -> 116.72, верх
#: 190.24 -> 214.89). Напрашивалась защита: не брать новую кривую, если невязка
#: по ТЕМ ЖЕ гамма-опорам выросла больше чем на столько-то ПШПВ. Развёртка
#: (снята / 0.50 / 0.25 / 0.10) показала, что защищать нечего: при 0.50 числа
#: ПОБИТОВО равны снятой, при 0.25 расходятся на десятые в обе стороны, а 0.10
#: покупает 2.4 % верха ценой 6.5 % низа и лишает починки шесть спектров из 78.
#: Суммы всех плеч лежат в 0.2 % друг от друга. **Прежние опоры новая кривая не
#: портит — она уезжает МЕЖДУ ними и ВЫШЕ верхней**, и порог, считающий невязку
#: по опорам, этого не видит по построению.
#: ⚠ Первая версия порога была ОТНОШЕНИЕМ и была слепа вдвойне: прежняя кривая
#: подогнана под свои опоры, при одной-двух опорах её невязка равна нулю, и любое
#: отношение к нулю срабатывает всегда — правило отвергалось у `G1S16_Cd109_P5`,
#: то есть у спектра, с которого `B25` и начиналась.


def match_low_anchor(counts, cal, cands, res_a):
    u"""Найти рентгеновские группы в спектре — поиском, годным при УЕХАВШЕЙ шкале.

    Отличие от `corpus_calib.match_lines` одно, и оно обязательное: затравка
    берётся не из шкалы, а из ЛОКАЛЬНОГО МАКСИМУМА в окне допуска. Шкала внизу
    не проверена ничем (в том и дефект), поэтому доверять её оценке канала
    нельзя — можно доверять только тому, что пик в окне один и он наибольший.

    ⚠ Максимум на самом краю окна не берётся: это склон соседней структуры, а
    не пик. Положительный контроль правила — профиль низа у одного прибора:
    у G1S16 максимум ниже 40 канала стоит в 9 (Cd-109, рентген 23.0), 12
    (Ba-133, 32.3), 13 (Cs-137, 32.2), 16 (Eu-152, 40.1), 24 (Am-241, гамма
    59.5) — он ДВИЖЕТСЯ с энергией рентгена образца, тогда как порог АЦП у
    всех тридцати семи спектров стоит в одном канале 5. Структура принадлежит
    образцу, а не прибору.

    -> список пар в том же виде, что даёт `match_lines`.
    """
    n = len(counts)
    c = np.asarray(counts, dtype=float)
    out = []
    for e_ref, label, purity, _e_seed in cands:
        ch0 = cal.channel(e_ref)
        dedch = abs(cal.dEdch(ch0))
        if dedch <= 0:
            continue
        fwhm_ch = max(res_a * np.sqrt(max(e_ref, 5.0)) / dedch, 1.2)
        lo = int(max(4, np.floor(ch0 - LOW_ANCHOR_TOL_FWHM * fwhm_ch)))
        hi = int(min(n - 5, np.ceil(ch0 + LOW_ANCHOR_TOL_FWHM * fwhm_ch)))
        if hi - lo < 2:
            continue
        k = lo + int(np.argmax(c[lo:hi + 1]))
        if k <= lo or k >= hi:                       # склон, а не пик
            continue
        r, _status = corpus_calib.fit_peak_ex(counts, k, fwhm_ch / corpus_calib.FWHM_SIGMA,
                                              window=2.2)
        if r is None or r['sig'] < LOW_ANCHOR_MIN_SIG:
            continue
        ratio = r['fwhm'] / fwhm_ch
        if not (LOW_ANCHOR_WIDTH[0] <= ratio <= LOW_ANCHOR_WIDTH[1]):
            continue
        out.append(dict(ch=r['mu'], e_ref=e_ref, label=label, purity=purity,
                        fwhm=r['fwhm'], sig=r['sig'], area=r['area'],
                        sig_fit=float(r.get('sig_fit', 0.0)),
                        # ⛔ Признак «опора низа» нужен НЕ для отчёта: по нему
                        # `collect_points` не берёт эту пару в модель разрешения
                        # группы. Наблюдаемая ширина K-серии — свёртка
                        # разрешения с расщеплением самих линий (у бария Kα и Kβ
                        # разнесены на 4.3 кэВ, у серебра на 3.0), и как точка
                        # модели `a·sqrt(E)` она завышает разрешение. Ловилось
                        # замером 10.09.2026: без этого признака ПШПВ@662 группы
                        # RC101 выросла 12.20 -> 13.12 %, а у трёх групп ASN8
                        # просела на 0.73…0.80 — модель поехала у половины
                        # корпуса от опор, которые разрешения не измеряют.
                        xlow=True))
    out.sort(key=lambda a: a['ch'])
    return out


def add_low_anchor(entry, sp, cal, pairs, res_a, tag):
    u"""⛔ Решение Amber 10.09.2026 (`B25`), дословно: «Рентген в опоры — только
    как опора НИЗА».

    Рентген подключается ТОЛЬКО там, где у спектра нет ни одной гамма-опоры
    ниже `LOW_ANCHOR_KEV`: там шкала внизу держится ни на чём и продолжается
    прямой (`B24`). Где гамма-опора внизу есть — Co-57 (14.41) и подобные —
    набор опор остаётся ПОБИТОВО прежним.

    ⚠ **«Не трогается» относится к НАБОРУ ОПОР, а не ко всему корпусу.** Шкала
    соседа по группе поехать может: модель разрешения группы (стадия 2а) строится
    по ВСЕМ её спектрам, и сдвиг у части группы доходит до остальных. Замером
    10.09.2026: шкала изменилась у 16 спектров, не получивших метки `/xlow`.

    Это точечное снятие запрета 05.09.2026 (`V27`: «K-серия серебра в опоры НЕ
    входит»), а не его отмена: наверху шкалы рентген по-прежнему не опора.

    ⚠ Подключение решается по КУРИРОВАННЫМ опорам, уже принятым калибровкой, а
    не по таблице нуклида: у Am-241 в таблице есть гамма 26.34, но её выход
    2.27 % ниже порога `wanted_lines`, и опорой она не становится никогда.

    -> (cal, pairs, tag) — те же, если правило не сработало.
    """
    if not LOW_ANCHOR_KEV or not pairs:      # None / 0 — правило выключено (мерки)
        return cal, pairs, tag
    e_lo = min(a['e_ref'] for a in pairs)
    if e_lo < LOW_ANCHOR_KEV:
        return cal, pairs, tag
    ent = dict(entry)
    res_fn = lambda e: res_a * np.sqrt(max(float(e), 5.0))          # noqa: E731
    # ⚠ Оба порога стоят ЗДЕСЬ, а не в `xray_candidates`: кандидатами
    # пользуются и мерки, а их население обязано быть одним и тем же у всех
    # вариантов правила, иначе развёртка сравнивает разные наборы.
    #
    # ⛔ **Верхняя граница — `LOW_ANCHOR_KEV`, а не только нижняя гамма-опора.**
    # Без неё «опора низа» у природных рядов оказывается K-рентгеном свинца и
    # висмута на 76…95 кэВ — серединой шкалы, а не низом: у этих спектров
    # нижняя ПРИНЯТАЯ гамма-опора стоит на 238.6 кэВ и выше. Замером по полному
    # корпусу 10.09.2026 именно там правило и вредило: `G1S24_Th232_Mar_2`
    # χ²/ndf 7.08 -> 16.13, `G1S24_Th232_Petri_2` 7.86 -> 13.88, тогда как
    # спектры с настоящим низом чинились кратно (`G1S24_Eu152_P5` 66.64 -> 37.01,
    # `G1S16_Ba133_P5` 34.74 -> 14.64). Правило лечит НИЗ шкалы, и опора обязана
    # быть внизу — ровно как сказано в решении Amber.
    cands = [c for c in xray_candidates(ent, res_fn, e_max=min(e_lo, LOW_ANCHOR_KEV))
             if c[0] >= LOW_ANCHOR_MIN_KEV]
    if not cands:
        return cal, pairs, tag
    extra = match_low_anchor(sp.counts, cal, cands, res_a)
    if not extra:
        return cal, pairs, tag
    stored = corpus_calib.Ecal(sp.ecal, sp.n)
    both = sorted(list(pairs) + extra, key=lambda a: a['ch'])
    t2, c2, _ = corpus_calib.choose(stored, both, res_a, sp.n,
                                    force=bool(entry.get('recal')))
    return c2, both, t2 + '/xlow'


def room_lines():
    """Сильные линии природных рядов — то, что даёт помещение любому спектру."""
    if not _ROOM_CACHE:
        for chain in ('232TH', '226RA'):
            for r in chain_lines(chain):
                if r['i_chain'] >= 3.0:
                    _ROOM_CACHE.append((r['energy'], r['i_chain'] * ROOM_SCALE,
                                        r['name'] + ' room'))
    return _ROOM_CACHE


def level_fallback_spectra(entries, fallback):
    """(`T93`/`T195`) Какие спектры из `entries` несут линии родителей из
    `fallback` (nucid-ы с ЗАПАСНОЙ ветвью правила уровня, см.
    `chains.level_fallback_nucids`). Возвращает [(key, [nucid, …]), …].

    Одно правило на сборщик и приёмку: `check_corpus.check_level_fallback`
    зовёт ЭТУ функцию, а не держит свой обход (четвёртого соглашения о том,
    что такое «родитель», не заводим — `D48`). Сопоставление — по именам тем
    же `sample_lines`, которым собирается корпус: имя линии до « (», хвост
    « room» снимается.
    """
    import chains
    by_name = dict((chains.pretty(n), n) for n in fallback)
    bad, memo = [], {}
    for e in entries:
        key = (tuple(e.get('chains') or []), tuple(e.get('nuclides') or []),
               e.get('extra'))
        if key not in memo:
            hit = set()
            for _, _, name in sample_lines(e):
                token = name.split(' (', 1)[0]
                if token.endswith(' room'):
                    token = token[:-5]
                if token in by_name:
                    hit.add(by_name[token])
            memo[key] = sorted(hit)
        if memo[key]:
            bad.append((e['key'], memo[key]))
    return bad


def sample_lines(entry):
    """Всё, что образец может излучить, с интенсивностью на распад родителя.

    Заменяет одноимённую функцию calibrate.py: там источником могли быть только
    цепочки, а в корпусе половина спектров — одиночные нуклиды (Cs-137, Am-241,
    Co-60, Lu-176, I-131), у которых ни одной цепочечной линии нет.
    """
    rows = []
    for ch in entry.get('chains') or []:
        if ch == 'U-238u':
            for r in chain_lines('238U'):
                if r['nucid'] in ('238U', '234TH', '234PAm1', '234PA', '234U'):
                    rows.append((r['energy'], r['i_chain'], r['name']))
            continue
        if ch in CHAINS:
            lines = chain_lines(CHAINS[ch])
        else:
            import chain_labels                       # (`T259`) подряд от члена
            lines = chain_labels.chain_lines(ch)
        for r in lines:
            rows.append((r['energy'], r['i_chain'], r['name']))
    for nucid in entry.get('nuclides') or []:
        rows.extend(nuclide_lines(nucid))
    for e, i, name in room_lines():
        if not any(abs(e - x) < 0.6 for x, _, _ in rows):
            rows.append((e, i, name))
    rows.extend(AMBIENT)
    if entry.get('extra') == 'WT':
        rows.extend(W_XRAY)
    rows.sort()
    return rows


def wanted_lines(entry):
    """Кандидаты в опорные линии: сильные линии содержимого плюс классический
    список calibrate.WANTED (он нужен там, где сильные линии сливаются)."""
    rows = sample_lines(entry)
    want = set(e for e, i, _ in rows if i >= 3.0)
    want.update(e for e in calibrate.WANTED
                if any(abs(e - x) < 0.6 for x, _, _ in rows))
    want.update(e for e, _, _ in AMBIENT
                if any(abs(e - x) < 0.6 for x, _, _ in rows))
    return sorted(want)


# Фон помещения: цепочки и калий есть всегда, этого хватает на калибровку
BG_ENTRY = dict(chains=['Th-232', 'Ra-226', 'U-238'], nuclides=['40K'])


# ---------------------------------------------------------------------------
# Стадия 1: вынуть ResultData, выбросить импульсы, подшить фон
# ---------------------------------------------------------------------------
def strip_pulses(rd):
    for pc in rd.findall('PulseCollection'):
        pulses = pc.find('Pulses')
        if pulses is not None and (pulses.text or ''):
            pulses.text = None


def ensure_livetime(es):
    """Живое время; при его отсутствии принимается мёртвое время = 0.

    ⚠ Литеральный `0` — ТОЖЕ отсутствие, и раньше он им не считался (`B16`,
    16.08.2026). Проверка была «пусто ли поле», а RadiaCode пишет туда именно
    ноль: у `RC103_Cs137_0cm` и `RC103_Lu176` в корпусе стояло `live_s = 0.0`,
    то есть всё, что делится на время — скорости счёта, МДА, пределы `S9`, —
    считалось от нуля и молча. Ноль живого времени физически невозможен у
    спектра с сотней тысяч отсчётов, так что это не данные, а пропуск.
    """
    lt = es.find('LiveTime')
    mt = es.findtext('MeasurementTime')
    try:
        have = float((lt.text or '').strip()) if lt is not None else 0.0
    except ValueError:
        have = 0.0
    if have <= 0.0 and mt:
        if lt is None:
            lt = ET.SubElement(es, 'LiveTime')
        lt.text = mt


def spectrum_sum(es):
    return sum(int(d.text or 0) for d in es.findall('Spectrum/DataPoint'))


def source_path(entry):
    """Откуда брать спектр: библиотека или СОБСТВЕННАЯ копия корпуса.

    Возвращает пару «путь, номер ResultData».

    ⛔ `from_corpus=True` — решение Amber 16.08.2026 по двум спектрам Lu-176.
    Их библиотечные файлы были пересохранены в приложении (14:30 и 14:50) уже
    ПОСЛЕ того, как корпус собран, и сторож входа это увидел. Прежних байтов
    библиотеки не существует — файл перезаписан, — поэтому «не брать новую
    версию» может означать ровно одно: не перечитывать их из библиотеки вовсе,
    а взять собственную копию корпуса.

    Копия равноценна старому исходнику во всём, чем пользуется конвейер: число
    каналов, мёртвое время и полный счёт сошлись с записью сторожа ДО ЕДИНИЦЫ
    (сверено чтением, 16.08.2026). Разница библиотечных файлов — во вшитой в
    них кривой эффективности, которую пересборка не читает.

    Копия уже прошла через `extract` однажды: в ней один `ResultData`, импульсы
    сняты, мёртвое время проставлено, фон лежит внутри как
    `BackgroundEnergySpectrum`. Поэтому номер `ResultData` здесь всегда 0, а
    фон возьмётся встроенный — библиотечный файл фона не понадобится тоже.
    """
    if entry.get('from_corpus'):
        path = os.path.join(PINNED, entry['key'] + '.xml')
        if not os.path.isfile(path):
            raise IOError('нет закреплённой копии: %s' % path)
        return path, 0

    return resolve(entry['path']), entry.get('idx', 0)


def extract(entry):
    """Единственный ResultData в отдельном файле, без импульсов, с фоном."""
    src, which = source_path(entry)
    tree = ET.parse(src)
    root = tree.getroot()
    rds = root.findall('ResultDataList/ResultData')
    rd = rds[which]
    lst = root.find('ResultDataList')
    for other in list(lst):
        if other is not rd:
            lst.remove(other)

    strip_pulses(rd)
    es = rd.find('EnergySpectrum')
    ensure_livetime(es)

    bg_source = None
    bg = rd.find('BackgroundEnergySpectrum')
    if bg is not None and spectrum_sum(bg) > 0:
        bg_source = 'встроен'
        ensure_livetime(bg)
    else:
        if bg is not None:
            rd.remove(bg)
            bg = None
        if entry.get('bg'):
            bgsrc = resolve(entry['bg'])
            brd = ET.parse(bgsrc).getroot().find('ResultDataList/ResultData')
            bes = brd.find('EnergySpectrum')
            ensure_livetime(bes)
            bes.tag = 'BackgroundEnergySpectrum'
            # порядок элементов внутри ResultData не важен для XmlSerializer
            # только пока каждый встречается один раз; вставляем сразу за
            # передним планом, как в файлах, где фон писало приложение
            idx = list(rd).index(es) + 1
            rd.insert(idx, bes)
            bg = bes
            bg_source = os.path.basename(bgsrc)
            ref = rd.find('BackgroundSpectrumFile')
            if ref is None:
                ref = ET.SubElement(rd, 'BackgroundSpectrumFile')
            ref.text = os.path.basename(bgsrc)

    # У части файлов ссылки на устройство нет вовсе (<DeviceConfigReference />
    # у HPGe и CZT — их привёз импорт из N42), у части GUID указывает на конфиг,
    # которого в дереве нет. Рабочая копия всегда ссылается на конфигурацию
    # своей группы из corpus/devices.
    ref = rd.find('DeviceConfigReference')
    if ref is None:
        ref = ET.SubElement(rd, 'DeviceConfigReference')
    name_el = ref.find('Name')
    if name_el is None:
        name_el = ET.SubElement(ref, 'Name')
    guid_el = ref.find('Guid')
    if guid_el is None:
        guid_el = ET.SubElement(ref, 'Guid')
    old_guid = (guid_el.text or '').strip()
    guid_el.text = device_guid(entry['det'])
    if entry['det'] in NEW_DEVICE:
        name_el.text = NEW_DEVICE[entry['det']]['name']

    # Пустой <Time /> роняет десериализацию всего документа: приложение читает
    # его как DateTime и получает FormatException, а харнесс — падение прогона
    # на всю группу. Такой файл приехал из апстрима (`CZTTeCd_Mix`), и группа
    # CZT_TECD молча не считалась НИ В ОДНОМ прогоне с c115209 по ec5136a:
    # gate_study печатает «ОШИБКА», но прогоны запускались с подавленным
    # выводом. Нормализуем здесь, чтобы дефект не приезжал со следующим
    # импортом.
    for si in root.iter('SampleInfo'):
        t = si.find('Time')
        if t is not None and not (t.text or '').strip():
            si.remove(t)

    os.makedirs(RAW, exist_ok=True)
    dest = os.path.join(RAW, entry['key'] + '.xml')
    tree.write(dest, encoding='utf-8', xml_declaration=True)

    # фон отдельным файлом — калибровать его нужно тем же кодом, а Spectrum
    # умеет читать только передний план
    bg_path = None
    if bg is not None:
        btree = ET.ElementTree(ET.fromstring(ET.tostring(root, encoding='unicode')))
        brd = btree.getroot().find('ResultDataList/ResultData')
        bfg = brd.find('EnergySpectrum')
        bbg = brd.find('BackgroundEnergySpectrum')
        brd.remove(bfg)
        bbg.tag = 'EnergySpectrum'
        bg_path = os.path.join(RAW, entry['key'] + '_bg.xml')
        btree.write(bg_path, encoding='utf-8', xml_declaration=True)

    return dest, bg_path, bg_source, old_guid


# ---------------------------------------------------------------------------
# Стадия 2: энергетическая калибровка
# ---------------------------------------------------------------------------
#: Правило приёмки второго прохода (`V12`).
#:
#:   * `legacy` — как было до 24.08.2026: каждая калибровка мерится СВОИМ
#:     набором линий и СВОИМ разрешением;
#:   * `union`  — обе мерятся ОБЪЕДИНЕНИЕМ наборов и одним разрешением;
#:   * `old`    — обе мерятся СТАРЫМ набором и одним разрешением.
#:
#: ⚖ УМОЛЧАНИЕ `union` — решение Amber 25.08.2026, вместе с разрешением на
#: пересборку. `legacy` оставлен ключом `--ecal-accept=legacy` только для
#: воспроизведения прежних баз; новые числа на нём не берутся.
#:
#: Почему не `legacy` — ПЕРЕПРОВЕРЕНО 25.08.2026 своими руками, наблюдением в
#: точке вызова `residual_fwhm` (а не по коду построения набора) и управляемым
#: опытом. 122 спектра, код фита взят из HEAD, то есть ДО правки `V13`, иначе
#: мерилось бы обе правки разом.
#:
#:   * наборы и разрешение: у `legacy` набор линий совпал у `before` и `after`
#:     лишь у **32 пар из 120**, разрешение — у **15 из 120**; у `union` и `old`
#:     — у 120 из 120 (`ecal_accept_check.py`, раздел «наблюдение»);
#:   * ⚖ **управляемый опыт, он и есть доказательство**: кандидату НЕ меняют
#:     кривую, у него лишь отнимают самую нижнюю линию, и притом такую, которая
#:     есть и у старой калибровки, — то есть кандидат объективно не улучшился,
#:     он просто перестал показывать свой худший промах. `legacy` после этого
#:     считает его лучше в **22 опытах из 64** и переворачивает ОТКАЗ в ПРИЁМ
#:     в **6**; `union` — в 17 и **1**; `old` — в 0 и 0;
#:   * по корпусу (траектория `legacy`, 244 решения стадии 2а): наборы разошлись
#:     у 155, `legacy` принял 43 из них, в 17 новый набор потерял САМУЮ НИЖНЮЮ
#:     опору, и по общему набору 9 из этих 17 отвергаются.
#:
#: Почему не `old`: он не может принять второй проход там, где ПЕРВЫЙ не нашёл
#: линий вовсе — старый набор пуст, `before` и `after` оба бесконечны, приёмка
#: отказывает всегда. Померено поимённо: так теряется `G1S16_Am241_P25` (первый
#: проход без опор, второй находит одну). ⚠ А `G1S16_Am241_P5` остаётся без опор
#: при ЛЮБОМ правиле — у него и второй проход не находит ничего; это дефект
#: `V13`, а не приёмки, и записывать его в цену `old` нельзя.
ECAL_ACCEPT = 'union'


def _fixed_set(old_lines, new_lines, mode, res_a=None):
    u"""Неподвижный набор (энергия -> канал), на котором мерятся ОБЕ калибровки.

    Канал — свойство ДАННЫХ, а не калибровки: обе подгонки фитили один и тот же
    пик в одном и том же спектре. Поэтому если линию нашли оба прохода, берётся
    среднее их каналов (они расходятся на доли полуширины), а если один — его.
    Ровно этим правилом живёт `ecal_compare.py`, единственная мерка `B24`,
    которая не слепнет на ненайденной линии.

    ⚠ **Ключом служит энергия, а она у одного и того же пика бывает РАЗНОЙ.**
    `calibrate.curate` возвращает не табличную энергию, а интенсивностно-
    взвешенный центроид бленда, и центроид зависит от РАЗРЕШЕНИЯ: у первого
    прохода оно своё, у второго — из модели группы. Один физический пик тогда
    попадает в объединение дважды (например 186.21 и 187.38 кэВ у радиевой
    группы). Смещения от этого достаются ОБОИМ кандидатам поровну, то есть
    предпочтения одному это не создаёт, но разницу между ними размывает.
    Померено `ecal_accept_check.py` на 122 спектрах: 411 таких пар в 207
    решениях из 487. Режим `union1` склеивает пары ближе 0.3 ПШПВ (`V14`).

    ⛔ **До 25.08.2026 ключ `union1` был МЁРТВЫМ**: `accept_recalibration` звала
    эту функцию без `res_a`, склейка молча отключалась, и `--ecal-accept=union1`
    в точности повторял `union`. Проверено вызовом: набор через
    `accept_recalibration` выходил `[186.21, 187.38, 661.66]` в обоих режимах, а
    напрямую с `res_a` — `[186.80, 661.66]`. Разрешение теперь передаётся.
    """
    src = old_lines if mode == 'old' else list(old_lines) + list(new_lines)
    by = {}
    for a in src:
        by.setdefault(round(float(a['e_ref']), 2), []).append(float(a['ch']))
    out = [dict(e_ref=e, ch=sum(v) / len(v)) for e, v in sorted(by.items())]
    if mode != 'union1' or res_a is None or len(out) < 2:
        return out

    merged = [out[0]]
    for a in out[1:]:
        b = merged[-1]
        fwhm = res_a * np.sqrt(max(a['e_ref'], 5.0))
        if a['e_ref'] - b['e_ref'] < 0.3 * fwhm:
            merged[-1] = dict(e_ref=0.5 * (a['e_ref'] + b['e_ref']),
                              ch=0.5 * (a['ch'] + b['ch']))
            continue
        merged.append(a)
    return merged


def accept_recalibration(old_cal, old_lines, old_r662,
                         new_cal, new_lines, new_r662, mode=None):
    u"""Брать ли калибровку второго прохода. -> (брать, before, after, набор).

    ⛔ **`V12`: прежнее сравнение было НЕЧЕСТНЫМ и премировало выброс линий.**
    `before` считался старой калибровкой по СТАРЫМ линиям, `after` — новой по
    НОВЫМ, и разрешение у каждой своё. Выбросив самую трудную линию (а трудная
    всегда нижняя), подгонка улучшала мерило САМИМ выбрасыванием и побеждала.
    Так `G1S16_Ba133_P5` лишился опоры 81 кэВ: первый проход её НАХОДИТ (poly2
    по четырём опорам), второй с моделью группы теряет — и выигрывает. Это и
    есть причина `B24`; запрет экстраполяции убрал ПОСЛЕДСТВИЕ, а сравнение
    осталось прежним.

    ⚠ Одно правило сохранено при ЛЮБОМ режиме: если второй проход не нашёл
    линий ВОВСЕ, он отвергается. Это не калибровка, а отказ калиброваться, и
    принять его значило бы выбросить рабочую — 16.08.2026 так потеряли
    проверенную энергокалибровку три спектра.

    ⛔ Функция ОДНА на двоих: её же зовёт `ecal_extrapolation.build_state`.
    До 24.08.2026 правило лежало ДВУМЯ копиями, и мерка `B24` меряла бы свою.
    """
    mode = mode or ECAL_ACCEPT

    def residual(cal, lines, r):
        if not lines:
            return float('inf')
        return corpus_calib.residual_fwhm(cal, lines, r * np.sqrt(662.0))

    if not new_lines:
        return False, residual(old_cal, old_lines, old_r662), float('inf'), []

    if mode == 'legacy':
        before = residual(old_cal, old_lines, old_r662)
        after = residual(new_cal, new_lines, new_r662)
        return (np.isfinite(after) and after <= before + 1e-9), before, after, []

    fixed = _fixed_set(old_lines, new_lines, mode, new_r662 * np.sqrt(662.0))
    # Одно разрешение на обе: иначе проход, у которого оценка ширины вышла
    # больше, получает меньшую невязку В ДОЛЯХ ПШПВ ни за что. Берётся
    # разрешение ВТОРОГО прохода — оно из модели группы, а не из одного спектра.
    before = residual(old_cal, fixed, new_r662)
    after = residual(new_cal, fixed, new_r662)
    return (np.isfinite(after) and after <= before + 1e-9), before, after, fixed


def calibrate_one(sp, entry, res_a_hint=None):
    """Калибровка одного спектра: см. corpus_calib.calibrate."""
    ent = dict(entry)
    ent['wanted'] = wanted_lines(entry)
    calibrate.sample_lines = sample_lines          # curate() берёт её из модуля

    # Курирование линий (какие вообще годятся в опорные при данном разрешении)
    # оставлено за calibrate.curate: там уже учтено, что близкие линии
    # сливаются в одну и калиброваться надо на центроид группы.
    stored = corpus_calib.Ecal(sp.ecal, sp.n)

    def res_of(a):
        return lambda e: a * np.sqrt(max(float(e), 5.0))

    # Разрешение: либо померенное по самому спектру (первый проход), либо
    # взятое из модели своей группы (второй проход). Модель группы надёжнее —
    # разрешение принадлежит кристаллу, а не образцу, и строится она по всем
    # спектрам детектора сразу.
    if res_a_hint:
        res_a, r662 = res_a_hint, res_a_hint / np.sqrt(662.0)
    else:
        res_a, r662 = corpus_calib.measure_resolution(sp.counts, stored, ent['wanted'])

    # Порог чистоты низкий намеренно. curate возвращает не табличную энергию, а
    # интенсивностно-взвешенный центроид группы — то самое, куда детектор
    # действительно ставит пик, — так что бленд калибровке не мешает. А вот
    # порог 0.6 на 1024-канальных приборах и на фонах оставлял два-три
    # кандидата, из которых не находилось ни одного, и калибровка оставалась
    # непроверенной (у фона Obsidian — с промахом 41 кэВ на 1120 кэВ).
    lines = calibrate.curate(ent, res_of(res_a), min_purity=0.45)
    if not lines:
        return stored, [], r662, 'stored/нет линий'

    cal, pairs, res_a, tag = corpus_calib.calibrate(sp.counts, sp.ecal, lines, res_a,
                                                    force=bool(entry.get('recal')))
    # `B25`, решение Amber 10.09.2026: где ниже 45 кэВ нет ни одной гамма-опоры,
    # низ шкалы держится на рентгене, а не на продолжении прямой.
    cal, pairs, tag = add_low_anchor(ent, sp, cal, pairs, res_a, tag)
    return cal, pairs, res_a / np.sqrt(662.0), tag


# ---------------------------------------------------------------------------
# Стадия 2б: семья на одной поставочной шкале (`V27`)
# ---------------------------------------------------------------------------
#: Сколько опор должно набраться в сводной таблице, чтобы семья получила
#: общий фит. То же число, что требовалось донору до 05.09.2026 (≥ 4 опор).
FAMILY_MIN_ANCHORS = 4

#: Кому достаётся шкала семьи. `'weak'` — только спектрам без двух своих опор
#: (тем же, кому прежде доставалась КОПИЯ донора; остальные члены семьи не
#: трогаются — умолчание, ближайшее к прежнему поведению). `'all'` — каждый
#: член ставит шкалу семьи на место поставочной и решает `choose` по своим
#: опорам (гибрид). Модульная константа по образцу `FORM`/`MODEL_TEST`:
#: `'all'` двигает шкалу у 89 спектров из 95 членов семей (мерка F12,
#: 05.09.2026), то есть базу целиком, — это слово Amber, не агента.
FAMILY_SCOPE = 'weak'


def families(state):
    u"""Семьи: спектры одной группы `det` с побайтно общей поставочной
    калибровкой и тем же числом каналов. Порядок детерминирован (по ключу),
    первый член — старший по ключу."""
    fams = []
    for key in sorted(state):
        st = state[key]
        for fam in fams:
            d = state[fam[0]]
            if (d['det'] == st['det'] and d['sp'].n == st['sp'].n
                    and len(d['sp'].ecal) == len(st['sp'].ecal)
                    and np.allclose(d['sp'].ecal, st['sp'].ecal, rtol=0, atol=1e-12)):
                fam.append(key)
                break
        else:
            fams.append([key])
    return fams


def family_stage(state, res_hint=None, log=print):
    u"""Стадия 2б. Спектры с побайтно общей поставочной калибровкой снимались
    на одной настройке усиления, и шкала у них ОДНА. До 05.09.2026 стадия лишь
    копировала калибровку сильнейшего донора (≥ 4 опор) слабым (< 2 опор):
    «Домик сутки 8192» (142 k отсчётов за 210 ks) своих опор не набирает вовсе.
    Решение Amber 05.09.2026 (`V27`): семья получает ОБЩИЙ фит по сводной
    таблице опор всех своих членов (у семей G1S — 30–39 опор против 4–8 у
    одного спектра) — ни у одного спектра нет столько опор, чтобы низ шкалы
    был проверен, у семьи есть. K-серия серебра в опоры НЕ входит (решение
    Amber: рентген, центроид дублета зависит от разрешения).

    Правила, и ни одно не новое:

      * общий фит — `corpus_calib.fit_table`: `choose` от поставочной (пул
        обязан побить её на десятую часть невязки, иначе шкала семьи —
        поставочная), потом отбраковка по MAD (`robust_refit`), как у одного
        спектра. Разрешение — модели группы (`res_hint`, стадия 2а), без неё —
        медиана по членам;
      * член без двух своих опор берёт шкалу семьи как есть (как прежде брал
        донорскую); метка `fam(<старший по опорам>)`;
      * член с двумя и более опорами при `FAMILY_SCOPE = 'weak'` (умолчание)
        не трогается — своя калибровка стадий 1–2а остаётся; при `'all'` он
        ставит шкалу семьи на место ПОСТАВОЧНОЙ и решает тем же `choose` по
        СВОИМ опорам: шкала семьи остаётся, если собственная поправка не лучше
        её на десятую часть (`keep_margin`), `B24`-запрет экстраполяции считает
        теперь от шкалы семьи, а не от поставочной. Метка `fam(<...>)` либо
        `fam(<...>)/<режим>`. `force` (`recal` в `corpus_def`) здесь не
        применяется: он снимает с пьедестала ПОСТАВОЧНУЮ, а точка отсчёта тут
        уже фит;
      * семья, в которой опоры есть лишь у ОДНОГО члена, ведёт себя как
        прежде: слабые копируют его калибровку (`ref-cal(<донор>)`), донору
        нужны те же ≥ 4 опор. Так семья из одного сильного спектра ничего не
        меняет — положительный контроль стадии.

    Мерка — `calib_null_check.py --stage2` на копиях `_corpus_raw`.

    -> {старший член: dict(cal, tag, members, n, keep, res_a, e_lo)} по семьям,
    получившим общий фит (для мерки; конвейеру не нужно).
    """
    result = {}
    for fam in families(state):
        if len(fam) < 2:
            continue
        det = state[fam[0]]['det']
        contributors = [k for k in fam if len(state[k]['accepted']) >= 1]
        table = [dict(a, src=k) for k in contributors for a in state[k]['accepted']]
        if len(contributors) < 2 or len(table) < FAMILY_MIN_ANCHORS:
            # прежнее правило: слабый наследует у единственного сильного донора
            donors = [k for k in fam if len(state[k]['accepted']) >= 4]
            if not donors:
                continue
            donor = state[max(donors, key=lambda k: len(state[k]['accepted']))]
            for key in fam:
                st = state[key]
                if len(st['accepted']) >= 2:
                    continue
                st['ecal'] = donor['ecal']
                st['r662'] = donor['r662']
                st['mode'] = 'ref-cal(%s)' % donor['entry']['key']
                if st.get('bg_mode', '').startswith('как передний план'):
                    st['bg_ecal'] = donor['ecal']
                log('%-20s наследует калибровку %s' % (key, donor['entry']['key']))
            continue

        sp = state[fam[0]]['sp']
        nmax = sp.n
        stored = corpus_calib.Ecal(sp.ecal, nmax)
        if res_hint and res_hint.get(det):
            res_a = float(res_hint[det])
        else:
            res_a = float(np.median([state[k]['r662'] for k in contributors])) * np.sqrt(662.0)
        table.sort(key=lambda a: a['ch'])
        fam_cal, fam_tag, keep = corpus_calib.fit_table(stored, table, res_a, nmax)
        head = max(contributors, key=lambda k: len(state[k]['accepted']))
        fam_id = 'fam(%s)' % head
        es = sorted(a['e_ref'] for a in keep)
        log(u'семья %s [%s], %d спектров, опор %d (после отбраковки %d), '
            u'%.1f…%.1f кэВ, разрешение %.4f, общий фит: %s'
            % (head, det, len(fam), len(table), len(keep), es[0], es[-1], res_a, fam_tag))
        result[head] = dict(cal=fam_cal, tag=fam_tag, members=list(fam), n=len(table),
                            keep=len(keep), res_a=res_a, e_lo=es[0], e_hi=es[-1])
        for key in fam:
            st = state[key]
            own = st['accepted']
            if len(own) < 2:
                cal, mode = fam_cal, fam_id
                st['r662'] = res_a / np.sqrt(662.0)
            elif FAMILY_SCOPE != 'all':
                continue
            else:
                tag2, cal, _ = corpus_calib.choose(fam_cal, own, res_a, nmax)
                mode = fam_id if tag2 == 'stored' else '%s/%s' % (fam_id, tag2)
            shift = float(np.max(np.abs(cal.energy(np.arange(nmax, dtype=float))
                                        - st['ecal'].energy(np.arange(nmax, dtype=float)))))
            log(u'   %-22s опор %2d, было %-18s стало %-24s max|ΔE| %.3f кэВ'
                % (key, len(own), st['mode'], mode, shift))
            st['ecal'] = cal
            st['mode'] = mode
            if st.get('bg_mode', '').startswith('как передний план'):
                st['bg_ecal'] = cal
    return result


def collect_points(state, det, min_purity, with_key=False):
    """Точки (E, FWHM, вес) группы `det`; `with_key` — четвёртым элементом имя
    спектра (нужно правилу `B31` и диагностике `--res-points=`; наружу, в
    отпечаток `points_sha` и в фит, уходят прежние тройки)."""
    pts = []
    for key, st in state.items():
        if st['det'] != det:
            continue
        for a in st['accepted']:
            # `B25`: опора низа задаёт ШКАЛУ, но не РАЗРЕШЕНИЕ — довод там же,
            # где ставится признак (`match_low_anchor`).
            if a.get('xlow'):
                continue
            if a.get('purity', 1.0) < min_purity:
                continue
            p = (a['e_ref'], a['fwhm'] * abs(st['ecal'].dEdch(a['ch'])),
                 min(a['sig'], 100.0) * a.get('purity', 1.0))
            pts.append(p + (key,) if with_key else p)
    return pts


#: `B31` (решение Amber 18.09.2026, вопросником, дословно: «Ограничить вес
#: одного спектра в модели группы»). Спектр судится ЦЕЛИКОМ до пофильтра:
#: приведённая ширина FWHM/sqrt(E) каждой его точки — против медианы приведённых
#: ширин ЧУЖИХ точек группы в окне энергий [E/w, E·w] (`RES_SPECTRUM_WINDOW`,
#: соседей не меньше `RES_SPECTRUM_MIN_NEIGHBOURS`); отношение спектра —
#: медиана по его точкам с соседями (точек с соседями не меньше двух — одна
#: линия судится пофильтром, а не как свойство спектра). Спектр вне
#: [1/tol, tol] точек в модель не даёт вовсе — сколько бы сильных линий у него
#: ни было; так один спектр не двигает разрешение кристалла.
#:
#: Что было. П99 (18.09.2026): новый спектр группы RC103 → подсказка разрешения
#: группы → `RC103_K40` (маринелли KCl, живое время 3.6 суток, собственная
#: ширина 13.7 % на 662 против 7.1…8.0 % у остальных семи — дрейф усиления за
#: долгую съёмку) принял линии ФОНА 1120 (Bi-214) и 2614 кэВ (Tl-208) с
#: приведёнными ширинами 2.94 и 3.29 при медиане группы 2.09 (×1.41 и ×1.57);
#: пофильтр `0.6…1.7 × медиана` их пропустил, и модель группы ушла 8.11 → 8.68 %
#: на 662 (`detectors.csv`, `RC-103.xml` Width_Fwhm 28 → 30), а с ней
#: `RC103_Lu176` χ²/ndf +14.6 %, `RC103_Cs137_0cm` +5.6 %. ⚠ Вес самих точек
#: (Σ 31.5 из 708 у группы, 4.4 %) ни при чём — измерено П103 по дампу
#: `--res-points=`: ограничивать надо не вес, а ПРАВО спектра голосовать за
#: разрешение кристалла, когда его собственные линии систематически шире.
#:
#: Почему ЛОКАЛЬНО, а не против медианы группы. Редакция против плоской
#: медианы приведённой ширины группы (П103, отвергнута замером по дампу 135
#: спектров) путает ЭНЕРГИЮ со СПЕКТРОМ: показатель степени ширины у всех
#: сцинтилляторов выше 0.5 (`V2`), поэтому спектр с одними низкими линиями
#: (Am-241, Cd-109, Co-57 на 60…122 кэВ) выходит «уже» группы на 20…40 %, а с
#: одной 1461 — «шире»; она резала 8 спектров из 35 у G1S16 и 7 из 43 у G1S24.
#: Против соседей по энергии (окно ×2, не меньше двух точек с соседями)
#: распределение 99 спектров корпуса тесное: медиана 1.00, 90-й процентиль
#: 1.18, 95-й 1.28; хвост — `AS80_K40` 1.38 (живое время 3.7 суток),
#: `RC103_K40` 1.46 (3.6 суток) — многосуточные съёмки K-40 с дрейфом
#: усиления, `G1S16_Mn54_P5` 1.82 (1100 имп/с впритык — наложения)
#: (`handover/p103-physics20/b31_eval_local.txt`).
#:
#: Порог 1.35: честный хвост кончается на 1.29 (спектры с двумя-тремя слабыми
#: линиями, ±30 % — их статистика), а дрейфовые съёмки начинаются с 1.38;
#: окно ×2 нужно, чтобы у линии 1120 кэВ (RC103_K40) нашлись соседи 584…662.
#: Гейт молчит, когда в группе меньше трёх спектров с точками или после него
#: осталось бы меньше двух спектров либо трёх точек. Рычаг замера —
#: `--res-spectrum-tol=<число>` (1.0 = гейт выключен, прежнее поведение).
#: Печать: кто отброшен и с каким отношением (лог пересборки).
RES_SPECTRUM_TOL = 1.35
RES_SPECTRUM_WINDOW = 2.0
RES_SPECTRUM_MIN_NEIGHBOURS = 2


def resolution_points(state, det, log=print):
    """Точки (E, FWHM, вес) группы, очищенные от выбросов.

    Одна плохо севшая линия портит модель на всю группу: у AS80x80 первый прогон
    дал 46 % на 60 кэВ — квадратичная по E модель с большим c0, вытянутая парой
    завышенных ширин. Отбрасываем то, что уходит от медианы приведённой ширины
    FWHM/sqrt(E) больше чем в полтора раза.

    `B31`: ДО пофильтра судится каждый СПЕКТР целиком — приведённая ширина его
    точек против чужих точек группы в окне энергий (`gate_spectra`,
    `RES_SPECTRUM_TOL`); спектр, чьи линии систематически шире (дрейф за долгую
    съёмку) или уже, точек в модель не даёт. Так один спектр не двигает
    разрешение кристалла, сколько бы сильных линий у него ни было.
    """
    pts = collect_points(state, det, 0.85, with_key=True)
    if len(pts) < 3:
        pts = collect_points(state, det, 0.0, with_key=True)
    if len(pts) < 3:
        _res_points_log(det, pts, [True] * len(pts))
        return [p[:3] for p in pts]
    pts, gated = gate_spectra(det, pts, log)
    red = np.array([f / np.sqrt(max(e, 1.0)) for e, f, _, _ in pts])
    med = float(np.median(red))
    kept = [0.6 * med <= r <= 1.7 * med for r in red]
    keep = [p for p, k in zip(pts, kept) if k]
    if len(keep) < 3:
        keep, kept = pts, [True] * len(pts)
    _res_points_log(det, gated + pts, [False] * len(gated) + kept)
    return [p[:3] for p in keep]


def gate_spectra(det, pts, log=print):
    """`B31`: (принятые точки, отброшенные точки) — приведённая ширина точек
    спектра против медианы приведённых ширин ЧУЖИХ точек группы в окне энергий
    [E/w, E·w]; отношение спектра — медиана по его точкам с соседями (не меньше
    двух точек). Печатает отброшенных с отношением."""
    tol = float(RES_SPECTRUM_TOL)
    w = float(RES_SPECTRUM_WINDOW)
    by_key = {}
    for p in pts:
        by_key.setdefault(p[3], []).append(p)
    if tol <= 1.0 or len(by_key) < 3:
        return pts, []

    def red(p):
        return p[1] / np.sqrt(max(p[0], 1.0))

    ratio_of = {}
    for k, mine in by_key.items():
        others = [q for k2, v in by_key.items() if k2 != k for q in v]
        ratios = []
        for p in mine:
            nb = [red(q) for q in others if p[0] / w <= q[0] <= p[0] * w]
            if len(nb) >= RES_SPECTRUM_MIN_NEIGHBOURS:
                ratios.append(red(p) / float(np.median(nb)))
        if len(ratios) >= 2:
            ratio_of[k] = (float(np.median(ratios)), len(ratios))
    out = {k: r for k, r in ratio_of.items() if not (1.0 / tol <= r[0] <= tol)}
    if not out:
        return pts, []
    keep = [p for p in pts if p[3] not in out]
    if len(keep) < 3 or len(set(p[3] for p in keep)) < 2:
        log(u'  B31 %-9s гейт молчит: без %s осталось бы %d точек от %d спектров'
            % (det, u', '.join(sorted(out)), len(keep), len(set(p[3] for p in keep))))
        return pts, []
    for k in sorted(out):
        log(u'  B31 %-9s %s: приведённая ширина против соседей группы по энергии ×%.2f (медиана по %d точкам; '
            u'допуск ×%.2f) — %d точек в модель разрешения не идут'
            % (det, k, out[k][0], out[k][1], tol, len(by_key[k])))
    return keep, [p for p in pts if p[3] in out]


def selftest_b31():
    """`B31`: положительный контроль гейта на искусственной группе (без библиотеки).

    Группа из четырёх честных спектров (приведённая ширина 2.0 ± 5 %, веса
    10…100, энергии 186…2614 кэВ так, что у каждой есть соседи) и ОДНОГО
    выброса — сильного спектра с шестью точками веса 100 при приведённой ширине
    ×1.5 (как `RC103_K40` П99: ×1.41…1.57). Ожидание:
    (1) с гейтом модель группы = модели честных четырёх (точки те же);
    (2) без гейта (`tol = 1.0`) модель на 662 уходит больше чем на 5 %;
    (3) честный пятый спектр в допуске (×1.10) гейтом не режется.
    Код 0 — сошлось, 1 — нет. Зовётся `build_corpus.py --selftest-b31`.
    """
    global RES_SPECTRUM_TOL
    saved = RES_SPECTRUM_TOL
    rng = np.random.RandomState(20260918)
    energies = [186.2, 351.9, 609.3, 661.7, 911.2, 1120.3, 1460.8, 1764.5, 2614.5]
    honest = []
    for i in range(4):
        for e in energies[i::2]:
            r = 2.0 * (1.0 + 0.05 * rng.uniform(-1.0, 1.0))
            honest.append((e, r * np.sqrt(e), float(rng.uniform(10.0, 100.0)), 'honest_%d' % i))
    outlier = [(e, 3.0 * np.sqrt(e), 100.0, 'drifted') for e in energies[::1][:6]]
    within = [(e, 2.2 * np.sqrt(e), 100.0, 'honest_4') for e in energies[1::3]]
    quiet = lambda *_a: None

    def model(points):
        return corpus_calib.resolution_fn(corpus_calib.fit_resolution_kev([q[:3] for q in points]))(662.0)

    bad = 0
    RES_SPECTRUM_TOL = 1.35
    kept, gone = gate_spectra('TEST', honest + outlier, quiet)
    ok1 = sorted(gone) == sorted(outlier) and abs(model(kept) / model(honest) - 1.0) < 1e-12
    print('  (1) выброс ×1.5 отброшен, модель = честной: %s (662: %.3f против %.3f кэВ)'
          % ('да' if ok1 else 'НЕТ', model(kept), model(honest)))
    bad += 0 if ok1 else 1
    RES_SPECTRUM_TOL = 1.0
    kept0, gone0 = gate_spectra('TEST', honest + outlier, quiet)
    shift = model(kept0) / model(honest) - 1.0
    ok2 = not gone0 and shift > 0.05
    print('  (2) гейт выключен: выброс в модели, сдвиг на 662 %+.1f %% (> 5 %%): %s' % (100 * shift, 'да' if ok2 else 'НЕТ'))
    bad += 0 if ok2 else 1
    RES_SPECTRUM_TOL = 1.35
    kept2, gone2 = gate_spectra('TEST', honest + within, quiet)
    ok3 = not gone2 and len(kept2) == len(honest) + len(within)
    print('  (3) честный спектр ×1.10 в допуске не режется: %s' % ('да' if ok3 else 'НЕТ'))
    bad += 0 if ok3 else 1
    RES_SPECTRUM_TOL = saved
    print('B31 самопроверка: %s' % ('СОШЛОСЬ' if bad == 0 else 'НЕ СОШЛОСЬ (%d)' % bad))
    return bad


#: Диагностика `B31`: `--res-points=<csv>` — все точки модели разрешения по
#: группам с именем спектра и приговором фильтра (стадия 3 зовёт
#: `resolution_points` последней — в файле остаётся её вызов).
RES_POINTS_CSV = None
_RES_POINTS = {}


def _res_points_log(det, pts, kept):
    if not RES_POINTS_CSV:
        return
    _RES_POINTS[det] = [(p[3], p[0], p[1], p[2], k) for p, k in zip(pts, kept)]
    with io.open(RES_POINTS_CSV, 'w', encoding='utf-8', newline='') as fh:
        fh.write(u'det,spectrum,e_kev,fwhm_kev,weight,reduced,kept\n')
        for d in sorted(_RES_POINTS):
            for key, e, f, w, k in sorted(_RES_POINTS[d]):
                fh.write(u'%s,%s,%r,%r,%r,%r,%d\n' % (d, key, float(e), float(f), float(w),
                                                        float(f) / np.sqrt(max(float(e), 1.0)), 1 if k else 0))


# ---------------------------------------------------------------------------
# Стадия 3: запись
# ---------------------------------------------------------------------------
def apply_ecal(es, coef):
    cal = es.find('EnergyCalibration')
    if cal is None:
        return
    order = cal.find('PolynomialOrder')
    if order is not None:
        order.text = str(len(coef) - 1)
    coefs = cal.find('Coefficients')
    for child in list(coefs):
        coefs.remove(child)
    for c in coef:
        ET.SubElement(coefs, 'Coefficient').text = repr(float(c))


# Умолчания FWHMPeakDetectionMethodConfig — ровно те, при которых считался
# отчёт. Спектр своей конфигурации нести не может: ResultData.
# PeakDetectionMethodConfig помечен [XmlIgnore], в файл не пишется и из файла не
# читается, а инициализирован новым объектом. Из-за этого проверка
# `peakConfig != null` в харнессе при загрузке ResultData всегда была истинной, и
# конфигурация устройства до поиска пиков не доходила (исправлено в Program.cs).
# Поэтому трём детекторам девятки конфигурация пишется С ЭТИМИ ЖЕ значениями:
# после исправления их поведение обязано остаться прежним.
PEAK_CONFIG_DEFAULTS = dict(
    Min_SNR=4, FWHM_AT_0=15, Ch_Fwhm=3756, Width_Fwhm=103, Max_Items=40,
    Tolerance=10, Min_Range=30, Max_Range=2800, Min_FWHM_Tol=1,
    Max_FWHM_Tol=199, Enabled='true', Ch_Concat=1024, PeakType=0,
    ExpGaussExpLeftTail=1, ExpGaussExpRightTail=1)

# Три детектора исходного исследования: им ничего не пересчитываем, чтобы после
# исправления LoadResultData числа отчёта остались прежними.
LEGACY_DETS = {'ASN16', 'AS80x80', 'RC103'}

PEAK_CONFIG_ORDER = ['Min_SNR', 'FWHM_AT_0', 'Ch_Fwhm', 'Width_Fwhm', 'Max_Items',
                     'Tolerance', 'Min_Range', 'Max_Range', 'Min_FWHM_Tol',
                     'Max_FWHM_Tol', 'Enabled', 'Ch_Concat', 'PeakType',
                     'ExpGaussExpLeftTail', 'ExpGaussExpRightTail']


def concat_for(fwhm_coef, ecal, nmax):
    """Ch_Concat — до скольки каналов финдер пересыпает спектр перед поиском
    (PeakDetector.PeakFinder: mul = N / Ch_Concat, потом combine_bins(mul)).
    Держим 14-20 ячеек на полуширину — столько же, сколько получается у девятки
    при умолчании 1024."""
    ch = float(np.clip(ecal.channel(662.0), 1.0, nmax - 2))
    fw = float(np.sqrt(max(fwhm_coef[0] + fwhm_coef[1] * ch + fwhm_coef[2] * ch * ch, 1e-6)))
    mul = max(1, int(round(fw / 16.0)))
    return max(64, nmax // mul)


def write_copy(raw_path, dest, fg_coef, bg_coef, fwhm_coef, peak_type=0):
    tree = ET.parse(raw_path)
    rd = tree.getroot().find('ResultDataList/ResultData')
    apply_ecal(rd.find('EnergySpectrum'), fg_coef)
    bg = rd.find('BackgroundEnergySpectrum')
    if bg is not None and bg_coef is not None:
        apply_ecal(bg, bg_coef)
    # ⛔ Снимать надо ВСЕ ТРИ вида кривой, а не одну корневую. Видов у поля
    # `ResultData.FwhmCalibration` три — `SimpleSqrtFwhmCalibration`,
    # `SqrtFwhmCalibration`, `PowerFwhmCalibration`, — и в исходном файле стоит
    # тот, которым пользовался человек. Снимая только `SqrtFwhmCalibration`, мы
    # оставляли чужой узел рядом со своим, а разбор брал ЧУЖОЙ: измерено
    # 17.08.2026 на трёх спектрах (`ASN16_Cs137`, `AS80_Cs137_0cm`,
    # `RC103_Lu176`) — проба печатала `SimpleSqrtFwhmCalibration`, и у
    # `AS80_Cs137_0cm` ядро поиска пиков выходило 163 канала вместо 243.
    for name in ('SimpleSqrtFwhmCalibration', 'SqrtFwhmCalibration',
                 'PowerFwhmCalibration'):
        for old in rd.findall(name):
            rd.remove(old)
    fw = ET.SubElement(rd, 'SqrtFwhmCalibration')
    ET.SubElement(fw, 'CalibrationPeaks')
    cs = ET.SubElement(fw, 'Coefficients')
    for c in fwhm_coef:
        ET.SubElement(cs, 'Coefficient').text = repr(float(c))
    ET.SubElement(fw, 'PeakType').text = str(peak_type)
    ET.SubElement(fw, 'ExpGaussExpLeftTail').text = '1.0'
    ET.SubElement(fw, 'ExpGaussExpRightTail').text = '1.0'
    ET.SubElement(fw, 'Chi2pNdp').text = '-1'
    os.makedirs(os.path.dirname(dest), exist_ok=True)
    write_tree(tree, dest)


def write_tree(tree, dest, tries=5, pause=0.4):
    u"""Записать XML, переждав чужой перехват файла (`A74`).

    ⛔ Зачем. Пересборка пишет 129 файлов подряд, и на Windows одиночная запись
    изредка отказывает `OSError [Errno 22] Invalid argument` — файл в этот
    момент держит кто-то ещё (антивирус, индексатор, чужая приёмка, читающая
    те же спектры). Отказ случайный: 02.09.2026 он свалил две пересборки подряд
    на РАЗНЫХ файлах и РАЗНЫХ шагах, а тесты на 60 и 25 записях его не
    воспроизвели ни разу.

    Цена отказа несоразмерна причине: шаг падает целиком, корпус остаётся
    НЕДОСОБРАННЫМ (узлы стёрты, новые не положены), и это состояние выглядит
    как готовый корпус — 129 файлов на месте и свежие.

    ⚠ Повтор — не «глушение ошибки»: последняя попытка бросает исключение
    как прежде, то есть настоящая беда (нет прав, нет места, битый путь)
    по-прежнему валит шаг и не притворяется успехом.
    """
    import time
    for attempt in range(tries):
        try:
            with atomic_output(dest) as staged:
                tree.write(staged, encoding='utf-8', xml_declaration=True)
            return attempt
        except OSError:
            if attempt == tries - 1:
                raise
            time.sleep(pause * (attempt + 1))
    return 0


DEVICE_TEMPLATE = """<?xml version="1.0"?>
<DeviceConfigInfo xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
  <FormatVersion>120920</FormatVersion>
  <Guid>{guid}</Guid>
  <Name>{name}</Name>
  <LastUpdated>2026-07-26T00:00:00.0000000+03:00</LastUpdated>
  <DefaultMeasurementTime>360000000</DefaultMeasurementTime>
  <ChannelPitch>1</ChannelPitch>
  <NumberOfChannels>{channels}</NumberOfChannels>
  <DeviceType>{dtype}</DeviceType>
  <ThermometerType>None</ThermometerType>
  <EnergyCalibrationType>Polynomial</EnergyCalibrationType>
  <!-- Конфигурация корпуса. Реального прибора за ней нет: она
       нужна, чтобы харнесс нашёл устройство спектра и взял отсюда
       Min_Range/Max_Range/Ch_Concat/Tolerance/Max_Items. Калибровки энергии и
       FWHM лежат в самих спектрах, здесь они только заглушка. -->
  <Note />
  <PolynomialEnergyCalibration>
    <PolynomialOrder>2</PolynomialOrder>
    <Coefficients>
      <Coefficient>{c0!r}</Coefficient>
      <Coefficient>{c1!r}</Coefficient>
      <Coefficient>{c2!r}</Coefficient>
    </Coefficients>
  </PolynomialEnergyCalibration>
  <StabilizerConfig>
    <TargetPeaks />
  </StabilizerConfig>
  <PeakDetectionMethodConfig>
    <Min_SNR>4</Min_SNR>
    <FWHM_AT_0>{fwhm0}</FWHM_AT_0>
    <Ch_Fwhm>{ch_fwhm}</Ch_Fwhm>
    <Width_Fwhm>{width_fwhm}</Width_Fwhm>
    <Max_Items>{max_items}</Max_Items>
    <Tolerance>{tolerance}</Tolerance>
    <Min_Range>{lo!r}</Min_Range>
    <Max_Range>{hi!r}</Max_Range>
    <Min_FWHM_Tol>{fwhm_tol_min}</Min_FWHM_Tol>
    <Max_FWHM_Tol>{fwhm_tol_max}</Max_FWHM_Tol>
    <Enabled>true</Enabled>
    <Ch_Concat>{concat}</Ch_Concat>
    <PeakType>0</PeakType>
    <ExpGaussExpLeftTail>1</ExpGaussExpLeftTail>
    <ExpGaussExpRightTail>1</ExpGaussExpRightTail>
  </PeakDetectionMethodConfig>
  <BackgroundSpectrumPathname />{tract}
</DeviceConfigInfo>
"""

#: (`AMBER155` (в), П228 03.10.2026) КРИВИЗНА ТРАКТА ПРИБОРА, 1/МэВ —
#: `DeviceConfigInfo.TractCurvature`, читает её разбор FSA с прямой картой
#: (`FsaAnalyzer.AdcTractCurvature`, приём `AdoptDevice`). Решение Amber
#: 02.10.2026 вопросником, дословно: «В генератор корпуса (Рекомендую)» —
#: G1S16 0.0023, G1S24 0.0026, прочие 0; κ CsI — «Оставить 0 (Рекомендую)».
#: Числа — растяжение тракта по сумм-пикам без модели света (c₁ + c₂ − c_s,
#: журнал П218 §3, П220 §4–§5). Группа без строки — ноль, и элемент в
#: конфигурацию не пишется вовсе (умолчание класса — тоже ноль): файлы
#: прочих приборов от этой правки не меняются ни байтом.
#: (`AMBER295`, полоса a295k 14.11.2026) ASN16 (CsI:Tl) −0.0084: решение Amber
#: 14.11.2026 вопросником, дословно: «Поправь кривизну тракта» — оно отменяет
#: «Оставить 0» от 02.10.2026 для этого прибора. Число — центры фотопиков
#: 60…2615 кэВ семи спектров ASN16 корпуса в световой шкале CsI:Tl (`matdb`),
#: c = A + k·L·(1 + κ·L/1000), одна κ на прибор, у каждого спектра свои A и k:
#: −0.0085 ± 0.0006 в шкале света, −0.0084 в шкале карты (верх 2614.5 кэВ);
#: без κ карта ставит 2614.5 кэВ на +24…+40 кэВ, с κ остальных спектров —
#: на +0.1…+5.9 кэВ; сумм-пик 2614.5 + 583.2 `ASN16_Th232` подтверждает знак
#: без модели света. Журнал `handover/handover-2026-11-14-a295k.md`.
TRACT_CURVATURE = {'G1S16': 0.0023, 'G1S24': 0.0026, 'ASN16': -0.0084}


def write_devices(state):
    """Конфигурация устройства на каждую группу — единственное место, откуда
    поиск пиков берёт Min_Range/Max_Range/Ch_Concat/Tolerance/Max_Items.

    Трём детекторам девятки пишутся ровно те значения, при которых считался
    отчёт (умолчания класса, см. PEAK_CONFIG_DEFAULTS): их поведение после
    исправления LoadResultData обязано остаться прежним. Новым группам —
    посчитанные: Ch_Concat под их разрешение, диапазон под их шкалу.
    """
    os.makedirs(OUT_DEVICES, exist_ok=True)
    written = []
    drift = []
    identity_drift = []
    for det in sorted({st['det'] for st in state.values()}):
        ref = max((st for st in state.values() if st['det'] == det),
                  key=lambda st: len(st['accepted']), default=None)
        if ref is None or 'peak_config' not in ref:
            continue
        cfg = ref['peak_config']
        ecal = ref['ecal']
        n = ref['sp'].n
        if det in NEW_DEVICE:
            guid, name = NEW_DEVICE[det]['guid'], NEW_DEVICE[det]['name']
            dtype = NEW_DEVICE[det]['dtype']
        else:
            # `B8`: личность прибора берётся ИЗ РЕПОЗИТОРИЯ, а не из рабочего
            # каталога сопровождающего. Исходник, если он на месте, только
            # сверяется — разошёлся, значит прибор перенастроили в приложении, и
            # об этом надо сказать, а не тихо утащить настройку в корпус.
            guid, name, dtype = DEVICE_IDENTITY[det]
            src = os.path.join(*COPY_DEVICE[det])
            if os.path.isfile(src):
                root = ET.parse(src).getroot()
                live = (root.findtext('Guid'), root.findtext('Name'),
                        root.findtext('DeviceType') or 'AudioInput')
                if live != (guid, name, dtype):
                    identity_drift.append((det, (guid, name, dtype), live))
        fname = re.sub(r'[\/:*?"<>|]', '-', name) + '.xml'
        coef = list(ecal.coef[:3]) + [0.0, 0.0]
        text = DEVICE_TEMPLATE.format(
            guid=guid, name=name, channels=n, dtype=dtype,
            c0=float(coef[0]), c1=float(coef[1]), c2=float(coef[2]),
            fwhm0=cfg['FWHM_AT_0'], ch_fwhm=cfg['Ch_Fwhm'],
            width_fwhm=cfg['Width_Fwhm'], lo=float(cfg['Min_Range']),
            hi=float(cfg['Max_Range']), concat=cfg['Ch_Concat'],
            tolerance=cfg['Tolerance'], max_items=cfg['Max_Items'],
            fwhm_tol_min=cfg['Min_FWHM_Tol'], fwhm_tol_max=cfg['Max_FWHM_Tol'],
            tract=('\n  <TractCurvature>%r</TractCurvature>' % float(TRACT_CURVATURE[det])
                   if TRACT_CURVATURE.get(det) else ''))
        dest = os.path.join(OUT_DEVICES, fname)
        changes = device_changes(dest, text)
        with open(dest, 'w', encoding='utf-8') as fh:
            fh.write(text)
        written.append((det, fname, 'Ch_Concat=%d  %g..%g кэВ' % (
            cfg['Ch_Concat'], cfg['Min_Range'], cfg['Max_Range'])))
        if changes:
            drift.append((det, fname, changes))
    if identity_drift:
        # Отдельно от `drift` нарочно: тот про НАСТРОЙКИ, а этот про ЛИЧНОСТЬ.
        # Разошедшийся guid страшнее разошедшегося порога поиска пиков — по нему
        # ищется матрица, и подмена оставила бы понятную часть без неё молча.
        print()
        print('⚠ ЛИЧНОСТЬ ПРИБОРА В %%AppData%% РАЗОШЛАСЬ С ЗАКРЕПЛЁННОЙ (B8): %d'
              % len(identity_drift))
        for det, mine, live in identity_drift:
            print('   %-10s в корпусе %s / %s / %s' % (det, mine[0][:8], mine[1], mine[2]))
            print('   %-10s у прибора %s / %s / %s' % ('', (live[0] or '?')[:8], live[1], live[2]))
        print('   взято ЗАКРЕПЛЁННОЕ: корпус не зависит от настроек одной машины')

    if drift:
        # ⚠ ЭТО ДИФФ ПРОТИВ ЗАКОММИЧЕННОГО, А НЕ ЗАВОЗ ИЗ `%AppData%`. Так было
        # раньше: до `B8` пять групп (ASN16, AS80x80, RC103, RC101, OBS) брали
        # имя, guid и НАСТРОЙКИ ПОИСКА ПИКОВ из рабочего каталога
        # сопровождающего, и любая правка прибора в приложении заезжала в корпус
        # при первой же пересборке — без чьего-либо решения и без следа.
        # Сегодня имя и guid стоят в `DEVICE_IDENTITY`, а настройки поиска пиков
        # считаются здесь же из модели разрешения корпуса (`PEAK_CONFIG_DEFAULTS`
        # плюс `concat_for`/`FWHM_AT_0`, сборка `pcfg` в `main`), и из чужого
        # каталога не приходит ничего. Печать остаётся: конфиг группы лежит в
        # git, и его расхождение с пересчитанным — событие, о котором надо
        # сказать вслух, а не «уезжает молча» (`B28`, поправлено 06.09.2026).
        print()
        print('⚠ КОНФИГУРАЦИИ ПРИБОРОВ ИЗМЕНИЛИСЬ (B8): %d из %d'
              % (len(drift), len(written)))
        for det, fname, changes in drift:
            print('   %-10s %s' % (det, fname))
            for tag, was, now in changes:
                print('      %-24s %s -> %s' % (tag, was, now))
        print('   Если правки не задумывалось — верните файлы: '
              'git checkout tools/CORPUS/corpus/devices')
    return written


# Поля, по которым сверяется конфигурация группы. Сравниваются ЗНАЧЕНИЯ тегов, а
# не текст файла: перестановка пробелов или комментарий диффом быть не должны.
DEVICE_WATCH = [
    'Name', 'Guid', 'NumberOfChannels', 'DeviceType',
    'PeakDetectionMethodConfig/Min_SNR', 'PeakDetectionMethodConfig/FWHM_AT_0',
    'PeakDetectionMethodConfig/Ch_Fwhm', 'PeakDetectionMethodConfig/Width_Fwhm',
    'PeakDetectionMethodConfig/Max_Items', 'PeakDetectionMethodConfig/Tolerance',
    'PeakDetectionMethodConfig/Min_Range', 'PeakDetectionMethodConfig/Max_Range',
    'PeakDetectionMethodConfig/Min_FWHM_Tol', 'PeakDetectionMethodConfig/Max_FWHM_Tol',
    'PeakDetectionMethodConfig/Ch_Concat',
]


def device_changes(dest, text):
    """Что изменилось в конфигурации группы против лежащей на диске (`B8`).

    Пусто — файла не было (новая группа: сообщать не о чем) или всё совпало.
    Энергокалибровка сверяется отдельно: она пишется числами с плавающей точкой,
    и сравнивать их надо по значению, а не по записи.
    """
    if not os.path.isfile(dest):
        return []

    try:
        old = ET.parse(dest).getroot()
        new = ET.fromstring(text)
    except ET.ParseError:
        return [('файл', 'не разобран', 'переписан')]

    changes = []
    for tag in DEVICE_WATCH:
        was, now = old.findtext(tag), new.findtext(tag)
        if (was or '') != (now or ''):
            changes.append((tag.split('/')[-1], was, now))

    was = [float(c.text) for c
           in old.findall('PolynomialEnergyCalibration/Coefficients/Coefficient')]
    now = [float(c.text) for c
           in new.findall('PolynomialEnergyCalibration/Coefficients/Coefficient')]
    if len(was) != len(now) or any(abs(a - b) > 1e-12 for a, b in zip(was, now)):
        changes.append(('энергокалибровка',
                        ' '.join('%.6g' % v for v in was),
                        ' '.join('%.6g' % v for v in now)))
    return changes


MANIFEST_COLUMNS = [
    'key', 'det', 'channels', 'live_s', 'counts', 'chains', 'nuclides',
    'background', 'ecal_mode', 'ecal_lines', 'ecal_rms_kev', 'ecal_rms_fwhm',
    'bg_ecal_mode',
    'fwhm_662_pct', 'result_data', 'source', 'why',
]


def legacy_manifest(entries):
    """Строки манифеста для девятки — из data/calibration.json, где лежат те же
    коэффициенты, которыми сделаны её рабочие копии."""
    cal = {r['key']: r for r in json.load(
        open(os.path.join(LAB, 'data', 'calibration.json'), encoding='utf-8'))}
    rows = []
    for e in entries:
        c = cal.get(e['key'], {})
        path = os.path.join(OUT_SPECTRA, e['key'] + '.xml')
        sp = Spectrum(path)
        res = c.get('res_kev')
        fw = (100 * float(np.sqrt(max(res[0] + res[1] * 662.0 + res[2] * 662.0 ** 2, 1e-9))) / 662.0
              if res else None)
        rd = ET.parse(path).getroot().find('ResultDataList/ResultData')
        bg_el = rd.find('BackgroundEnergySpectrum')
        has_bg = bg_el is not None
        # ⛔ Графа `bg_ecal_mode` была ЖЁСТКО «как передний план» и с 07.09.2026
        # это стало неправдой: у `AS80_Charoite` фон держит СВОЮ шкалу (`A278`,
        # `bg_ecal` в `data/calibration.json`). Спрашиваем сам файл, а не
        # посылку о нём.
        bg_mode = '-'
        if has_bg:
            def _coef(el):
                c = el.find('EnergyCalibration/Coefficients')
                return None if c is None else [x.text for x in c]
            bg_mode = ('как передний план'
                       if _coef(bg_el) == _coef(rd.find('EnergySpectrum'))
                       else 'своя шкала')
        rows.append(dict(
            key=e['key'], det=e['det'], channels=sp.n, live=round(sp.live, 1),
            counts=int(sp.counts.sum()),
            chains=';'.join(e.get('chains') or []),
            # `T239`: раньше здесь стояло `nuclides=''` безусловно, и приказ
            # Amber 02.09.2026 про K-40 у чароитов ОТМЕНЯЛСЯ пересборкой молча.
            # Поле истины заполняется ровно так же, как `chains`.
            nuclides=';'.join(e.get('nuclides') or []),
            background='встроен' if has_bg else 'нет',
            ecal_mode=c.get('mode', '?'), ecal_lines=c.get('n_lines', ''),
            ecal_rms_kev=round(c['rms'], 2) if 'rms' in c else '',
            ecal_rms_fwhm='',
            bg_ecal_mode=bg_mode,
            fwhm_662_pct=round(fw, 2) if fw else '',
            source=os.path.relpath(resolve(e['path']), corpus_def.LIB),
            result_data=0, why=e['why']))
    return rows


def write_manifest(rows):
    order = {e['key']: i for i, e in enumerate(corpus_def.ALL)}
    rows.sort(key=lambda r: order.get(r['key'], 999))
    path = os.path.join(CORPUS, 'manifest.csv')
    with open(path, 'w', encoding='utf-8-sig', newline='') as fh:
        w = csv.writer(fh)
        w.writerow(MANIFEST_COLUMNS)
        for r in rows:
            w.writerow([r.get('live' if c == 'live_s' else c, '') for c in MANIFEST_COLUMNS])
    print('манифест: %s (%d строк)' % (path, len(rows)))


def file_sha(path):
    """SHA-256 файла; пустая строка, если файла нет (исходник мог уехать)."""
    try:
        h = hashlib.sha256()
        with open(path, 'rb') as fh:
            for chunk in iter(lambda: fh.read(1 << 20), b''):
                h.update(chunk)
        return h.hexdigest()
    except OSError:
        return ''


def points_sha(pts):
    """Отпечаток точек модели разрешения — ровно тех, по которым её и строят.

    Считается по `repr` без округления НАРОЧНО: счёт детерминирован (два прогона
    подряд дают побайтно одно), поэтому любое движение здесь настоящее, а не шум
    последнего разряда. Огрубление скрыло бы как раз тот случай, ради которого
    отпечаток и заведён.
    """
    h = hashlib.sha256()
    for e, f, w in sorted(pts):
        h.update(('%s|%s|%s\n' % (repr(e), repr(f), repr(w))).encode('utf-8'))
    return h.hexdigest()


def source_label(entry, source):
    if entry.get('from_corpus'):
        return os.path.join('<закреплено>', os.path.basename(source))
    return os.path.relpath(source, corpus_def.LIB)


def input_fingerprint(state, res_coef, legacy=None):
    """Отпечаток ВХОДА пересборки: исходные файлы и принятые линии (`B10`).

    Зачем. 16.08.2026 пересборка не воспроизвела вчерашнюю: у группы `AS80x80`
    поехала модель разрешения (`res_c1` 5.6565… → 5.6494…), а назвать причину
    было нечем — счёт детерминирован, значит поехал ВХОД, но входа никто не
    записывал. Сторож `B8` смотрит только конфигурации приборов; исходные файлы
    и отбор линий не сверял никто.

    Отпечаток нарочно двухслойный, и в этом весь смысл: слой «исходный файл»
    отвечает на «поехал ли файл на диске», слой «точки модели» — на «поехал ли
    ОТБОР при том же файле». Один общий хеш сказал бы «что-то изменилось» и
    оставил бы ровно тот вопрос, с которого началась строка.
    """
    rows = []
    for key in sorted(state):
        st = state[key]
        e = st['entry']
        src, which = source_path(e)
        try:
            size = os.path.getsize(src)
        except OSError:
            size = ''
        # У закреплённых ключей источник — копия корпуса, и записать надо ЕЁ:
        # сторож обязан сверять то, что читалось на самом деле.
        rel = source_label(e, src)
        rows.append(dict(
            scope='spectrum', det=st['det'], spectrum=key,
            source=rel,
            sha256=file_sha(src), bytes=size, result_data=which,
            channels=st['sp'].n, live_s=round(st['sp'].live, 1),
            counts=int(st['sp'].counts.sum()),
            lines=len(st['accepted']), res_c=''))

    # Девятка копируется БАЙТ-В-БАЙТ и в `state` не попадает, поэтому под общий
    # обход выше не подходит. Оставить её вне отпечатка было нельзя: дыра в
    # семь спектров внутри сторожа, который заведён ради «назвать поехавший
    # вход», — это ровно тот молчащий пропуск, от которого сторож и защищает.
    # Вход у неё свой: готовая копия в `scripts/spectra` (её нет в репозитории)
    # и коэффициенты в `data/calibration.json`, откуда берётся строка манифеста.
    for e in (legacy or []):
        src = os.path.join(LEGACY_DIR, e['key'] + '.xml')
        try:
            size = os.path.getsize(src)
        except OSError:
            size = ''
        rows.append(dict(
            scope='legacy', det=e['det'], spectrum=e['key'],
            source=os.path.relpath(src, LAB), sha256=file_sha(src), bytes=size,
            result_data=0, channels='', live_s='', counts='', lines='', res_c=''))

    cal_path = os.path.join(LAB, 'data', 'calibration.json')
    rows.append(dict(
        scope='data', det='', spectrum='', source='data/calibration.json',
        sha256=file_sha(cal_path), bytes=os.path.getsize(cal_path)
        if os.path.isfile(cal_path) else '',
        result_data='', channels='', live_s='', counts='', lines='', res_c=''))

    for det in sorted(res_coef):
        pts = resolution_points(state, det, log=lambda *_a: None)   # B31: гейт уже напечатан стадией 3
        rows.append(dict(
            scope='group', det=det, spectrum='',
            source='точки модели разрешения',
            sha256=points_sha(pts), bytes='', result_data='',
            channels='', live_s='', counts='', lines=len(pts),
            res_c=';'.join(repr(float(c)) for c in res_coef[det])))
    return rows


INPUTS_FIELDS = ['scope', 'det', 'spectrum', 'source', 'sha256', 'bytes',
                 'result_data', 'channels', 'live_s', 'counts', 'lines', 'res_c']


def write_inputs(state, res_coef, legacy=None):
    """Сверить вход с записанным и переписать (`B10`).

    ⚠ Сначала СВЕРКА, потом запись. Отпечаток, который молча перезаписывается,
    не сторож, а протокол: он покажет расхождение ровно один раз — в `git diff`,
    которого никто не открывает, пока не заподозрит. Здесь расхождение
    называется вслух и поимённо, в тот же прогон, что его создал.
    """
    path = os.path.join(CORPUS, 'inputs.csv')
    fresh = input_fingerprint(state, res_coef, legacy)
    old = {}
    if os.path.isfile(path):
        with open(path, encoding='utf-8-sig', newline='') as fh:
            for r in csv.DictReader(fh):
                old[(r['scope'], r['det'], r['spectrum'])] = r

    moved_src, moved_pts, moved_model, added, gone = [], [], [], [], []
    for r in fresh:
        k = (r['scope'], r['det'], r['spectrum'])
        was = old.pop(k, None)
        if was is None:
            added.append(k)
            continue
        if r['scope'] != 'group':
            if was['sha256'] != r['sha256'] or was['source'] != r['source']:
                moved_src.append('%s: исходник %s (%s… → %s…)'
                                 % (r['spectrum'] or r['scope'], r['source'],
                                    (was['sha256'] or '?')[:8], (r['sha256'] or '?')[:8]))
            elif r['scope'] == 'spectrum' and was['lines'] != str(r['lines']):
                moved_pts.append('%s: принятых линий %s → %d (файл ТОТ ЖЕ)'
                                 % (r['spectrum'], was['lines'], r['lines']))
        else:
            if was['sha256'] != r['sha256']:
                moved_pts.append('%s: точки модели разрешения (%s… → %s…), линий %s → %d'
                                 % (r['det'], was['sha256'][:8], r['sha256'][:8],
                                    was['lines'], r['lines']))
            # Сама модель — то, ЧЕМ `B10` себя и проявила: в `detectors.csv`
            # поехал `res_c1`, а сказать, отчего, было нечем. Здесь она названа
            # рядом с причиной, в одном выводе и в одном прогоне.
            if (was.get('res_c') or '') != r['res_c']:
                moved_model.append('%s: res_c %s → %s'
                                   % (r['det'], was.get('res_c') or '(не записано)', r['res_c']))
    gone = sorted(old)

    print('\n== вход пересборки (B10) ==')
    if not os.path.isfile(path):
        print('  отпечатка ещё не было — записан впервые, сверять будет со следующего раза')
    elif not (moved_src or moved_pts or moved_model or added or gone):
        print('  СОШЛОСЬ: %d строк, вход не двигался' % len(fresh))
    else:
        # Порядок намеренный: сперва файл, потом отбор, потом модель. Поехавший
        # исходник объясняет поехавшие точки, точки объясняют модель; обратное
        # неверно, и читать это надо сверху вниз, как цепочку причин.
        for line in moved_src:
            print('  ФАЙЛ ПОЕХАЛ   %s' % line)
        for line in moved_pts:
            print('  ОТБОР ПОЕХАЛ  %s' % line)
        for line in moved_model:
            print('  МОДЕЛЬ ПОЕХАЛА %s' % line)
        for k in added:
            print('  НОВОЕ         %s %s %s' % k)
        for k in gone:
            print('  ПРОПАЛО       %s %s %s' % k)
        if (moved_pts or moved_model) and not moved_src:
            print('  ⚠ исходные файлы те же — поехал ОТБОР линий, а не данные')

    with open(path, 'w', encoding='utf-8-sig', newline='') as fh:
        w = csv.DictWriter(fh, fieldnames=INPUTS_FIELDS)
        w.writeheader()
        for r in fresh:
            w.writerow(r)
    return fresh


def write_detectors(state, res_coef, rows):
    """corpus/detectors.csv — модель разрешения и рабочий диапазон на группу.

    Нужен всему, что строит сеты: ширина линии на энергии определяет и фильтр
    разноса k*FWHM, и куда можно сдвигать линии обманки. Раньше эти модели
    существовали только для трёх детекторов девятки, внутри
    data/calibration.json, и mkconfig.py знал ровно их.
    """
    channels, ranges = {}, {}
    for st in state.values():
        channels.setdefault(st['det'], st['sp'].n)
        cfg = st.get('peak_config') or PEAK_CONFIG_DEFAULTS
        ranges.setdefault(st['det'], (cfg['Min_Range'], cfg['Max_Range']))
    for row in rows:
        channels.setdefault(row['det'], int(row['channels']))
        ranges.setdefault(row['det'], (PEAK_CONFIG_DEFAULTS['Min_Range'],
                                       PEAK_CONFIG_DEFAULTS['Max_Range']))

    path = os.path.join(CORPUS, 'detectors.csv')
    with open(path, 'w', encoding='utf-8-sig', newline='') as fh:
        w = csv.writer(fh)
        w.writerow(['det', 'channels', 'spectra', 'e_lo', 'e_hi',
                    'res_c0', 'res_c1', 'res_c2', 'fwhm_662_pct'])
        for det in sorted(res_coef):
            coef = res_coef[det]
            rf = corpus_calib.resolution_fn(coef)
            lo, hi = ranges.get(det, (30.0, 2800.0))
            w.writerow([det, channels.get(det, ''),
                        sum(1 for r in rows if r['det'] == det), lo, hi,
                        repr(float(coef[0])), repr(float(coef[1])), repr(float(coef[2])),
                        round(100 * rf(662.0) / 662.0, 2)])
    print('детекторы: %s (%d групп)' % (path, len(res_coef)))


# ---------------------------------------------------------------------------
# `S45`: та же настройка или другая
# ---------------------------------------------------------------------------
# Фон, снятый ТЕМ ЖЕ прибором в ТОЙ ЖЕ настройке, обязан жить в шкале переднего
# плана: его собственная калибровка считается по спектру, у которого линий две-
# три, и она заведомо хуже. Прежний признак «той же настройки» — ПОБАЙТНОЕ
# совпадение хранившихся коэффициентов — слишком узок, и цена этого измерена
# 16.08.2026: наша перекалибровка РАЗВОДИТ шкалы, которые в исходных файлах
# стояли вплотную. Медиана расхождения по корпусу 5.69 → 9.65 кэВ, разведено 53
# спектра из 95, сведено 28; у восьми спектров `G1S24_*_P5` исходные шкалы
# расходились на 1.70 кэВ, а после перекалибровки — на 12–31 кэВ. Перекладка
# фона (`FsaAnalyzer.Rebin`) переносит это выдуманное расхождение честно и
# потому портит разбор.
#
# Порог назван по измеренному распределению (`доля ПШПВ` по всему корпусу): до
# 0.30 лежат 96 спектров из 117, дальше разрыв — 0.35, 0.42, 0.54 и хвост до
# 267 ПШПВ у германия, где настройки РАЗНЫЕ на самом деле. Смысл порога: сдвиг
# меньше трети полуширины на бедном линиями фоне не измеряется — его оценка
# будет шумом, а не поправкой.
SAME_SETTING_FWHM = 0.30


def same_setting(fg_coef, bg_coef, n, r662):
    """Сняты ли фон и спектр в одной настройке — по ХРАНИВШИМСЯ калибровкам.

    Меряем не коэффициенты (они несравнимы между полиномами разной степени), а
    сами шкалы: среднее |E_фон(ch) − E_спектр(ch)| по рабочей части шкалы, в
    долях ПШПВ на той же энергии.
    """
    if not len(fg_coef) or not len(bg_coef):
        return False
    a = max(float(r662), 1e-6) * np.sqrt(662.0)        # ПШПВ(E) = a·sqrt(E)
    lo, hi = int(0.05 * n), int(0.95 * n)
    if hi <= lo:
        return False
    ch = np.arange(lo, hi)
    e = np.polyval(list(reversed(list(fg_coef))), ch)
    d = np.abs(np.polyval(list(reversed(list(bg_coef))), ch) - e)
    ok = e > 1.0
    if not ok.any():
        return False
    return float(np.mean(d[ok] / (a * np.sqrt(e[ok])))) < SAME_SETTING_FWHM


# ---------------------------------------------------------------------------
def library_permission(argv):
    """⛔ В библиотеку сопровождающего — ТОЛЬКО ПО РАЗРЕШЕНИЮ (`B8`).

    Правило Amber 16.08.2026, дословно: «корпус должен хранить СВОИ копии у себя
    и не лезть в мою папку, если я этого не разрешил».

    Корпус САМОДОСТАТОЧЕН: рабочие копии всех 126 спектров лежат в
    `corpus/spectra` и в коммите, и разбор читает именно их. Библиотека
    (`corpus_def.LIB`) нужна ровно одному действию — ПЕРЕСОБРАТЬ эти копии
    заново, и это действие теперь требует явного `--from-library`.

    ⚠ Почему это не придирка к порядку, а защита данных. 16.08.2026
    `!AS80x80\\Lu-176.xml` был пересохранён в приложении ПОСРЕДИ РАБОТЫ (14:30),
    пересборка молча взяла новую версию — и `AS80_Lu176` потерял калибровку
    целиком: «ни одной линии», ERROR, весь спектр в промах. До того тот же файл
    так же тихо сдвинул модель разрешения всей группы (`B10`). Корпус — единица
    измерения; он не может меняться оттого, что рядом открыли файл.
    """
    if '--from-library' in argv:
        return True

    print('⛔ ПЕРЕСБОРКА ИЗ БИБЛИОТЕКИ НЕ РАЗРЕШЕНА')
    print()
    print('Корпус держит свои копии сам: %d файлов в %s, все в коммите.'
          % (len(glob.glob(os.path.join(OUT_SPECTRA, '*.xml'))), OUT_SPECTRA))
    print('Читать их не мешает ничто — приёмка, раздел, сводка и прогон работают')
    print('как обычно. Пересборка же берёт исходники из библиотеки')
    print('    %s' % corpus_def.LIB)
    print('то есть из рабочей папки сопровождающего, и это делается ТОЛЬКО')
    print('с разрешения (правило Amber 16.08.2026):')
    print()
    print('    python tools/CORPUS/scripts/build_corpus.py --from-library')
    print()
    print('⚠ Разрешая, помните: файл в библиотеке мог быть пересохранён между')
    print('  прогонами. 16.08.2026 так потерялась калибровка AS80_Lu176 целиком,')
    print('  а до того уехала модель разрешения всей группы AS80x80 (B8, B10).')
    print('  Что именно поехало, назовёт сторож входа в конце пересборки.')
    return False


def main():
    only = None
    if '--selftest-b31' in sys.argv[1:]:
        # (`B31`) самопроверка гейта — без библиотеки и без записи; код — приговор
        sys.exit(selftest_b31())
    if not library_permission(sys.argv[1:]):
        return None

    for a in sys.argv[1:]:
        if a.startswith('--only='):
            only = set(a.split('=', 1)[1].split(','))
        elif a.startswith('--ecal-accept='):
            # (`V12`) Правило приёмки второго прохода. Умолчание с 25.08.2026 —
            # `union`, по решению Amber; `legacy` оставлен только чтобы
            # воспроизвести прежние базы, новые числа на нём не берутся.
            global ECAL_ACCEPT
            ECAL_ACCEPT = a.split('=', 1)[1]
            print('приёмка второго прохода: %s' % ECAL_ACCEPT)
        elif a.startswith('--res-points='):
            # (`B31`) диагностика: точки модели разрешения по группам с именем спектра
            global RES_POINTS_CSV
            RES_POINTS_CSV = a.split('=', 1)[1]
            print('точки модели разрешения пишутся в %s' % RES_POINTS_CSV)
        elif a.startswith('--res-spectrum-tol='):
            # (`B31`) рычаг замера: допуск спектра против медианы группы; 1.0 — гейт выключен
            global RES_SPECTRUM_TOL
            RES_SPECTRUM_TOL = float(a.split('=', 1)[1])
            print('B31: допуск спектра в модели разрешения группы ×%.3f%s'
                  % (RES_SPECTRUM_TOL, ' (гейт выключен)' if RES_SPECTRUM_TOL <= 1.0 else ''))
        elif a.startswith('--res-form='):
            # (`V2`) Форма модели разрешения группы. Умолчание не тронуто:
            # смена формы двигает ПШПВ-калибровку КАЖДОГО спектра, то есть базу.
            corpus_calib.FORM = a.split('=', 1)[1]
            print('форма модели разрешения: %s' % (corpus_calib.FORM or 'нынешняя'))

    entries = [e for e in corpus_def.NEW + corpus_def.VIBE + corpus_def.ETALON
               if only is None or e['key'] in only]
    os.makedirs(OUT_SPECTRA, exist_ok=True)

    # (`T195`) Сводное число в ШАПКЕ пересборки, до стадии 1: сколько спектров
    # собирается на строках СОСЕДНЕГО уровня родителя. Признак печатается в
    # момент срабатывания (`sample_lines`) и роняет приёмку `check_corpus.py`
    # (`T93`), но читающий шапку видел лишь россыпь предупреждений, а не число.
    # Считается той же функцией, что и приёмка (`level_fallback_spectra`).
    import chains as _chains
    _c = _chains.conn()
    _fallback = _chains.level_fallback_nucids(_c)
    _c.close()
    _on_fallback = level_fallback_spectra(entries, _fallback) if _fallback else []
    print('запасная ветвь правила родителя (T93): родителей в базе %d%s; '
          'спектров на ней %d из %d%s'
          % (len(_fallback), (' — ' + ', '.join(_fallback)) if _fallback else '',
             len(_on_fallback), len(entries),
             (' — ' + ', '.join(k for k, _ in _on_fallback)) if _on_fallback else ''))
    if _on_fallback:
        print('  ⛔ такой корпус приёмку check_corpus.py НЕ ПРОЙДЁТ')

    # --- девятка: побайтная копия ---
    # `S196` (П177, 28.09.2026): нет хоть одной рабочей копии — ОТКАЗ до первой
    # записи, а не строка в логе. Прежде пропажа печаталась и пропускалась:
    # 24.09.2026 (П161) пересборка в worktree без `scripts/spectra` (каталога
    # нет в git) выкинула 7 строк из `manifest.csv` (136 -> 129), сдвинула модели
    # разрешения групп и вышла кодом 0; повторено П177 тем же числом.
    absent = [e['key'] for e in corpus_def.LEGACY
              if not os.path.isfile(os.path.join(LEGACY_DIR, e['key'] + '.xml'))]
    if absent:
        print('⛔ ОТКАЗ (S196): нет рабочих копий девятки — %d из %d в %s:'
              % (len(absent), len(corpus_def.LEGACY), LEGACY_DIR))
        print('   %s' % ', '.join(absent))
        print('   Без них манифест потеряет эти строки, а модели разрешения групп')
        print('   ASN16/AS80x80 поедут. Корпус НЕ тронут. Каталог в git не лежит:')
        print('   в worktree — скопировать из основного дерева и сверить sha256 со')
        print('   строками scope=legacy в corpus/inputs.csv; apply_calibration.py')
        print('   пишет копии из библиотеки заново и может сменить байты (B8).')
        sys.exit(3)
    legacy_rows = []
    for e in corpus_def.LEGACY:
        src = os.path.join(LEGACY_DIR, e['key'] + '.xml')
        dest = os.path.join(OUT_SPECTRA, e['key'] + '.xml')
        with atomic_output(dest) as staged:
            shutil.copyfile(src, staged)
        legacy_rows.append(e)
    print('девятка: скопировано %d' % len(legacy_rows))

    # --- стадии 1, 2а, 2б: энергокалибровки (`S209`: одной функцией с пробой) ---
    state, _ = calibrate_stage1(entries)
    hints = {}
    calibrate_stage2(state, stored_hints=load_res_hints(), hints_out=hints)
    if only is None:
        # (`S209`) подсказки групп — только полной пересборкой, как клеймо (`T244`)
        save_res_hints(hints)
        print(u'подсказки разрешения групп (S209): %s, %d групп' % (RES_HINT_FILE, len(hints)))

    # --- стадия 3: модель разрешения на группу ---
    # ⛔ РАЗМОРОЖЕНО решением Amber 16.08.2026: «размораживаю, перекалибровывай
    # если надо». До этого дня у трёх детекторов исходной девятки модель
    # разрешения НЕ пересчитывалась — она бралась готовой из
    # `data/calibration.json`, и числа отчёта держались на ней. Довод был такой:
    # пересчёт по одним лишь новым спектрам даст AS80x80 9.0 % на 662 кэВ против
    # 7.7 % у девятки, то есть два разных разрешения у одного кристалла внутри
    # одного корпуса.
    #
    # Довод остаётся в силе КАК ПРЕДУПРЕЖДЕНИЕ, а не как запрет: девятка лежит в
    # корпусе готовыми копиями (`corpus_def.LEGACY`), в `state` её нет, и точки
    # для модели приходят только от новых спектров группы. Значит смена модели
    # здесь — не уточнение по большему числу данных, а замена одной оценки на
    # другую, снятую с других спектров. Разница печатается ниже поимённо, чтобы
    # её было видно, а не находить потом по съехавшим χ².
    #
    # Файл остаётся ЗАПАСНЫМ путём: если точек в корпусе нет вовсе, модель
    # берётся из него, иначе группа осталась бы без разрешения совсем.
    return write_stage3(state, legacy_rows, only)


def calibrate_stage1(entries, log=print, extractor=None):
    u"""Стадия 1: извлечь каждый спектр и откалибровать его по СОБСТВЕННОМУ
    разрешению (`calibrate_one` без подсказки), фон — по своему правилу.

    (`S209`, П205 01.10.2026) Вынесено из `main` без изменения поведения, чтобы
    проба устойчивости (`stability_probe.py`) гоняла ТОТ ЖЕ код, что пересборка,
    а не его копию (копия стадий 1–2а уже жила в `ecal_extrapolation.build_state`
    и меряла бы своё). `extractor` — подмена `extract` (проба читает тот же
    вход); None — библиотека, как у пересборки.

    -> (state, {}) — второй элемент оставлен для совместимости вызова.
    """
    extractor = extractor or extract
    state = {}
    for e in entries:
        try:
            raw, bg_raw, bg_source, old_guid = extractor(e)
        except Exception as ex:
            log('%-20s ОШИБКА извлечения: %s' % (e['key'], ex))
            continue
        sp = Spectrum(raw)
        ecal, acc, r662, mode = calibrate_one(sp, e)
        st = dict(entry=e, det=e['det'], raw=raw, bg_raw=bg_raw, bg_source=bg_source,
                  old_guid=old_guid, sp=sp, ecal=ecal, accepted=acc, r662=r662, mode=mode)
        # фон
        st['bg_ecal'] = None
        st['bg_mode'] = '-'
        if bg_raw:
            bsp = Spectrum(bg_raw)
            if len(bsp.ecal) == len(sp.ecal) and np.allclose(bsp.ecal, sp.ecal, rtol=0, atol=1e-12):
                st['bg_ecal'] = ecal
                st['bg_mode'] = 'как передний план'
            elif same_setting(sp.ecal, bsp.ecal, sp.n, r662):
                # `S45`: шкалы разные, но расходятся меньше чем на треть ПШПВ —
                # это одна настройка, и своя калибровка фону только вредит.
                st['bg_ecal'] = ecal
                st['bg_mode'] = 'как передний план/S45'
            else:
                becal, bacc, br662, bmode = calibrate_one(bsp, BG_ENTRY)
                st['bg_ecal'] = becal
                st['bg_mode'] = bmode
                st['bg_accepted'] = bacc
                st['bg_sp'] = bsp
        state[e['key']] = st
        log('%-20s %-9s ch=%-6d live=%-9.0f R662=%5.2f%% lines=%2d '
            'rms=%6.2f кэВ = %5.2f FWHM  %s' % (
                e['key'], e['det'], sp.n, sp.live, 100 * r662, len(acc),
                calibrate.rms(acc, ecal),
                corpus_calib.residual_fwhm(ecal, acc, r662 * np.sqrt(662.0)),
                mode))
    return state, {}


#: ⛔ (`S209`, решение Amber 01.10.2026 «Чинить сейчас, до rev39») ГИСТЕРЕЗИС
#: ПОДСКАЗКИ РАЗРЕШЕНИЯ ГРУППЫ. Подсказка стадии 2а — медиана приведённых ширин
#: FWHM/√E опор группы, и через неё набор опор каждого спектра зависел от ЧУЖИХ
#: спектров группы на сотые доли процента: конвейер калибровки — цепь пороговых
#: решений (целое окно фита, приёмка второго прохода `after <= before`, выбор
#: степени `choose`, чистота бленда, гейт `B31`), и при подсказке ×(1 ± 0.0005)
#: набор опор сменился у 21 спектра из 129, шкала уезжала до 166 кэВ
#: (`ASN16_Lu176_P0` poly1 → stored), у `RC103_K40Village` развёртка шагом
#: 0.025 % дала семь переключений на ±0.3 % (журнал
#: `handover/handover-2026-10-01-p205-s209-generator.md`, проба
#: `stability_probe.py`). Сглаживать каждый порог — не выход, и это ИЗМЕРЕНО:
#: дробные края окна фита (`gaussfit`) сделали фит непрерывным, сдвинули шкалу у
#: 119 спектров из 129 и оставили неустойчивыми 37.
#:
#: Правило: подсказка группы ЗАПИСАНА (`data/res_hint.csv`, пишет полная
#: пересборка) — своя у КАЖДОГО прохода 2а (медиана первого прохода стоит на
#: калибровках стадии 1, второго — на перекалиброванных, и расходятся они до
#: 7 %: GS4000 1.462 → 1.355), — и держится, пока новая медиана отходит от неё
#: не дальше
#: `RES_HINT_HYSTERESIS` (относительно); дальше — берётся новая медиана и
#: записывается. Сдвиг модели группы на доли процента (добор слабой линии в базу,
#: новый спектр в группе) набора опор больше не трогает; смена разрешения
#: кристалла на проценты — трогает, как и должна. Нет файла или группы в нём —
#: медиана, как до 01.10.2026 (первая пересборка с правилом корпус не меняет).
RES_HINT_FILE = os.path.join(LAB, 'data', 'res_hint.csv')

#: Полоса гистерезиса подсказки, доля. Две сотых: пересборка тем же генератором
#: повторяет медиану побитово, правка Kβ сдвинула модели групп на сотые доли
#: процента (ASN16 — на 0.5 %), сдвиг П202 у RC103 — 0.9 %; всё это держится.
#: Смена разрешения кристалла на проценты (П202: ASN3 3.54 → 7.27 %) проходит.
RES_HINT_HYSTERESIS = 0.02


def load_res_hints(path=None):
    u"""(`S209`) Записанные подсказки: {(det, проход): a, кэВ^½}; нет файла — {}."""
    path = path or RES_HINT_FILE
    out = {}
    if not os.path.isfile(path):
        return out
    with io.open(path, encoding='utf-8') as fh:
        for row in csv.DictReader(line for line in fh if not line.startswith('#')):
            out[(row['det'], int(row['pass']))] = float(row['res_a'])
    return out


def save_res_hints(hints, path=None):
    u"""(`S209`) Записать подсказки {(det, проход): a} (только полная пересборка)."""
    path = path or RES_HINT_FILE
    eol = chr(10)
    with io.open(path, 'w', encoding='utf-8', newline=eol) as fh:
        fh.write(u'# S209: подсказка разрешения группы по проходам стадии 2а build_corpus.py '
                 u'(FWHM = res_a·√E, кэВ); держится в полосе RES_HINT_HYSTERESIS' + eol)
        fh.write(u'det,pass,res_a' + eol)
        for det, npass in sorted(hints):
            fh.write(u'%s,%d,%r' % (det, npass, float(hints[(det, npass)])) + eol)


def held_hint(key, median, stored, log=print):
    u"""(`S209`) Подсказка с гистерезисом: записанная для `key` = (det, проход),
    если медиана в полосе `RES_HINT_HYSTERESIS`, иначе сама медиана.
    -> (a, держится ли)."""
    was = (stored or {}).get(key)
    if was and abs(median / was - 1.0) <= RES_HINT_HYSTERESIS:
        return was, True
    if was:
        log(u'  S209 %-10s проход %d: подсказка обновлена %.6f -> %.6f (%+.2f %% > ±%.0f %%)'
            % (key[0], key[1], was, median, 100.0 * (median / was - 1.0), 100.0 * RES_HINT_HYSTERESIS))
    return median, False


def calibrate_stage2(state, log=print, res_scale=1.0, stored_hints=None, hints_out=None):
    u"""Стадии 2а (второй проход по модели разрешения группы) и 2б (семья).

    (`S209`) Вынесено из `main`. `res_scale` — множитель к медиане разрешения
    группы: рычаг ПРОБЫ устойчивости; пересборка зовёт с 1.0. `stored_hints` —
    записанные подсказки (`load_res_hints`), к которым медиана приводится с
    гистерезисом (`held_hint`); None — без гистерезиса, как до 01.10.2026.
    `hints_out` — словарь, куда кладутся взятые подсказки {(det, проход): a}.
    Меняет `state` на месте. -> res_a (подсказки групп последнего прохода).
    """
    # --- стадия 2а: второй проход с разрешением, взятым из модели группы ---
    # Разрешение принадлежит кристаллу, а не образцу, и модель, построенная по
    # всем спектрам детектора сразу, надёжнее оценки по одному спектру: у
    # негативов (Am-241, K-40, фон) своих линий одна-две, и мерить ширину не на
    # чем. Первый проход нужен только чтобы эту модель было из чего построить.
    for round_no in (1, 2):
        res_a = {}
        for det in sorted({st['det'] for st in state.values()}):
            pts = resolution_points(state, det, log=log)
            if len(pts) >= 2:
                median = float(np.median([w / np.sqrt(e) for e, w, _ in pts])) * res_scale
                if stored_hints is None:
                    res_a[det] = median
                else:
                    res_a[det], _held = held_hint((det, round_no), median, stored_hints, log)
                if hints_out is not None:
                    hints_out[(det, round_no)] = res_a[det]
                log(u'  S209 проход %d %-10s медиана %.6f, подсказка %.6f%s'
                    % (round_no, det, median, res_a[det],
                       u' (записанная держится)' if stored_hints is not None and _held else u''))
        # ⛔ Решение Amber 16.08.2026: «перекалибровка обязательная и по энергии,
        # и по ПШПВ для корпуса» (`S48`). Поэтому здесь СНЯТЫ обе прежние
        # оговорки:
        #
        #   * порог «двигать, только если медиана группы отличается больше чем
        #     на 2 %» — теперь по модели группы считается КАЖДЫЙ спектр;
        #   * приёмка `if len(acc) < len(st['accepted']): continue` — она
        #     принимала перекалибровку по ЧИСЛУ ЛИНИЙ и только, из-за чего
        #     подгонка, севшая на большее число линий ХУЖЕ, побеждала: у
        #     `AS80_Cs137_0cm` линий стало 7 → 8, а СКО выросло 8.95 → 10.81 кэВ
        #     и χ²/ndf разбора 5.16 → 14.59.
        #
        # Перекалибровка по ПШПВ обязательна и была: `SqrtFwhmCalibration`
        # каждому спектру пишется из модели РАЗРЕШЕНИЯ ГРУППЫ (стадия 3), а не
        # из исходного файла. Единственное исключение там — три детектора
        # исходной девятки, чья модель заморожена в `data/calibration.json`
        # (см. стадию 3); это отдельное прежнее решение, и оно не тронуто.
        moved, kept = 0, []
        for key, st in state.items():
            hint = res_a.get(st['det'])
            if hint is None:
                continue
            ecal, acc, r662, mode = calibrate_one(st['sp'], st['entry'], res_a_hint=hint)

            # Приёмка ПО НЕВЯЗКЕ, как и просит `S48`, — а не по числу линий и не
            # «всегда молча». Два случая, и оба реальны:
            #
            #   * новый проход не нашёл линий ВОВСЕ (`stored/нет линий`) — это
            #     не калибровка, а отказ калиброваться, и взять его значило бы
            #     ВЫБРОСИТЬ рабочую. Ровно так 16.08.2026 при первом же прогоне
            #     потеряли проверенную энергокалибровку три спектра
            #     (`G1S16_Ce139_P25`, `G1S16_Y88_P25`, `G1S24_Am241_P5`), и
            #     сказала об этом сводка, а не расчёт;
            #   * линии есть, но подгонка ХУЖЕ прежней по приведённой невязке —
            #     тогда прежняя и остаётся. Прежний код сравнивал ЧИСЛО линий, и
            #     подгонка, севшая на большее число хуже, побеждала.
            #
            # Невязка берётся в долях ПШПВ (`residual_fwhm`), а не в кэВ: у
            # спектров разное разрешение, и кэВ между ними несравнимы. Само
            # правило сравнения — в `accept_recalibration` (`V12`), одно на
            # двоих с `ecal_extrapolation.build_state`.
            take, before, after, _fixed = accept_recalibration(
                st['ecal'], st['accepted'], st['r662'], ecal, acc, r662)
            if not take:
                kept.append('%s (%.3f -> %.3f FWHM, %d -> %d линий)'
                            % (key, before, after, len(st['accepted']), len(acc)))
                continue

            st.update(ecal=ecal, accepted=acc, r662=r662, mode=mode + '/grp')

            # ФОН ПЕРЕКАЛИБРОВЫВАЕТСЯ ТОЖЕ (указание Amber 16.08.2026).
            # Раньше он считался ОДИН РАЗ в стадии 1 и модель группы к нему не
            # возвращалась: у фона своих линий две-три, разрешение по нему
            # меряется хуже всего, и именно его калибровка была слабым звеном —
            # `S45` (перекладка фона к шкале спектра верна как операция, но
            # ухудшала понятную часть, потому что перекладывала ПО ПЛОХОЙ
            # калибровке фона). Модель разрешения группы — лучшее, что у нас
            # есть, и фону она нужна больше, чем переднему плану.
            if st['bg_mode'].startswith('как передний план'):
                st['bg_ecal'] = ecal
            elif st.get('bg_sp') is not None:
                becal, bacc, br662, bmode = calibrate_one(st['bg_sp'], BG_ENTRY,
                                                          res_a_hint=hint)
                st.update(bg_ecal=becal, bg_accepted=bacc, bg_mode=bmode + '/grp')

            moved += 1
        log('  проход %d: пересчитано по модели группы %d, оставлено прежних %d'
            % (round_no, moved, len(kept)))
        for line in kept:
            log('     прежняя лучше: %s' % line)
        if not moved:
            break

    # --- стадия 2б: семья на одной поставочной шкале — общий фит (`V27`) ---
    family_stage(state, res_a, log=log)
    return res_a


def write_stage3(state, legacy_rows, only):
    u"""Стадия 3 (модель разрешения группы) и запись корпуса — хвост `main`."""
    frozen = {}
    for row in json.load(open(os.path.join(LAB, 'data', 'calibration.json'),
                              encoding='utf-8')):
        if row.get('res_kev'):
            frozen[row['det']] = np.array(row['res_kev'], dtype=float)

    res_coef = {}
    for det in sorted({st['det'] for st in state.values()}):
        pts = resolution_points(state, det)
        if not pts:
            if det in frozen:
                res_coef[det] = frozen[det]
                print('  %-10s модель из calibration.json (в корпусе нет точек)' % det)
            else:
                print('  НЕТ ТОЧЕК для модели разрешения %s' % det)
            continue
        if len(pts) >= 3:
            coef = corpus_calib.fit_resolution_kev(pts)
        else:
            # одна-две точки: только однопараметрическая sqrt(k*E), как у
            # исходной девятки (ASN16 = sqrt(2.940*E)); двух точек не хватит,
            # чтобы отличить настоящий c0 от шума
            w = np.array([p[2] for p in pts])
            e = np.array([p[0] for p in pts])
            f = np.array([p[1] for p in pts])
            coef = np.array([0.0, float((f ** 2 * e * w).sum() /
                                        max((e * e * w).sum(), 1e-9)), 0.0])
        res_coef[det] = coef
        rf = corpus_calib.resolution_fn(coef)
        if not (0.001 <= rf(662.0) / 662.0 <= 0.30):
            print('  МОДЕЛЬ РАЗРЕШЕНИЯ %s неправдоподобна: %.2f%% на 662 кэВ'
                  % (det, 100 * rf(662.0) / 662.0))
    for det in sorted(res_coef):
        rf = corpus_calib.resolution_fn(res_coef[det])
        print('  %-10s FWHM: ' % det + '  '.join(
            '%d:%.1f%%' % (e, 100 * rf(e) / e) for e in (60, 300, 662, 1461, 2615)))

    # --- запись ---
    rows = []
    for key, st in state.items():
        det = st['det']
        if det not in res_coef:
            print('%-20s пропущен: нет модели разрешения' % key)
            continue
        rf = corpus_calib.resolution_fn(res_coef[det])
        fwhm_ch = corpus_calib.fwhm_channel_coef(st['ecal'], rf, st['sp'].n)
        st['fwhm_ch'] = fwhm_ch
        pcfg = dict(PEAK_CONFIG_DEFAULTS)
        if det not in LEGACY_DETS:
            pcfg['Ch_Concat'] = concat_for(fwhm_ch, st['ecal'], st['sp'].n)
        pcfg['FWHM_AT_0'] = round(float(np.sqrt(max(fwhm_ch[0], 1e-6))), 4)
        pcfg['Ch_Fwhm'] = st['sp'].n // 2
        pcfg['Width_Fwhm'] = int(round(float(np.sqrt(max(
            fwhm_ch[0] + fwhm_ch[1] * (st['sp'].n // 2) +
            fwhm_ch[2] * (st['sp'].n // 2) ** 2, 1e-6)))))
        if det in NEW_DEVICE and det not in LEGACY_DETS:
            pcfg['Min_Range'] = NEW_DEVICE[det]['lo']
            pcfg['Max_Range'] = NEW_DEVICE[det]['hi']
        st['peak_config'] = pcfg
        dest = os.path.join(OUT_SPECTRA, key + '.xml')
        write_copy(st['raw'], dest,
                   st['ecal'].coef,
                   st['bg_ecal'].coef if st['bg_ecal'] is not None else None,
                   fwhm_ch)
        e = st['entry']
        source, result_index = source_path(e)
        rows.append(dict(
            key=key, det=det, channels=st['sp'].n,
            live=round(st['sp'].live, 1),
            counts=int(st['sp'].counts.sum()),
            chains=';'.join(e.get('chains') or []),
            nuclides=';'.join(e.get('nuclides') or []),
            background=st['bg_source'] or 'нет',
            ecal_mode=st['mode'], ecal_lines=len(st['accepted']),
            ecal_rms_kev=round(calibrate.rms(st['accepted'], st['ecal']), 2),
            ecal_rms_fwhm=round(corpus_calib.residual_fwhm(
                st['ecal'], st['accepted'], st['r662'] * np.sqrt(662.0)), 3),
            bg_ecal_mode=st['bg_mode'],
            fwhm_662_pct=round(100 * rf(662.0) / 662.0, 2),
            source=source_label(e, source),
            result_data=result_index,
            why=e['why'],
        ))

    devices = write_devices(state)
    print('устройства: %d' % len(devices))
    for det, fname, how in devices:
        print('   %-10s %-45s %s' % (det, fname, how))

    if only is None:
        rows = legacy_manifest(legacy_rows) + rows
        write_manifest(rows)
        write_detectors(state, res_coef, rows)
        # `B10`: отпечаток входа пишется только при ПОЛНОЙ пересборке. При
        # `--only` в state лежит один детектор, и запись стёрла бы остальные,
        # превратив сторожа в источник ложных «ПРОПАЛО».
        write_inputs(state, res_coef, legacy_rows)
        # `T244`: клеймо ГЕНЕРАТОРА — чем собран корпус — тоже только при полной
        # пересборке: после `--only` корпус смесь двух поколений, и клеймо
        # «собрано нынешним» было бы ложью. Читатели: `check_corpus.py`
        # (шаг 4/4 пересборки) и `tools/check_corpus_generator.py` в приёмке.
        stamp_path, stamp = corpus_stamp.write(CORPUS)
        print('клеймо генератора: %s (%d файлов, отпечаток %s, HEAD %s%s)'
              % (stamp_path, len(stamp['files']), stamp['fp'][:16], stamp['head'][:8],
                 ('; ⚠ генератор ГРЯЗЕН: ' + ', '.join(stamp['dirty'])) if stamp['dirty'] else ''))
    else:
        print('клеймо генератора (T244) при --only НЕ обновляется: корпус теперь смесь двух')
        print('  поколений, и check_corpus.py будет красен, пока не пройдёт полная пересборка')

    with open(os.path.join(HERE, 'corpus_state.json'), 'w', encoding='utf-8') as fh:
        json.dump({k: dict(det=v['det'], ecal=[float(c) for c in v['ecal'].coef],
                           fwhm_ch=[float(c) for c in v.get('fwhm_ch', [])],
                           res_kev=[float(c) for c in res_coef.get(v['det'], [])],
                           mode=v['mode'], bg_mode=v['bg_mode'])
                   for k, v in state.items()}, fh, ensure_ascii=False, indent=1)
    return rows


#: Узел привязки кривой — `<Efficiency>` с `<Guid>` сразу за ним.
#: ⚠ Спрашивать наличие узла подстрокой `'<Efficiency>' in text` НЕЛЬЗЯ: в
#: файле с кривой тег встречается 35 раз — каждая её точка записана им же
#: (`<Efficiency>0.00636…</Efficiency>` внутри `ROIEfficiencyData`).
EFF_NODE = re.compile(r'<Efficiency>\s*<Guid>')


def efficiency_keys():
    u"""Ключи копий, у которых узел привязки сейчас ЕСТЬ."""
    keys = set()
    for path in glob.glob(os.path.join(OUT_SPECTRA, '*.xml')):
        with io.open(path, encoding='utf-8-sig') as fh:
            if EFF_NODE.search(fh.read()) is not None:
                keys.add(os.path.splitext(os.path.basename(path))[0])
    return keys


def report_lost_efficiency(had):
    u"""Назвать поимённо тех, у кого узел `<Efficiency>` БЫЛ и пропал (T30).

    Пересборка строит копии заново и о вставленных узлах привязки не знает —
    кривая и матрица понятной части исчезают МОЛЧА, а прогон после этого просто
    тихо становится хуже. 14.08.2026 так пропали узлы всех тринадцати понятных
    спектров, и заметили это не по отказу, а случайно.

    Сравнение идёт с тем, что было ДО пересборки, а не со списком «кому
    положено»: у непонятной части узла нет и быть не должно, и пересчёт по
    `parts.csv` называл бы сотню спектров, у которых всё в порядке. Признак,
    который кричит всегда, читать перестают на второй день.

    Здесь не чинится, а НАЗЫВАЕТСЯ: вставка узлов — своя команда со своим
    ключом `--apply`, и делать её молчаливым хвостом пересборки нельзя.
    """
    lost = sorted(had - efficiency_keys())
    if not lost:
        print(u'узлы <Efficiency>: сохранены все (%d)' % len(had))
        return

    print()
    print(u'⚠ УЗЕЛ <Efficiency> ПРОПАЛ: %d из %d копий' % (len(lost), len(had)))
    print(u'   %s' % (', '.join(lost[:12]) + (u', …' if len(lost) > 12 else '')))
    print(u'   Это кривая и матрица понятной части: без узла разбор идёт БЕЗ')
    print(u'   них — молча, без единой ошибки. Вернуть ТЕ ЖЕ узлы из git:')
    print(u'       python tools/CORPUS/scripts/restore_eff_nodes.py --apply')
    print(u'   и затем сверить: python tools/CORPUS/scripts/check_corpus.py')


if __name__ == '__main__':
    # T137: cp1251-консоль не роняет печать знаков вне неё (⛔, →, σ): приговор кодом важнее вида.
    for _stream in (sys.stdout, sys.stderr):
        try:
            _stream.reconfigure(encoding='utf-8', errors='replace')
        except (AttributeError, ValueError):  # поток подменён (StringIO) или закрыт
            pass
    if '--from-library' in sys.argv and '--selftest-b31' not in sys.argv:
        refusal = corpus_lock.guard(CORPUS, corpus_lock.WRITE, 'пересборка build_corpus.py',
                                    writer_token=os.environ.get(corpus_lock.WRITER_TOKEN_ENV))
        if refusal is not None:
            print(refusal)
            sys.exit(3)
    had = efficiency_keys()
    result = main()
    if result is None:
        # Разрешения не дали — корпус НЕ ТРОНУТ, и это нормальный исход, а не
        # сбой. Код 2 отличает его от «пересобрал успешно» (0), чтобы скрипт
        # конвейера не поехал дальше как ни в чём не бывало.
        sys.exit(2)

    print('\nзаписано новых копий: %d' % len(result))
    report_lost_efficiency(had)
