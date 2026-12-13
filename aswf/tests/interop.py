"""Verify installed SDK consumers. Invoked from verify-sdk.ps1."""
import os
from pathlib import Path
import subprocess
from struct import pack_into, unpack_from
from zlib import crc32
import sys
import tempfile

from aswf import AswfReader, AswfWriter

ROOT = Path(__file__).resolve().parents[1]
# Use the original reference writer for independent positive and negative fixtures.
sys.path.insert(0, str(ROOT))
from verify import DEMO, EMPTY, FULL, MIDDLE, SAMPLES, check, fixtures, invoke

SDK_FULL = "rows=3 total=4294967347"
SDK_MIDDLE = "rows=2 total=4294967339"
SDK_ROW = "rows=1 total=4294967297"


def check_content(path):
    with AswfReader(path) as src:
        check(src.metadata.get("title") == "SDK" and src.metadata["kind"] == "export"
              and src.metadata["source"] == "native", "wrong header")
        check(src.baseline == (17, 0, 0, 0, 0) and src.baseline_type == 1, "wrong baseline")
        rows = list(src.read_all())
        check(len(rows) == 3, "missing row")
        for i, row in enumerate(rows):
            check((row.session, row.sequence, row.duration_us, row.end_ticks) ==
                  (7, i, 1000000, (i+1)*10000000), f"wrong timing/identity #{i}")
        check([r.grid for r in rows] == [0, 1, 255], "wrong grids")
        check([r.calibration for r in rows] == [(0, 3), (1, 2.5), (0.25, 4)], "wrong calibration")
        check([r.counts for r in rows] == [[1, 0, 3, 4, 0], [0, 4294967295, 2], [0]*64+[42]],
              "wrong channel values")
        check(rows[0].temperature == 21.5 and rows[2].telemetry["org.example.pressure.v1"] ==
              {"value": 101325, "unit": "Pa"}, "wrong sensors")


def check_copy(source, target):
    with AswfReader(source) as a, AswfReader(target) as b:
        for key in ("channels", "minor", "mask", "metadata_json", "baseline_type", "baseline", "count"):
            check(getattr(a, key) == getattr(b, key), f"{target}: different {key}")
        for old, new in zip(a, b):
            # Writers may choose different lossless encodings of the same channels.
            old.code = new.code = None
            check(old == new, f"{target}: different row {old.index}")


def invalid_rows(folder):
    """Preserve the checksums so these exercise the decoder, not just CRC rejection."""
    results = []
    def mutate(name, source, i, update):
        data = bytearray(source.read_bytes())
        index = unpack_from("<Q", data, len(data)-24)[0]
        start = unpack_from("<Q", data, index+i*8)[0]
        size = unpack_from("<I", data, start+4)[0]
        end = start+size-4
        update(data, start)
        pack_into("<I", data, end, crc32(data[start:end]))
        file = folder/(name+".aswf")
        file.write_bytes(data)
        results.append(file)
    mutate("reserved_code", DEMO, 0, lambda b, p: pack_into("B", b, p+40, 17))
    mutate("bad_grid", DEMO, 0, lambda b, p: pack_into("B", b, p+41, 12))
    mutate("missing_inline", DEMO, 0, lambda b, p: pack_into("B", b, p+41, 255))
    mutate("unexpected_inline", DEMO, 6, lambda b, p: pack_into("B", b, p+41, 0))
    mutate("unordered", DEMO, 0, lambda b, p: pack_into("<H", b, p+52, 2))
    mutate("undeclared", DEMO, 0, lambda b, p: pack_into("<H", b, p+52, 16501))
    mutate("invalid_payload", DEMO, 0, lambda b, p: pack_into("<H", b, p+42, 0xffff))
    mutate("bad_padding", SAMPLES/"sample.aswf", 0, lambda b, p: pack_into("B", b, p+47, 0xf0))
    mutate("conflict", DEMO, 1, lambda b, p: pack_into("<I", b, p+36, 0))
    # The first demo row has code 0 and begins with a four-byte temperature TLV.
    mutate("temperature_nan", DEMO, 0, lambda b, p: pack_into("<f", b, p+48, float("nan")))
    mutate("negative_dose", DEMO, 0, lambda b, p: pack_into("<HHf", b, p+44, 2, 4, -1.0))
    # Header edits have the same encoded length so the offsets remain valid.
    for name, old, new in [
        ("declared_sensor", b"org.example.humidity.v1", b"org.example.pressure.v1"),
        ("duplicate_key", b'"title":"SDK"', b'"kind":"x"'),
        ("grid_key", b'"1":{"channels"', b'"x":{"channels"'),
        ("float_channels", b'"channels":3,"calibration":[1.0,', b'"channels":3.0,"calibration":[1,'),
        ("lone_surrogate", b'"title":"SDK"', br'"k":"\ud800"'),
    ]:
        source = DEMO if name == "declared_sensor" else SAMPLES/"sdk.aswf"
        data = bytearray(source.read_bytes())
        size = unpack_from("<I", data, 8)[0]
        header = data[32:32+size]
        check(header.count(old) == 1 and len(new) <= len(old), name)
        data[32:32+size] = header.replace(old, new.ljust(len(old)))
        h = crc32(data[:28]+data[32:32+size])
        pack_into("<I", data, 28, h)
        pack_into("<I", data, len(data)-12, h)
        pack_into("<I", data, len(data)-4, crc32(data[-40:-4]))
        path = folder/(name+".aswf")
        path.write_bytes(data)
        results.append(path)
    return results


