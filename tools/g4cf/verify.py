"""Check the installed Geant4 reference tools. No writes to application data."""
from pathlib import Path
import os
import subprocess
import sys
import tempfile
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import geant_runtime as g4
from g4_logs import read_windows


def check(condition, message):
    if not condition:
        raise SystemExit(message)


def expect_rejection(action, reason):
    try:
        action()
    except SystemExit as exc:
        check(reason in str(exc), str(exc))
    else:
        raise SystemExit("Missing rejection for " + reason)


def run(tool, args, expected):
    exe, env = g4.runtime(tool)
    p = subprocess.run([exe, *args], env=env, stdout=subprocess.PIPE,
                       stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace")
    check(p.returncode == 0 and "G4Exception-START" not in p.stdout, p.stdout[-1800:])
    for line in ["geant4-11-05-ref-00", *expected]:
        check(line in p.stdout, "Missing " + line + "\n" + p.stdout[-1000:])


def main():
    scene = g4.HERE.parents[1] / "handover/p121-cascade-summing/G1S_point5.scene"
    with patch.dict(os.environ, G4LEDATA="invalid", G4RADIOACTIVEDATA="invalid"):
        exe, env = g4.runtime("g4cf")
        check(Path(env["G4LEDATA"]).name == "G4EMLOW9.0", "unexpected G4EMLOW")
        decay = Path(env["G4RADIOACTIVEDATA"])
        check(decay.name == "RadioactiveDecay6.1.4", "unexpected decay data")
        rows = [line.split() for line in (decay / "z39.a88").read_text().splitlines()]
        q = [float(r[4]) for r in rows if len(r) >= 5 and r[0] == "BetaPlus"
             and float(r[1]) == 1836.09]
        check(q == [1786.51], "Y-88 beta+ Q mismatch")
        with tempfile.TemporaryDirectory(dir=g4.build_dir()) as temp:
            fake = Path(temp) / "g4cf.exe"
            fake.write_bytes(Path(exe).read_bytes())
            Path(str(fake) + ".version").write_text("g4cf 11.5.0 wrong", encoding="ascii")
            with patch.dict(os.environ, G4CF_EXE=str(fake)):
                expect_rejection(lambda: g4.runtime("g4cf"), "checksum")
            (Path(temp) / "G4run.dll").touch()
            cwd = Path.cwd()
            try:
                os.chdir(temp)
                expect_rejection(lambda: g4.runtime("g4cf"), "Shadowing")
            finally:
                os.chdir(cwd)
            log = Path(temp) / "reference.log"
            sample = ("SETUP " + g4.PROFILE + "\nGeant4 version Name: " + g4.BANNER +
                      "\nRESULT decays=10\nRESULT window=511.000 counts=1 eps=1.0e-01\n")
            log.write_text(sample, encoding="ascii")
            check(read_windows(log) == (10, {511.0: (1, 0.1)}), "wrong reference log")
            for invalid in [sample + sample, sample.replace(g4.PROFILE, "Geant4 old"),
                            sample.replace(g4.BANNER, "old")]:
                log.write_text(invalid, encoding="ascii")
                expect_rejection(lambda: read_windows(log), "Expected one")
        run("g4cf", ["seed", "130088", "corr", "scene", scene, "ion", "39", "88",
                     "2000000", "511", "2734.13"],
            ["phys=opt4 ", "SETUP correlatedGamma=1", "RESULT decays=2000000",
             "window=511.000 counts=152 ", "window=2734.130 counts=145 "])
        run("g4eta", ["G4_Al", "500", "50000", "0.01", "17245"],
            ["phys=opt4 eta_prim=0.11306 "])
    print("Geant4 11.5.0: Y-88 and Al reference checks passed")


if __name__ == "__main__":
    main()
