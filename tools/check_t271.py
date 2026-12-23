"""T271 acceptance. Run from the repository root with Python 3.11+ on Windows."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
from threading import RLock

import check_measurements as checks

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_mutually_exclusive_group(required=True)
    for name in ("quick", "extended", "full"):
        modes.add_argument("--" + name, action="store_true")
    parser.add_argument("--probes", type=Path, help="existing stamped build_all.ps1 output")
    parser.add_argument("--jobs", type=int, choices=range(1, 7), default=3, help="isolated mutation builds")
    options = parser.parse_args()
    checks.WORK.mkdir(exist_ok=True, parents=True)
    work = Path(tempfile.mkdtemp(prefix="accept-t271-", dir=checks.WORK))
    report = work / "report.json"
    print(report, flush=True)
    state = {"mode": "quick" if options.quick else "full" if options.full else "extended",
             "started": datetime.now(timezone.utc).isoformat(), "status": "running", "steps": [],
             "excluded": [] if options.quick else ["ASN16_Cs137"]}
    ps = [checks.POWERSHELL, "-NoProfile", "-File"]
    python = [sys.executable, "-B", "-u"]
    suite = checks.SUITE

    lock = RLock()

    def save():
        with lock:
            write_report()

    def write_report():
        tmp = report.with_suffix(".tmp")
        tmp.write_text(json.dumps(state, ensure_ascii=False, indent=2), encoding="utf-8")
        tmp.replace(report)

    def step(name, args, env=None, cwd=checks.ROOT):
        with lock:
            log = work / f"{len(state['steps']) + 1:02d}-{name.replace(' ', '-')}.log"
            row = {"name": name, "log": log.name, "status": "running"}
            state["steps"].append(row)
            save()
        start = time.monotonic()
        print(name, flush=True)
        try:
            environment = dict(os.environ, PYTHONUTF8="1", PYTHONDONTWRITEBYTECODE="1")
            environment.update(env or {})
            with log.open("wb") as stream:
                result = checks.run_bounded(args, cwd=cwd, env=environment, stdout=stream,
                                            stderr=subprocess.STDOUT, timeout=3600)
            output = log.read_text(encoding="utf-8", errors="replace")
            with lock:
                row["exit"] = result.returncode
                if result.returncode:
                    row["failures"] = [s for s in output.splitlines() if re.match(
                        r"^(?:\w+Tests\.Test\w+:|FAILED |  FAIL: )", s)]
                    raise RuntimeError(f"{name} exited with {result.returncode}. See {log}")
                row["status"] = "passed"
            return output
        finally:
            with lock:
                if row["status"] == "running":
                    row["status"] = "failed"
                row["seconds"] = round(time.monotonic() - start, 2)
                save()

    def run_tests(name, *args):
        output = step(name, [binary / "CoverageTests.exe", *args], cwd=build)
        row = state["steps"][-1]
        summary = re.search(r"(?m)^(\d+) tests, (\d+) failures, (\d+) skipped$", output)
        if not summary or int(summary[2]):
            raise RuntimeError("Missing or invalid test summary")
        row.update(total=int(summary[1]), failed=int(summary[2]), skipped=int(summary[3]))
        row["tests"] = re.findall(r"(?m)^\w+Tests\.Test\w+$", output)
        expected = required if "--stress" in args else required - {checks.DAY}
        if expected - set(row["tests"]) or row["total"] != len(row["tests"]):
            raise RuntimeError("Incomplete test list in " + name)
        if row["skipped"]:
            if (name != "Extended" or row["skipped"] != 1 or
                    not re.search(r"AccumulatorTests\.TestRecordedDump\n\s*SKIPPED: pass -Dump", output)):
                raise RuntimeError("Unexpected skip in " + name)
            row["skipped_tests"] = ["AccumulatorTests.TestRecordedDump"]
        print(summary[0], flush=True)

    try:
        required = checks.validate_registry()
        state.update(required=len(required), groups=18)
        build = work / "app"
        build.mkdir()
        binary = build / "bin"
        step("Build", ps + [suite / "Measure-BecqCoverage.ps1", "-RiskBuild", build])
        run_tests("Quick", "--risk")
        if not options.quick:
            step("Soak checks", python + [suite / "test_soak.py"])
            run_tests("Extended", "--stress")
            step("Channel limit", [binary / "CoverageTests.exe", "--channel-limit"], cwd=build)
            step("Window", python + [checks.ROOT / "tools/check_measurements.py", "--window"])
            probes = options.probes.resolve() if options.probes else work / "probes"
            corpus_bin = binary
            if options.probes:
                # A second MSBuild with the same sources can have a different EXE hash.
                # Use the exact pair and let run_appwd validate sources, hashes and paths.
                stamp = json.loads((probes / ".appwd.json").read_text(encoding="utf-8-sig"))
                corpus_bin = Path(stamp["bin"]).resolve()
                if (Path(stamp["repo"]).resolve() != checks.ROOT or
                        Path(stamp["probes"]).resolve() != probes or
                        checks.WORK.resolve() not in corpus_bin.parents):
                    raise ValueError("Probe build does not belong to this checkout and workspace")
            else:
                base = checks.ROOT / "tools/effmaker/probes"
                (work / "data").mkdir()
                shutil.copy2(base / "data/P195_NuclideDefinition.xml", work / "data")
                step("Probes", ps + [base / "build_all.ps1", "-Bin", binary, "-Out", probes])
            state.update(probes=str(probes), corpus_bin=str(corpus_bin))
            step("Corpus", ps + [suite / "analysis-corpus.ps1", "-Bin", corpus_bin, "-ProbeBuild", probes,
                                 "-Wd", work / "wd", "-Out", work / "corpus",
                                 "-SkipAsn16Cs137", "-RequirePassport"])
            if options.full:
                # The protocol simulators use only loopback and their own build folders.
                # Run them beside the project guards, away from timing-sensitive Serial tests.
                from t271_stands import run_stand
                with ThreadPoolExecutor(max_workers=2) as pool:
                    stands = [pool.submit(run_stand, name, step, work / "stands", binary)
                              for name in ("tcp", "rest")]
                    step("Project", python + [checks.ROOT / "tools/check_all.py", "--probes", probes])
                    output = step("Controls", python + [checks.ROOT / "tools/check_measurements.py",
                                  "--mutations", "--jobs", str(options.jobs)])
                    count = len(checks.MUTATIONS)
                    if f"Controls detected: {count}/{count}" not in output:
                        raise RuntimeError("Incomplete mutation summary")
                    with lock:
                        state["controls"] = count
                    for stand in stands:
                        stand.result()
        state["status"] = "passed"
    except Exception as exc:
        state.update(status="failed", error=str(exc))
        if state["steps"] and all(r["status"] == "passed" for r in state["steps"]):
            state["steps"].append({"name": "Validation", "status": "failed", "error": str(exc)})
        print(exc, file=sys.stderr)
        return 1
    finally:
        state["finished"] = datetime.now(timezone.utc).isoformat()
        save()
    print("PASS", report)
    return 0


if __name__ == "__main__":
    sys.exit(main())
