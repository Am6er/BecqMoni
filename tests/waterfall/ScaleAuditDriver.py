"""Generate or evaluate a scale audit in an explicitly supplied external directory.

All row arguments below are one-based inclusive. Source substitutions require
--allow-alternative and are recorded. NumPy and the two compiled probes suffice.
"""
import argparse
import csv
import hashlib
import json
import subprocess
import sys
from pathlib import Path
import numpy as np

HERE = Path(__file__).resolve().parent
HASHES = {
    "aug16": "be91f2fb12827f1f0fde9e012373a79305246209492d2f691017977ed67f9a16",
    "aug25": "414857cf8c2588751008b1c74bf55f376a51da38cd920bbb4be89af4a11ca164",
    "dec10": "1855ecbc473938775be2e6ababd6ce7b39f9ddb4b43b23e20ecdda3065f199b8",
}


def digest(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for b in iter(lambda: f.read(1024 * 1024), b""):
            h.update(b)
    return h.hexdigest()


def run(*args):
    subprocess.run([str(x) for x in args], check=True)


def generate_real(a, out, provenance):
    out.mkdir()
    cache = {}
    def extract(path, ranges):
        counts = np.zeros(8192, dtype=np.int64)
        seconds = 0.
        coeff = None
        for lo, hi in ranges:
            key = (str(path), lo, hi)
            if key not in cache:
                tmp = out / "extract.bin"
                run(a.extract, a.assembly, path, tmp, lo-1, hi-1, lo-1, hi-1)
                lines = Path(str(tmp) + ".txt").read_text().splitlines()
                cache[key] = (np.fromfile(tmp, dtype="<i8", count=8192), float(lines[0]), lines[2])
            c, t, k = cache[key]
            counts += c
            seconds += t
            if coeff is not None and coeff != k:
                raise ValueError("Calibration changed")
            coeff = k
        return counts, seconds, coeff

    cases = []
    def add(name, sample, background, direction):
        s, st, sk = sample
        b, bt, bk = background
        if sk != bk:
            raise ValueError("Different calibration")
        filename = name + ".bin"
        with (out / filename).open("wb") as f:
            s.astype("<i8").tofile(f)
            b.astype("<i8").tofile(f)
        cases.append(dict(file=filename, pair=0, seconds=st, background_seconds=bt,
                          gain="", fraction="", seed="", direction=direction, coefficients=sk))
    sources = {}
    for label in (() if a.short_only else HASHES):
        path = getattr(a, label)
        sha = digest(path)
        if sha != HASHES[label] and not a.allow_alternative:
            raise ValueError(f"{label}: SHA mismatch; use --allow-alternative only for deliberate substitution")
        provenance[label] = dict(path=str(path), sha256=sha, alternative=sha != HASHES[label])
        sources[label] = path
    if not a.short_only:
        event = extract(sources["aug16"], [(621, 657)])
        before = extract(sources["aug16"], [(617, 620)])
        after = extract(sources["aug16"], [(658, 661)])
        both = extract(sources["aug16"], [(577, 620), (658, 701)])
        for label, sample, bg in [("before", event, before), ("after", event, after),
                                  ("both", event, both), ("before-after", before, after),
                                  ("after-before", after, before)]:
            add("aug16-" + label, sample, bg, label)
        for label, row in [("aug25", 525), ("dec10", 155)]:
            sample = extract(sources[label], [(row, row)])
            for side, ranges in [("before", [(row-3, row-1)]), ("after", [(row+1, row+3)])]:
                add(label + "-" + side, sample, extract(sources[label], ranges), side)

        # Dependent consistency checks, not independent observations.
        for label, spans in [("first", [(621, 638)]), ("second", [(639, 657)]),
                             ("odd", [(i, i) for i in range(621, 658, 2)]),
                             ("even", [(i, i) for i in range(622, 658, 2)])]:
            add("aug16-" + label, extract(sources["aug16"], spans), both, label)
        add("aug22", extract(sources["aug25"], [(23, 55)]),
            extract(sources["aug25"], [(1, 22), (56, 64)]), "both")
        for row in (143, 197):
            for side, ranges in [("before", [(row-3, row-1)]), ("after", [(row+1, row+3)])]:
                add(f"dec10-{row}-{side}", extract(sources["dec10"], [(row, row)]),
                    extract(sources["dec10"], ranges), side)

        # Conditional Poisson resampling, sample then background per pair.
        rng = np.random.default_rng(8446)
        for label, s, b in [("event", event, both), ("before-after", before, after),
                             ("after-before", after, before)]:
            for t in (180, 1200, 6660):
                name = f"aug16-resample-{label}-{t}.bin"
                with (out / name).open("wb") as f:
                    for i in range(a.real_repeats):
                        rng.poisson(s[0] / s[1] * t).astype("<i8").tofile(f)
                        rng.poisson(b[0] / b[1] * t).astype("<i8").tofile(f)
                        cases.append(dict(file=name, pair=i, seconds=t, background_seconds=t,
                                          gain="", fraction="", seed=8446, direction=label, coefficients=s[2]))
    if a.short_recording:
        sha = digest(a.short_recording)
        if a.short_sha256 and sha.lower() != a.short_sha256.lower():
            raise ValueError("Short recording SHA mismatch")
        starts_path = Path(a.short_starts) if a.short_starts else out / "short-starts.txt"
        if not a.short_starts:
            run(a.extract, "blocks", a.assembly, a.short_recording, starts_path)
        starts = [int(x) for x in starts_path.read_text().split()]
        if len(starts) != 100 or any(y-x < 6 for x, y in zip(sorted(starts), sorted(starts)[1:])):
            raise ValueError("Provide 100 non-overlapping one-based six-row block starts")
        provenance["short"] = dict(path=a.short_recording, sha256=sha, starts=starts)
        coeff = extract(a.short_recording, [(starts[0], starts[0]+1)])[2]
        name = "short.bin"
        run(a.extract, "short", a.assembly, a.short_recording, starts_path, out / name)
        for i in range(len(starts)):
            cases.append(dict(file=name, pair=i, seconds=10, background_seconds=20,
                              gain="", fraction="", seed="", direction="short", coefficients=coeff))
    (out / "extract.bin").unlink(missing_ok=True)
    (out / "extract.bin.txt").unlink(missing_ok=True)
    with (out / "index.csv").open("w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=cases[0].keys())
        w.writeheader()
        w.writerows(cases)


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--stage", choices=["generate", "evaluate", "all"], required=True)
    for k in ("output", "assembly", "runner", "extract"):
        p.add_argument("--" + k, required=True)
    for k in ("rate-pair", "aug16", "aug25", "dec10", "short-recording", "short-starts", "short-sha256"):
        p.add_argument("--" + k)
    p.add_argument("--rate-seconds", type=float)
    p.add_argument("--rate-side", choices=["sample", "background"], default="sample")
    p.add_argument("--allow-alternative", action="store_true")
    p.add_argument("--short-only", action="store_true")
    p.add_argument("--real-repeats", type=int, default=60)
    p.add_argument("--coefficients", help="Polynomial coefficients for simulated rate")
    p.add_argument("--results", help="New external directory for evaluation of reusable pairs")
    p.add_argument("--quick", action="store_true", help="Use one simulated pair per case for smoke testing")
    a = p.parse_args()
    if (a.short_starts or a.short_sha256 or a.short_only) and not a.short_recording:
        p.error("short-recording required")
    out = Path(a.output).resolve()
    if out == HERE or HERE in out.parents or HERE.parent.parent in out.parents:
        p.error("output must be outside the repository")
    if a.stage in ("generate", "all"):
        if not a.short_only and not all((a.rate_pair, a.rate_seconds, a.aug16, a.aug25, a.dec10)):
            p.error("generation requires rate-pair, rate-seconds, aug16, aug25, dec10")
        out.mkdir(parents=True, exist_ok=False)
        prov = ({} if a.short_only else {"rate": dict(path=a.rate_pair, sha256=digest(a.rate_pair),
                seconds=a.rate_seconds, side=a.rate_side), "real_resampling": "conditional Poisson, seed 8446"})
        generate_real(a, out / "real", prov)
        (out / "provenance.json").write_text(json.dumps(prov, indent=2), encoding="utf-8")
        for mode, seed in ([] if a.short_only else [("full", 346121), ("extra", 834621), ("august", 346)]):
            run(sys.executable, HERE / "ScaleAuditGenerate.py", "--source", a.rate_pair,
                "--source-seconds", a.rate_seconds, "--source-side", a.rate_side,
                "--mode", mode, "--seed", seed, "--output", out / mode,
                *(["--repeats", 1] if a.quick else []))
    if a.stage in ("evaluate", "all"):
        results = Path(a.results).resolve() if a.results else None
        if results:
            if results == HERE.parent.parent or HERE.parent.parent in results.parents:
                p.error("results must be outside the repository")
            results.mkdir(parents=True, exist_ok=False)
        for mode in (("real",) if a.short_only else ("real", "full", "extra", "august")):
            extra = ["--results", results / mode] if results else []
            if mode == "real":
                # Each real recording may have a different calibration.
                run(sys.executable, HERE / "ScaleAuditRun.py", "--directory", out / mode,
                    "--runner", a.runner, "--assembly", a.assembly, "--per-case-coefficients", *extra)
            else:
                run(sys.executable, HERE / "ScaleAuditRun.py", "--directory", out / mode,
                    "--runner", a.runner, "--assembly", a.assembly, *extra,
                    *(["--coefficients", a.coefficients] if a.coefficients else []))


if __name__ == "__main__":
    main()
