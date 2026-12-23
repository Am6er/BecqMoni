"""Автономные TCP и REST стенды T271. Окна и оборудование не используются."""

from pathlib import Path
import re
import sys


def check_report(name, output):
    """Проверить итоговые счётчики, включая полноту отчёта."""
    if name == "tcp":
        rules = [
            (r"^mock tests \(base, real build\): (\d+)/(\d+)$", 35),
            (r"^mock tests \(base, source build\): (\d+)/(\d+)$", 35),
            (r"^mutations red: (\d+)/(\d+)$", 22),
        ]
        if "TCP only: PASS" not in output:
            raise RuntimeError("Нет успешного итога TCP")
    elif name == "rest":
        rules = [
            (r"^rest mock tests \(base, real build\): (\d+)/(\d+)$", 278),
            (r"^rest mutations red: (\d+)/(\d+)$", 143),
            (r"^real-build mutations red: (\d+)/(\d+)$", 37),
        ]
        matches = re.findall(
            r"^rest mock tests \(base, source build\): (\d+)/(\d+), n/a: (\d+)$",
            output, re.MULTILINE)
        if len(matches) != 1:
            raise RuntimeError("Нет итога исходной сборки REST")
        passed, total, unavailable = map(int, matches[0])
        # Some controller and form scenarios cannot run against the source stubs.
        # Require the established minimum of executable source scenarios too.
        if total < 278 or passed < 207 or passed + unavailable != total:
            raise RuntimeError(f"Неполный итог исходной сборки REST: {matches[0]}")
    else:
        raise ValueError(name)
    for pattern, minimum in rules:
        matches = re.findall(pattern, output, re.MULTILINE)
        if len(matches) != 1:
            raise RuntimeError(f"Отсутствует или повторяется итог {name}: {pattern}")
        passed, total = map(int, matches[0])
        if total < minimum or passed != total:
            raise RuntimeError(f"Неполный итог {name}: {passed}/{total}, минимум {minimum}")


def run_stand(name, step, work, binary):
    root = Path(__file__).resolve().parents[1]
    work = Path(work).resolve()
    binary = Path(binary).resolve()
    base = Path("D:/BqMoni_Claude").resolve()
    if base not in work.parents:
        raise ValueError(f"Рабочий каталог стендов должен быть внутри {base}: {work}")
    if not (binary / "BecquerelMonitor.exe").is_file():
        raise FileNotFoundError(binary / "BecquerelMonitor.exe")
    work.mkdir(parents=True, exist_ok=True)
    src = root / "BecquerelMonitor"
    common = {"PYTHONDONTWRITEBYTECODE": "1", "PYTHONUTF8": "1"}
    if name not in ("tcp", "rest"):
        raise ValueError(name)
    folder = work / name
    folder.mkdir(exist_ok=False)
    env = dict(common, REST_WORK=str(folder))
    if name == "tcp":
        args = [sys.executable, str(root / "tests/atomspectra/run_review_tests.py"),
                str(binary), str(src), "--tcp-only"]
    else:
        # Проверяем каждую подмену на её целевом сценарии. Проверки
        # остальных сценариев для каждой подмены нужны для диагностики.
        env["REST_TARGET_ONLY"] = "1"
        env["REST_MUTATION_JOBS"] = "3"
        args = [sys.executable, str(root / "tests/atomspectra/rest_suite.py"),
                str(binary), str(src)]
    output = step("AtomSpectra " + name.upper(), args, env=env)
    check_report(name, output)
