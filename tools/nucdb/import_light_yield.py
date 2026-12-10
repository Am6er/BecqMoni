# -*- coding: utf-8 -*-
"""
Втягивает в matdb.sqlite непропорциональность светового выхода сцинтилляторов
(TODO F11): параметры механистической модели Пейна и посчитанные из них кривые
относительного выхода L(E)/E для электронов.

Модель (Payne III, ур. 3; форма сверена с Breitenmoser 2023, Nature Comm. 14,
7790, ур. 1 и алгоритм S1 — экспонента ловушек ВЛОЖЕНА в онсагеровскую):

    l(S) = [1 − η · exp(−(S/S_Ons) · exp(−S_Trap/S))] / [1 + S/S_Birks]

где S — коллизионная тормозная способность в МэВ/см, η — доля свободных
e-/h пар после термализации, S_Ons = 36.4 МэВ/см (зафиксирован у Пейна для
всех веществ), S_Trap — экранировка ловушками, S_Birks — тушение
экситон-экситонной аннигиляцией. Свет электрона начальной энергии E:

    L(E) = ∫_0^E l(S(E')) dE'          (Breitenmoser, ур. S30)

и в таблицу пишется относительный выход yield_rel = (L(E)/E) / (L(662)/662),
то есть 1.0 на 662 кэВ — привязка та же, что у фотонных кривых Ходюка.

⛔ (`AMBER155`, П220 02.10.2026) УМОЛЧАНИЯ С 02.10.2026 — КРУТЫЕ КРИВЫЕ БЕЗ УСЛОВИЯ ЛИНЕЙНОСТИ
ФОТОПИКОВ: NaI:Tl `p220_t7_khodyuk2010_sums` (η 0.412 / S_Trap 7.0 / S_Birks 426 — вариант «t7»
П200: Ходюк 2010 9…100 кэВ в ±0.4 % плюс наклон составных событий корпуса — сумм-пики, SE, края
комптона) и CsI:Tl `p220_khodyuk2012_free` (η 0.398 / 1.0 / 642 — тот же перебор П200 по Ходюку 2012
без условия линейности). Решение Amber 02.10.2026 вопросником, дословно: «Прямая карта + крутая
кривая (Рекомендую)». Условие «линейности фотопиков» (ниже) снято замером П218: его мерили в
ОБЪЯВЛЕННОЙ шкале, где полином калибровки файла кривизну света уже выпрямил; в каналах тракт G1S
линеен (нуль тракта по сумм-пикам c₁ + c₂ − c_s = −0.3…−2.9 кан), и кривизна фотопиков в каналах
(2614 от хорды 239–583: −49/−50 кэВ, в свете −61/−60) — у СВЕТА, ровно у «t7» (−60.2). Крутая
кривая уводила пик 2614 образа на 30 кэВ вниз только вместе с картой «свет → канал» формы
полинома, которая кривизну света клала второй раз; с прямой картой (`FsaAnalyzer.AdcLinear`) она
стоит на месте. Строки `p200_fit_*` оставлены с `is_default 0`. Журналы
`handover/handover-2026-10-02-p218-amber155-light-map.md` и П220.

Прежние умолчания NaI:Tl и CsI:Tl (01.10–02.10.2026) — строки `p200_fit_*` (`AMBER152`/`AMBER155`,
П200): η, S_Trap и S_Birks ПОДОГНАНЫ сквозь ТЕКУЩИЙ перенос (физика 26: кривая в коде с
продолжением Joy-Luo ниже 1 кэВ, обрыв короткого трека E_q 0.45 кэВ / p 1.2, раздельный
каскад, `ecomp`) пробой `LightFitP200` — свет пика линеен по узлам кривой, коэффициенты
a_k(E) сняты разностью на одном потоке историй, подгонка — в питоне без переноса:

    NaI:Tl  η 0.33/28.25/415 → 0.579/24.8/130: фотонная нПР Ходюка 2010 (рис. 5) 9/20/34.5/50
            кэВ в ±1.1 %, 100 кэВ −2.1 %, K-провал 34.5/33.0 −0.95 % (рис. 6: −0.89 %)
    CsI:Tl  η 0.375/24.5/251.5 → 0.542/23.5/151: фотонная нПР Ходюка 2012 (табл. I 112 % на
            10 кэВ; рис. 15 — у CsI:Tl та же кривая, что у NaI:Tl: 117 % на 20 кэВ, 111 % на
            100 кэВ) в ±1.0 %

⛔ ВТОРОЕ УСЛОВИЕ ПОДГОНКИ — ЛИНЕЙНОСТЬ ФОТОПИКОВ ВЫШЕ 300 кэВ. Положения фотопиков корпуса
(опоры привязки Th-228: 239/583/2614 кэВ) лежат на прямой до −5…−10 кэВ у 2614, и прежняя
кривая это давала (−5); таблица `FsaLightScale` ставит пики по фотонной кривой. Подгонка
только по Ходюку (или с наклоном Брайтенмозера — края комптона, сумм-пики, SE корпуса,
`AMBER155`) берёт S_Trap 1…7 и даёт локальный выход, падающий до МэВ: фотонная кривая
r(2614)/r(662) 0.962 вместо ~0.99, пик 2614 образа уходит на 30…60 кэВ ниже данных
(замер П200 на двух пересчитанных сценах). Значит S_Trap обязан оставаться большим (выход
выше ~300 кэВ постоянен, свет фотопика аффинен по энергии), а горб Ходюка набирается η и
S_Birks. Цена — составные события (сумм-пики, SE, края комптона) получают примерно половину
измеренного в `AMBER155` сдвига: при аффинном свете фотопиков сдвиг сумм-пика равен
смещению нуля света E_off, и Ходюк с линейностью вместе ограничивают его ~14 кэВ при
измеренных +30. Числа и варианты — журнал П200.

Прежние умолчания (`*_eta_fit_photon`, 07.08.2026) калибровались переносом физики 4 по одной
точке 10/662 и после смены физики света (`kdip=1`, обрыв E_q, каскад) не повторялись — сегодня
давали фотонный горб в 2.5…3 раза мельче измеренного (`AMBER152`). Строки оставлены с
`is_default 0` как история.

Ниже — история калибровки 07.08.2026 (строки `*_eta_fit_photon`, снятые с умолчания).
Тогда η ОТКАЛИБРОВАН по измеренной ФОТОННОЙ
непропорциональности сквозь наш же перенос (проба LightScaleProbe, геометрия
Nano16Pro, 1e6 историй, 07.08.2026). Причина: параметры Пейна подогнаны под
электронные данные SLYNCI, а те систематически круче фотонных измерений
(известное расхождение SLYNCI ↔ K-dip-спектроскопия); чистый Payne III через
наш перенос даёт фотонный горб 1.209 у CsI:Tl против измеренных 1.12
(Khodyuk 2012, таблица I). Прибор меряет фотонную кривую — по ней и калибр:

    CsI:Tl  η 0.438 → 0.375: фотонная 10/662 = 1.120 (цель 1.12) ✓
    NaI:Tl  η 0.3725 → 0.33: фотонная 10/662 ≈ 1.141 (цель 1.14) ✓
    CsI:Na  η 0.465 → 0.398: тот же относительный сдвиг, что у CsI:Tl
            (сквозь перенос не проверить — симулятор ставит CsI:Tl по
            веществу кристалла; строка лежит на будущее)

Остаток (в TODO): середина шкалы всё ещё круче измеренной (NaI 60 кэВ:
1.069 у нас против ~1.10 у Ходюка) — одним η форму не выправить; провал у
K-края в переносе выходит ступенькой ВВЕРХ, а не вниз — не хватает
подкэвного обвала кривой (ESTAR кончается на 1 кэВ, кривая зажата) и
раздельного каскада (оже-электроны слиплись с фотоэлектроном). Это вторая
половина F11 — пофит по своим спектрам.

Откуда параметры моделей (все при комнатной температуре +20 °C):

  * CsI:Tl, CsI:Na, NaI:Tl — Payne et al., «Nonproportionality of Scintillator
    Detectors. III. Temperature Dependence» (IEEE TNS 61 (2014) 2771,
    LLNL-JRNL-648819, свободный PDF osti.gov/servlets/purl/1762905), таблица I:
    колонки +40/0/−40 °C, значения растут к холоду; +20 °C — линейная
    интерполяция колонок 0 и +40. LaBr3:Ce, CeBr3 — там же, таблица II
    (колонки +40/0/−35 °C).
  * NaI:Tl (второй источник) — Breitenmoser et al. 2023 (Nature Comm. 14,
    7790, arXiv:2302.05641), байесовский MAP по комптоновскому краю, sum mode:
    η = 0.596, S_Trap = 14.6, S_Birks = 322 МэВ/см. Умолчанием НЕ взят:
    их данные — комптоновские края 477–1612 кэВ, ниже модель чистая
    экстраполяция, и кривая из MAP выходит на 1.72 к 5 кэВ (сходится с их же
    рис. S27b, ось до 1.8) — это противоречит измеренному ФОТОННОМУ отклику
    NaI:Tl (114 % на 10 кэВ, Khodyuk 2012, таблица I). Параметры Пейна
    ограничены электронными измерениями по всей шкале — они и умолчание.
    Строка Breitenmoser оставлена как заготовка под будущий пофит по своим
    спектрам (вторая половина F11).

Тормозная способность S(E): NIST ESTAR для готовых соединений — CESIUM IODIDE
(matno=141) и SODIUM IODIDE (matno=252), с эффектом плотности и штатными I.
Сырые ответы сервера лежат в data/estar/ (получены 07.08.2026 POST-запросом
  curl --data "matno=141&ShowDefault=on&Energies=0.00100%0D%0A..."
       https://physics.nist.gov/cgi-bin/Star/e_table-t.pl
с добавкой сетки 1–9 кэВ; штатная сетка начинается с 10 кэВ). Они же
складываются в таблицу estar_collision_stopping — коллизионной тормозной
для СОЕДИНЕНИЙ в базе до сих пор не было (была только радиационная по
элементам). Ниже 1 кэВ интеграл доводится членом l(S(1 кэВ))·1 кэВ — перенос
электроны ниже 1 кэВ всё равно не различает.

Кривые соединений БЕЗ таблицы NIST (LaBr3:Ce, CeBr3, SrI2, GAGG) здесь НЕ считаются, а
берутся ГОТОВЫМИ рядами (`AMBER272`, полоса `dbdata`, 02.11.2026; решение Amber 29.10.2026
вопросником, дословно: «Записать и пересчитать склад»): тормозная у них — счёт ESTAR из базы
по составу (`EstarCalculator.Stopping`, C#), и ряд — табличная форма той самой кривой, что
перенос строит в коде (`MaterialDatabase.LightYieldPayne` с η базы, без продолжения ниже 1 кэВ
и обрыва, `computedStopping`), снятая пробой `LightTablesDbProbeA272 --electron-out=` в
`data/electron_light/<вещество>.tsv` (G17 — круговая запись double; «R» в .NET 4.8 не всегда
круговой). Числа берутся ТЕКСТОМ (`float(text)` — тот же double). Ряд зависит от строк
`scint_npsm_params`, поэтому новое вещество пишется в два шага: `--without-ready` (параметры;
прежние готовые ряды сохраняются как были), сборка, проба, полный прогон.

⚠ Эти ряды — вход только абляции `--kdip=0`: штатный перенос (`kdip=1`) кривую электронов
считает в коде из `scint_npsm_params`. Но таблица входит в отпечаток переноса (`mdb=`
клейма ВСЕХ матриц и кривых, `MaterialDatabase.SimulatorTables`): строка любого вещества
меняет клеймо всего склада — пересчёт склада и переобъявление базы (решение Amber
29.10.2026 «Записать и пересчитать склад»).

SrI2 (решение Amber 29.10.2026, дословно: «SrI2(Eu), Payne 2009 (Рекомендую)»): Payne et al.,
IEEE TNS 56 (2009) 2506, табл. I, SrI2(Eu): (dE/dx)Ons 27.8 МэВ/см, η 22 %, (dE/dx)Birks
526 МэВ/см (ρ 4.6, I 0.513 кэВ). Модель части I — без члена ловушек (при S_Trap 0 форма базы
сводится к ур. 9 части I дословно) и со СВОИМ S_Ons, поэтому у строки свой
`dedx_ons_mev_cm`, а не общий 36.4. ⚠ Подгонка части I шла с тормозной Бете — Блоха c = 2.8,
перенос считает ESTAR по составу — параметры взяты как опубликованы, без перекалибровки.
GAGG (решение Amber 29.10.2026, дословно: «Kole & De Angelis (Рекомендую)»): Kole & De Angelis,
arXiv:2510.02920v2 (NIM A 1084 (2026) 171206), закон Биркса по рентгену 20–80 кэВ, kB 0.075 мм/МэВ
→ в форме Пейна η 0, S_Trap 0, S_Birks = 1/kB = 133.33 МэВ/см (S_Ons при η 0 не работает —
общий 36.4). ⛔ С 02.11.2026 (полоса `dbdata2`) эта строка — история (`is_default 0`): в модели базы
(гашение по средней тормозной вдоль трека CSDA) kB Kole даёт σ_nPR 9.59 % против 2.4–3.0 %. Решение Amber
02.11.2026 вопросником, дословно: «Подогнать в нашей модели (Рекомендую)» — η и S_Birks подогнаны сквозь
перенос (коэффициенты `LightFitP200 --jac`) к форме Kole рис. 2 и к σ_nPR вместе; строка
`dbdata2_fit_kole2025_campana2023`, журнал `handover/handover-2026-11-02-amber274-dbdata2.md`.

    python import_light_yield.py <matdb.sqlite> [--apply]                   # всё, готовые ряды обязательны
    python import_light_yield.py <matdb.sqlite> --without-ready [--apply]   # шаг 1 нового вещества
Без --apply выполняется проверка на копии базы в памяти.
"""
import math
import os
import re
import sqlite3
import sys

