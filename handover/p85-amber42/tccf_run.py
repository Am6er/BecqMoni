# -*- coding: utf-8 -*-
r"""П85 (AMBER42): прогон настоящего нуклида в TCCFCALC2 с ключом angular=true/false.
Пишет tccfcalc.in из <геометрия>.in через run_tccf2.upgrade_in (блок параметров ЦЕЛИКОМ),
зовёт TccfProbe2.exe, копирует отчёт в out_<tag>.txt.
    python tccf_run.py --workdir D:\BqMoni_Claude\p85\tccf --geometry <.in> --a 60 --z 27 --decays 40000000 --angular 1 --tag co60_ang1 [--seed 20260915]
"""
import argparse, os, re, shutil, subprocess, sys, tempfile, time
from pathlib import Path
sys.path.insert(0, r"C:\Users\moroz\source\repos\BQ Eng res .NET 4.8\tools\tccfcalc2")
import run_tccf2

p = argparse.ArgumentParser()
p.add_argument("--workdir", required=True)
p.add_argument("--geometry", required=True)
p.add_argument("--a", type=int, required=True)
p.add_argument("--z", type=int, required=True)
p.add_argument("--m", type=int, default=0)
p.add_argument("--decays", type=int, default=1000000)
p.add_argument("--angular", type=int, default=1)
p.add_argument("--seed", type=int, default=20260915)
p.add_argument("--tag", required=True)
a = p.parse_args()

wd = a.workdir
out = Path(wd) / "tccfcalc.out"
dst = Path(wd) / ("out_%s.txt" % a.tag)
previous = dst.with_name("previous_%s.txt" % a.tag)
try:
    if dst.exists():
        try:
            dst.replace(previous)
        except OSError:
            archive = Path(tempfile.mkdtemp(dir=dst.parent, prefix="previous-"))
            try:
                dst.replace(archive / dst.name)
            except OSError:
                archive.rmdir()
                raise
    out.unlink(missing_ok=True)
    run_tccf2.upgrade_in(a.geometry, os.path.join(wd, "tccfcalc.in"), variant="full", threads=1,
                         extra_params={"angular": bool(a.angular), "calc_coincidence": True})
except (OSError, ValueError) as exc:
    raise SystemExit("%s: подготовка TccfProbe2: %s" % (a.tag, exc)) from None
args = [os.path.join(wd, "TccfProbe2.exe"), wd, str(a.a), str(a.z), str(a.m), str(a.decays), "--seed=%d" % a.seed]
t0 = time.time()
try:
    proc = subprocess.run(args, cwd=wd, capture_output=True, text=True, encoding="latin-1")
except OSError as exc:
    raise SystemExit("%s: запуск TccfProbe2: %s" % (a.tag, exc)) from None
dt = time.time() - t0
log = Path(wd) / ("log_%s.txt" % a.tag)
log_failed = False
try:
    log.write_text(proc.stdout + proc.stderr, encoding="utf-8")
except OSError as exc:
    print("%s: журнал TccfProbe2: %s" % (a.tag, exc), file=sys.stderr)
    log_failed = True
if proc.returncode != 0 or not all(re.search(r"^%s -> 0[ \t]*\r?$" % step, proc.stdout, re.M)
                                  for step in ("Prepare", "Calculate")):
    sys.stderr.write(proc.stdout[-3000:] + proc.stderr)
    print("%s: TccfProbe2: код %d / Prepare или Calculate отказал" % (a.tag, proc.returncode), file=sys.stderr)
    raise SystemExit(proc.returncode or 1)
if log_failed:
    raise SystemExit(1)
temp_path = None
try:
    with out.open("rb") as source:
        if os.fstat(source.fileno()).st_size == 0:
            raise ValueError("пустой tccfcalc.out")
        with tempfile.NamedTemporaryFile(dir=dst.parent, prefix="tccf-", suffix=".tmp", delete=False) as target:
            temp_path = Path(target.name)
            shutil.copyfileobj(source, target)
    temp_path.replace(dst)
except (OSError, ValueError) as exc:
    raise SystemExit("%s: публикация tccfcalc.out: %s" % (a.tag, exc)) from None
finally:
    if temp_path is not None:
        temp_path.unlink(missing_ok=True)
print("%s: A=%d Z=%d распадов %d angular=%d зерно %d, %.1f с -> %s" % (a.tag, a.a, a.z, a.decays, a.angular, a.seed, dt, dst))
