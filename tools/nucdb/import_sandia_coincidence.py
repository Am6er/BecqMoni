# -*- coding: utf-8 -*-
"""
Втягивает в nucdb.sqlite гамма-совпадения из `sandia.decay.xml` — файла
библиотеки распада SandiaDecay, что едет с InterSpec.

Зачем. Для поправки на каскадное суммирование нужно знать, какие две гаммы
вылетают вместе и с какой вероятностью. У нас есть схемы распада ENSDF
(`ensdf_levels`, `ensdf_gammas`), но к конечному уровню там привязано **93.4 %**
переходов, а по **5283** гаммам привязки нет вовсе — каскад по ним не собрать.
У Sandia связи уже посчитаны и обкатаны в чужом приложении.

⚠ Прежде здесь стояло «78.3 % и 5038 гамм» — числа ДО починки разбора номера
уровня (~~`W17`~~, 08.08.2026), пережившие её на месяц; поймано 10.09.2026
(полоса П15) сверкой с базой. Довод в пользу Sandia от этого не слабеет: 5283
непривязанных остаются, и 4235 из них — гаммы без предшествующей записи уровня
(в основном линии осколков спонтанного деления, где схемы нет вовсе).

Формат. Внутри `<transition>` каждая гамма может нести детей
`<coincidentGamma id intensity>`; `id` указывает на другую гамму ТОГО ЖЕ
перехода:

    <transition branchRatio="1" child="Ni60" mode="b-" parent="Co60">
        <gamma energy="1173.228" intensity="0.9985">
            <coincidentGamma id="3" intensity="0.99987"/>
        </gamma>
        <gamma energy="1332.492" id="3" intensity="0.999826"/>
    </transition>

Три вещи, которые надо знать, прежде чем этим пользоваться:

1. **Доля условна по той линии, которая её несёт.** Запись выше читается как
   P(1332.492 | 1173.228) = 0.99987. Обратной записи в файле НЕТ: пара хранится
   один раз (проверено — встречных пар ноль из 334 382). Обратная условная
   считается сама: P(A|B) = P(B|A)·I_A/I_B, поэтому оба выхода сложены в ту же
   строку и таблица самодостаточна.

2. **Интенсивность внутри перехода, а не на распад.** Умножаем на
   `branchRatio` перехода и складываем по переходам родителя — тогда получается
   процент на распад, как в `decay_radiations`.

3. **Метастабильные у Sandia — отдельные нуклиды, и с нашими они не сходятся.**
   У Cs-137 у них нет ни одной значимой гаммы: 661.657 принадлежит Ba-137m,
   который стоит следом в цепочке. У нас всё сложено на 137CS, а под 137BA в
   `decay_radiations` нет вообще ни строки. Наш `l_seqno` — это НОМЕР УРОВНЯ
   в схеме NuclideMaster, а не порядковый номер изомера: значения доходят до
   200, и порядковый номер Sandia лежит отдельным полем `isomer`.

   ⚠ **Вывод «ни один из 418 изомеров не сошёлся» был НЕВЕРЕН (D11,
   09.08.2026).** Сверка делалась по БАЗОВОМУ имени (`108AG`), а изомер лежит
   в `nuclides` отдельной строкой С СУФФИКСОМ — `108AGm`, `234PAm1`. По
   полному имени находятся 236 изомеров из 418, и номер берётся у них
   ГОТОВЫМ, а не вычисляется. Остальные 182 — нуклиды, которых у нас нет
   вовсе; им `l_seqno` остаётся `null`, потому что нашей нумерации для этого
   состояния не существует, а придумывать её нельзя: на ней держится вся
   привязка линий.

Отсечка и укладка. Берём пары, где обе линии дают не меньше 0.1 % на распад, а
доля совпадения не меньше 0.1 %; ключи `--min-intensity=` / `--min-fraction=`
(`D10`) меняют это, не трогая исходник, умолчания прежние.

⚠ **«Без отсечки база пухнет на 20 МБ» — число, снятое 10.09.2026 (П15):** оно
мерилось ДО укладки целыми, а на сегодняшней укладке полное снятие отсечки стоит
**+6.55 МБ**. Отброшено при этом 196 177 пар из 324 606 различных, и они несут
**0.241 %** веса совпадений (Σ I₁·min(f,1) — число совпадающих пар на 100
распадов). Сетку считает `tools/nucdb/coincidence_cutoff.py`, он ничего не пишет.

⛔ **В поставке есть доли БОЛЬШЕ ЕДИНИЦЫ** — 1820 пар базы у 99 родителей,
максимум 205 835 (`Er151m`); подробности и последствия — `database/scheme.md`,
§8 «Ловушки». Отсечка их не убирает: она нижняя.

Дальше числа
уложены целыми (энергия в тысячных кэВ, доли в миллионных) и выходы линий
вынесены в отдельную таблицу — иначе `REAL` по восемь байт на поле раздувает
128 429 строк до +9.5 МБ вместо +3.5 МБ. Округление энергии до 0.001 кэВ
задевает 124 линии из 109 743 и на 0.0005 кэВ — против лучшей ПШПВ германия в
полкэВ это ничто. Читать полагается через представления `v_gamma_coincidence` и
`v_gamma_coincidence_line`, где кэВ и проценты возвращены на место.

Запуск:

    python tools/nucdb/import_sandia_coincidence.py BecquerelMonitor/nucdb.sqlite \
        "<InterSpec>/data/sandia.decay.xml" [--apply]

Без --apply выполняется проверка на копии базы в памяти.

Источник — InterSpec / SandiaDecay, Sandia National Laboratories (NTESS),
LGPL v2.1; разбор поставки — `tools/interspec/README.md`.
"""

