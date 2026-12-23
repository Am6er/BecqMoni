"""Verify a completed recording-soak run. No app, config or hardware access."""
import argparse
import csv
import hashlib
import math
from pathlib import Path
import re
from statistics import median


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def assess(samples, seconds, elapsed, rows, interval_ms):
    require(seconds >= 120 and interval_ms > 0, "need at least two minutes of samples")
    require(math.isfinite(elapsed) and seconds <= elapsed <= seconds + interval_ms / 1000 + 30,
            "incomplete or stalled worker")
    # Thread.Sleep on Windows can round up by one scheduler tick at short intervals.
    minimum = seconds * 1000 / (interval_ms + max(20, interval_ms * 0.05))
    require(minimum <= rows <= math.ceil(seconds * 1000 / interval_ms) + 1, "unexpected recording cadence")
    times = [r[0] for r in samples]
    require(len(times) >= seconds * 0.9 and times[0] <= 5 and abs(times[-1] - elapsed) <= 5,
            "incomplete sampler log")
    gaps = [b - a for a, b in zip(times, times[1:])]
    require(min(gaps) > 0 and max(gaps) <= 10 and all(math.isfinite(t) and t >= 0 for t in times),
            "invalid sampler clock or gap over 10 s")
    # Ignore CLR startup and the final full readback. Compare medians over equal windows.
    stable = [r for r in samples if 10 <= r[0] < seconds - 5]
    require(len(stable) >= 80 and all(min(r[1:]) > 0 for r in stable), "invalid process counters")
    n = len(stable) // 10
    print(f"rows={rows} elapsed={elapsed:.3f}s samples={len(samples)} max_gap={max(gaps):.3f}s")
    for j, (name, cap) in enumerate((("private", 32 * 1024**2), ("handles", 16), ("working_set", None)), 1):
        first = median(r[j] for r in stable[:n])
        last = median(r[j] for r in stable[-n:])
        print(f"{name} first={first:.1f} last={last:.1f} delta={last-first:.1f} max={max(r[j] for r in samples)}")
        require(cap is None or last - first <= cap, f"excessive {name} growth")


def last_run(directory):
    marker = directory / ".becq-recording-soak"
    require(marker.read_text() == "BecqMoni synthetic recording soak v1", "unknown recording")
    return sorted(directory.glob("*.process.csv"))[-1].name.removesuffix(".process.csv")


def verify(directory, seconds, interval, recovered=None):
    original = last_run(directory)
    result = recovered or directory
    prefix = last_run(result)
    expected = (result / (prefix + ".sha256")).read_text().split()
    with (result / "recording.aswf").open("rb") as f:
        digest = hashlib.file_digest(f, "sha256").hexdigest().upper()
    require(expected == [digest, "recording.aswf"], "recording changed after readback")
    log = (result / (prefix + ".stdout.log")).read_text().strip()
    match = re.fullmatch(r"verified_rows=(\d+) elapsed_seconds=(\d+\.\d+)(?: previous_rows=(\d+))?", log)
    require(match is not None, "missing worker verification")
    with (directory / (original + ".process.csv")).open(encoding="utf-8-sig", newline="") as f:
        samples = [(float(r["ElapsedSeconds"]), int(r["PrivateBytes"]), int(r["Handles"]),
                    int(r["WorkingSetBytes"])) for r in csv.DictReader(f)]
    if recovered is None:
        assess(samples, seconds, float(match[2]), int(match[1]) - int(match[3] or 0), interval)
        return
    require(not (directory / (original + ".sha256")).exists(), "original run already completed")
    require(len(list(directory.glob("*.process.csv"))) == 1, "need one uninterrupted sampling interval")
    with (directory / "recording.aswf").open("rb") as f:
        source_hash = hashlib.file_digest(f, "sha256").hexdigest().upper()
    require(source_hash == (result / "before-recovery.sha256").read_text().strip(), "different recovery source")
    previous = int(match[3] or 0)
    require(0 < previous < int(match[1]), "no verified continuation")
    require(samples and samples[-1][0] >= seconds, "interrupted before the requested minimum")
    elapsed = samples[-1][0]
    print(f"interrupted run, verified after continuation to {match[1]} rows")
    assess(samples, int(elapsed), elapsed, previous, interval)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--seconds", type=int, default=86400)
    parser.add_argument("--interval-ms", type=int, default=1000)
    parser.add_argument("--recovered", type=Path, help="resumed copy of an interrupted single run, seconds is a minimum")
    args = parser.parse_args()
    verify(args.directory, args.seconds, args.interval_ms, args.recovered)