import pieces

# T137: cp1251-консоль не роняет печать знаков вне неё (⛔, →, σ): приговор кодом важнее вида.
for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(encoding='utf-8', errors='replace')
    except (AttributeError, ValueError):  # поток подменён (StringIO) или закрыт
        pass

HERE = os.path.dirname(os.path.abspath(__file__))

# S_Ons общий для всех строк (Payne II/III, Breitenmoser)
DEDX_ONS = 36.4

# material, source, is_default, T °C, η, S_Trap, S_Birks, примечание
PARAMS = [
    ("CsI:Tl", "p220_khodyuk2012_free", 1, 20.0, 0.398, 1.0, 642.0,
     "П220 02.10.2026 (AMBER155): кандидат П200 по фотонной нПР Khodyuk 2012 БЕЗ условия линейности "
     "фотопиков (снято замером П218: кривизна фотопиков в каналах - у света); решение Amber "
     "02.10.2026 'Прямая карта + крутая кривая'"),
    ("CsI:Tl", "p200_fit_khodyuk2012", 0, 20.0, 0.542, 23.5, 151.0,
     "П200 01.10.2026: eta/Trap/Birks сквозь перенос физики 26 по фотонной нПР Khodyuk 2012 "
     "(т.I 112 % на 10 кэВ, рис.15 15...100 кэВ), sigma_photon-nPR 6.78 % и линейности фотопиков 0.3-1.3 МэВ"),
    ("CsI:Tl", "payne2014_eta_fit_photon", 0, 20.0, 0.375, 24.5, 251.5,
     "умолчание 07.08-01.10.2026: Trap/Birks из Payne III, eta по фотонной 1.12 на 10 кэВ сквозь перенос физики 4"),
    ("CsI:Tl", "payne2014_tableI_20C", 0, 20.0, 0.438, 24.5, 251.5,
     "интерполяция колонок 0/+40 C: eta 43/44.6 %, Trap 21/28, Birks 218/285"),
    ("CsI:Na", "payne2014_eta_fit_photon", 1, 20.0, 0.398, 21.5, 255.0,
     "Trap/Birks из Payne III, eta сжат фактором калибровки CsI:Tl (0.856)"),
    ("CsI:Na", "payne2014_tableI_20C", 0, 20.0, 0.465, 21.5, 255.0,
     "интерполяция колонок 0/+40 C: eta 46/47 %, Trap 18/25, Birks 235/275"),
    ("NaI:Tl", "p220_t7_khodyuk2010_sums", 1, 20.0, 0.412, 7.0, 426.0,
     "П220 02.10.2026 (AMBER155): вариант t7 П200 - фотонная нПР Khodyuk 2010 9...100 кэВ в +-0.4 % "
     "и наклон составных событий корпуса (сумм-пики, SE, края комптона), кривизна фотопиков в каналах "
     "(П218); решение Amber 02.10.2026 'Прямая карта + крутая кривая'"),
    ("NaI:Tl", "p200_fit_khodyuk2010_corpus", 0, 20.0, 0.579, 24.8, 130.0,
     "П200 01.10.2026: eta/Trap/Birks сквозь перенос физики 26 по фотонной нПР Khodyuk 2010 "
     "(9/20/34.5/50/100 кэВ, K-провал) при линейности фотопиков корпуса 0.24-2.6 МэВ (опоры Th-228)"),
    ("NaI:Tl", "payne2014_eta_fit_photon", 0, 20.0, 0.33, 28.25, 415.0,
     "умолчание 07.08-01.10.2026: Trap/Birks из Payne III, eta по фотонной 1.14 на 10 кэВ сквозь перенос физики 4"),
    ("NaI:Tl", "payne2014_tableI_20C", 0, 20.0, 0.3725, 28.25, 415.0,
     "интерполяция колонок 0/+40 C: eta 37/37.5 %, Trap 28/28.5, Birks 405/425"),
    ("NaI:Tl", "breitenmoser2023_map_sum", 0, 20.0, 0.596, 14.6, 322.0,
     "MAP по комптон-краю, sum mode; ниже ~100 кэВ экстраполяция, кривой не давать"),
    ("LaBr3:Ce", "payne2014_tableII_20C", 1, 20.0, 0.18, 0.0, 465.0,
     "таблица II, интерполяция 0/+40 C: Birks 440/490, Trap 0, eta 18 %"),
    ("CeBr3", "payne2014_tableII_20C", 1, 20.0, 0.345, 20.0, 132.5,
     "таблица II, интерполяция 0/+40 C: Birks 128/137, Trap 20/20, eta 34.5 %"),
    # (`AMBER272`, 02.11.2026) девятый элемент строки — свой S_Ons (иначе DEDX_ONS)
    ("SrI2", "payne2009_tableI_SrI2Eu", 1, 20.0, 0.22, 0.0, 526.0,
     "Payne et al., IEEE TNS 56 (2009) 2506, табл. I, SrI2(Eu): (dE/dx)Ons 27.8, eta 22 %, (dE/dx)Birks 526 "
     "МэВ/см, rho 4.6, I 0.513 кэВ; модель части I без ловушек, тормозная Бете-Блоха c=2.8; решение Amber "
     "29.10.2026 'SrI2(Eu), Payne 2009'", 27.8),
    # (`AMBER272`, полоса `dbdata2`, 02.11.2026) подгонка в модели базы: форма Kole & De Angelis рис. 2
    # (25.7-75.7 кэВ) и σ_nPR 2.4-3.0 % (Breitenmoser табл. 4.1 по Campana et al.) ВМЕСТЕ — решение Amber
    # 02.11.2026 вопросником «Подогнать в нашей модели (Рекомендую)»; строка Kole — история (is_default 0)
    ("GAGG", "dbdata2_fit_kole2025_campana2023", 1, 20.0, 0.656, 0.0, 70.1,
     "AMBER272 dbdata2 02.11.2026: eta/S_Birks (S_Ons 36.4, S_Trap 0.0) сквозь перенос физики 29 по форме Kole & "
     "De Angelis arXiv:2510.02920 рис. 2 (25.7-75.7 кэВ, СКО 0.75 %) и sigma_nPR 2.70 % (цель 2.4-3.0 %, Breitenmoser "
     "табл. 4.1 по Campana et al., NIM A 1056 (2023)); kB Kole 0.075 мм/МэВ в модели базы давал 9.59 %; решение Amber "
     "02.11.2026 'Подогнать в нашей модели'"),
    ("GAGG", "kole2025_birks_xray", 0, 20.0, 0.0, 0.0, 1.0 / 0.0075,
     "Kole & De Angelis, arXiv:2510.02920v2 (NIM A 1084 (2026) 171206): закон Биркса по рентгену 20-80 кэВ, "
     "kB 0.075 мм/МэВ (лучшие 70-80 мкм/МэВ; 72 при Ga:Al 2.4:2.6) -> eta 0, Trap 0, Birks 1/kB; решение Amber "
     "29.10.2026 'Kole & De Angelis'"),
]

