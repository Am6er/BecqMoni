#!/usr/bin/env python3
import os
import sys
import re
import shutil
import subprocess
import tempfile
import json


def main():
    if len(sys.argv) != 7:
        print("Usage: python mutate.py <ckpa_dir> <sdk_dir> <samples_dir> <tests_dir> <mutations.json> <expected_tests>")
        sys.exit(1)

    ckpa_dir, sdk_dir, samples_dir, tests_dir, mutations_path = map(os.path.abspath, sys.argv[1:6])
    expected_tests = int(sys.argv[6])

    with open(mutations_path, encoding="utf-8") as f:
        mutations = json.load(f)

    pattern = re.compile(
        r"^(test_\w+) \(([\w.]+)\)\s*\.\.\. (ok|FAIL|ERROR|skipped.*)$",
        re.MULTILINE,
    )

    def setup(tmp: str) -> tuple:
        c_dir = os.path.join(tmp, "c")
        s_dir = os.path.join(tmp, "s")
        os.makedirs(c_dir, exist_ok=True)
        os.makedirs(s_dir, exist_ok=True)
        shutil.copy2(os.path.join(ckpa_dir, "ckpa.py"), os.path.join(c_dir, "ckpa.py"))
        shutil.copytree(os.path.join(sdk_dir, "aswf"), os.path.join(s_dir, "aswf"))
        return c_dir, s_dir

    def apply_mutation(c_dir: str, s_dir: str, m: dict) -> bool:
        rel = m["file"]
        path = os.path.join(c_dir if rel == "ckpa.py" else s_dir, rel)
        with open(path, encoding="utf-8") as f:
            text = f.read()
        if m["old"] not in text:
            return False
        if text.count(m["old"]) != 1:
            raise ValueError("mutation target must be unique: " + m["name"])
        text = text.replace(m["old"], m["new"], 1)
        with open(path, "w", encoding="utf-8") as f:
            f.write(text)
        return True

    def run_tests(c_dir: str, s_dir: str) -> subprocess.CompletedProcess:
        cmd = [
            sys.executable, "-I", "-X", "utf8", "-W", "ignore", "-B", "-c",
            "import sys; sys.path.insert(0, '.'); import unittest; "
            "unittest.main(module='test_ckpa', argv=['x', '-v'])",
        ]
        env = dict(
            os.environ,
            CKPA_DIR=c_dir,
            ASWF_SDK=s_dir,
            ASWF_SAMPLES=samples_dir,
            PYTHONIOENCODING="utf-8",
            PYTHONUTF8="1",
        )
        return subprocess.run(
            cmd,
            cwd=tests_dir,
            env=env,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=900,
        )

    def parse_output(output: str) -> tuple:
        matches = pattern.findall(output)
        total = len(matches)
        red = set()
        skipped = 0
        for name, _cls, status in matches:
            if status in ("FAIL", "ERROR"):
                red.add(name)
            elif status != "ok":
                skipped += 1
        return total, red, skipped

    # --- Baseline ---
    baseline_green = False
    tmp = tempfile.mkdtemp()
    try:
        c_dir, s_dir = setup(tmp)
        result = run_tests(c_dir, s_dir)
        output = result.stdout + "\n" + result.stderr
        total, red, skipped = parse_output(output)
        if total == 0:
            for line in output.splitlines()[-30:]:
                print(line)
            print("BASELINE tests=0 red=-")
        else:
            baseline_green = (result.returncode == 0 and not red and skipped == 0
                              and total == expected_tests)
            red_str = ",".join(sorted(red)) if red else "-"
            print(f"BASELINE tests={total} expected={expected_tests} skipped={skipped} "
                  f"rc={result.returncode} red={red_str}")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)

    # --- Mutations ---
    ok_count = 0
    bad_count = 0
    for m in mutations:
        name = m["name"]
        expect = m["expect"]
        expect_set = {expect} if isinstance(expect, str) else set(expect)
        tmp = tempfile.mkdtemp()
        try:
            c_dir, s_dir = setup(tmp)
            if not apply_mutation(c_dir, s_dir, m):
                print(f"MUTATION_NOT_APPLIED {name}")
                bad_count += 1
                continue
            result = run_tests(c_dir, s_dir)
            output = result.stdout + "\n" + result.stderr
            total, red, skipped = parse_output(output)
            if total == 0:
                for line in output.splitlines()[-30:]:
                    print(line)
                verdict = "BAD"
                bad_count += 1
                red_str = "-"
            else:
                if (total == expected_tests and skipped == 0 and result.returncode != 0
                        and red == expect_set):
                    verdict = "OK"
                    ok_count += 1
                else:
                    verdict = "BAD"
                    bad_count += 1
                red_str = ",".join(sorted(red)) if red else "-"
            print(f"RUN {name} red={red_str} expect={expect} verdict={verdict}")
        finally:
            shutil.rmtree(tmp, ignore_errors=True)

    total_mut = len(mutations)
    baseline_str = "GREEN" if baseline_green else "RED"
    print(f"MUTATIONS total={total_mut} ok={ok_count} bad={total_mut - ok_count} baseline={baseline_str}")
    sys.exit(0 if (baseline_green and bad_count == 0) else 1)


if __name__ == "__main__":
    main()
