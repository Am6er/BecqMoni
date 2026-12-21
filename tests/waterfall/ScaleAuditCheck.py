"""Acceptance checks on *paired* ScaleAuditDriver results, not release thresholds."""
import csv
from collections import Counter
import sys
from pathlib import Path


def records(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


def require(ok, label):
    if not ok:
        raise ValueError(label)


def check(directory):
    root = Path(directory)
    pairs = 0
    totals = []
    invariant = ("State", "Model", "Aligned", "CanAlign", "Suspect", "IsMixture",
                 "Gain", "ValidationDeviance", "MixtureDeviance", "DriftDeviance")
    expected = {
        "august": [(10, 1, 0), (1200, 1, 0)],
        "full": [(t, g, f) for t in (10, 180, 1200, 6660)
                 for g, f in ((1, 0), (1.078, 1), (1.032, .6), (1.078, .2), (1.078, .6), (.922, .6))],
        "extra": [(1200, 1.078, 1), (6660, 1.078, 1), (6660, 1.078, .6)]
                 + [(t, 1.078, -1) for t in (10, 180, 1200, 6660)],
    }
    real = {"aug16-" + side + ".bin" for side in ("before", "after", "both", "before-after", "after-before")}
    real.update(f"{case}-{side}.bin" for case in ("aug25", "dec10") for side in ("before", "after"))
    real.update({"aug16-first.bin", "aug16-second.bin", "aug16-even.bin", "aug16-odd.bin", "aug22.bin"})
    real.update(f"dec10-{row}-{side}.bin" for row in (143, 197) for side in ("before", "after"))
    real.update(f"aug16-resample-{side}-{t}.bin" for side in ("event", "before-after", "after-before")
                for t in (180, 1200, 6660))
    for mode, count in (("august", 2), ("full", 24), ("extra", 7), ("real", None)):
        cases = records(root / mode / "summary.csv")
        ordinary = [s for s in cases if s["mask"] == "none"]
        require(count is None or len(ordinary) == count, mode + ": missing cases")
        require(len(ordinary) == len(set(s["file"] for s in ordinary)), mode + ": duplicate cases")
        if mode == "real":
            require(real <= {s["file"] for s in ordinary}, "missing real controls")
        else:
            actual = Counter((float(s["seconds"]), float(s["gain"]), float(s["fraction"])) for s in ordinary)
            require(actual == Counter(expected[mode]), mode + ": scenario mismatch")
            require(all(float(s["background_seconds"]) == 2*float(s["seconds"]) for s in ordinary),
                    mode + ": incorrect exposure")
        for s in ordinary:
            tag = mode + "/" + s["file"]
            rows = records(root / mode / (s["file"] + ".results.csv"))
            size = int(s["n"])
            if mode == "real":
                require(size == (60 if "resample" in tag else 100 if s["file"] == "short.bin" else 1), tag + ": wrong sample size")
            else:
                require(size == (100 if mode == "august" else 60), tag + ": wrong sample size")
            require(len(rows) == 3*size, tag)
            for i in range(size):
                group = rows[3*i:3*i+3]
                require({r["mask"] for r in group} == {"none", "sample", "both"}, tag)
                for r in group:
                    require(int(r["pair"]) == i and r["State"], tag + ": row or state missing")
                    require(all(r[k] == group[0][k] for k in invariant), tag + ": edge leak")
                    require(r["CanAlign"] == r["Aligned"], tag + ": alignment")
                    require(r["IsMixture"] != "True" or r["Suspect"] == "True", tag + ": mixture")
                    require(r["Suspect"] != "True" or r["Aligned"] == "False", tag + ": veto")
            pairs += size
            base = [r for r in rows if r["mask"] == "none"]
            mix, suspect, aligned = (sum(r[key] == "True" for r in base)
                                     for key in ("IsMixture", "Suspect", "Aligned"))
            if mode == "real":
                if s["file"] == "aug22.bin":
                    require(aligned == 1 and abs(float(base[0]["Gain"])-.9993052) < 1e-6, tag + ": alignment")
                if s["file"] in ("aug16-before.bin", "aug16-both.bin", "aug16-first.bin",
                                 "aug16-second.bin", "aug16-odd.bin", "aug16-even.bin"):
                    require(suspect == 1 and not aligned, tag + ": heterogeneous shape missed")
                continue
            t, g, fraction = float(s["seconds"]), float(s["gain"]), float(s["fraction"])
            correct = sum(r["Aligned"] == "True" and abs(float(r["Gain"])-g) <= .01 for r in base)
            totals.append((tag, t, g, fraction, mix, suspect, aligned, size-aligned))
            if fraction == 0:
                require(max(mix, suspect) <= .05*size, tag + ": false alarms")
            if fraction == 1:
                require(mix <= 3, tag + ": false mixture")
            if fraction in (0, 1) and t >= 1200:
                require(correct >= .8*size, tag + ": too many wrong gains or refusals")
            if fraction == .6 and g == 1.078 and t == 6660:
                require(mix >= 54 and aligned == 0, tag + ": mixture sensitivity")
            if fraction < 0 and t == 6660:
                require(mix <= 3 and suspect >= 54, tag + ": continuous drift")
    print("case t g fraction mixture suspect aligned refused")
    for line in totals:
        print(*line)
    print("PASS", pairs, "pairs,", 3*pairs, "decisions")


if __name__ == "__main__":
    check(sys.argv[1])