import os
import re
import sqlite3
import sys

import pieces
import xml.etree.ElementTree as ET
from collections import defaultdict

# T137: cp1251-консоль не роняет печать знаков вне неё (⛔, →, σ): приговор кодом важнее вида.
for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(encoding='utf-8', errors='replace')
    except (AttributeError, ValueError):  # поток подменён (StringIO) или закрыт
        pass

NS = "{sandia.decay.xsd}"

#: Минимальный выход линии, % на распад родителя.
MIN_INTENSITY = 0.1
#: Минимальная доля совпадения.
MIN_FRACTION = 0.001

ELEMENT = re.compile(r"^([A-Za-z]+)(\d+)(m\d*)?$")


def mkev(energy):
    """Энергия в тысячных кэВ."""
    return int(round(energy * 1000.0))


def ppm(fraction):
    """Доля в миллионных."""
    return int(round(fraction * 1.0e6))


def to_nucid(symbol):
    """`Ba137m` -> `('137BA', 1, '137BAm')`; `Co60` -> `('60CO', 0, '60CO')`.

    Второе — порядковый номер изомера У SANDIA, а не наш `l_seqno`; см. шапку.
    Третье — наш `nucid` ВМЕСТЕ С СУФФИКСОМ состояния: изомер лежит в
    `nuclides` отдельной строкой (`108AGm`, `234PAm1`), и искать его по
    базовому имени бессмысленно — на этом и споткнулась первая версия (D11).
    Возвращает `(None, None, None)`, если символ не разбирается (нейтрон `n1`
    и прочая экзотика).
    """
    m = ELEMENT.match(symbol or "")
    if not m:
        return None, None, None
    el, mass, iso = m.group(1), m.group(2), m.group(3)
    isomer = 0
    if iso:
        isomer = int(iso[1:]) if len(iso) > 1 else 1
    base = "%s%s" % (mass, el.upper())
    return base, isomer, base + (iso or "")


