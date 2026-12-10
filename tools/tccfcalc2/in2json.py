# -*- coding: utf-8 -*-
u"""
Перевод геометрии `.in` в json для `TCCFCALC_Prepare_Json` новой DLL ЛСРМ.

Зачем: через `tccfcalc.in` НЕДОСТУПНА половина ключей расчёта — `useEPDL97`,
`useGLECS`, `calc_electron_real`, все пороги и параметры спектра читаются
только из json, и умолчания у EPDL97/GLECS — `false` (разобрано 08.08.2026,
см. [README.md](README.md) §13.3, §13.5). Единственный способ включить
связанный комптон и форм-фактор Рэлея — этот путь.

Схема json восстановлена из самой DLL и проверена прогоном: json, собранный
отсюда из `Nano16Pro_tube.in`, даёт `Prepare_Json -> 0`, отчёт печатает ту же
геометрию до знака, эффективность сходится с `.in`-прогоном в пределах шума.

Что важно знать:

* узел `Source` ОБЯЗАТЕЛЕН (без него код 18);
* узел `ContainerSource` (ячейки произвольной формы) в 2.10.1844 **мёртв** —
  при наличии `Source` он не разбирается вовсе, мусор в нём проходит с кодом 0.
  Поэтому здесь его нет;
* зерно ГСЧ через json НЕ задаётся: `Prepare_Json` принимает только два слова,
  шестого (зерна) у него нет. Хотите воспроизводимость — считайте через `.in`
  и `--seed`;
* имена ключей геометрии те же, что в `.in`, но БЕЗ префиксов
  `DS_`/`DC_`/`SC_`/`SM_`.

    python in2json.py <геометрия.in> <выход.json> --nuclide=A,Z,M [ключ=значение ...]

Ключи в конце — блок `CalculationParameters`, например `useGLECS=true`
`calc_full_eff=true` `threads_number=1`.
"""
import argparse
import io
import json
import math
import os
import re
import sys

# Наше расширение формата (`DS_CrystalBox*`) ни та ни другая DLL не видит.
IGNORED_PREFIX = "DS_CrystalBox"

DET_GEOM = {
    "SCINTILLATOR": ("DS_", [
        "CrystalDiameter", "CrystalHeight",
        "CrystalFrontReflectorThickness", "CrystalSideReflectorThickness",
        "CrystalFrontCladdingThickness", "CrystalSideCladdingThickness",
        "DetectorMountingThickness",
        "DetectorFrontPackagingThickness", "DetectorSidePackagingThickness",
        "DetectorFrontCapThickness", "DetectorSideCapThickness",
    ]),
    "COAXIAL": ("DC_", [
        "CrystalDiameter", "CrystalHeight",
        "CrystalHoleDiameter", "CrystalHoleHeight",
        "CrystalFrontDeadLayer", "CrystalSideDeadLayer", "CrystalBackDeadLayer",
        "CrystalHoleBottomDeadLayer", "CrystalHoleSideDeadLayer",
        "CrystalSideCladdingThickness", "CapToCrystalDistance",
        "DetectorCapDiameter", "DetectorCapFrontThickness",
        "DetectorCapSideThickness", "DetectorCapBackThickness",
        "DetectorMountingThickness", "BevelLength",
    ]),
}

# Узел материала, имя в файле и размеры, при которых этот слой участвует в расчёте.
DET_MAT = {
    "SCINTILLATOR": [
        ("Crystal", "Crystal", ("CrystalHeight",)),
        ("CrystalCladding", "CrystalCladding", ("CrystalFrontCladdingThickness", "CrystalSideCladdingThickness")),
        ("CrystalReflector", "CrystalReflector", ("CrystalFrontReflectorThickness", "CrystalSideReflectorThickness")),
        ("DetectorPackaging", "DetectorPackaging", ("DetectorFrontPackagingThickness", "DetectorSidePackagingThickness")),
        ("DetectorCap", "DetectorCap", ("DetectorFrontCapThickness", "DetectorSideCapThickness")),
    ],
    "COAXIAL": [
        ("Crystal", "Crystal", ("CrystalHeight",)),
        ("CrystalSideCladding", "CrystalSideCladding", ("CrystalSideCladdingThickness",)),
        ("CrystalMounting", "CrystalMounting", ("DetectorMountingThickness",)),
        ("DetectorCap", "DetectorCap", ("DetectorCapSideThickness", "DetectorCapBackThickness")),
        ("DetectorCapFront", "DetectorCap", ("DetectorCapFrontThickness",)),
        ("Vacuum", "Vacuum", ("CapToCrystalDistance",)),
    ],
}

