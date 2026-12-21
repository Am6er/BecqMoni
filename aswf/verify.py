"""Cross-reader checks. Run verify.ps1 or pass the directory with the two builds."""
import hashlib
import os
from pathlib import Path
from struct import pack_into, unpack_from
import subprocess
import sys
import tempfile
from zlib import crc32

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT / "python"))
from aswf7 import Reader, Row, write
from g64 import Encoder, decode

SAMPLES = ROOT / "samples"
DEMO = SAMPLES / "demo.aswf"
HASH = "6a73807e12fc4828effbe1d5822773a121a1af5269454f5d7c7aa98ba5639970"
FULL = "rows=16 total=390000317688"
MIDDLE = "rows=4 total=9265"
EMPTY = "rows=0 total=0"


def check(ok, problem):
    if not ok:
        raise RuntimeError(problem)


def invoke(command, *args, expected=None, reject=False):
    p = subprocess.run([*command, *map(str, args)], capture_output=True, timeout=30)
    summary = p.stdout.splitlines()[-1:] or [b""]
    if (p.returncode != 0) != reject or (expected and summary[0] != expected.encode()):
        raise RuntimeError(f"{command[0]} {args} exit={p.returncode} expected={expected!r} "
                           f"reject={reject} got={summary!r} stderr={p.stderr!r}")


def verify_codec():
    encoder = Encoder()
    # Group ties choose bits. Whole-row ties choose RAW. Never carry old padding into a tail.
    for values, expected_code, payload in [
        ([0xffffffff]*1033, 4, b"\xff"*4132),
        ([1]*8+[0]*56, 64, b"\x01\xff"+bytes(7)),
        ([1, 1], 1, b"\x01\x01"),
        ([1]*9, 64, b"\x01\xff\x01"),
        ([0xffffffff]+[1]*8+[0]*55, 64, b"\x89\xc0"+b"\xff"*4+bytes(range(1, 9))),
        ([0]*65536, 0, b""),
    ]:
        code, data = encoder.encode(values)
        check(code == expected_code and data == payload, "canonical codec choice")
        check(decode(code, data, len(values)) == values, "canonical round trip")


def fixtures(folder, data):
    index = unpack_from("<Q", data, len(data)-24)[0]
    offsets = unpack_from("<16Q", data, index)

    def save(name, value):
        (folder / (name+".aswf")).write_bytes(value)

    for name, pos in [("header", 28), ("baseline", offsets[0]-1), ("footer", -1),
                      ("row0", offsets[1]-1), ("row6", offsets[7]-1), ("index", index+8)]:
        damaged = bytearray(data)
        damaged[pos] ^= 1
        save(name, damaged)
    save("short", data[:-1])

    # The same extension with and without the required flag, both with valid CRC.
    for name, tag in [("optional", 123), ("required", 0x8000 | 123)]:
        changed = bytearray(data)
        pack_into("<H", changed, offsets[0]+44, tag)
        pack_into("<I", changed, offsets[1]-4, crc32(changed[offsets[0]:offsets[1]-4]))
        save(name, changed)

    # Index checksum failure isolated from all offsets, with valid footer CRC.
    bad = bytearray(data)
    bad[-16] ^= 1
    pack_into("<I", bad, len(data)-4, crc32(bad[-40:-4]))
    save("index_crc", bad)
    meta = {"kind": "export", "source": "native"}
    write(folder/"empty.aswf", 1, meta, [])
    # Cross the 8192-offset page boundary, including the final implicit end.
    rows = (Row(10000000*(i+1), 1000000, 1, i, 0, [i % 2]) for i in range(8194))
    write(folder/"pages.aswf", 1, meta, rows)
    # A full 32-bit G64 group, followed by zero groups and a partial final group.
    counts = [0xffffffff]*64 + [0]*65
    write(folder/"wide.aswf", 129, meta, [Row(10000000, 1000000, 1, 0, 0, counts)])
    with Reader(folder/"wide.aswf") as r:
        row = r.row(0)
        check(row.counts == counts and row.code == 64, "G64 unsigned 32-bit group")


    # Exercise short packed tails and invalid sparse data with valid row CRCs.
    write(folder/"bits.aswf", 9, meta, [Row(1, 1, 1, 0, 0, [1]*9)])
    for name, payload in (("badpad", b"\x01\xff\x81"), ("duplicate", b"\x82\x00\x00"),
                          ("escape", b"\x81\xc0\x00"), ("trailing", b"\x00\x00\x00")):
        bad = bytearray((folder/"bits.aswf").read_bytes())
        start = unpack_from("<Q", bad, len(bad)-48)[0]
        bad[start+44:start+47] = payload
        pack_into("<I", bad, start+47, crc32(bad[start:start+47]))
        save(name, bad)


