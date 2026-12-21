"""Validate benchmark coverage and produce Markdown tables from Windows process counters."""
import argparse
import csv
import math
from pathlib import Path

NAMES = {"v6": "ASWF v6", "txt": "AtomSpectra TXT", "ios": "RCSPG iOS",
         "android": "RCSPG Android", "v7": "ASWF v7 (маска 15)",
         "v7-31": "ASWF v7 (маска 31)",
         "v8": "ASWF v8 (маска 15, TLV 1, 2, 11–20)",
         "v8-31": "ASWF v8 (маска 31, TLV 1, 2, 11–20)"}
SPAN = {60: "Час", 525600: "Год"}
POSITION = ("Начало", "Середина", "Конец")


def load(path):
    data = {}
    with path.open(encoding="utf-8-sig", newline="") as src:
        for r in csv.DictReader(src):
            key = r["format"], int(r["rows"]), r["operation"], int(r["first"])
            if key in data:
                raise ValueError(f"duplicate {key}")
            v = {k: float(x) for k, x in r.items() if k not in ("format", "operation") and x}
            if not all(map(math.isfinite, v.values())):
                raise ValueError(f"non-finite metric {key}")
            if min(v[k] for k in ("ms", "peak_ws", "file_bytes", "repetitions")) <= 0:
                raise ValueError(f"invalid {key}")
            # Both producers round IOPS and each operation count to 3 decimals,
            # and milliseconds to 6. The IOPS error grows with the trial duration.
            ms, iops = v["ms"], v["iops"]
            rounding = 0.001 + (ms * 0.0005 + (iops + 0.0005) * 0.0000005) / 1000
            if abs(iops * ms / 1000 - v["reads"] - v["writes"]) > rounding:
                raise ValueError(f"inconsistent counters {key}")
            data[key] = v
    return data


def keys(formats, sizes):
    for n in sizes:
        for f in formats:
            yield f, n, "write", -1
            if (n, f) == (60, "v6"):
                yield f, n, "record", -1
            if f in ("v6", "txt", "v7", "v7-31", "v8", "v8-31"):
                yield f, n, "append", n
            for i in (0, (n-10)//2, n-10):
                for op in ("first", "ready"):
                    yield f, n, op, i


def num(x, digits=0):
    return f"{x:,.{digits}f}".replace(",", " ").replace(".", ",")


def label(key):
    f, n, op, pos = key
    if op in ("first", "ready"):
        return POSITION[(0, (n-10)//2, n-10).index(pos)]
    return SPAN[n]


def report(data, formats, sizes):
    lines = []

    def table(title, header):
        lines.extend(["", "### " + title, "", "| " + " | ".join(header) + " |",
                      "|---|---|" + "---:|" * (len(header)-2)])

    def row(*values):
        lines.append("| " + " | ".join(values) + " |")

    table("Размер файла и скорость создания", ["Формат", "Период", "Байт в файле", "Байт/строку",
          "Сжатие, ×", "Строк/с", "Временные данные при чтении, МиБ"])
    for n in sizes:
        for f in formats:
            w = data[f, n, "write", -1]
            b = w["file_bytes"]
            t = data[f, n, "first", 0]["temp_bytes"]
            row(NAMES[f], SPAN[n], num(b), num(b/n, 1), num(n*4096/b, 3),
                num(n*1000/w["ms"]), num(t / 2**20, 3))

    def metrics(title, cases, read=False):
        if not cases:
            return
        table(title, ["Формат", "Срез" if read else "Период", "мс", "p95, мс", "CPU, мс",
                      "CPU, %", "Чт. / зап.", "IOPS", "Ввод / вывод, КиБ", "Пик, МиБ"])
        for k in cases:
            m = data[k]
            digits = 5 if k[2] == "ready" else 3
            row(NAMES[k[0]], label(k), num(m["ms"], digits),
                num(m["p95_ms"], digits) if "p95_ms" in m else "—",
                num(m["cpu_ms"], digits), num(m["cpu_percent"], 1),
                num(m["reads"]) + " / " + num(m["writes"]), num(m["iops"]),
                num(m["read_bytes"]/1024, 1) + " / " + num(m["write_bytes"]/1024, 1),
                num(m["peak_ws"]/2**20, 1))

    order = list(keys(formats, sizes))
    for op, title in [("write", "Создание файла целиком"), ("record", "ASWF v6 с синхронизацией каждой строки"),
                      ("append", "Дозапись одного спектра в существующий файл")]:
        metrics(title, [k for k in order if k[2] == op])
    for op, title in [("first", "Открытие и первый срез"), ("ready", "Срез при открытом файле")]:
        for n in sizes:
            metrics(f"{title} · {SPAN[n].lower()}", [k for k in order if k[1:3] == (n, op)], True)
    return "\n".join(lines).strip() + "\n"


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("csv", type=Path)
    parser.add_argument("--formats", nargs="+", choices=NAMES, default=list(NAMES))
    parser.add_argument("--smoke", action="store_true")
    parser.add_argument("--baseline", type=Path)
    args = parser.parse_args()
    sizes = [60] if args.smoke else list(SPAN)
    data = load(args.csv)
    expected = set(keys(args.formats, sizes))
    if expected != set(data):
        raise ValueError(f"unexpected or missing trials {expected ^ set(data)}")
    for (f, n, op, pos), v in data.items():
        w = data[f, n, "write", -1]
        if op in ("first", "ready") and v["file_bytes"] != w["file_bytes"]:
            raise ValueError(f"source size changed {f} {n}")
        if op == "append" and v["file_bytes"] <= w["file_bytes"]:
            raise ValueError(f"no growth {f} {n}")
    out = args.csv.parent
    (out/"report.md").write_text(report(data, args.formats, sizes), encoding="utf-8")
    if args.baseline:
        base = load(args.baseline)
        missing = expected - set(base)
        if missing:
            # Permit only complete historical suites, never partial baseline CSVs.
            legacy = ["v6", "txt", "ios", "android", "v7"]
            if not expected.intersection(base) or not any(
                    set(base) == set(keys(profiles, spans))
                    for profiles in (legacy, legacy + ["v7-31"])
                    for spans in (sizes, SPAN)):
                raise ValueError("baseline does not cover this run")
            print(f"Legacy baseline: {len(expected)-len(missing)} trials compared, "
                  f"{len(missing)} new trials without baseline.")
        with (out/"changes.csv").open("w", newline="", encoding="utf-8") as dst:
            csvout = csv.writer(dst)
            csvout.writerow(["format", "rows", "operation", "first", "metric", "before", "after", "change_percent"])
            for k, v in data.items():
                if k in missing:
                    continue
                for field in ("file_bytes", "ms", "p95_ms", "cpu_ms", "cpu_percent", "reads", "writes",
                              "iops", "read_bytes", "write_bytes", "peak_ws", "temp_bytes"):
                    if field in v and field in base[k]:
                        old = base[k][field]
                        csvout.writerow([*k, field, old, v[field],
                                         round(100*(v[field]/old-1), 3) if old else ""])


if __name__ == "__main__":
    main()
