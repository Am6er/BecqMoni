"""Read the mono and ion logs produced by run_g4cf.bat for the current release."""
import os
from pathlib import Path
import re

from geant_runtime import BANNER, PROFILE

LOG_DIR = Path(os.environ.get("G4CF_LOG_DIR", Path(__file__).parent))
MONO_TAG = {604.7: "604", 795.9: "795", 1173.2: "1173", 1332.5: "1332",
            1365.2: "1365", 1168.0: "1168"}


def read_windows(path):
    text = path.read_text(encoding="utf-8-sig", errors="replace")
    profiles = re.findall(r"^SETUP Geant4 .+$", text, re.M)
    banners = re.findall(r"Geant4 version Name:\s*(\S+)", text)
    if profiles != ["SETUP " + PROFILE] or banners != [BANNER]:
        raise SystemExit("Expected one %s run in %s" % (PROFILE, path))
    totals = re.findall(r"^RESULT decays=(\d+)", text, re.M)
    if len(totals) != 1 or int(totals[0]) <= 0 or "G4Exception-START" in text:
        raise SystemExit("Invalid run in %s" % path)
    rows = re.findall(r"^RESULT window=([\d.]+) counts=(\d+) eps=([\deE.+-]+)", text, re.M)
    wins = {float(e): (int(n), float(eps)) for e, n, eps in rows}
    if not wins or len(wins) != len(rows):
        raise SystemExit("Missing or duplicated result windows in %s" % path)
    return int(totals[0]), wins


def mono_peak(tag, energy):
    path = LOG_DIR / ("g4_mono_%s.log" % tag)
    if not path.exists():
        return None
    _, wins = read_windows(path)
    win = min(wins, key=lambda w: abs(w - energy))
    if abs(win - energy) >= 0.5:
        raise SystemExit("Wrong mono energy in %s" % path)
    return wins[win]