def verify(build, folder):
    verify_codec()
    programs = {
        "Python": [sys.executable, "-B", ROOT/"python"/"demo.py"],
        "Java": ["java", "-cp", os.pathsep.join(map(str, [build/"classes", build/"json.jar"])), "AswfDemo"],
        "C#": [build/"AswfDemo.exe"],
    }
    data = DEMO.read_bytes()
    check(hashlib.sha256(data).hexdigest() == HASH, "Unexpected demo.aswf hash")
    with Reader(DEMO) as reader:
        rows = list(reader.read_all())
        check(reader.baseline == (17,)+(0,)*1023, "baseline")
        check([r.code for r in rows] == [0, 1, 2, 4, 64, 64, 64, 64]*2, "codes")
        check([len(r.counts) for r in rows[5:9]] == [1024, 1001, 1024, 1024], "channel counts")
        check(rows[5].calibration != rows[7].calibration and rows[6].calibration == (0.5, 3.125),
              "calibrations")
        check(rows[4].counts[300] == 70004 and rows[3].counts[64] == 3000000064, "channel values")
    invoke([sys.executable, "-B", ROOT/"python"/"by_grid.py"])
    fixtures(folder, data)
    v8 = (SAMPLES / "v8/demo.aswf").read_bytes()
    check(v8[:6] == b"ASW8\x08\x00", "v8 demo header")
    for name, program in programs.items():
        path = folder / (name+"-v8.aswf")
        invoke(program, "write8", path)
        check(path.read_bytes() == v8, name+" output differs from v8/demo.aswf")
        for peer in programs.values():
            invoke(peer, "read", path, expected=FULL)
            invoke(peer, "slice", path, 5, 9, expected=MIDDLE)
            invoke(peer, "row", path, 3, expected="rows=1 total=195000002080")
        print(name, "v8 all fields and cross-read OK", flush=True)
    outputs = []
    for name, program in programs.items():
        path = folder / (name+".aswf")
        invoke(program, "write", path)
        check(path.read_bytes() == data, name+" output differs from demo.aswf")
        invoke(program, "write", path, reject=True)
        check(path.read_bytes() == data, name+" changed existing file")
        outputs.append(path)
        print(name, "write OK, byte-identical", len(data), "bytes", flush=True)

    for name, program in programs.items():
        for path in outputs:
            invoke(program, "read", path, expected=FULL)
            invoke(program, "slice", path, 5, 9, expected=MIDDLE)
            invoke(program, "row", path, 3, expected="rows=1 total=195000002080")
        for path, result in [(SAMPLES/"sample.aswf", "rows=1 total=8"),
                             (SAMPLES/"mixed.aswf", "rows=10 total=55"),
                             (folder/"empty.aswf", EMPTY), (folder/"optional.aswf", FULL),
                             (folder/"bits.aswf", "rows=1 total=9"),
                             (folder/"wide.aswf", "rows=1 total=274877906880")]:
            invoke(program, "read", path, expected=result)
        invoke(program, "read", folder/"pages.aswf", expected="rows=8194 total=4097")
        invoke(program, "slice", folder/"pages.aswf", 8191, 8194, expected="rows=3 total=2")
        for i in [0, 16]:
            invoke(program, "slice", DEMO, i, i, expected=EMPTY)
        invoke(program, "row", DEMO, 15, expected="rows=1 total=7680")
        for args in [("row", DEMO, -1), ("row", DEMO, 16), ("slice", DEMO, 9, 5),
                     ("slice", DEMO, 15, 17)]:
            invoke(program, *args, reject=True)
        for case in ["header", "baseline", "footer", "short", "index", "index_crc",
                     "row0", "row6", "required", "badpad", "duplicate", "escape", "trailing"]:
            invoke(program, "read", folder/(case+".aswf"), reject=True)
        for case in ["row0", "index", "required"]:
            invoke(program, "slice", folder/(case+".aswf"), 5, 9, expected=MIDDLE)
        invoke(program, "slice", folder/"row6.aswf", 5, 9, reject=True)
        print(name, "read, slice, row, edge cases and corruption checks OK", flush=True)
    print("PASS: 3 writers x 3 readers")


if __name__ == "__main__":
    build_dir = Path(sys.argv[1]).resolve()
    with tempfile.TemporaryDirectory(dir=build_dir) as tmp:
        verify(build_dir, Path(tmp))
