"""Run generated cases and summarize all masks. Does not modify source data."""
import argparse
import csv
import subprocess
import math
from collections import Counter
from pathlib import Path


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--directory", required=True)
    p.add_argument("--runner", required=True)
    p.add_argument("--assembly", required=True)
    p.add_argument("--coefficients", help="comma-separated polynomial coefficients")
    p.add_argument("--per-case-coefficients", action="store_true")
    p.add_argument("--results", help="new directory for evaluation, allowing reuse of binary pairs")
    a = p.parse_args()
    d = Path(a.directory).resolve()
    results = Path(a.results).resolve() if a.results else d
    if a.results:
        results.mkdir(parents=True, exist_ok=False)
    with (d / "index.csv").open(newline="", encoding="utf-8") as f:
        cases = list(csv.DictReader(f))
    unique = {r["file"]: r for r in cases}
    summary = []
    for name, info in unique.items():
        target = results / (name + ".results.csv")
        if target.exists():
            raise FileExistsError(target)
        cmd = [a.runner, a.assembly, str(d / name), str(target),
               info["seconds"], info["background_seconds"]]
        if a.per_case_coefficients:
            cmd.append(info["coefficients"])
        elif a.coefficients:
            cmd.append(a.coefficients)
        subprocess.run(cmd, check=True)
        with target.open(newline="") as f:
            rows = list(csv.DictReader(f))
        if len(rows) != 3 * sum(r["file"] == name for r in cases):
            raise ValueError(f"Unexpected result count for {name}")
        for mask in ("none", "both", "sample"):
            subset = [r for r in rows if r["mask"] == mask]
            row = {k: info[k] for k in ("file", "seconds", "background_seconds", "gain", "fraction", "seed")}
            if "direction" in info:
                row["scenario"] = info["direction"]
            row.update(mask=mask, n=len(subset))
            for key in ("IsMixture", "Suspect", "Aligned", "CanAlign", "EdgeSensitive", "AlignmentRefused",
                        "StudyRefused", "OverflowLike", "SearchDrift", "WidthChange", "AmbiguousShape"):
                if key not in subset[0]:
                    continue
                row[key] = (sum(r[key] == "True" for r in subset)
                            if any(r[key] != "" for r in subset) else "")
            n = len(subset)
            if not n:
                raise ValueError(f"No rows for {name}, {mask}")
            z = 1.959963984540054
            rate = row["IsMixture"] / n
            den = 1 + z*z/n
            mid = (rate + z*z/(2*n)) / den
            half = z * math.sqrt(rate*(1-rate)/n + z*z/(4*n*n)) / den
            row["MixtureWilsonLow"] = max(0., mid-half)
            row["MixtureWilsonHigh"] = min(1., mid+half)
            for key in ("State", "Model", "Direction"):
                if key not in subset[0]:
                    continue
                row[key] = ";".join(f"{k}={v}" for k, v in sorted(Counter(r[key] for r in subset if r[key]).items()))
            summary.append(row)
    with (results / "summary.csv").open("x", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=summary[0].keys())
        w.writeheader()
        w.writerows(summary)


if __name__ == "__main__":
    main()