def verify(build, folder):
    programs = {
        "python": [sys.executable, "-I", "-B", ROOT/"examples/python/example.py"],
        "java": ["java", "-Xmx64m", "-cp", os.pathsep.join(map(str, [
            build/"classes", ROOT/"packages/java/aswf-7.0.0.jar"])), "Example"],
        "csharp": [build/"Example.exe"],
    }
    if (build/"modern/Consumer.dll").exists():
        programs["nuget"] = ["dotnet", build/"modern/Consumer.dll"]
    files = build/"files"
    files.mkdir(exist_ok=True)
    fixtures(folder, DEMO.read_bytes())
    invalid = invalid_rows(folder)
    # All six G64 bit widths, sparse escapes, non-64 tail and uint32 extremes.
    values = sum(([n]*64 for n in (1, 3, 15, 255, 65535, 4294967295)), []) + [0]*130
    values[-1] = 4294967295
    with AswfWriter(folder/"groups.aswf", len(values)) as dst:
        dst.write(values)
    for name, program in programs.items():
        path = files/(name+".aswf")
        invoke(program, "write", path)
        check_content(path)
        original = path.read_bytes()
        invoke(program, "write", path, reject=True)
        check(path.read_bytes() == original, "overwrote file")
        print(name, "write, fields and overwrite protection OK", flush=True)

    for name, program in programs.items():
        for sample in SAMPLES.glob("*.aswf"):
            target = folder/(name+"-"+sample.name)
            invoke(program, "copy", sample, target)
            check_copy(sample, target)
        for path in files.glob("*.aswf"):
            invoke(program, "read", path, expected=SDK_FULL)
            invoke(program, "slice", path, 1, 3, expected=SDK_MIDDLE)
            invoke(program, "row", path, 1, expected=SDK_ROW)
        for path, result in [(DEMO, FULL), (SAMPLES/"sample.aswf", "rows=1 total=8"),
                             (SAMPLES/"mixed.aswf", "rows=10 total=55"),
                             (folder/"empty.aswf", EMPTY), (folder/"optional.aswf", FULL),
                             (folder/"pages.aswf", "rows=8194 total=4097"),
                             (folder/"groups.aswf", f"rows=1 total={sum(values)}"),
                             (folder/"wide.aswf", "rows=1 total=274877906880")]:
            invoke(program, "read", path, expected=result)
        invoke(program, "slice", DEMO, 5, 9, expected=MIDDLE)
        invoke(program, "slice", DEMO, 16, 16, expected=EMPTY)
        invoke(program, "row", DEMO, 15, expected="rows=1 total=7680")
        for args in [("row", DEMO, -1), ("row", DEMO, 16), ("slice", DEMO, 9, 5),
                     ("slice", DEMO, 15, 17)]:
            invoke(program, *args, reject=True)
        for malformed in invalid:
            invoke(program, "read", malformed, reject=True)
        for case in ["header", "baseline", "footer", "short", "index", "index_crc",
                     "row0", "row6", "required"]:
            invoke(program, "read", folder/(case+".aswf"), reject=True)
        for case in ["row0", "index", "required"]:
            invoke(program, "slice", folder/(case+".aswf"), 5, 9, expected=MIDDLE)
        invoke(program, "slice", folder/"row6.aswf", 5, 9, reject=True)
        print(name, "read, slice, row, edge cases and corruption checks OK", flush=True)
    return programs


if __name__ == "__main__":
    build_dir = Path(sys.argv[1]).resolve()
    with tempfile.TemporaryDirectory(dir=build_dir) as tmp:
        programs = verify(build_dir, Path(tmp))
        if len(sys.argv) > 2:
            subprocess.run(["pwsh", "-NoProfile", "-File", ROOT/"tests/android.ps1",
                            "-Build", build_dir, "-Serial", sys.argv[2]], check=True)
            path = build_dir/"files/android.aswf"
            check_content(path)
            for stem in ("sample", "mixed", "demo"):
                check_copy(SAMPLES/(stem+".aswf"), build_dir/"android"/(stem+".copy"))
            for program in programs.values():
                invoke(program, "read", path, expected=SDK_FULL)
                invoke(program, "slice", path, 1, 3, expected=SDK_MIDDLE)
                invoke(program, "row", path, 1, expected=SDK_ROW)
            programs["android"] = None
    print(f"PASS: {len(programs)} x {len(programs)} SDK consumers")