# материал кривой -> (файл ESTAR, star_materials.id)
CURVES = {
    "CsI:Tl": ("estar_141_csi.txt", 141),
    "CsI:Na": ("estar_141_csi.txt", 141),
    "NaI:Tl": ("estar_252_nai.txt", 252),
}

# (`AMBER272`, 02.11.2026) вещество без таблицы NIST -> готовый ряд кривой электронов
READY = {
    "LaBr3:Ce": "LaBr3_Ce.tsv",
    "CeBr3": "CeBr3.tsv",
    "SrI2": "SrI2.tsv",
    "GAGG": "GAGG.tsv",
}

NORM_KEV = 661.657


def read_ready(path):
    """Ряд «energy_kev<TAB>yield_rel» (шапка `#`); число — текстом записи."""
    rows = []
    with open(path, encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line or line.startswith("#") or line.startswith("energy_kev"):
                continue
            e, y = line.split("\t")
            rows.append((float(e), float(y)))
    if len(rows) < 2 or any(b[0] <= a[0] for a, b in zip(rows, rows[1:])) \
            or any(not (y > 0.0) or math.isinf(y) for _, y in rows):
        raise SystemExit("готовый ряд негоден: %s" % path)
    return rows


# ---------------------------------------------------------------- ESTAR

def parse_estar(path):
    """Текстовый ответ e_table-t.pl: заголовок Z/A · плотность · I, дальше
    строки «T CLOSS RLOSS TLOSS DELTA» (МэВ, МэВ·см²/г)."""
    with open(path, encoding="latin-1") as f:
        text = f.read().replace("<br>", "\n")
    text = re.sub(r"<[^>]+>", "", text)
    lines = text.splitlines()
    za = density = ionization = None
    rows = []
    for i, line in enumerate(lines):
        if "Z/A" in line and "Density" in line:
            vals = lines[i + 1].split()
            za, density, ionization = (float(v) for v in vals[:3])
        parts = line.split()
        if len(parts) == 5:
            try:
                vals = [float(p) for p in parts]
            except ValueError:
                continue
            rows.append(vals)
    if density is None or not rows:
        raise SystemExit("не разобран %s" % path)
    energies = [r[0] for r in rows]
    if any(b <= a for a, b in zip(energies, energies[1:])):
        raise SystemExit("сетка не монотонна: %s" % path)
    return za, density, ionization, rows


def interp_loglog(xs, ys, x):
    """Лог-лог интерполяция по узлам (xs возрастают, ys > 0)."""
    if x <= xs[0]:
        return ys[0]
    if x >= xs[-1]:
        return ys[-1]
    lo, hi = 0, len(xs) - 1
    while hi - lo > 1:
        mid = (lo + hi) // 2
        if xs[mid] <= x:
            lo = mid
        else:
            hi = mid
    t = (math.log(x) - math.log(xs[lo])) / (math.log(xs[hi]) - math.log(xs[lo]))
    return math.exp(math.log(ys[lo]) + t * (math.log(ys[hi]) - math.log(ys[lo])))


# ---------------------------------------------------------------- модель

def local_yield(s_mev_cm, eta, trap, birks):
    inner = (s_mev_cm / DEDX_ONS) * math.exp(-trap / s_mev_cm)
    return (1.0 - eta * math.exp(-inner)) / (1.0 + s_mev_cm / birks)


def build_curve(estar_rows, density, eta, trap, birks):
    """Кривая (энергия кэВ, относительный выход) на лог-сетке 1 кэВ – 3 МэВ.

    Интеграл ур. S30 — трапециями по плотной сетке (500 точек на декаду);
    отрезок ниже 1 кэВ приближён постоянным l(S(1 кэВ))."""
    e_kev = [r[0] * 1000.0 for r in estar_rows]
    s_cm = [r[1] * density for r in estar_rows]

    def s_of(e):
        return interp_loglog(e_kev, s_cm, e)

    e_lo, e_hi = 1.0, 3000.0
    steps = int(500 * math.log10(e_hi / e_lo))
    grid = [e_lo * (e_hi / e_lo) ** (i / float(steps)) for i in range(steps + 1)]
    light = [local_yield(s_of(e_lo), eta, trap, birks) * e_lo]
    for a, b in zip(grid, grid[1:]):
        la = local_yield(s_of(a), eta, trap, birks)
        lb = local_yield(s_of(b), eta, trap, birks)
        light.append(light[-1] + 0.5 * (la + lb) * (b - a))

    def rel(e):
        return interp_loglog(grid, light, e) / e

    norm = rel(NORM_KEV)
    points_per_decade = 20
    n = int(points_per_decade * math.log10(e_hi / e_lo)) + 1
    out = []
    for i in range(n):
        e = e_lo * (e_hi / e_lo) ** (i / float(n - 1))
        out.append((e, rel(e) / norm))
    return out


# ---------------------------------------------------------------- база

def main():
    args = sys.argv[1:]
    without_ready = "--without-ready" in args
    apply = "--apply" in args
    paths = [arg for arg in args if arg not in ("--without-ready", "--apply")]
    if len(paths) != 1 or paths[0].startswith("--"):
        raise SystemExit(__doc__)
    with pieces.import_database(paths[0], apply) as db:
        import_data(db, without_ready)
    if not apply:
        print("Проверена копия в памяти. Для записи требуется --apply.")


def import_data(db, without_ready):
    kept = []
    if without_ready:
        # шаг 1 нового вещества: прежние готовые ряды (если есть) остаются как были
        try:
            kept = db.execute("select material, energy_kev, yield_rel from scint_electron_light_yield"
                              " where material in (%s)" % ",".join("?" * len(READY)), sorted(READY)).fetchall()
        except sqlite3.OperationalError:
            kept = []
    cur = db.cursor()

    pieces.apply_schema(db, """
        drop table if exists scint_npsm_params;
        create table scint_npsm_params (
            material           text not null,
            source             text not null,
            is_default         integer not null,
            temperature_c      real not null,
            eta_eh             real not null,
            dedx_ons_mev_cm    real not null,
            dedx_trap_mev_cm   real not null,
            dedx_birks_mev_cm  real not null,
            note               text not null,
            primary key (material, source)
        ) without rowid;

        drop table if exists scint_electron_light_yield;
        create table scint_electron_light_yield (
            material    text not null,
            energy_kev  real not null,
            yield_rel   real not null,
            primary key (material, energy_kev)
        ) without rowid;

        drop table if exists estar_collision_stopping;
        create table estar_collision_stopping (
            material_star_id     integer not null,
            energy_mev           real not null,
            collision_mev_cm2_g  real not null,
            radiative_mev_cm2_g  real not null,
            delta                real not null,
            primary key (material_star_id, energy_mev)
        ) without rowid;
    """)

    for row in PARAMS:
        mat, source, default, temp, eta, trap, birks, note = row[:8]
        ons = row[8] if len(row) > 8 else DEDX_ONS
        cur.execute(
            "insert into scint_npsm_params values (?,?,?,?,?,?,?,?,?)",
            (mat, source, default, temp, eta, ons, trap, birks, note))

    stored_star = set()
    for mat, (fname, star_id) in sorted(CURVES.items()):
        za, density, ionization, rows = parse_estar(
            os.path.join(HERE, "data", "estar", fname))
        if star_id not in stored_star:
            stored_star.add(star_id)
            cur.executemany(
                "insert into estar_collision_stopping values (?,?,?,?,?)",
                [(star_id, r[0], r[1], r[2], r[4]) for r in rows])
            # плотность и I должны сойтись с уже лежащими в star_materials
            db_row = cur.execute(
                "select density_g_cm3, potential_ev from star_materials where id=?",
                (star_id,)).fetchone()
            if db_row and (abs(db_row[0] - density) > 1e-6
                           or abs(db_row[1] - ionization) > 0.05):
                raise SystemExit("ESTAR разошёлся со star_materials: id %d" % star_id)

        eta, trap, birks = next(
            (p[4], p[5], p[6]) for p in PARAMS if p[0] == mat and p[2] == 1)
        curve = build_curve(rows, density, eta, trap, birks)
        cur.executemany(
            "insert into scint_electron_light_yield values (?,?,?)",
            [(mat, e, y) for e, y in curve])

        peak = max(curve, key=lambda p: p[1])
        at = lambda e: interp_loglog([p[0] for p in curve],
                                     [p[1] for p in curve], e)
        print("%-8s горб %.3f на %.0f кэВ; 3 кэВ %.3f, 10 кэВ %.3f, "
              "60 кэВ %.3f, 100 кэВ %.3f, 3 МэВ %.3f"
              % (mat, peak[1], peak[0], at(3), at(10), at(60), at(100), at(3000)))
        if not (1.0 < peak[1] < 1.6 and 3.0 <= peak[0] <= 300.0):
            raise SystemExit("кривая %s не похожа на щёлочно-галоидную" % mat)

    if without_ready:
        cur.executemany("insert into scint_electron_light_yield values (?,?,?)", kept)
        print("готовые ряды не тронуты (--without-ready): строк %d" % len(kept))
    else:
        for mat, fname in sorted(READY.items()):
            if not any(p[0] == mat and p[2] == 1 for p in PARAMS):
                raise SystemExit("готовый ряд %s без строки параметров по умолчанию" % mat)
            curve = read_ready(os.path.join(HERE, "data", "electron_light", fname))
            norm = interp_loglog([p[0] for p in curve], [p[1] for p in curve], NORM_KEV)
            if abs(norm - 1.0) > 1e-3:
                raise SystemExit("готовый ряд %s не нормирован на 661.657 кэВ: %.6f" % (mat, norm))
            cur.executemany("insert into scint_electron_light_yield values (?,?,?)",
                            [(mat, e, y) for e, y in curve])
            xs = [p[0] for p in curve]
            ys = [p[1] for p in curve]
            print("%-8s готовый ряд %s: %d узлов; 3 кэВ %.3f, 10 кэВ %.3f, 60 кэВ %.3f, 100 кэВ %.3f, 3 МэВ %.3f"
                  % (mat, fname, len(curve), interp_loglog(xs, ys, 3), interp_loglog(xs, ys, 10),
                     interp_loglog(xs, ys, 60), interp_loglog(xs, ys, 100), interp_loglog(xs, ys, 3000)))

    for row in cur.execute(
            "select material, count(*), min(energy_kev), max(energy_kev) "
            "from scint_electron_light_yield group by material"):
        print("в базе:", row)


if __name__ == "__main__":
    main()