SRC_GEOM = {
    "POINT": ("", ["pdistance", "prho"]),
    "CYLINDER": ("SC_", ["BeakerToDetectorFrontDistance", "BeakerDiameter",
                         "BeakerHeight", "BeakerSideWallThickness",
                         "BeakerEndWallThickness", "SourceHeight"]),
    "MARINELLI": ("SM_", ["BeakerToDetectorFrontDistance", "BeakerDiameter",
                          "BeakerHeight", "BeakerHoleDiameter",
                          "BeakerHoleHeight", "BeakerSideThickness",
                          "BeakerEndWallThickness", "BeakerHoleSideThickness",
                          "BeakerHoleEndWallThickness", "SourceHeight"]),
}

SRC_MAT_PREFIX = {"POINT": "SC_", "CYLINDER": "SC_", "MARINELLI": "SM_"}
SRC_MAT = [("Wall", "Wall"), ("Source", "Source"), ("EmptySpace", "EmptySpace")]


def read_in(path):
    u"""Ключ -> строка значения. Единицы («cm») отбрасываются."""
    out = {}
    with io.open(path, encoding="latin-1") as f:
        for line in f:
            line = line.split("//")[0]
            m = re.match(r"^\s*([A-Za-z_][A-Za-z0-9_\[\].]*)\s*=\s*(.+?)\s*$", line)
            if not m:
                continue
            key, value = m.group(1), m.group(2)
            if key.startswith(IGNORED_PREFIX):
                continue
            out[key] = value.split()[0] if value.split() else value
    return out


def num(cfg, key, default=None):
    if key not in cfg:
        if default is None:
            raise KeyError(u"нет ключа %s" % key)
        return default
    return float(cfg[key])


def material_number(cfg, key):
    try:
        value = float(cfg[key])
    except ValueError:
        raise ValueError(f"{key}: ожидалось число") from None
    if not math.isfinite(value):
        raise ValueError(f"{key}: ожидалось конечное число")
    return value


def material(cfg, prefix, name):
    u"""Собрать узел вещества. Имена счётчика и типа долей в поставке ЛСРМ
    не единообразны — `DS_FractionTypeReflector` против
    `DS_FractionTypeCrystalReflector`, `DC_nVacuum` против `..._nVacuumElements`,
    поэтому берём первое попавшееся из списка кандидатов."""
    count_key = prefix + "n" + name + "Elements"
    alternative_count = prefix + "n" + name
    density_key = prefix + "Ro" + name
    fraction_types = (prefix + "FractionType" + name,
                      prefix + "FractionType" + name.replace("Crystal", ""))
    element_fields = (prefix + "Z" + name + "[", prefix + "Fractions" + name + "[")
    found_count = next((key for key in (count_key, alternative_count) if key in cfg), None)
    if found_count is None:
        reason = "нет числа элементов: " + count_key
        if density_key in cfg or any(key in cfg for key in fraction_types) or any(
                key.startswith(element_fields) for key in cfg):
            raise ValueError(reason)
        raise KeyError(reason)
    size = material_number(cfg, found_count)
    if not size.is_integer() or size <= 0.0:
        raise ValueError(f"{found_count}: ожидалось положительное целое число элементов")
    count = int(size)
    if density_key not in cfg:
        raise ValueError("нет плотности вещества: " + density_key)
    rho = material_number(cfg, density_key)
    ftype = next((cfg[key] for key in fraction_types if key in cfg), "MASS")
    elements = []
    for i in range(count):
        z_key = "%sZ%s[%d]" % (prefix, name, i)
        fraction_key = "%sFractions%s[%d]" % (prefix, name, i)
        if z_key not in cfg or fraction_key not in cfg:
            raise ValueError(u"неполный состав вещества %s%s: нужен %s" % (
                prefix, name, z_key if z_key not in cfg else fraction_key))
        z = material_number(cfg, z_key)
        if not z.is_integer():
            raise ValueError(f"{z_key}: ожидался целый атомный номер")
        frac = material_number(cfg, fraction_key)
        elements.append({"z": int(z), "frac": frac})
    return {"rho": rho, "fraction_type": ftype, "elements": elements}


