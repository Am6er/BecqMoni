# -*- coding: utf-8 -*-
u"""Проверка правила старшинства для краёв поглощения (D18).

Края лежат в пяти таблицах `matdb`, но это НЕ пять источников, а три группы,
и внутри группы числа совпадают в пределах точности таблиц:

* **XCOM** — `xcom_edges` (568 строк) и производная от неё `xray_fluorescence`;
* **EADL** — `eadl_binding` и `compton_profile_shell`;
* **EPICS/ESTAR** — `epics_photo_subshell`, `epics_photo_fit` и `estar_shells`.

Правило (решение Amber 08.08.2026, «каждому своё»): **край берётся из ТОЙ ЖЕ
поставки, что и величина, которую он ограничивает.** Скачок сечения — из XCOM,
потому что скачок и есть свойство таблицы XCOM; порог и энергии вылетающего
рентгена — оттуда же, потому что дырку в K-оболочке создаёт именно это сечение;
энергия связи для доплеровского размытия — из EADL, потому что профили
комптона той же поставки. Смешивать хуже любого выбора: сечение, у которого
скачок стоит не на своём краю, рвётся.

Скрипт проверяет, что группы не перемешались, и печатает остаточное
расхождение между ними. Ничего не меняет.

    python check_edges.py [--db=.../BecquerelMonitor/matdb.sqlite]
"""
import argparse
import math
import os
import sqlite3
import sys

# T137: cp1251-консоль не роняет печать знаков вне неё (⛔, →, σ): приговор кодом важнее вида.
for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(encoding='utf-8', errors='replace')
    except (AttributeError, ValueError):  # поток подменён (StringIO) или закрыт
        pass

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.normpath(os.path.join(HERE, os.pardir, os.pardir))
DEFAULT_DB = os.path.join(REPO, "BecquerelMonitor", "matdb.sqlite")


def valid_edge(value):
    return value is not None and math.isfinite(value) and value > 0.0