def collect(xml_path):
    """Собирает пары совпадений по всем переходам, приводя выходы к % на распад.

    Возвращает `{символ Sandia: {(E1, E2): [доля, I1, I2]}}`. Складывание по
    переходам одного родителя нужно потому, что одна и та же линия может идти
    из нескольких ветвей распада.
    """
    root = ET.parse(xml_path).getroot()

    lines = defaultdict(lambda: defaultdict(float))   # символ -> энергия -> I, %
    pairs = defaultdict(dict)                         # символ -> (E1,E2) -> доля

    for tr in root.iter(NS + "transition"):
        parent = tr.get("parent")
        try:
            br = float(tr.get("branchRatio") or 0.0)
        except ValueError:
            continue
        if not parent or br <= 0.0:
            continue

        gammas = [g for g in tr if g.tag == NS + "gamma"]
        if not gammas:
            continue

        by_id = {g.get("id"): g for g in gammas if g.get("id")}

        for g in gammas:
            energy = float(g.get("energy"))
            lines[parent][energy] += 100.0 * float(g.get("intensity")) * br

        for g in gammas:
            energy = float(g.get("energy"))
            for c in g:
                if c.tag != NS + "coincidentGamma":
                    continue
                other = by_id.get(c.get("id"))
                if other is None:
                    continue
                key = (energy, float(other.get("energy")))
                fraction = float(c.get("intensity"))
                # У одного родителя пара может встретиться в двух ветвях —
                # берём наибольшую долю, складывать вероятности нельзя.
                if fraction > pairs[parent].get(key, 0.0):
                    pairs[parent][key] = fraction

    return lines, pairs


def main():
    # `D10`: отсечка задаётся ключами, а не правкой исходника. Умолчания — те
    # же, что и были (0.1 % и 0.001), поэтому команда без ключей воспроизводит
    # сегодняшнюю базу до строки. Чего стоит их опустить, считает
    # `tools/nucdb/coincidence_cutoff.py` — он не пишет ничего.
    global MIN_INTENSITY, MIN_FRACTION
    plain = []
    apply = False
    for a in sys.argv[1:]:
        if a.startswith("--min-intensity="):
            MIN_INTENSITY = float(a[16:])
        elif a.startswith("--min-fraction="):
            MIN_FRACTION = float(a[15:])
        elif a == "--apply":
            apply = True
        elif a.startswith("--"):
            sys.exit("неизвестный ключ %s" % a)
        else:
            plain.append(a)
    if len(plain) != 2:
        sys.exit("usage: import_sandia_coincidence.py <nucdb.sqlite> <sandia.decay.xml>"
                 " [--min-intensity=%] [--min-fraction=доля] [--apply]")

    db_path, xml_path = plain[0], plain[1]
    if not os.path.isfile(xml_path):
        sys.exit("нет файла %s" % xml_path)
    print("отсечка: выход линии >= %g %% на распад, доля совпадения >= %g"
          % (MIN_INTENSITY, MIN_FRACTION))

    lines, pairs = collect(xml_path)
    with pieces.import_database(db_path, apply, vacuum=True) as db:
        import_data(db, lines, pairs)
    if apply:
        print("размер базы: %.2f МБ" % (os.path.getsize(db_path) / 1e6))
    else:
        print("Проверена копия в памяти. Для записи требуется --apply.")


