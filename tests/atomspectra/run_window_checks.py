"""PR2 review 2, H2: the window checks of the stand (check_gui.py: s3c delete of a joined spectrum, s4b Clear "Yes", s4a Clear "No") on a build.
Real MainForm on a hidden desktop, REST stub. The stand is outside the repository: its directory comes ONLY from the environment variable PR2_GUI_DIR.
Usage: python run_window_checks.py <exeDir>; also called by run_review_tests.py. run() returns True = PASS, False = FAIL, None = SKIPPED (no PR2_GUI_DIR,
no check_gui.py, REST_NO_WINDOW_CHECKS=1): a skip is NOT a pass. Exit code of a skip is 0 (a maintainer without the stand is not failed), unless PR2_REQUIRE_WINDOWS=1.
Why the stand and not the harness: "No leaves the document as it was" lives in DCControlPanel.ClearMeasurementResult, which needs the MainForm."""
import os, subprocess, sys, tokenize
sys.stdout.reconfigure(encoding="utf-8")

def skipped(reason):
    print("WINDOW CHECKS: SKIPPED (" + reason + ") - the window checks were NOT run")

def unavailable_reason():
    gui = os.environ.get("PR2_GUI_DIR", "")
    if os.environ.get("REST_NO_WINDOW_CHECKS"):
        return "REST_NO_WINDOW_CHECKS is set"
    if not gui:
        return "PR2_GUI_DIR is not set"
    script = os.path.join(gui, "check_gui.py")
    if not os.path.isfile(script):
        return "no check_gui.py in PR2_GUI_DIR=" + gui

def script_error(script):
    try:
        with tokenize.open(script) as source:
            compile(source.read(), script, "exec")
    except (OSError, UnicodeError, SyntaxError) as error:
        return "cannot read or compile " + script + ": " + str(error)

def run_result(exe_dir, scenarios=()):
    reason = unavailable_reason()
    if reason:
        skipped(reason)
        return None
    gui = os.environ["PR2_GUI_DIR"]
    script = os.path.join(gui, "check_gui.py")
    error = script_error(script)
    if error:
        print("WINDOW CHECKS: ERROR: " + error)
        return 2
    try:
        p = subprocess.run([sys.executable, script, "mut"] + list(scenarios), capture_output=True, text=True, encoding="utf-8", errors="replace",
                           env=dict(os.environ, GUI_MUT_DIR=os.path.abspath(exe_dir), PYTHONIOENCODING="utf-8"), timeout=900)
    except (OSError, subprocess.TimeoutExpired) as error:
        print("WINDOW CHECKS: ERROR: " + str(error))
        return 2
    for output in (p.stdout, p.stderr):
        for line in output.splitlines():
            print("    " + line)
    code = p.returncode
    if code == 1 and "Traceback (most recent call last):" in p.stderr:
        code = 2
    print("WINDOW CHECKS: " + ("PASS" if code == 0 else "FAIL" if code == 1 else "ERROR (code %d)" % code))
    return code

def run(exe_dir, scenarios=()):
    code = run_result(exe_dir, scenarios)
    if code is None:
        return False if os.environ.get("PR2_REQUIRE_WINDOWS") else None
    return code == 0

if __name__ == "__main__":
    sys.exit(0 if run(sys.argv[1]) is not False else 1)
