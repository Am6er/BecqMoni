"""Generate independent count pairs for ScaleAuditRunner. Requires NumPy.

Input is raw little-endian int64 pairs (8192 channels each). Select the
sample or background as the rate source. No source is modified.
"""
import argparse
from pathlib import Path
import csv
import numpy as np


def warp(rate, gain):
    # Keep the instrument's last channel independent of the gain transfer.
    ordinary = rate.copy()
    ordinary[-1] = 0
    edges = np.clip((np.arange(len(rate) + 1) - 0.5) / gain + 0.5, 0, len(rate))
    result = np.diff(np.interp(edges, np.arange(len(rate) + 1), np.r_[0., np.cumsum(ordinary)]))
    result[-1] = rate[-1]
    return result


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--source", required=True, help="raw int64 pairs; first sample used")
    p.add_argument("--source-seconds", type=float, required=True)
    p.add_argument("--source-side", choices=["sample", "background"], default="background")
    p.add_argument("--mode", choices=["quick", "full", "extra", "august"], required=True)
    p.add_argument("--seed", type=int)
    p.add_argument("--output", required=True, help="new directory for generated files")
    p.add_argument("--repeats", type=int)
    a = p.parse_args()
    if a.source_seconds <= 0 or (a.repeats is not None and a.repeats < 1):
        p.error("positive exposure and repeats required")
    with open(a.source, "rb") as f:
        if a.source_side == "background":
            f.seek(8192 * 8)
        rate = np.fromfile(f, dtype="<i8", count=8192).astype(float) / a.source_seconds
    if len(rate) != 8192 or np.any(rate < 0):
        p.error("invalid source spectrum")
    out = Path(a.output)
    out.mkdir(parents=True, exist_ok=False)
    seed = a.seed if a.seed is not None else (346 if a.mode == "august" else 346121)
    rng = np.random.default_rng(seed)
    if a.mode == "august":
        cases = [(t, 1., 0.) for t in (10, 1200)]
        n = a.repeats or 100
    elif a.mode == "extra":
        # Independent controls, including the long exposure mixture.
        cases = [(1200, 1.078, 1.), (6660, 1.078, 1.), (6660, 1.078, .6)]
        cases += [(t, 1.078, -1.) for t in (10, 180, 1200, 6660)]
        n = a.repeats or 60
    else:
        times = (10,) if a.mode == "quick" else (10, 180, 1200, 6660)
        cases = [(t, g, f) for t in times for g, f in
                 [(1., 0.), (1.078, 1.), (1.032, .6), (1.078, .2), (1.078, .6), (.922, .6)]]
        n = a.repeats or (2 if a.mode == "quick" else 60)
    with (out / "index.csv").open("w", newline="", encoding="utf-8") as index:
        writer = csv.writer(index)
        writer.writerow(["file", "pair", "seconds", "background_seconds", "gain", "fraction", "seed"])
        for case, (t, gain, fraction) in enumerate(cases):
            moved = (sum((warp(rate, g) for g in np.linspace(1., gain, 65)), np.zeros_like(rate)) / 65
                     if fraction < 0 else warp(rate, gain))
            shape = moved if fraction < 0 else rate * (1-fraction) + moved * fraction
            name = f"case{case:02d}.bin"
            with (out / name).open("wb") as f:
                for i in range(n):
                    rng.poisson(shape * t).astype("<i8").tofile(f)
                    rng.poisson(rate * (2*t)).astype("<i8").tofile(f)
                    writer.writerow([name, i, t, 2*t, gain, fraction, seed])


if __name__ == "__main__":
    main()