def convert(in_path, params=None, nuclide=None):
    if nuclide is None:
        raise ValueError(u"укажите нуклид (A,Z,M) явно")
    cfg = read_in(in_path)
    det_type = cfg.get("DetectorType", "SCINTILLATOR").strip()
    src_type = cfg.get("SourceType", "CYLINDER").strip()
    if det_type not in DET_GEOM:
        raise ValueError(u"тип детектора %s не поддержан" % det_type)
    if src_type not in SRC_GEOM:
        raise ValueError(u"тип пробы %s не поддержан" % src_type)

    dprefix, dkeys = DET_GEOM[det_type]
    # Слои, которых нет в старых файлах, — нулевые: это та же геометрия,
    # которую читала старая DLL (см. NEW_KEYS в run_tccf2.py).
    dgeom = dict((k, num(cfg, dprefix + k, 0.0)) for k in dkeys)
    dmat = {}
    for node, name, dimensions in DET_MAT[det_type]:
        try:
            dmat[node] = material(cfg, dprefix, name)
        except KeyError as exc:
            if any(dgeom[key] != 0.0 for key in dimensions):
                raise ValueError(exc.args[0]) from None
            # Слой нулевой толщины, но узел материала нужен формату.
            dmat[node] = {"rho": 2.7, "fraction_type": "MASS",
                          "elements": [{"z": 13, "frac": 1.0}]}

    sprefix, skeys = SRC_GEOM[src_type]
    sgeom = dict((k, num(cfg, sprefix + k, 0.0)) for k in skeys)
    source_layers = {
        "Source": sgeom.get("SourceHeight", 0.0) != 0.0,
        "Wall": any(value != 0.0 for key, value in sgeom.items()
                    if key.startswith("Beaker") and key.endswith("Thickness")),
    }
    smat = {}
    for node, name in SRC_MAT:
        try:
            smat[node] = material(cfg, SRC_MAT_PREFIX[src_type], name)
        except KeyError as exc:
            if source_layers.get(node, False):
                raise ValueError(exc.args[0]) from None
            smat[node] = {"rho": 0.001205, "fraction_type": "MASS",
                          "elements": [{"z": 7, "frac": 0.78},
                                       {"z": 8, "frac": 0.22}]}

    doc = {
        "Nuclide": {"a": nuclide[0], "z": nuclide[1], "m": nuclide[2]},
        "Detector": {"Type": det_type, "Geometry": dgeom, "Material": dmat},
        "Source": {"Type": src_type, "Geometry": sgeom, "Material": smat},
    }
    if params:
        doc["CalculationParameters"] = dict(params)
    return doc


def parse_nuclide(value):
    try:
        mass, z, isomer = map(int, value.split(","))
    except ValueError:
        raise argparse.ArgumentTypeError("нуклид задаётся тремя целыми числами A,Z,M")
    if not 1 <= z <= 118 or mass < z or isomer < 0:
        raise argparse.ArgumentTypeError("недопустимые A,Z,M")
    return mass, z, isomer


def main():
    parser = argparse.ArgumentParser(description="Перевод геометрии .in в JSON для Prepare_Json.")
    parser.add_argument("geometry")
    parser.add_argument("output")
    parser.add_argument("--nuclide", type=parse_nuclide, required=True, metavar="A,Z,M")
    parser.add_argument("parameters", nargs="*", metavar="ключ=значение")
    args = parser.parse_intermixed_args()
    params = {}
    for arg in args.parameters:
        key, equals, value = arg.partition("=")
        if not key or not equals:
            parser.error("параметр должен быть задан как ключ=значение: %s" % arg)
        if value in ("true", "false"):
            params[key] = (value == "true")
        else:
            try:
                params[key] = int(value)
            except ValueError:
                try:
                    number = float(value)
                except ValueError:
                    parser.error("число или true/false ожидается в %s" % arg)
                if not math.isfinite(number):
                    parser.error("ожидается конечное число в %s" % arg)
                params[key] = number
    try:
        doc = convert(args.geometry, params, args.nuclide)
        payload = json.dumps(doc, indent=1, ensure_ascii=False, allow_nan=False)
    except (OSError, ValueError) as exc:
        parser.exit(1, str(exc) + "\n")
    with io.open(args.output, "w", encoding="utf-8") as f:
        f.write(payload)
    if args.nuclide[0] >= 290:
        sys.stderr.write("Моноэнергетический набор Scale отключает рентген, аннигиляцию, угловые корреляции и совпадения.\n")
    return 0

if __name__ == "__main__":
    sys.exit(main())