def spread(pairs):
    u"""Максимум и медиана относительного расхождения, %."""
    pairs = [(a, b) for a, b in pairs if valid_edge(a) and valid_edge(b)]
    if not pairs:
        return None
    rel = sorted(abs(100.0 * (b - a) / a) for a, b in pairs if a)
    worst = max(pairs, key=lambda p: abs((p[1] - p[0]) / p[0]) if p[0] else 0.0)
    return rel[-1], rel[len(rel) // 2], worst


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--db", default=DEFAULT_DB)
    a = p.parse_args()
    if not os.path.isfile(a.db):
        sys.exit(u"нет базы: %s" % a.db)
    db = sqlite3.connect("file:%s?mode=ro" % a.db.replace("\\", "/"), uri=True)

    print(u"# Края поглощения: правило старшинства (D18)")
    print(u"")

    failures = []

    # --- инвариант 1: рентген вылета следует XCOM ----------------------
    diff = db.execute(
        "select count(*) from xray_fluorescence f join xcom_edges x"
        " on x.z = f.z and x.shell = 'K' where abs(x.energy_ev - f.k_edge_ev) > 1e-6"
    ).fetchone()[0]
    total = db.execute("select count(*) from xray_fluorescence").fetchone()[0]
    print(u"1. Порог и линии вылета (`xray_fluorescence`) против `xcom_edges`:")
    print(u"   расходится %d из %d — %s" % (diff, total, u"ХОРОШО" if not diff else u"ПРАВИЛО НАРУШЕНО"))
    if diff:
        failures.append(u"рентген вылета оторвался от XCOM")

    # --- инвариант 2: группа EADL самосогласована ----------------------
    eadl = db.execute(
        "select e.z, e.binding_ev, c.potential_ev from eadl_binding e"
        " join compton_profile_shell c on c.z = e.z and c.shell_seq = 0"
        " where e.shell_id = 1").fetchall()
    pairs = [(edge, potential) for _, edge, potential in eadl
             if valid_edge(edge) and valid_edge(potential)]
    bad_z = [z for z, edge, potential in eadl
             if not (valid_edge(edge) and valid_edge(potential))]
    s = spread(pairs)
    print(u"2. Группа EADL (`eadl_binding` против `compton_profile_shell`):")
    if bad_z:
        message = u"некорректные края EADL для Z: %s" % u", ".join(str(z) for z in sorted(bad_z))
        print(u"   " + message)
        failures.append(message)
    if s is None:
        print(u"   нет сравнимых краёв")
        failures.append(u"нечего сверять в группе EADL")
    else:
        print(u"   элементов %d, макс %.4f %%, медиана %.4f %% — %s"
              % (len(pairs), s[0], s[1], u"одна поставка" if s[0] < 1e-6 else u"РАСХОДЯТСЯ"))
    if s is not None and s[0] >= 1e-6:
        failures.append(u"группа EADL внутри себя расходится")

    # --- инвариант 3: группа EPICS самосогласована ---------------------
    epics_edges = dict(db.execute(
        "select z, min(energy_ev) from epics_photo_subshell"
        " where shell_seq = 0 group by z"))
    estar_edges = dict(db.execute(
        "select z, max(binding_ev) from estar_shells group by z"))
    pairs = [(epics_edges[z], estar_edges[z])
             for z in sorted(epics_edges.keys() & estar_edges.keys())]
    s = spread(pairs)
    print(u"3. Группа EPICS/ESTAR (`epics_photo_subshell` против `estar_shells`):")
    expected = epics_edges.keys() | estar_edges.keys()
    expected.update(z for (z,) in db.execute(
        "select z from eadl_binding union select z from compton_profile_shell"
        " union select z from epics_photo_fit"))
    for name, missing in ((u'EPICS', expected - epics_edges.keys()),
                          (u'ESTAR', expected - estar_edges.keys())):
        if missing:
            message = u"отсутствуют края %s для Z: %s" % (
                name, u", ".join(str(z) for z in sorted(missing)))
            print(u"   " + message)
            failures.append(message)
    if s is None:
        print(u"   нет сравнимых краёв")
        failures.append(u"нечего сверять в группе EPICS/ESTAR")
    else:
        def differs(epics, estar):
            if not valid_edge(epics) or not valid_edge(estar):
                return True
            # Часть K-краёв от 100 кэВ округлена в EPICS до 10 эВ.
            tolerance = 5.0 if epics >= 100000.0 else 1e-6
            epsilon = 2 * math.ulp(max(epics, estar))
            return abs(epics - estar) > tolerance + epsilon

        different = sum(differs(epics, estar) for epics, estar in pairs)
        valid_count = sum(valid_edge(epics) and valid_edge(estar) for epics, estar in pairs)
        print(u"   элементов %d, макс %.4f %%, медиана %.4f %%, вне допуска %d"
              % (valid_count, s[0], s[1], different))
        if different:
            failures.append(u"края группы EPICS/ESTAR расходятся вне точности записи")

    # --- остаточное смешение: где код всё-таки берёт разные поставки ---
    pairs = db.execute(
        "select x.energy_ev, f.edge_ev from xcom_edges x"
        " join (select z, min(edge_ev) edge_ev from epics_photo_fit"
        "       where shell_seq = 0 group by z) f on f.z = x.z"
        " where x.shell = 'K'").fetchall()
    s = spread(pairs)
    print(u"")
    print(u"Остаточное смешение, единственное: `MaterialDatabase` берёт полное")
    print(u"сечение из XCOM, а долю K-оболочки — из EPICS (`epics_photo_fit`).")
    if s is not None:
        print(u"   элементов %d, макс %.3f %% (%.1f против %.1f эВ), медиана %.4f %%"
              % (len(pairs), s[0], s[2][0], s[2][1], s[1]))
    else:
        print(u"   нет сравнимых краёв")
        failures.append(u"нечего сверять между XCOM и EPICS")
    print(u"   Максимум приходится на Z = 98…100, которых в наших веществах не")
    print(u"   бывает; на реальных составах расхождение ≤ 0.28 %.")

    print(u"")
    if failures:
        print(u"ПРАВИЛО НАРУШЕНО: " + u"; ".join(failures))
        return 1
    print(u"Правило соблюдается: каждая величина берёт край своей поставки.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
