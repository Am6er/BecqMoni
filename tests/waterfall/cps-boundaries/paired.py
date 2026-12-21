"""Compare two Accuracy.cs exports. Intervals are [start, end) in minutes."""
import csv
import math
import sys
from dataclasses import dataclass
from statistics import fmean


@dataclass(frozen=True)
class Score:
    truth: tuple
    extra: int
    hit: bool = False
    bad: bool = False
    mae: float = 0
    iou: float = 0


def score(row):
    shape, trial, start, stop, left, right, iou, da, db, extra, missed, bad = row
    key = shape, int(trial)
    extra = int(extra)
    if not shape or key[1] < 1 or extra < 0:
        raise ValueError("invalid scenario, trial or extra")
    if shape in ("Flat", "Pulse"):
        if any((start, stop, left, right, iou, da, db, missed, bad)):
            raise ValueError("unexpected signal in control")
        return key, Score((), extra)
    a, b = int(start), int(stop)
    if not 0 <= a < b:
        raise ValueError("invalid truth")
    if missed == "1":
        if any((left, right, da, db, bad)) or float(iou) != 0:
            raise ValueError("inconsistent miss")
        return key, Score((a, b), extra)
    x, y = int(left), int(right)
    overlap = min(b, y) - max(a, x)
    if missed != "0" or x < 0 or 2 * overlap <= b - a:
        raise ValueError("invalid match")
    ratio = overlap / (b - a + y - x - overlap)
    extension = 4 * (y - x - overlap) > b - a
    errors = abs(a - x), abs(b - y)
    if (bad != str(int(extension)) or errors != (int(da), int(db))
            or not math.isclose(float(iou), ratio, rel_tol=1e-14)):
        raise ValueError("inconsistent score")
    return key, Score((a, b), extra, True, extension, sum(errors) / 2, ratio)


def load(path):
    rows = {}
    with open(path, encoding="utf-8-sig", newline="") as stream:
        reader = csv.reader(stream, strict=True)
        if next(reader, None) != ("scenario,trial,true_start,true_end,found_start,found_end,"
                                  "iou,abs_start_error,abs_end_error,extra,missed,bad_extension").split(","):
            raise ValueError(f"{path}: invalid header")
        for row in reader:
            try:
                key, value = score(row)
                if key in rows:
                    raise ValueError(f"duplicate {key}")
                rows[key] = value
            except ValueError as exc:
                raise ValueError(f"{path}:{reader.line_num}: {exc}") from exc
    if not rows:
        raise ValueError(f"{path}: empty dataset")
    return rows


def report(shape, pairs):
    def totals(field):
        return "->".join(str(sum(getattr(s, field) for s in group)) for group in zip(*pairs))

    def means(sample, field):
        if not sample:
            return "NA"
        return "->".join(f"{fmean(getattr(s, field) for s in group):.5f}"
                         for group in zip(*sample))

    base = f"{shape} n={len(pairs)} extra={totals('extra')}"
    if not pairs[0][0].truth:
        print(base)
        return
    shared = [(a, b) for a, b in pairs if a.hit and b.hit]
    lost = [a for a, b in pairs if a.hit and not b.hit]
    gained = [b for a, b in pairs if b.hit and not a.hit]
    print(base, f"hits={totals('hit')} lost={len(lost)} gained={len(gained)}",
          f"bad={totals('bad')} new={sum(b.bad and not a.bad for a,b in shared)}",
          f"fixed={sum(a.bad and not b.bad for a,b in shared)}",
          f"lost_bad={sum(a.bad for a in lost)} gained_bad={sum(b.bad for b in gained)}",
          f"shared={len(shared)} MAE_min={means(shared, 'mae')}",
          f"IoU_shared={means(shared, 'iou')} IoU_all={means(pairs, 'iou')}")


def compare(old, new):
    if old.keys() != new.keys():
        raise ValueError(f"unpaired trial {min(old.keys() ^ new.keys())}")
    groups = {}
    for key, value in old.items():
        if value.truth != new[key].truth:
            raise ValueError(f"different truth for {key}")
        groups.setdefault(key[0], []).append((value, new[key]))
    signals = []
    for shape, pairs in groups.items():
        report(shape, pairs)
        if pairs[0][0].truth:
            signals.extend(pairs)
    if signals:
        report("AllSignals", signals)


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit("Usage: python paired.py baseline.csv candidate.csv")
    try:
        compare(load(sys.argv[1]), load(sys.argv[2]))
    except (ValueError, OSError, csv.Error) as error:
        sys.exit(str(error))