def import_data(db, lines, pairs):
    pieces.apply_schema(db, """
        drop view  if exists v_gamma_coincidence;
        drop view  if exists v_gamma_coincidence_line;
        drop table if exists gamma_coincidence;
        drop table if exists gamma_coincidence_line;
        drop table if exists gamma_coincidence_parent;

        create table gamma_coincidence_parent (
            id            integer primary key,
            sandia_symbol text not null,   -- как зовут родителя у Sandia: Co60, Ba137m
            nucid         text,            -- 60CO, 137BA (null, если символ не разобран)
            isomer        integer,         -- порядковый номер изомера У SANDIA: 0, 1, 2...
            l_seqno       integer          -- наш номер уровня; заполнен только у isomer = 0
        );

        -- Выходы линий, участвующих в совпадениях. Вынесены сюда, чтобы не
        -- дублировать их в каждой паре: 43 231 строка против 256 858 значений.
        create table gamma_coincidence_line (
            parent_id     integer not null,
            energy_mkev   integer not null,  -- энергия в тысячных кэВ
            intensity_ppm integer not null   -- выход, миллионных доли на распад родителя
        );

        -- P(coinc_energy | energy) = fraction. Обратная условная считается сама:
        --   P(energy | coinc_energy) = fraction * I(energy) / I(coinc_energy),
        -- выходы обеих линий лежат в gamma_coincidence_line.
        create table gamma_coincidence (
            parent_id         integer not null,
            energy_mkev       integer not null,
            coinc_energy_mkev integer not null,
            fraction_ppm      integer not null  -- доля совпадения, миллионных
        );

        create view v_gamma_coincidence as
            select p.nucid, p.isomer, p.l_seqno, p.sandia_symbol,
                   c.energy_mkev/1000.0       as energy_kev,
                   c.coinc_energy_mkev/1000.0 as coinc_energy_kev,
                   c.fraction_ppm/1.0e6       as fraction
              from gamma_coincidence c
              join gamma_coincidence_parent p on p.id = c.parent_id;

        create view v_gamma_coincidence_line as
            select p.nucid, p.isomer, p.l_seqno, p.sandia_symbol,
                   l.energy_mkev/1000.0     as energy_kev,
                   l.intensity_ppm/1.0e4    as intensity_pct
              from gamma_coincidence_line l
              join gamma_coincidence_parent p on p.id = l.parent_id;
    """)

    n_pairs = n_lines = n_parents = n_unmapped = 0
    # ⛔ Доли БОЛЬШЕ ЕДИНИЦЫ в поставке (найдено 10.09.2026, полоса П15).
    # Условная вероятность больше единицы невозможна, а в `sandia.decay.xml`
    # такие стоят дословно — до 205 835 у `Er151m`. Отсечка их не убирает: она
    # нижняя. Приложение зажимает их в единицу молча
    # (`FsaCascadeSummer.SurviveAll`), то есть выносит линию из пика по
    # максимуму, и узнать об этом было неоткуда. Счётчик — чтобы узнать.
    n_over_one = 0
    over_one_parents = set()
    worst_over_one = (0.0, None, 0.0, 0.0)
    n_isomer_linked = n_isomer_unlinked = 0
    dropped = 0
    parent_id = 0
    # Наши номера уровней по ПОЛНОМУ имени состояния — читаются один раз.
    our_levels = {n: s for n, s in db.execute(
        "select nucid, l_seqno from nuclides where l_seqno is not null")}
    for symbol in sorted(pairs):
        kept = []
        for (e1, e2), fraction in pairs[symbol].items():
            i1 = lines[symbol].get(e1, 0.0)
            i2 = lines[symbol].get(e2, 0.0)
            if (fraction < MIN_FRACTION
                    or i1 < MIN_INTENSITY or i2 < MIN_INTENSITY):
                dropped += 1
                continue
            kept.append((e1, e2, fraction, i1, i2))
            # ⚠ Судим по ТОМУ, ЧТО ЛЯЖЕТ В БАЗУ, а не по исходному числу:
            # `ppm()` округляет, и 36 пар с долей 1.0000004 дают ровно
            # 1 000 000 миллионных — то есть в базе они единица и никакой
            # ловушки не образуют. Пока счётчик считал `fraction > 1.0`, он
            # печатал 1856/105 против 1820/99 в базе, и два верных числа
            # выглядели расхождением (поймано 10.09.2026 сверкой с базой).
            if ppm(fraction) > 1000000:
                n_over_one += 1
                over_one_parents.add(symbol)
                if fraction > worst_over_one[0]:
                    worst_over_one = (fraction, symbol, e1, e2)
        if not kept:
            continue

        parent_id += 1
        n_parents += 1
        nucid, isomer, state_nucid = to_nucid(symbol)
        if nucid is None:
            n_unmapped += 1
        # `l_seqno` у основного состояния — ноль; у изомера берётся ГОТОВЫМ из
        # `nuclides` по имени С СУФФИКСОМ (`108AGm`), а не вычисляется. Если
        # такой строки у нас нет, остаётся null: нашей нумерации для этого
        # состояния не существует, и придумывать её нельзя (D11).
        if isomer == 0:
            l_seqno = 0
        else:
            l_seqno = our_levels.get(state_nucid)
            if l_seqno is None:
                n_isomer_unlinked += 1
            else:
                n_isomer_linked += 1
        db.execute("insert into gamma_coincidence_parent values (?,?,?,?,?)",
                   (parent_id, symbol, nucid, isomer, l_seqno))
        db.executemany("insert into gamma_coincidence values (?,?,?,?)",
                       [(parent_id, mkev(e1), mkev(e2), ppm(f))
                        for e1, e2, f, _, _ in sorted(kept)])
        n_pairs += len(kept)

        involved = {}
        for e1, e2, _, i1, i2 in kept:
            involved[e1] = i1
            involved[e2] = i2
        db.executemany("insert into gamma_coincidence_line values (?,?,?)",
                       [(parent_id, mkev(e), ppm(0.01 * i))
                        for e, i in sorted(involved.items())])
        n_lines += len(involved)

    # Указатели: на родителях (их 1643, он ничего не стоит) и на parent_id
    # обеих больших таблиц.
    #
    # Прежде на самих парах указателя нарочно не было — довод «весит два
    # мегабайта, а таблицы всё равно грузятся в память целиком» оказался
    # НЕВЕРЕН: `FsaCascadeSummer` спрашивает их через представления с фильтром
    # по нуклиду, план запроса был `SCAN` — полный проход на КАЖДЫЙ нуклид
    # библиотеки, 9.2 мс на пары и 2.9 мс на линии, ≈0.36 с на библиотеке из
    # тридцати. С указателем план стал `SEARCH` (T22, 08.08.2026); цена — 1.6 МБ
    # на базу.
    db.execute("create index ix_gamma_coincidence_parent"
               " on gamma_coincidence_parent(nucid, l_seqno)")
    db.execute("create index ix_gamma_coincidence_parent_id"
               " on gamma_coincidence(parent_id)")
    db.execute("create index ix_gamma_coincidence_line_parent_id"
               " on gamma_coincidence_line(parent_id)")
    # Сколько родителей нашлось в нашей ядерной части — это не проверка данных,
    # а мера того, насколько таблицей вообще можно пользоваться через nucid.
    known = db.execute(
        "select count(*) from gamma_coincidence_parent p"
        " where p.isomer = 0 and exists (select 1 from nuclides n"
        "               where n.nucid = p.nucid and n.l_seqno = 0)"
    ).fetchone()[0]
    ground = db.execute("select count(*) from gamma_coincidence_parent"
                        " where isomer = 0").fetchone()[0]

    print("совпадения: %d пар и %d линий у %d родителей (отброшено по отсечке %d)"
          % (n_pairs, n_lines, n_parents, dropped))
    print("основных состояний %d, из них есть в nuclides %d; изомеров %d"
          " — привязано к нашей нумерации %d, нуклида нет у нас у %d;"
          " символ не разобран у %d"
          % (ground, known, n_parents - ground, n_isomer_linked,
             n_isomer_unlinked, n_unmapped))
    if n_over_one:
        print("⛔ ДОЛЯ БОЛЬШЕ ЕДИНИЦЫ у %d пар (%.2f %%) и %d родителей —"
              " дефект поставки, не разбора: числа взяты из XML дословно."
              " Худшее: %s %.3f + %.3f, доля %g."
              % (n_over_one, 100.0 * n_over_one / max(1, n_pairs),
                 len(over_one_parents), worst_over_one[1], worst_over_one[2],
                 worst_over_one[3], worst_over_one[0]))
        print("   Приложение зажимает их в единицу молча"
              " (FsaCascadeSummer.SurviveAll) — то есть выносит линию из пика"
              " по максимуму. Подробности: database/scheme.md, §8 «Ловушки».")


if __name__ == "__main__":
    main()
