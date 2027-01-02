"""Version-matched Windows binaries and data for the BecqMoni reference tools."""
import hashlib
import os
from pathlib import Path
import subprocess
import sys

HERE = Path(__file__).resolve().parent
VERSION = "11.5.0"
DATASETS = {
    "G4LEDATA": "G4EMLOW9.0",
    "G4RADIOACTIVEDATA": "RadioactiveDecay6.1.4",
    "G4LEVELGAMMADATA": "PhotonEvaporation6.1.2",
    "G4ENSDFSTATEDATA": "G4ENSDFSTATE3.0",
    "G4PARTICLEXSDATA": "G4PARTICLEXS4.2",
    "G4NEUTRONHPDATA": "G4NDL4.7.1",
    "G4PIIDATA": "G4PII1.3",
    "G4REALSURFACEDATA": "RealSurface2.2",
    "G4SAIDXSDATA": "G4SAIDDATA2.0",
    "G4ABLADATA": "G4ABLA3.3",
    "G4INCLDATA": "G4INCL1.3",
    "G4CHANNELINGDATA": "G4CHANNELING2.0",
}
OPTIONAL = {
    "G4NUDEXLIBDATA": "G4NUDEXLIB1.0",
    "G4URRPTDATA": "G4URRPT1.1",
    "G4PARTICLEHPDATA": "G4TENDL1.4",
}


def root():
    return Path(os.environ.get("G4ROOT", Path.home() / "source/repos/GEANT4")).resolve()


def data_paths():
    base = root()
    return {k: base / v for k, v in DATASETS.items()}


def build_dir():
    # Keep different worktrees and ABI versions apart even for identical repo names.
    key = hashlib.sha256(os.path.normcase(str(HERE)).encode()).hexdigest()[:12]
    return Path(r"D:\BqMoni_Claude\g4cf") / key / VERSION


def install_dir():
    return root() / ("geant4-%s-win64" % VERSION)


PROFILE = "Geant4 %s %s %s" % (VERSION, DATASETS["G4LEDATA"], DATASETS["G4RADIOACTIVEDATA"])
BANNER = "geant4-11-05-ref-00"


def runtime(tool):
    exe = Path(os.environ.get(tool.upper() + "_EXE", build_dir() / (tool + ".exe"))).resolve()
    stamp = Path(str(exe) + ".version")
    if not exe.is_file() or not stamp.is_file():
        raise SystemExit("Missing binary or version stamp: %s. Run tools/g4cf/build.ps1" % exe)
    expected = [tool, VERSION, hashlib.sha256(exe.read_bytes()).hexdigest()]
    if stamp.read_text(encoding="ascii").split() != expected:
        raise SystemExit("Wrong tool, Geant4 version or executable checksum: %s" % exe)
    lib = install_dir() / "bin"
    for dll in ("G4run.dll", "G4global.dll", "G4processes_core.dll", "G4processes_hadronic.dll"):
        if not (lib / dll).is_file():
            raise SystemExit("Missing library: " + str(lib / dll))
    if any(exe.parent.glob("G4*.dll")):
        raise SystemExit("Shadowing Geant4 DLL next to " + str(exe))
    # Windows searches the current directory before PATH. Keep relative scene paths.
    if Path.cwd().resolve() != lib.resolve() and any(Path.cwd().glob("G4*.dll")):
        raise SystemExit("Shadowing Geant4 DLL in current directory: " + str(Path.cwd()))
    data = data_paths()
    for path in data.values():
        if not path.is_dir():
            raise SystemExit("Missing Geant4 dataset: " + str(path))
    for key, name in (("G4LEDATA", "dpwa/grid.dat"), ("G4RADIOACTIVEDATA", "z39.a88")):
        if not (data[key] / name).is_file():
            raise SystemExit("Incomplete Geant4 dataset: " + str(data[key]))
    env = os.environ.copy()
    env["PATH"] = str(lib) + os.pathsep + env["PATH"]
    env["GEANT4_DATA_DIR"] = env["G4ROOT"] = str(root())
    env.update({k: str(v) for k, v in data.items()})
    env.pop("G4TENDLDATA", None)
    for key, name in OPTIONAL.items():
        path = root() / name
        env.pop(key, None)
        if path.is_dir():
            env[key] = str(path)
    return str(exe), env


def build():
    dest = build_dir()
    cmake_dir = install_dir() / "lib/cmake/Geant4"
    if not (cmake_dir / "Geant4Config.cmake").is_file():
        raise SystemExit("Missing Geant4 package: " + str(cmake_dir))
    subprocess.run(["cmake", "-S", HERE, "-B", dest, "-G", "Ninja",
                    "-DCMAKE_BUILD_TYPE=Release", "-DGeant4_DIR=" + str(cmake_dir)], check=True)
    subprocess.run(["cmake", "--build", dest, "--parallel", "2"], check=True)
    print(dest)


if __name__ == "__main__":
    if sys.argv[1:] == ["build"]:
        build()
    elif sys.argv[1:2] in (["g4cf"], ["g4eta"]):
        binary, environment = runtime(sys.argv[1])
        print("SETUP " + PROFILE, flush=True)
        sys.exit(subprocess.call([binary, *sys.argv[2:]], env=environment))
    else:
        sys.exit("Use build, g4cf or g4eta")
